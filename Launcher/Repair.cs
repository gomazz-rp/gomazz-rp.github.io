using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace GoMazing;

public static class Repair
{
    sealed record RangeMap(string Archive, Dictionary<string, long[]> Files);
    sealed record Entry(string Relative, long Size, byte[] Hash, long Offset, long Compressed, int Method, bool Replace);

    public static async Task<int> Restore(string folder, Server server, FileReport report, bool replaceChanged,
        string backup, IProgress<Transfer> progress, CancellationToken token)
    {
        using var catalog = Open("Gomazing.Files");
        using var ranges = Open("Sergevsk.Ranges");
        return await Restore(folder, server, report, replaceChanged, backup, progress, token, catalog, ranges);
    }

    static Stream Open(string name) => typeof(Repair).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidDataException("В лаунчере отсутствует каталог восстановления.");

    static List<Entry> Plan(Server server, FileReport report, bool replaceChanged, Stream catalog, Stream ranges,
        CancellationToken token)
    {
        using var index = new GZipStream(ranges, CompressionMode.Decompress);
        var map = JsonSerializer.Deserialize<RangeMap>(index);
        using var files = new BinaryReader(new GZipStream(catalog, CompressionMode.Decompress));
        if (map?.Files == null || !server.Sha256.Equals(map.Archive, StringComparison.OrdinalIgnoreCase) ||
            !server.Sha256.Equals(files.ReadString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Каталог восстановления не соответствует версии игры.");

        var missing = report.Missing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = replaceChanged ? report.Changed.ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var result = new List<Entry>();
        int count = files.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            string relative = files.ReadString();
            long size = files.ReadInt64();
            byte[] hash = files.ReadBytes(32);
            bool replace = changed.Contains(relative);
            if (!replace && !missing.Contains(relative)) continue;
            if (!map.Files.TryGetValue(relative.Replace('\\', '/'), out var range) ||
                range.Length != 3 || range[0] < 0 || range[1] < 0 || range[0] > server.ArchiveBytes - range[1] ||
                range[2] is not (0 or 8) || size < 0 || hash.Length != 32 || (range[2] == 0 && size != range[1]))
                throw new InvalidDataException($"Нет корректных данных для восстановления {relative}.");
            result.Add(new(relative, size, hash, range[0], range[1], (int)range[2], replace));
        }
        if (result.Count != missing.Count + changed.Count)
            throw new InvalidDataException("Отчёт не соответствует каталогу восстановления.");
        return result;
    }

    internal static async Task<int> Restore(string folder, Server server, FileReport report, bool replaceChanged,
        string backup, IProgress<Transfer> progress, CancellationToken token, Stream catalog, Stream ranges,
        HttpClient? client = null)
    {
        if (server.Parts.Length == 0)
            throw new InvalidDataException("Для восстановления нужны части архива на GitHub.");
        var plan = Plan(server, report, replaceChanged, catalog, ranges, token);
        if (plan.Count == 0) return 0;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string staging = Path.Combine(root, ".sergevsk-repair-" + Guid.NewGuid().ToString("N"));
        CheckLink(root);
        Directory.CreateDirectory(staging);
        try
        {
            // Count compressed bytes and one extra unit per file for verification and replacement.
            long total = plan.Sum(e => e.Compressed + 1);
            long done = 0;
            var meter = new Installer(server, progress);
            const string stage = "Восстановление файлов";
            meter.Report(stage, 0, total);
            foreach (var entry in plan)
            {
                token.ThrowIfCancellationRequested();
                string destination = SafePath(root, entry.Relative);
                string packed = Path.Combine(staging, "packed.tmp");
                string ready = Path.Combine(staging, "ready.tmp");
                using (var stream = new FileStream(packed, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, true))
                {
                    await FetchEntry(server, entry, stream, n => meter.Report(stage, done + n, total), token, client);
                    stream.Position = 0;
                    using var deflated = entry.Method == 8 ? new DeflateStream(stream, CompressionMode.Decompress, true) : null;
                    await Unpack((Stream?)deflated ?? stream, ready, entry, token);
                }
                File.Delete(packed);
                token.ThrowIfCancellationRequested();
                destination = SafePath(root, entry.Relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (entry.Replace)
                {
                    CheckLink(root);
                    CheckLink(backup);
                    string original = SafePath(backup, entry.Relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    File.Replace(ready, destination, original);
                }
                else
                {
                    File.Move(ready, destination);
                }
                done += entry.Compressed + 1;
                meter.Report(stage, done, total);
            }
            return plan.Count;
        }
        finally
        {
            try { Directory.Delete(staging, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static async Task FetchEntry(Server server, Entry entry, Stream target, Action<long> progress,
        CancellationToken token, HttpClient? client)
    {
        long offset = entry.Offset, remaining = entry.Compressed, partStart = 0;
        foreach (var part in server.Parts)
        {
            if (remaining == 0) return;
            long partEnd = partStart + part.Bytes;
            if (offset < partEnd)
            {
                long count = Math.Min(remaining, partEnd - offset);
                long done = entry.Compressed - remaining;
                await Release.FetchRange(part, offset - partStart, count, target, n => progress(done + n), token, client);
                offset += count;
                remaining -= count;
            }
            partStart = partEnd;
        }
        if (remaining != 0) throw new InvalidDataException("Части релиза не покрывают диапазон файла.");
    }

    static async Task Unpack(Stream source, string path, Entry entry, CancellationToken token)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int n;
        while ((n = await source.ReadAsync(buffer, token)) > 0)
        {
            if (n > entry.Size - output.Position) throw new InvalidDataException($"Неверный размер файла {entry.Relative}.");
            hash.AppendData(buffer, 0, n);
            await output.WriteAsync(buffer.AsMemory(0, n), token);
        }
        if (output.Position != entry.Size || !hash.GetHashAndReset().SequenceEqual(entry.Hash))
            throw new InvalidDataException($"SHA-256 или размер файла {entry.Relative} не совпали с оригиналом.");
    }

    internal static string SafePath(string root, string relative)
    {
        string path = root;
        foreach (string part in relative.Split(['/', '\\']))
        {
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("Недопустимый путь восстановления.");
            path = Path.Combine(path, part);
            CheckLink(path);
        }
        return path;
    }

    internal static void CheckLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Путь восстановления содержит ссылку или точку подключения: {path}");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
    }
}
