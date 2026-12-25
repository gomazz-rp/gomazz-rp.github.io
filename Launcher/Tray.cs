using System.Windows;
using Forms = System.Windows.Forms;

namespace GoMazing;

public partial class MainWindow
{
    Forms.NotifyIcon? tray;
    Forms.ToolStripMenuItem? trayCheck;

    void InitializeTray()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("Sergevsk.Icon")!;
        var icon = new System.Drawing.Icon(stream, 32, 32);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть Sergevsk Online", null, (_, _) => RestoreWindow());
        trayCheck = new Forms.ToolStripMenuItem("Проверить файлы", null, (_, _) =>
        {
            RestoreWindow();
            VerifyFiles(this, new RoutedEventArgs());
        });
        menu.Items.Add(trayCheck);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выйти", null, (_, _) =>
        {
            if (active != null) RestoreWindow();
            Close();
        });
        tray = new Forms.NotifyIcon { Icon = icon, Text = Title, ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) RestoreWindow(); };
        Closed += (_, _) =>
        {
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            icon.Dispose();
            tray = null;
            trayCheck = null;
        };
    }

    internal void RestoreWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }
}
