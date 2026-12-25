using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace GoMazing;

public record Transfer(string Stage, long Done, long Total)
{
    public double Percent => Done * 100d / Total;
    public static string Size(long bytes) => $"{bytes / 1e9:0.00} ГБ";
}

public sealed class Rate
{
    readonly Queue<(double Time, long Bytes)> points = new();
    Transfer? last;
    public double Measure(Transfer p, double seconds)
    {
        if (p.Stage != last?.Stage || p.Done < last.Done) points.Clear();
        last = p;
        points.Enqueue((seconds,p.Done));
        while (points.Count > 1 && seconds - points.Peek().Time > 6) points.Dequeue();
        var first = points.Peek();
        return seconds - first.Time >= .5 ? (p.Done - first.Bytes) / (seconds - first.Time) : 0;
    }

    public static string Clock(double seconds)
    {
        long n = (long)Math.Ceiling(seconds);
        return $"{n / 3600:00}:{n / 60 % 60:00}:{n % 60:00}";
    }
}

public sealed class Installer(Server server, IProgress<Transfer> progress)
{
    const int BufferSize = 512 * 1024;
    long last;
    string lastStage = "";

    public void Report(string stage, long done, long total)
    {
        long now = Environment.TickCount64;
        if (lastStage != stage || done == 0 || done == total || now - last >= 120)
        {
            lastStage = stage;
            progress.Report(new(stage, done, total));
            last = now;
        }
    }

    public static void CheckSpace(string folder, long bytes)
    {
        var drive = new DriveInfo(Path.GetPathRoot(folder)!);
        if (drive.DriveFormat == "FAT32")
            throw new IOException("Выберите диск NTFS или exFAT для больших файлов.");
        if (drive.AvailableFreeSpace < bytes + 256 * 1024 * 1024)
            throw new IOException($"Освободите место на диске {drive.Name} Для установки нужно около {Transfer.Size(bytes + 268435456)}.");
    }

    public Task<string> Install(string parent, string? local, CancellationToken token)
    {
        var destination = Path.Combine(parent, "Sergevsk Online");
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"Папка {destination} уже существует. Выберите другую папку или укажите установленную игру.");
        return InstallCore(parent, destination, local, false, token);
    }

    public Task<string> Update(string folder, string? local, CancellationToken token)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"Папка игры {folder} не найдена.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string parent = Path.GetDirectoryName(full) ?? throw new IOException("Не удалось определить папку для обновления.");
        return InstallCore(parent, full, local, true, token);
    }

    async Task<string> InstallCore(string parent, string destination, string? local, bool replace, CancellationToken token)
    {
        string file = local ?? Path.Combine(parent, $".gmz-{server.Sha256[..16]}.part");
        long remaining = local == null ? Math.Max(0, server.ArchiveBytes - (File.Exists(file) ? new FileInfo(file).Length : 0)) : 0;
        CheckSpace(parent, server.UnpackedBytes + remaining);
        if (local == null)
            await Release.Fetch(server, file, Report, token);

        bool done = false;
        try
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize);
            Verify(input, token);
            string path = Unpack(input, parent, destination, replace, token);
            done = true;
            return path;
        }
        catch (InvalidDataException)
        {
            if (local == null) File.Delete(file);
            throw;
        }
        finally
        {
            if (local == null && done)
            {
                try { File.Delete(file); } catch (IOException) { }
            }
        }
    }

    void Verify(FileStream file, CancellationToken token)
    {
        if (file.Length != server.ArchiveBytes)
            throw new InvalidDataException($"Неверный размер ZIP. Нужен архив игры размером {Transfer.Size(server.ArchiveBytes)}.");
        Report("Проверка ZIP", 0, file.Length);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[BufferSize];
        int n;
        while ((n = file.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, n);
            Report("Проверка ZIP", file.Position, file.Length);
        }
        if (!server.Sha256.Equals(Convert.ToHexString(hash.GetHashAndReset()), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма ZIP не совпала. Выберите исходный архив игры или скачайте его заново.");
        file.Position = 0;
    }

    string Unpack(Stream file, string parent, string destination, bool replace, CancellationToken token)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, true);
        string[] starters = zip.Entries.Where(e => e.Name.Equals(Game.Starter, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.FullName).ToArray();
        if (starters.Length != 1 || zip.Entries.Sum(e => e.Length) != server.UnpackedBytes)
            throw new InvalidDataException("Проверьте версию архива, размер распаковки и файл запуска.");
        string prefix = starters[0][..^Game.Starter.Length];
        string staging = Path.Combine(parent, ".gmz-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            byte[] buffer = new byte[BufferSize];
            long done = 0;
            Report("Распаковка", 0, server.UnpackedBytes);
            foreach (var e in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (e.FullName == prefix || !e.FullName.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string relative = e.FullName[prefix.Length..].Replace('/', '\\');
                var parts = relative.TrimEnd('\\').Split('\\');
                if (parts.Any(p => p.Length == 0 || p.EndsWith('.') || p.EndsWith(' ') ||
                    p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    Regex.IsMatch(p, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase)))
                    throw new InvalidDataException("В архиве недопустимый путь.");
                string path = Path.GetFullPath(Path.Combine(staging, relative));
                if (!path.StartsWith(staging + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Путь выходит за пределы папки игры.");
                if (relative.EndsWith('\\')) { Directory.CreateDirectory(path); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var source = e.Open();
                using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                int n;
                while ((n = source.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    target.Write(buffer, 0, n);
                    done += n;
                    Report("Распаковка", done, server.UnpackedBytes);
                }
                if (target.Position != e.Length) throw new InvalidDataException($"Повреждён файл {e.Name}.");
            }
            token.ThrowIfCancellationRequested();
            if (!Game.Installed(staging) || done != server.UnpackedBytes)
                throw new InvalidDataException("Архив не содержит полного клиента игры.");
            File.WriteAllText(Path.Combine(staging, Game.VersionFile), server.GameVersion);
            if (!replace)
            {
                Directory.Move(staging, destination);
                return destination;
            }
            string backup = destination + ".old-" + Guid.NewGuid().ToString("N");
            Directory.Move(destination, backup);
            try
            {
                Directory.Move(staging, destination);
            }
            catch
            {
                if (!Directory.Exists(destination) && Directory.Exists(backup)) Directory.Move(backup, destination);
                throw;
            }
            try { Directory.Delete(backup, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return destination;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }
}
