using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;

namespace GoMazing;

internal static class GameShaders
{
    private const string BundledLibrary = "_enbseries.not_use_asi";
    // Signed copy of the ENBSeries 0.430 ASI build.
    private const string BundleHash = "2C1EEBED028911F15578771FE85F020917475EA6337824FAD230F91DA3857556";
    private const string HelperHash = "DFBFB17A6950A807C91F2F80EE28E055674500411EBF456B98AF7DEFBE3E3D0B";
    private const string HelperRelativePath = "enbseries/enbhelper.dll";
    private const string DisabledSuffix = ".sergevsk-disabled";
    private const string AsiMarker = ".sergevsk-enb-asi";

    // A clean client must initialise its native configuration before the ASI is loaded.
    internal static bool ReadyForEnb(string folder) => File.Exists(Path.Combine(folder, "gomazing", "amz_mp.cfg"));

    internal static void Apply(string folder, bool enabled)
    {
        string target = Path.Combine(folder, "enbseries.asi");
        string marker = Path.Combine(folder, AsiMarker);
        string legacyWrapper = Path.Combine(folder, "d3d9.dll");
        string legacyMarker = Path.Combine(folder, ".sergevsk-enb");
        string source = Path.Combine(folder, BundledLibrary);
        string helper = Path.Combine(folder, HelperRelativePath);
        string parkedHelper = helper + DisabledSuffix;
        bool managed = File.Exists(marker);
        bool installed = File.Exists(target);
        bool wrapperExists = File.Exists(legacyWrapper);
        bool legacyManaged = File.Exists(legacyMarker);
        bool removeLegacy = legacyManaged && (!wrapperExists || IsBundledLibrary(legacyWrapper));

        bool ownsTarget = managed && (!installed || IsBundledLibrary(target));
        bool helperExists = File.Exists(helper);
        bool parkHelper = enabled && helperExists;
        bool parkedHelperExists = File.Exists(parkedHelper);
        bool restoreHelper = !enabled && !helperExists && parkedHelperExists && HasHash(parkedHelper, HelperHash);
        bool duplicateHelper = parkHelper && parkedHelperExists && HasHash(parkedHelper, HelperHash);
        if (enabled)
        {
            if (wrapperExists && !removeLegacy)
                throw new IOException("В папке игры уже есть другой d3d9.dll. Уберите его перед подключением ENB.");
            if ((installed && !ownsTarget) || File.Exists(Path.Combine(folder, "_enbseries.asi")))
                throw new IOException("В папке игры уже есть сторонний ENB ASI. Уберите его перед включением ENB в лаунчере.");
            if (parkHelper && (!HasHash(helper, HelperHash) || (parkedHelperExists && !duplicateHelper)))
                throw new IOException("В папке игры есть другой enbhelper.dll или уже существует его резервная копия.");
            if ((!installed && (!File.Exists(source) || !IsBundledLibrary(source))) ||
                !File.Exists(Path.Combine(folder, "enblocal.ini")) ||
                !File.Exists(Path.Combine(folder, "enbseries.ini")) ||
                !File.Exists(Path.Combine(folder, "enbseries", "enbeffect.fx")))
                throw new IOException("В выбранной папке нет полного комплекта ENB. Проверьте файлы игры или выключите улучшенную графику.");
        }

        bool changeAsi = enabled ? !installed : ownsTarget;
        if (changeAsi || removeLegacy || parkHelper || restoreHelper) EnsureGameClosed(folder);
        if (removeLegacy)
        {
            if (wrapperExists) File.Delete(legacyWrapper);
            File.Delete(legacyMarker);
        }
        if (!enabled)
        {
            if (changeAsi)
            {
                if (installed) File.Delete(target);
                File.Delete(marker);
            }
            if (restoreHelper && (!installed || ownsTarget)) File.Move(parkedHelper, helper);
            return;
        }
        if (!changeAsi)
        {
            if (duplicateHelper) File.Delete(helper);
            else if (parkHelper) File.Move(helper, parkedHelper);
            return;
        }

        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".pending";
        try
        {
            File.Copy(source, temporary);
            if (!IsBundledLibrary(temporary)) throw new IOException("Не удалось проверить копию ENB.");
            if (!managed)
            {
                using var owner = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                owner.WriteByte(1);
            }
            // This client needs the ASI build without the optional ENB helper.
            if (duplicateHelper) File.Delete(helper);
            else if (parkHelper) File.Move(helper, parkedHelper);
            try { File.Move(temporary, target); }
            catch
            {
                if (duplicateHelper) File.Copy(parkedHelper, helper);
                else if (parkHelper) File.Move(parkedHelper, helper);
                throw;
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static string VerificationPath(string folder, string relative, byte[] expected)
    {
        string path = Path.Combine(folder, relative);
        if (!relative.Replace('\\', '/').Equals(HelperRelativePath, StringComparison.OrdinalIgnoreCase) ||
            !Convert.ToHexString(expected).Equals(HelperHash, StringComparison.Ordinal) ||
            !File.Exists(Path.Combine(folder, AsiMarker)) || File.Exists(path))
            return path;
        string parked = path + DisabledSuffix;
        return File.Exists(parked) && HasHash(parked, HelperHash) ? parked : path;
    }

    private static bool IsBundledLibrary(string path) => HasHash(path, BundleHash);

    private static bool HasHash(string path, string expectedHash)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(expectedHash, StringComparison.Ordinal);
    }

    internal static void EnsureGameClosed(string folder, string message = "Закройте игру перед переключением шейдеров.")
    {
        string fullFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var runningProcesses = Process.GetProcessesByName("gta_sa")
            .Concat(Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Game.Starter)));
        foreach (Process game in runningProcesses)
        {
            using (game)
            {
                string? runningPath;
                try { runningPath = game.MainModule?.FileName; }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { continue; }
                if (string.Equals(Path.GetDirectoryName(runningPath), fullFolder, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(message);
            }
        }
    }
}
