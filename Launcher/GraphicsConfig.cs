using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GoMazing;

public sealed record GraphicsOptions(bool Enb = false, bool? Bloom = null, int? FpsLimit = null)
{
    internal bool NeedsEnb => Enb || FpsLimit != null;
    internal static GraphicsOptions Optimized { get; } = new(FpsLimit: 30);
}

internal static class GraphicsConfig
{
    const string StateFile = ".sergevsk-graphics.json";

    sealed record Setting(string File, string Section, string Key);
    sealed record SavedValue(string Original, string Applied, string? Previous = null);

    internal static void Apply(string folder, GraphicsOptions options, bool enbReady)
    {
        if (options.FpsLimit is not (null or 30 or 45 or 60 or 90 or 120))
            throw new InvalidDataException("Выберите поддерживаемый лимит FPS.");

        string statePath = Repair.SafePath(folder, StateFile);
        var saved = File.Exists(statePath)
            ? JsonSerializer.Deserialize<Dictionary<string, SavedValue>>(File.ReadAllText(statePath))
                ?? throw new InvalidDataException("Не удалось прочитать сохранённые настройки графики.")
            : new Dictionary<string, SavedValue>();
        var pending = new Dictionary<string, SavedValue>(saved);
        var updated = new Dictionary<string, SavedValue>();
        var configs = new Dictionary<string, (string Text, Encoding Encoding)>(StringComparer.OrdinalIgnoreCase);
        var edits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? enabled = enbReady && options.FpsLimit != null ? "true" : null;
        string? bloom = enbReady && options.Enb && options.Bloom is bool value ? (value ? "true" : "false") : null;

        Change(new("enbseries.ini", "GLOBAL", "UseEffect"), enbReady && options.NeedsEnb ? (options.Enb ? "true" : "false") : null);
        Change(new("enbseries.ini", "EFFECT", "EnableBloom"), bloom);
        Change(new("enbseries.ini", "BLOOM", "AmountDay"), bloom == "true" ? "0.32" : null);
        Change(new("enbseries.ini", "BLOOM", "AmountNight"), bloom == "true" ? "0.12" : null);
        Change(new("enblocal.ini", "LIMITER", "EnableFPSLimit"), enabled);
        Change(new("enblocal.ini", "LIMITER", "FPSLimit"), enabled != null
            ? options.FpsLimit!.Value.ToString("0.0", CultureInfo.InvariantCulture) : null);

        if (edits.Count == 0 && saved.SequenceEqual(updated)) return;
        GameShaders.EnsureGameClosed(folder);
        // Keep both applied values until all INIs are replaced. A retry can
        // recognise either file state after an interruption.
        if (pending.Count != 0) Write(statePath, JsonSerializer.Serialize(pending));
        foreach (var (file, content) in edits) Write(file, content, configs[file].Encoding);
        if (updated.Count == 0) File.Delete(statePath);
        else Write(statePath, JsonSerializer.Serialize(updated));

        void Change(Setting setting, string? desired)
        {
            string key = setting.File + "/" + setting.Section + "/" + setting.Key;
            saved.TryGetValue(key, out var previous);
            if (desired == null && previous == null) return;
            string file = Repair.SafePath(folder, setting.File);
            if (!configs.TryGetValue(file, out var original))
            {
                using var reader = new StreamReader(file, Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
                original = (reader.ReadToEnd(), reader.CurrentEncoding);
                configs.Add(file, original);
            }
            string input = edits.GetValueOrDefault(file, original.Text);
            var section = Regex.Match(input, $@"(?im)^\[{Regex.Escape(setting.Section)}\][^\S\r\n]*\r?$[\s\S]*?(?=^\[|\z)");
            var keys = Regex.Matches(section.Value,
                $@"(?im)^[^\S\r\n]*{Regex.Escape(setting.Key)}[^\S\r\n]*=[^\S\r\n]*(?<value>[^;#\r\n]*?)(?=[^\S\r\n]*(?:[;#]|\r?$))");
            if (keys.Count != 1)
                throw new InvalidDataException($"В {setting.File} не найден однозначный параметр {setting.Key}.");

            var token = keys[0].Groups["value"];
            string current = token.Value;
            bool managed = previous != null && (previous.Applied == current || previous.Previous == current);
            string baseline = managed ? previous!.Original : current;
            string next = desired ?? baseline;

            if (desired != null && next != baseline)
            {
                pending[key] = new(baseline, next, managed ? current : null);
                updated[key] = new(baseline, next);
            }
            if (next != current)
                edits[file] = input.Remove(section.Index + token.Index, token.Length).Insert(section.Index + token.Index, next);
        }
    }

    static void Write(string file, string content, Encoding? encoding = null)
    {
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".pending";
        try
        {
            File.WriteAllText(temporary, content, encoding ?? new UTF8Encoding(false));
            File.Move(temporary, file, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
