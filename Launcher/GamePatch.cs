using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GoMazing;

internal sealed record GamePatchFile(string Path, string? BaseSha256, long Bytes, string Sha256, string? PreviousSha256 = null);

internal sealed class GamePatch
{
    static readonly Lazy<GamePatch> Embedded = new(() => Load("Sergevsk.GamePatch"));
    static readonly Lazy<GamePatch> Rebrand = new(() => Load("Sergevsk.GamePatch83"));
    static readonly Lazy<GamePatch> Released = new(() => Load("Sergevsk.GamePatch81"));
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    sealed record Manifest(string BaseVersion, string Version, ReleasePart Archive, GamePatchFile[] Files, string? PreviousVersion = null);
    readonly Manifest manifest;
    readonly HashSet<string> affected;

    GamePatch(byte[] metadata)
    {
        manifest = JsonSerializer.Deserialize<Manifest>(metadata) ?? throw new InvalidDataException("Нет манифеста обновления.");
        if (!Updates.IsNewer(Updates.ParseVersion(Version), Updates.ParseVersion(BaseVersion)) ||
            (manifest.PreviousVersion is string previous &&
             (!Updates.IsNewer(Updates.ParseVersion(previous), Updates.ParseVersion(BaseVersion)) ||
              !Updates.IsNewer(Updates.ParseVersion(Version), Updates.ParseVersion(previous)))) ||
            manifest.Archive.Bytes <= 0 || !IsHash(manifest.Archive.Sha256) || manifest.Files.Length == 0)
            throw new InvalidDataException("Некорректный манифест обновления игры.");
        Release.Validate(manifest.Archive.Url);
        affected = new(Paths);
        foreach (var file in manifest.Files)
        {
            if (file.Path == Game.VersionFile || file.Path.Contains('\\') || file.Bytes <= 0 ||
                !IsHash(file.Sha256) || (file.BaseSha256 is not null && !IsHash(file.BaseSha256)) ||
                (file.PreviousSha256 is not null && !IsHash(file.PreviousSha256)) ||
                !affected.Add(file.Path))
                throw new InvalidDataException("Некорректный список файлов обновления.");
        }
    }

    internal static GamePatch Current => Embedded.Value;
    internal static GamePatch? ForVersion(string? version) =>
        version == Current.Version ? Current : version == Released.Value.Version ? Released.Value :
        version == Rebrand.Value.Version ? Rebrand.Value : null;
    internal static GamePatch? ForVersion(Version version) =>
        version == Updates.ParseVersion(Current.Version) ? Current :
        version == Updates.ParseVersion(Released.Value.Version) ? Released.Value :
        version == Updates.ParseVersion(Rebrand.Value.Version) ? Rebrand.Value : null;
    internal string BaseVersion => manifest.BaseVersion;
    internal string Version => manifest.Version;
    internal GamePatch? Predecessor => BaseVersion == Current.Version ? Current : null;
    internal bool Accepts(string version) => version == BaseVersion || version == manifest.PreviousVersion;

    static GamePatch Load(string resourceName)
    {
        using var source = typeof(GamePatch).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException("Нет встроенного манифеста обновления игры.");
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        return new(buffer.ToArray());
    }

    internal async Task ConfirmManifest(Uri url, CancellationToken token, HttpClient? client = null)
    {
        var uri = Updates.ValidateManifest(url.AbsoluteUri);
        var fresh = new UriBuilder(uri);
        fresh.Query = (uri.Query.Length > 0 ? uri.Query.TrimStart('?') + "&" : "") +
            "v=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var response = await (client ?? Client).GetAsync(fresh.Uri, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        using var input = await response.Content.ReadAsStreamAsync(token);
        byte[] remote = new byte[64 * 1024];
        int size = await input.ReadAtLeastAsync(remote, remote.Length, false, token);
        var published = size < remote.Length ? JsonSerializer.Deserialize<Manifest>(remote.AsSpan(0, size)) : null;
        if (published is null || published.BaseVersion != BaseVersion || published.Version != Version ||
            published.PreviousVersion != manifest.PreviousVersion ||
            published.Archive != manifest.Archive || published.Files is null || !published.Files.SequenceEqual(manifest.Files))
            throw new InvalidDataException("Манифест игры на GitHub отличается от манифеста в лаунчере.");
    }

    internal async Task<int> DownloadAndApply(string folder, Server server, IProgress<Transfer> progress,
        CancellationToken token, FileReport? report = null, bool replaceChanged = false, string? backupFolder = null,
        HttpClient? client = null, GamePatch? installedPatch = null)
    {
        if (installedPatch != null && (report == null || installedPatch.Predecessor != this))
            throw new InvalidDataException("Пакет восстановления не соответствует установленной версии.");
        var files = report == null ? manifest.Files : FilesForRepair(report, replaceChanged);
        if (files.Length == 0) return 0;
        string part = Path.Combine(folder, ".sergevsk-patch-" + manifest.Archive.Sha256[..16] + ".part");
        Repair.CheckLink(folder);
        Repair.CheckLink(part);
        Installer.CheckSpace(folder, checked(manifest.Archive.Bytes + files.Sum(f => f.Bytes)));
        var download = server with
        {
            Parts = [manifest.Archive], ArchiveBytes = manifest.Archive.Bytes, Sha256 = manifest.Archive.Sha256
        };
        var meter = new Installer(download, progress);
        await Release.Fetch(download, part, meter.Report, token, client);
        int count = ApplyZip(folder, part, files, report == null, meter.Report, token, backupFolder, installedPatch);
        try { File.Delete(part); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return count;
    }

    GamePatchFile[] FilesForRepair(FileReport report, bool replaceChanged)
    {
        var selected = report.Missing.Concat(replaceChanged ? report.Changed : [])
            .Select(Normalize).ToHashSet(Paths);
        return manifest.Files.Where(f => selected.Contains(f.Path)).ToArray();
    }

    internal int ApplyLocal(string folder, string zip, CancellationToken token) =>
        ApplyZip(folder, zip, manifest.Files, true, (_, _, _) => { }, token);

    int ApplyZip(string folder, string zip, GamePatchFile[] files, bool upgrade, Action<string, long, long> progress,
        CancellationToken token, string? backupFolder = null, GamePatch? installedPatch = null)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Game.Installed(root)) throw new DirectoryNotFoundException("Не найдена папка установленной игры.");
        Repair.CheckLink(root);
        GameShaders.EnsureGameClosed(root, "Закройте игру перед обновлением файлов.");
        string versionPath = Repair.SafePath(root, Game.VersionFile);
        string version = Game.ReadVersion(root) ?? (Predecessor == null ? BaseVersion : "8.0");
        if (version != (installedPatch?.Version ?? Version) && (!upgrade || !Accepts(version)))
            throw new InvalidDataException($"Пакет {Version} не подходит для установленной игры {version}.");

        using var body = File.OpenRead(zip);
        if (body.Length != manifest.Archive.Bytes || !Matches(body, manifest.Archive.Sha256))
            throw new InvalidDataException("Контрольная сумма пакета обновления не совпала.");
        body.Position = 0;
        using var archive = new ZipArchive(body, ZipArchiveMode.Read);
        if (archive.Entries.Count != affected.Count || !affected.SetEquals(archive.Entries.Select(e => e.FullName)))
            throw new InvalidDataException("Состав архива отличается от манифеста.");

        string stagePath = Path.Combine(root, ".sergevsk-patch-" + Guid.NewGuid().ToString("N"));
        // Stage on the game volume so the final replacements are atomic.
        Directory.CreateDirectory(stagePath);
        string backup = backupFolder ?? Path.Combine(root, ".sergevsk-backup-" + Guid.NewGuid().ToString("N"));
        var applied = new List<(string Destination, string? Backup)>();
        try
        {
            var ready = new List<(GamePatchFile File, string Staged)>();
            long total = files.Sum(f => f.Bytes), done = 0;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                string destination = Repair.SafePath(root, file.Path);
                bool exists = File.Exists(destination);
                if (!exists || !Matches(destination, file.Sha256))
                {
                    string? expected = version == manifest.PreviousVersion ? file.PreviousSha256 : file.BaseSha256;
                    if (upgrade && (expected is null ? exists : !exists || !Matches(destination, expected)))
                        throw new IOException($"Файл {file.Path} отличается от версии {version}. Проверьте файлы игры перед обновлением.");
                    var entry = archive.GetEntry(file.Path);
                    if (entry == null || entry.Length != file.Bytes)
                        throw new InvalidDataException($"Неверный размер файла {file.Path} в архиве.");
                    string staged = Path.Combine(stagePath, ready.Count.ToString());
                    entry.ExtractToFile(staged);
                    if (!Matches(staged, file.Sha256))
                        throw new InvalidDataException($"Контрольная сумма файла {file.Path} не совпала.");
                    ready.Add((file, staged));
                }
                done += file.Bytes;
                progress("Проверка обновления игры", done, total);
            }
            token.ThrowIfCancellationRequested();
            GameShaders.EnsureGameClosed(root, "Закройте игру перед обновлением файлов.");
            foreach (var (file, staged) in ready)
            {
                string destination = Repair.SafePath(root, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (File.Exists(destination))
                {
                    Repair.CheckLink(backup);
                    string original = Repair.SafePath(backup, file.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    File.Replace(staged, destination, original);
                    applied.Add((destination, original));
                }
                else
                {
                    File.Move(staged, destination);
                    applied.Add((destination, null));
                }
            }
            if (upgrade && Game.ReadVersion(root) != Version)
            {
                string stagedVersion = Path.Combine(stagePath, Game.VersionFile);
                File.WriteAllText(stagedVersion, Version);
                File.Move(stagedVersion, versionPath, true);
            }
            return applied.Count;
        }
        catch (Exception failure)
        {
            try
            {
                foreach (var (destination, original) in applied.AsEnumerable().Reverse())
                {
                    if (original is null) File.Delete(destination);
                    else File.Move(original, destination, true);
                }
            }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Не удалось полностью отменить обновление. Резервные копии: {backup}",
                    new AggregateException(failure, rollback));
            }
            throw;
        }
        finally
        {
            try { Directory.Delete(stagePath, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal FileReport WithoutPatchFiles(FileReport report) => report with
    {
        Missing = report.Missing.Where(p => !affected.Contains(Normalize(p))).ToList(),
        Changed = report.Changed.Where(p => !affected.Contains(Normalize(p))).ToList(),
        Unreadable = report.Unreadable.Where(p => !affected.Contains(Normalize(p))).ToList()
    };

    internal FileReport Verify(string folder, FileReport baseReport, CancellationToken token)
    {
        var report = WithoutPatchFiles(baseReport) with { Count = baseReport.Count + manifest.Files.Count(f => f.BaseSha256 is null) };
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string destination = Repair.SafePath(folder, file.Path);
                using var input = File.OpenRead(destination);
                if (input.Length != file.Bytes || !Matches(input, file.Sha256)) report.Changed.Add(file.Path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { report.Missing.Add(file.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { report.Unreadable.Add(file.Path); }
        }
        return report;
    }

    static string Normalize(string relative) => relative.Replace('\\', '/');
    static bool IsHash(string text) => Regex.IsMatch(text, @"\A[A-Fa-f0-9]{64}\z");
    static bool Matches(Stream input, string expected) =>
        Convert.ToHexString(SHA256.HashData(input)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    static bool Matches(string path, string expected)
    {
        using var input = File.OpenRead(path);
        return Matches(input, expected);
    }
}
