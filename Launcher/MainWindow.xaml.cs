using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GoMazing;

public partial class MainWindow : Window
{
    readonly Server server;
    Profile player = new();
    CancellationTokenSource? active;
    bool checking;
    bool MotionOn => player.Motion && SystemParameters.ClientAreaAnimation;
    bool Installed => Game.Installed(player.Folder);
    static Visibility ShowIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    readonly string profilePath;
    public MainWindow() : this(Profile.Settings) { }
    internal MainWindow(string settingsPath, Server? config = null)
    {
        server = config ?? Server.Load();
        profilePath = settingsPath;
        InitializeComponent();
        double scale = Math.Min(1, Math.Min(SystemParameters.WorkArea.Width / Width, SystemParameters.WorkArea.Height / Height));
        Width *= scale;
        Height *= scale;
        try { player = Profile.Read(profilePath); }
        catch (Exception ex) { Error(ex); }
        if (!Installed && Game.Locate(AppContext.BaseDirectory) is string dir)
            player = player with { Folder = dir };
        Nick.Text = player.Nick;
        Motion.IsChecked = player.Motion;
        Site.Visibility = ShowIf(!string.IsNullOrWhiteSpace(server.Website));
        Refresh();
        NickState();
    }

    void OnReady(object sender, RoutedEventArgs e)
    {
        WireButtons(this);
        Reveal(Brand, 0);
        Reveal(Form, 90);
        BackgroundMotion();
        Reload(sender,e);
    }

    void WireButtons(DependencyObject container)
    {
        foreach (var b in Descendants(container).OfType<Button>())
        {
            b.MouseEnter += (_, _) => Hover(b, .115, 1.016);
            b.MouseLeave += (_, _) => Hover(b, 0, 1);
            b.PreviewMouseLeftButtonDown += (_, _) => Hover(b, .19, .97);
            b.PreviewMouseLeftButtonUp += (_, _) => Hover(b, b.IsMouseOver ? .115 : 0, b.IsMouseOver ? 1.016 : 1);
        }
    }

    async void Reload(object sender, RoutedEventArgs e)
    {
        ReloadButton.IsEnabled = false;
        await Task.WhenAll(UpdateCount(), UpdatePosts());
        ReloadButton.IsEnabled = true;
    }

    internal async Task UpdateCount()
    {
        try
        {
            var count = await Live.Count(server);
            Total.Text = count.Players.ToString();
            Players.Text = $"{count.Players} / {count.Limit}";
        }
        catch { Total.Text = "—"; Players.Text = "Нет данных"; }
    }

    internal async Task UpdatePosts()
    {
        try
        {
            var posts = await Task.Run(() => Live.News(server.Telegram));
            if (posts.Count == 0) throw new InvalidDataException();
            NewsStatus.Visibility = Visibility.Collapsed;
            News.ItemsSource = posts;
            News.UpdateLayout();
            WireButtons(News);
            Reveal(News, 0);
        }
        catch
        {
            if (News.Items.Count == 0) NewsStatus.Text = "Не удалось получить новости. Откройте канал в Telegram или обновите ленту позже.";
        }
    }

    void OpenPost(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(((Uri)((Button)sender).Tag).AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Error(ex); }
    }

    void Help(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this, "1. Введите имя игрока латиницей и нажмите «Сохранить».\n\n2. Нажмите «Установить» или выберите «Игра уже установлена» и укажите папку с gmzstarter_r.exe.\n\n3. Нажмите «Играть». Пароль вводится в самой игре.\n\nПо вопросам игры перейдите в Discord. Для связи с автором лаунчера нажмите «Разработчик».", "Как начать игру");
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var c = VisualTreeHelper.GetChild(parent, i);
            yield return c;
            foreach (var node in Descendants(c)) yield return node;
        }
    }

    DoubleAnimation Ease(double to, int ms) => new(to, TimeSpan.FromMilliseconds(MotionOn ? ms : 0))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };

    void Hover(Button b, double opacity, double scale)
    {
        if (b.Template.FindName("Glow", b) is not Border glow || b.Template.FindName("Surface", b) is not Grid surface) return;
        glow.BeginAnimation(OpacityProperty, Ease(opacity, 170));
        var t = (ScaleTransform)surface.RenderTransform;
        if (t.IsFrozen) surface.RenderTransform = t = t.Clone();
        t.BeginAnimation(ScaleTransform.ScaleXProperty, Ease(MotionOn ? scale : 1, 175));
        t.BeginAnimation(ScaleTransform.ScaleYProperty, Ease(MotionOn ? scale : 1, 175));
    }

    void Reveal(UIElement target, int delay)
    {
        if (!MotionOn) return;
        var slide = new TranslateTransform(0, 14);
        target.RenderTransform = slide;
        var y = Ease(0, 480);
        y.BeginTime = TimeSpan.FromMilliseconds(delay);
        slide.BeginAnimation(TranslateTransform.YProperty, y);
        var fade = Ease(1, 370);
        fade.BeginTime = y.BeginTime;
        target.Opacity = 0;
        target.BeginAnimation(OpacityProperty, fade);
    }

    void BackgroundMotion()
    {
        if (Zoom == null) return;
        DoubleAnimation? drift = MotionOn && WindowState == WindowState.Normal
            ? new DoubleAnimation(1, 1.035, TimeSpan.FromSeconds(16))
              { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }
            : null;
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, drift);
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, drift);
    }

    void OnState(object sender, EventArgs e) => BackgroundMotion();
    void ToggleMotion(object sender, RoutedEventArgs e)
    {
        Store(player with { Motion = Motion.IsChecked == true });
        Motion.IsChecked = player.Motion;
        BackgroundMotion();
    }

    void Refresh()
    {
        bool installed = Installed, busy = active != null;
        Caption.Text = busy ? "ОТМЕНИТЬ" : installed ? "ИГРАТЬ" : "УСТАНОВИТЬ";
        ActionSub.Text = busy ? (checking ? "Проверка файлов" : "Идёт установка") : installed ? "Игра готова к запуску" : $"Архив игры · {Transfer.Size(server.ArchiveBytes)}";
        ActionIcon.Text = busy ? "\uE711" : installed ? "\uE768" : "\uE896";
        FolderCaption.Text = installed ? "Открыть папку игры" : "Игра уже установлена";
        Choose.Visibility = ShowIf(!busy);
        Meter.Visibility = ShowIf(busy);
        Elapsed.Visibility = ShowIf(busy);
        Promo.Visibility = ShowIf(!busy);
        Action.IsEnabled = true;
    }

    bool Store(Profile next)
    {
        try
        {
            next.Save(profilePath);
            player = next;
            return true;
        }
        catch (Exception ex) { Error(ex); return false; }
    }

    void NickState()
    {
        bool same = Nick.Text.Length > 0 && Nick.Text == player.Nick && Game.ValidNick(player.Nick);
        Save.IsEnabled = !same;
        Hint.Visibility = ShowIf(Nick.Text.Length == 0);
        Saved.Text = same ? "✓  Сохранено" : "";
        Feedback.Foreground = new SolidColorBrush(Color.FromRgb(218,229,255));
        Feedback.Text = same ? "" : "До 24 символов · латиница, цифры и знак _";
    }

    void Typing(object sender, TextChangedEventArgs e) { if (Save != null) NickState(); }
    void FocusNick(object sender, RoutedEventArgs e) => InputFrame.BorderBrush =
        Nick.IsKeyboardFocused ? Brushes.DeepSkyBlue : new SolidColorBrush(Color.FromArgb(68,255,255,255));
    void NickKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; SaveNick(sender, e); }
    }

    void Warn(string message)
    {
        Feedback.Foreground = Brushes.LightSalmon;
        Feedback.Text = message;
        Nick.Focus();
    }

    void SaveNick(object sender, RoutedEventArgs e)
    {
        string nick = Nick.Text.Trim();
        if (!Game.ValidNick(nick)) { Warn("Введите от 1 до 24 латинских букв, цифр или знаков _."); return; }
        if (!Store(player with { Nick = nick })) return;
        Nick.Text = nick;
        NickState();
        Reveal(Saved, 0);
    }

    async void Primary(object sender, RoutedEventArgs e)
    {
        if (active != null)
        {
            active.Cancel();
            Caption.Text = "Отмена…";
            Action.IsEnabled = false;
            return;
        }
        if (!Installed) { OpenPanel(false); return; }
        if (Nick.Text != player.Nick || !Game.ValidNick(player.Nick))
        { Warn("Перед запуском введите ник и нажмите «Сохранить»."); return; }
        try
        {
            Action.IsEnabled = false;
            Caption.Text = "Запуск…";
            using var process = Process.Start(Game.Command(server, player)) ?? throw new IOException("Не удалось запустить игру.");
            await Task.Delay(1200);
            WindowState = WindowState.Minimized;
        }
        catch (Exception ex) { Error(ex); }
        finally { Refresh(); }
    }

    void Settings(object sender, RoutedEventArgs e) => OpenPanel(true);
    void OpenPanel(bool settings)
    {
        bool available = server.Parts.Length > 0;
        Preferences.Visibility = ShowIf(settings);
        Preferences.IsEnabled = active == null;
        CheckFiles.IsEnabled = Directory.Exists(player.Folder);
        Cloud.Visibility = ShowIf(available && active == null);
        Local.Visibility = ShowIf(active == null);
        PanelTitle.Text = settings ? "Настройки" : "Установка игры";
        PanelInfo.Text = settings ? "Папка игры\n" + (Directory.Exists(player.Folder) ? player.Folder : "Пока не выбрана")
            : available ? $"Для загрузки и распаковки нужно около {Transfer.Size(server.ArchiveBytes + server.UnpackedBytes + 268435456)}. Выберите источник игры."
            : "Автоматическая загрузка не настроена. Выберите архив gomazing sell.zip на компьютере — для установки из ZIP нужно 17 ГБ.";
        Overlay.Visibility = Visibility.Visible;
        Main.IsEnabled = false;
        Reveal(Panel, 0);
        Panel.UpdateLayout();
        Panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    void ClosePanel() { Overlay.Visibility = Visibility.Collapsed; Main.IsEnabled = true; }
    void Back(object sender, RoutedEventArgs e) => ClosePanel();
    void Dismiss(object sender, MouseButtonEventArgs e) { if (e.OriginalSource == Overlay) ClosePanel(); }
    void KeyPressed(object sender, KeyEventArgs e) { if (e.Key == Key.Escape && Overlay.IsVisible) ClosePanel(); }

    void PickExisting(object sender, RoutedEventArgs e)
    {
        if (sender == Choose && Installed)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { player.Folder } })?.Dispose(); }
            catch (Exception ex) { Error(ex); }
            return;
        }
        var picker = new OpenFolderDialog { Title = "Папка с gmzstarter_r.exe" };
        if (picker.ShowDialog(this) != true) return;
        if (Game.Locate(picker.FolderName) is not string path)
        { Error(new FileNotFoundException("В папке нет gmzstarter_r.exe. Выберите корневую папку игры.")); return; }
        if (Store(player with { Folder = path })) { ClosePanel(); Refresh(); }
    }

    async void FromCloud(object sender, RoutedEventArgs e) => await Install(null);
    async void FromZip(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Архив игры (*.zip)|*.zip", Title = "Выберите архив Gomazing 8.0" };
        if (picker.ShowDialog(this) == true) await Install(picker.FileName);
    }

    async Task Install(string? local)
    {
        var source = server;
        if (local == null && source.Parts.Length == 0)
        {
            Error(new InvalidDataException("В server.json не указаны файлы релиза GitHub."));
            return;
        }
        var picker = new OpenFolderDialog { Title = "Где создать папку GoMazing?" };
        if (picker.ShowDialog(this) != true) return;
        var parent = picker.FolderName;
        ClosePanel();
        using var cts = active = new CancellationTokenSource();
        var install = new Installer(source, StartMeter(cts, source.ArchiveBytes));
        try
        {
            var path = await Task.Run(() => install.Install(parent, local, cts.Token));
            if (Store(player with { Folder = path })) Feedback.Text = "Игра установлена";
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { Feedback.Text = "Установка отменена"; }
        catch (OperationCanceledException) { Error(new IOException("Истекло время ожидания. Повторите загрузку в ту же папку.")); }
        catch (Exception ex) { Error(ex); }
        finally { StopMeter(); }
    }

    async void VerifyFiles(object sender, RoutedEventArgs e)
    {
        if (active != null || !Directory.Exists(player.Folder)) return;
        string folder = player.Folder;
        ClosePanel();
        checking = true;
        using var cts = active = new CancellationTokenSource();
        var progress = StartMeter(cts,server.UnpackedBytes);
        try
        {
            var report = await Task.Run(() => Integrity.Verify(folder, server, progress, cts.Token));
            if (report.Clean)
            {
                Feedback.Text = "Все файлы совпадают с оригиналом";
                MessageBox.Show(this,report.Summary + "\n\nВсе файлы совпадают с оригиналом.", "Проверка файлов");
            }
            else
            {
                string log = report.Save(Path.GetDirectoryName(profilePath)!);
                Feedback.Text = "Обнаружены отличия от оригинала";
                if (MessageBox.Show(this,report.Summary + "\n\nИгра может изменять свои настройки. Файлы оставлены без изменений.\n\nОткрыть отчёт?",
                    "Проверка файлов", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { log } })?.Dispose();
            }
        }
        catch (OperationCanceledException) { Feedback.Text = "Проверка отменена"; }
        catch (Exception ex) { Error(ex); }
        finally { checking = false; StopMeter(); }
    }

    DispatcherTimer? meterTimer;
    IProgress<Transfer> StartMeter(CancellationTokenSource cts, long total)
    {
        Refresh();
        var stopwatch = Stopwatch.StartNew();
        var rate = new Rate();
        Transfer current = new("Подготовка",0,Math.Max(1,total));
        void Draw()
        {
            double sec = stopwatch.Elapsed.TotalSeconds;
            UpdateMeter(current, sec, rate.Measure(current,sec));
        }
        Draw();
        meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        meterTimer.Tick += (_,_) => Draw();
        meterTimer.Start();
        return new Progress<Transfer>(p =>
        {
            if (active != cts || cts.IsCancellationRequested) return;
            current = p;
            Draw();
        });
    }

    void StopMeter()
    {
        meterTimer?.Stop();
        meterTimer = null;
        active = null;
        Refresh();
    }

    internal void UpdateMeter(Transfer p, double seconds, double speed)
    {
        long left = Math.Max(0,p.Total - p.Done);
        Stage.Text = $"{p.Stage}  ·  {p.Percent:0.0}%";
        Elapsed.Text = $"Прошло  {Rate.Clock(Math.Floor(seconds))}";
        Speed.Text = speed >= 1e6 ? $"{speed / 1e6:0.0} МБ/с" : $"{speed / 1000:0} КБ/с";
        Amount.Text = $"{(p.Stage == "Загрузка" ? "Скачано" : "Обработано")} {Transfer.Size(p.Done)} из {Transfer.Size(p.Total)}";
        LeftBytes.Text = $"Осталось {Transfer.Size(left)}";
        Eta.Text = left == 0 ? "Готово" : speed > 0 ? $"До конца этапа ≈ {Rate.Clock(left/speed)}" : "Оценка времени…";
        Fill.BeginAnimation(WidthProperty, Ease(772 * p.Percent / 100, p.Done == 0 ? 0 : 155));
    }

    void Link(object sender, RoutedEventArgs e)
    {
        try
        {
            var uri = ((Button)sender).Tag switch
            {
                "Discord" => Server.Social(server.Discord),
                "Developer" => Server.Social(server.Developer),
                "Website" when Uri.TryCreate(server.Website, UriKind.Absolute, out var u) && u.Scheme == "https" => u,
                "Telegram" => Server.Social(server.Telegram),
                _ => throw new InvalidDataException("Проверьте ссылку в server.json.")
            };
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { Error(ex); }
    }

    void Error(Exception ex) => MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (active == null) return;
        e.Cancel = true;
        if (MessageBox.Show(this, checking ? "Отменить проверку файлов?" : "Отменить установку? После очистки временных файлов окно можно будет закрыть.",
                Title, MessageBoxButton.YesNo) == MessageBoxResult.Yes) active.Cancel();
    }

    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Quit(object sender, RoutedEventArgs e) => Close();
    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && !e.Handled) DragMove();
    }
}
