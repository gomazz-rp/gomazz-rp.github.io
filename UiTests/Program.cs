using GoMazing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Input;

class UiTests
{
    static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Check(bool ok) { if (!ok) throw new Exception("UI assertion failed"); }
    static void WritePng(string path, int width, int height, byte shade)
    {
        var pixels = new byte[width * height];
        Array.Fill(pixels, shade);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width)));
        using var output = File.Create(path);
        encoder.Save(output);
    }

    static void CheckF1Help(string root)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "gomazing")).FullName;
        string target = Path.Combine(folder, "f1_help_overlay.png");
        string replacement = Path.Combine(root, "replacement.png");
        string wrongSize = Path.Combine(root, "wrong.png");
        WritePng(target, 1920, 1080, 32);
        WritePng(replacement, 1920, 1080, 64);
        WritePng(wrongSize, 64, 64, 128);
        byte[] original = File.ReadAllBytes(target);
        var settings = new F1HelpWindow(root);
        Check(settings.Preview.Source != null && !settings.RestoreButton.IsEnabled);
        try { settings.Replace(wrongSize); throw new Exception("Wrong PNG size accepted"); }
        catch (InvalidDataException) { }
        Check(File.ReadAllBytes(target).SequenceEqual(original) && !File.Exists(target + ".original"));
        settings.Replace(replacement);
        Check(settings.RestoreButton.IsEnabled && File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(replacement)));
        WritePng(replacement, 1920, 1080, 128);
        settings.Replace(replacement);
        Check(File.ReadAllBytes(target + ".original").SequenceEqual(original));
        settings.Close();
        var reopened = new F1HelpWindow(root);
        Check(reopened.RestoreButton.IsEnabled);
        reopened.Restore();
        Check(File.ReadAllBytes(target).SequenceEqual(original));
        reopened.Close();
    }
    static void Capture(MainWindow w, string file)
    {
        w.UpdateLayout();
        var result = new RenderTargetBitmap(1250,790,96,96,PixelFormats.Pbgra32);
        result.Render((Visual)w.Content);
        using var output = File.Create(file);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(result));
        png.Save(output);
    }
    [STAThread]
    static void Main()
    {
        var root = Directory.CreateTempSubdirectory("GmzUi-").FullName;
        try
        {
            var app = new App(openMainWindow: false);
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            CheckF1Help(root);
            var path = Path.Combine(root, "profile.json");
            var loaded = Server.Load();
            var config = loaded with { Updates = "" };
            var w = new MainWindow(path, config, enableTray: true) { ShowInTaskbar=false, Left=-4000, WindowStartupLocation=WindowStartupLocation.Manual };
            w.Show();
            w.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            var loop = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            int ticks=0;
            timer.Tick += (_,_) => { if (++ticks>100 || (ticks>13 && w.ReloadButton.IsEnabled)) loop.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(loop);
            timer.Stop();
            Console.WriteLine($"Posts: {w.News.Items.Count}, Players: {w.Players.Text}");
            w.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            Capture(w, "preview.png");
            Check(w.Site.IsVisible == !string.IsNullOrWhiteSpace(Server.Load().Website));
            w.Promo.Visibility=Visibility.Collapsed;
            w.Meter.Visibility=w.Elapsed.Visibility=Visibility.Visible;
            w.Choose.Visibility=Visibility.Collapsed;
            w.Caption.Text="ОТМЕНИТЬ";
            w.ActionSub.Text="Идёт установка";
            w.ActionIcon.Text="\uE711";
            w.UpdateMeter(new Transfer("Загрузка", 6280000000, 10145493314), 211, 27800000);
            Check(w.Eta.Text.Contains("00:02:20") && w.Speed.Text.Contains("МБ/с"));
            w.Fill.BeginAnimation(FrameworkElement.WidthProperty,null);
            w.Fill.Width = 478;
            Capture(w,"progress-preview.png");
            w.Promo.Visibility=w.Choose.Visibility=Visibility.Visible;
            w.Meter.Visibility=w.Elapsed.Visibility=Visibility.Collapsed;
            w.Caption.Text="УСТАНОВИТЬ";
            w.ActionSub.Text="Архив игры";
            w.ActionIcon.Text="\uE896";
            w.Action.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0) { RoutedEvent=Mouse.MouseEnterEvent });
            w.Action.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,1) { RoutedEvent=Mouse.MouseLeaveEvent });
            w.Nick.Text = "Test & error";
            Click(w.Save);
            Check(!File.Exists(path));
            w.Nick.Text = "Misha_Sokolov";
            Click(w.Save);
            Check(Profile.Read(path).Nick=="Misha_Sokolov");
            Click(w.Action);
            Check(w.Overlay.IsVisible && w.Local.IsVisible && w.Cloud.IsVisible);
            var popupLoop = new DispatcherFrame();
            var popupTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
            popupTimer.Tick += (_,_) => popupLoop.Continue = false;
            popupTimer.Start();
            Dispatcher.PushFrame(popupLoop);
            popupTimer.Stop();
            w.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            Check(w.Panel.Opacity > .99);
            Capture(w, "install-preview.png");
            w.WindowState = WindowState.Minimized;
            Check(!w.IsVisible);
            w.RestoreWindow();
            Check(w.IsVisible && w.WindowState == WindowState.Normal);
            w.Close();
            File.WriteAllBytes(Path.Combine(root,Game.Starter),[]);
            (Profile.Read(path) with { Folder = root }).Save(path);
            var again = new MainWindow(path, Server.Load() with { Host = "invalid host", Telegram = "" });
            Check(again.Nick.Text=="Misha_Sokolov" && !again.Save.IsEnabled);
            Check(again.Caption.Text=="ИГРАТЬ");
            var failureLoop = new DispatcherFrame();
            again.Dispatcher.BeginInvoke(async () =>
            {
                await Task.WhenAll(again.UpdateCount(), again.UpdatePosts());
                failureLoop.Continue = false;
            });
            Dispatcher.PushFrame(failureLoop);
            Check(again.Players.Text=="Нет данных" && again.NewsStatus.Text.Contains("Не удалось") && again.Action.IsEnabled);
            again.Nick.Text="Change";
            Click(again.Action);
            Check(again.Feedback.Text.Contains("Сохранить"));
            again.Close();
            Console.WriteLine("OK: window, profile validation, save, reopen, install panel");
            app.Shutdown();
        }
        finally { Directory.Delete(root, true); }
    }
}
