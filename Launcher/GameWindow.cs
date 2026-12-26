using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GoMazing;

internal static class GameWindow
{
    const uint SetText = 0x000C;
    const uint AbortIfHung = 0x0002;

    internal static async Task UpdateTitle(string folder, DateTime launchTime)
    {
        string expected = Path.GetFullPath(Path.Combine(folder, "gta_sa.exe"));
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(60))
        {
            await Task.Delay(500).ConfigureAwait(false);
            foreach (var process in Process.GetProcessesByName("gta_sa"))
            {
                using (process)
                {
                    try
                    {
                        if (process.StartTime.ToUniversalTime() < launchTime ||
                            !expected.Equals(process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase) ||
                            !process.MainWindowTitle.Equals("GOMAZING ONLINE", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var window = process.MainWindowHandle;
                        if (window == IntPtr.Zero ||
                            GetWindowThreadProcessId(window, out uint id) == 0 || id != process.Id)
                            continue;

                        // The native client can reset its caption while loading.
                        _ = SendMessageTimeoutW(window, SetText, IntPtr.Zero, "Sergevsk Online",
                            AbortIfHung, 500, out _);
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                }
            }
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr wParam, string lParam,
        uint flags, uint timeout, out IntPtr result);
}
