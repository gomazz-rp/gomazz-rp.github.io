using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GoMazing;

public sealed record UpdateInfo(Version Launcher, Version Game, Uri LauncherUri, Uri GameManifestUri, string? LauncherSha256 = null);

public static class Updates
{
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };
    static readonly HttpClient FileClient = new() { Timeout = TimeSpan.FromMinutes(5) };
    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static Version CurrentVersion => ParseVersion(typeof(Updates).Assembly.GetName().Version?.ToString() ?? "0");

    public static Version ParseVersion(string? text)
    {
        string s = (text ?? "").Trim().TrimStart('\uFEFF', 'v', 'V');
        if (!Version.TryParse(s, out var v)) throw new InvalidDataException("Неверный формат версии.");
        return new Version(v.Major, v.Minor, v.Build < 0 ? 0 : v.Build);
    }

    public static Version Normalize(Version v) => new(v.Major, v.Minor, v.Build < 0 ? 0 : v.Build);

    public static bool IsNewer(Version candidate, Version current) => Normalize(candidate) > Normalize(current);

    static Uri ValidateLink(string? link, string error, params string[] hosts)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Port != 443 ||
            !hosts.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(error);
        return u;
    }

    public static Uri ValidateFeed(string? link) => ValidateLink(link,
        "Укажите HTTPS-ссылку на обновления.txt на GitHub.", "raw.githubusercontent.com", "github.com");

    public static Uri ValidateLauncher(string? link) => ValidateLink(link,
        "Ссылка на новый лаунчер должна вести на GitHub Releases.", "github.com");

    public static Uri ValidateManifest(string? link) => ValidateLink(link,
        "Ссылка на файлы игры должна вести на GitHub.", "raw.githubusercontent.com", "github.com");

    static Uri Fresh(Uri uri) =>
        new(uri.AbsoluteUri + (string.IsNullOrEmpty(uri.Query) ? "?" : "&") + "v=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    public static UpdateInfo Parse(string text)
    {
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(l => l.Trim().TrimStart('\uFEFF')).Where(l => l.Length > 0).ToArray();
        if (lines.Length < 4) throw new InvalidDataException("В обновления.txt должно быть четыре строки.");
        string? sha256 = lines.Length >= 5 ? lines[4] : null;
        if (sha256 != null && !Regex.IsMatch(sha256, @"\A[A-Fa-f0-9]{64}\z"))
            throw new InvalidDataException("Неверная контрольная сумма лаунчера.");
        return new(ParseVersion(lines[0]), ParseVersion(lines[1]), ValidateLauncher(lines[2]), ValidateManifest(lines[3]), sha256);
    }

    public static async Task<UpdateInfo?> Fetch(Server server, CancellationToken token, HttpClient? client = null)
    {
        if (string.IsNullOrWhiteSpace(server.Updates)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, Fresh(ValidateFeed(server.Updates)));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = await (client ?? Client).SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(token));
    }

    sealed record GameManifest(string? Version, long ArchiveBytes, long UnpackedBytes, string? Sha256, ReleasePart[]? Parts);

    public static async Task<Server> FetchManifest(Server server, Uri manifest, CancellationToken token, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Fresh(ValidateManifest(manifest.AbsoluteUri)));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = await (client ?? Client).SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var m = await JsonSerializer.DeserializeAsync<GameManifest>(stream, JsonOptions, token)
            ?? throw new InvalidDataException("Не удалось прочитать game.json.");
        if (string.IsNullOrWhiteSpace(m.Version)) throw new InvalidDataException("В game.json не указана версия игры.");
        ParseVersion(m.Version);
        if (m.UnpackedBytes <= 0 || m.ArchiveBytes <= 0 || !Regex.IsMatch(m.Sha256 ?? "", @"\A[A-Fa-f0-9]{64}\z"))
            throw new InvalidDataException("Проверьте размер и SHA-256 в game.json.");
        ReleasePart[] parts = m.Parts ?? [];
        long total = 0;
        foreach (var part in parts)
        {
            if (part.Bytes <= 0 || !Regex.IsMatch(part.Sha256 ?? "", @"\A[A-Fa-f0-9]{64}\z"))
                throw new InvalidDataException("Проверьте части архива в game.json.");
            Release.Validate(part.Url);
            total = checked(total + part.Bytes);
        }
        if (parts.Length == 0 || total != m.ArchiveBytes)
            throw new InvalidDataException("Сумма размеров частей в game.json не совпадает с ArchiveBytes.");
        return server with
        {
            Parts = parts, ArchiveBytes = m.ArchiveBytes, UnpackedBytes = m.UnpackedBytes,
            Sha256 = m.Sha256!, GameVersion = m.Version!.Trim()
        };
    }

    public static async Task Download(Uri uri, string path, IProgress<Transfer> progress, CancellationToken token, HttpClient? client = null, string? sha256 = null)
    {
        ValidateLauncher(uri.AbsoluteUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await (client ?? FileClient).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? 0;
        if (total is > 0 and < 1_000_000) throw new InvalidDataException("Файл обновления слишком маленький.");
        long done = 0;
        await using (var input = await response.Content.ReadAsStreamAsync(token))
        await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 131072, true))
        {
            byte[] buffer = new byte[131072];
            progress.Report(new Transfer("Обновление лаунчера", 0, Math.Max(1, total)));
            while (true)
            {
                int n = await input.ReadAsync(buffer, token);
                if (n == 0) break;
                await output.WriteAsync(buffer.AsMemory(0, n), token);
                done += n;
                progress.Report(new Transfer("Обновление лаунчера", done, Math.Max(1, total)));
            }
        }
        if (total > 0 && done != total) throw new IOException("Загрузка обновления прервалась.");
        if (done < 1_000_000) throw new InvalidDataException("Файл обновления слишком маленький.");
        using var check = File.OpenRead(path);
        byte[] mz = new byte[2];
        if (check.Read(mz, 0, 2) != 2 || mz[0] != (byte)'M' || mz[1] != (byte)'Z')
            throw new InvalidDataException("Полученный файл обновления не является программой.");
        if (sha256 != null)
        {
            check.Position = 0;
            byte[] digest = await SHA256.HashDataAsync(check, token);
            if (!Convert.ToHexString(digest).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма лаунчера не совпала.");
        }
    }
}

public static class SelfUpdate
{
    public static void Launch(string newExe, string currentExe)
    {
        if (!File.Exists(newExe)) throw new FileNotFoundException("Файл обновления не найден.", newExe);
        string qNew = Quote(newExe), qCur = Quote(currentExe);
        int pid = Environment.ProcessId;
        string directory = Quote(Path.GetDirectoryName(currentExe) ?? ".");
        string staged = Quote(Path.Combine(Path.GetDirectoryName(currentExe) ?? ".", $".sergevsk-launcher-{Guid.NewGuid():N}.pending"));
        string script =
            $"Wait-Process -Id {pid} -ErrorAction SilentlyContinue; $ErrorActionPreference = 'Stop'; " +
            $"$source = {qNew}; $target = {qCur}; $staged = {staged}; " +
            "try { Copy-Item -LiteralPath $source -Destination $staged; " +
            "for ($i = 0; ; $i++) { try { [IO.File]::Replace($staged, $target, [NullString]::Value, $true); break } " +
            "catch { if ($i -ge 19) { throw }; Start-Sleep -Milliseconds 300 } } } " +
            "catch { Add-Type -AssemblyName System.Windows.Forms; " +
            "[void][System.Windows.Forms.MessageBox]::Show('Не удалось заменить лаунчер. Повторите обновление.', 'Sergevsk Online') } " +
            "finally { Remove-Item -LiteralPath $staged, $source -Force -ErrorAction SilentlyContinue }; " +
            $"Start-Process -FilePath $target -WorkingDirectory {directory}";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}")
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        using var updater = Process.Start(psi) ?? throw new IOException("Не удалось запустить установщик обновления.");
    }

    static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
}
