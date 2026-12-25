using System.Windows;

namespace GoMazing;

public partial class App : Application
{
    public App() : this(true) { }
    internal App(bool openMainWindow)
    {
        if (openMainWindow) StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);
    }
    readonly Mutex single = new(false, @"Local\GomazingLauncher8");
    protected override void OnStartup(StartupEventArgs e)
    {
        if (StartupUri is null) { base.OnStartup(e); return; }
        bool acquired;
        try { acquired = single.WaitOne(0); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired)
        {
            MessageBox.Show("Лаунчер уже открыт.", "Sergevsk Online");
            Shutdown();
            return;
        }
        try { Server.Load(); }
        catch (Exception ex)
        {
            MessageBox.Show("Ошибка настроек сервера. " + ex.Message, "Sergevsk Online");
            Shutdown(); return;
        }
        base.OnStartup(e);
    }
}
