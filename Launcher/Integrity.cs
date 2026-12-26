using System.IO.Compression;
using System.Security.Cryptography;

namespace GoMazing;

public sealed record FileReport(int Count, List<string> Missing, List<string> Changed, List<string> Unreadable)
{
    public bool Clean => Missing.Count + Changed.Count + Unreadable.Count == 0;
    public string Summary => $"Проверено файлов: {Count:N0}\nОтсутствуют: {Missing.Count}\nИзменены: {Changed.Count}\nНет доступа: {Unreadable.Count}";
    public string Save(string folder)
    {
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"Проверка-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        using var log = new StreamWriter(file);
        log.WriteLine(Summary);
        log.WriteLine("\nОтсутствуют");
        foreach (var s in Missing) log.WriteLine(s);
        log.WriteLine("\nИзменены");
        foreach (var s in Changed) log.WriteLine(s);
        log.WriteLine("\nНет доступа");
        foreach (var s in Unreadable) log.WriteLine(s);
        return file;
    }
}

public static class Integrity
{
    public static FileReport Verify(string directory, Server server, IProgress<Transfer> progress, CancellationToken token)
    {
        using var resource = typeof(Integrity).Assembly.GetManifestResourceStream("Gomazing.Files")
            ?? throw new InvalidDataException("Список файлов не встроен в лаунчер.");
        return VerifyCatalog(resource,directory,server,progress,token);
    }

    internal static FileReport VerifyCatalog(Stream resource,string directory,Server server,IProgress<Transfer> progress,CancellationToken token)
    {
        using var catalog = new BinaryReader(new GZipStream(resource,CompressionMode.Decompress));
        if (!server.Sha256.Equals(catalog.ReadString(),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Каталог файлов не соответствует выбранной версии игры.");
        int count = catalog.ReadInt32();
        var result = new FileReport(count,[],[],[]);
        var meter = new Installer(server,progress);
        long done = 0;
        const string stage = "Проверка файлов";
        meter.Report(stage,0,server.UnpackedBytes);
        byte[] buffer = new byte[256*1024];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            string relative = catalog.ReadString();
            long size = catalog.ReadInt64();
            var expected = catalog.ReadBytes(32);
            try
            {
                string file = GameShaders.VerificationPath(directory, relative, expected);
                using var input = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                if (input.Length != size) result.Changed.Add(relative);
                else
                {
                    long pos = 0;
                    int n;
                    while ((n = input.Read(buffer)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        hash.AppendData(buffer,0,n);
                        pos += n;
                        meter.Report(stage,done + pos,server.UnpackedBytes);
                    }
                    if (!hash.GetHashAndReset().SequenceEqual(expected)) result.Changed.Add(relative);
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { result.Missing.Add(relative); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                hash.GetHashAndReset();
                result.Unreadable.Add(relative);
            }
            done += size;
            meter.Report(stage,done,server.UnpackedBytes);
        }
        if (done != server.UnpackedBytes) throw new InvalidDataException("Ошибка размера каталога файлов.");
        return result;
    }
}
