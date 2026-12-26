using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GoMazing;

public sealed record ReleasePart(string Url, long Bytes, string Sha256);

public sealed record Server(string Host, int Port, ReleasePart[] Parts, string Updates, string GameVersion,
    string Telegram, string Discord, string Developer, string Website, long ArchiveBytes, long UnpackedBytes, string Sha256)
{
    public static Server Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "server.json");
        using Stream source = File.Exists(path) ? File.OpenRead(path)
            : typeof(Server).Assembly.GetManifestResourceStream("GoMazing.server.json")!;
        var s = JsonSerializer.Deserialize<Server>(source) ?? throw new InvalidDataException();
        if (Uri.CheckHostName(s.Host) == UriHostNameType.Unknown || s.Port is < 1 or > 65535 ||
            s.ArchiveBytes <= 0 || s.UnpackedBytes <= 0 || !Regex.IsMatch(s.Sha256, @"\A[A-Fa-f0-9]{64}\z"))
            throw new InvalidDataException("Проверьте адрес сервера, размер и SHA-256 в server.json.");
        ReleasePart[] parts = s.Parts ?? [];
        long total = 0;
        foreach (var part in parts)
        {
            if (part.Bytes <= 0 || !Regex.IsMatch(part.Sha256 ?? "", @"\A[A-Fa-f0-9]{64}\z"))
                throw new InvalidDataException("Проверьте размер и SHA-256 частей архива в server.json.");
            Release.Validate(part.Url);
            total = checked(total + part.Bytes);
        }
        if (parts.Length > 0 && total != s.ArchiveBytes)
            throw new InvalidDataException("Сумма размеров частей архива не совпадает с ArchiveBytes в server.json.");
        string updates = s.Updates ?? "";
        if (updates.Length > 0) GoMazing.Updates.ValidateFeed(updates);
        string gameVersion = string.IsNullOrWhiteSpace(s.GameVersion) ? "0" : s.GameVersion.Trim();
        GoMazing.Updates.ParseVersion(gameVersion);
        return s with { Parts = parts, Updates = updates, GameVersion = gameVersion };
    }

    public static Uri Social(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" ||
            u.Host is not ("t.me" or "telegram.me" or "discord.gg" or "discord.com" or "www.discord.com" or "discordapp.com"))
            throw new InvalidDataException("Проверьте ссылку на сообщество в server.json.");
        return u;
    }
}

public record Profile(string Nick = "", string Folder = "", bool Motion = true, bool Snow = true, bool Shaders = false,
    GraphicsOptions? Graphics = null, GraphicsOptions? BeforeOptimization = null)
{
    public static readonly string Settings = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GoMazingLauncher", "profile.json");

    public static Profile Read(string path)
    {
        if (!File.Exists(path)) return new();
        string json = File.ReadAllText(path);
        var p = JsonSerializer.Deserialize<Profile>(json);
        if (p is not { Nick: not null, Folder: not null }) throw new InvalidDataException("Не удалось прочитать профиль.");
        return json.Contains("\"Snow\"", StringComparison.Ordinal) ? p : p with { Snow = true };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }
}

public static class Game
{
    public const string Starter = "gmzstarter_r.exe";
    public const string VersionFile = ".gomazing-version";
    public static bool ValidNick(string nick) => Regex.IsMatch(nick, @"\A[A-Za-z0-9_]{1,24}\z");

    public static bool Installed(string? path) => !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path) && File.Exists(Path.Combine(path, Starter));

    public static string? Locate(string path)
    {
        if (Installed(path) || ReadVersion(path) != null) return path;
        foreach (var name in new[] { "Sergevsk Online", "GoMazing", "gomazing sell" })
        {
            string child = Path.Combine(path, name);
            if (Installed(child) || ReadVersion(child) != null) return child;
        }
        return null;
    }

    public static string? ReadVersion(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        string file = Path.Combine(folder, VersionFile);
        try { return File.Exists(file) ? File.ReadAllText(file).Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static ProcessStartInfo Command(Server server, Profile player)
    {
        if (!ValidNick(player.Nick)) throw new InvalidDataException("Сначала сохраните никнейм.");
        if (!Installed(player.Folder)) throw new FileNotFoundException($"Выберите папку с {Starter}.");
        return new ProcessStartInfo(Path.Combine(player.Folder, Starter))
        {
            WorkingDirectory = player.Folder, UseShellExecute = false,
            ArgumentList = { "-amazing", "-c", "-h", server.Host, "-p", server.Port.ToString(), "-n", player.Nick }
        };
    }
}
