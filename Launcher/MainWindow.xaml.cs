using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace GoMazing;

public partial class MainWindow : Window
{
    readonly Server server;
    readonly HttpClient? updateClient;
    Profile player = new();
    CancellationTokenSource? active;
    bool checking;
    bool updatesBusy;
    bool launching;
    UpdateInfo? availableUpdates;
    bool OperationInProgress => updatesBusy || launching || active != null;
    bool MotionOn => player.Motion && SystemParameters.ClientAreaAnimation;
    bool SnowOn => player.Snow && MotionOn;
    bool Installed => Game.Installed(player.Folder);
    static Visibility ShowIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    readonly string profilePath;
    public MainWindow() : this(Profile.Settings, enableTray: true) { }
    internal MainWindow(string settingsPath, Server? config = null, bool enableTray = false, HttpClient? updateClient = null)
    {
        server = config ?? Server.Load();
        this.updateClient = updateClient;
        profilePath = settingsPath;
        InitializeComponent();
        LauncherVersion.Text = $"LAUNCHER  {Updates.CurrentVersion} beta";
        if (enableTray) InitializeTray();
        double scale = Math.Min(1, Math.Min(SystemParameters.WorkArea.Width / Width, SystemParameters.WorkArea.Height / Height));
        Width *= scale;
        Height *= scale;
        try { player = Profile.Read(profilePath); }
        catch (Exception ex) { Error(ex); }
        if (!Directory.Exists(player.Folder) && Game.Locate(AppContext.BaseDirectory) is string dir)
            player = player with { Folder = dir };
        Nick.Text = player.Nick;
        Motion.IsChecked = player.Motion;
        SnowCheck.IsChecked = player.Snow;
        SetupSnow();
        Site.Visibility = ShowIf(!string.IsNullOrWhiteSpace(server.Website));
        Refresh();
        NickState();
    }

    void OnReady(object sender, RoutedEventArgs e)
    {
        WireButtons(this);
        Reveal(Brand, 0);
        Reveal(Form, 90);
        Reveal(ServerCard, 45);
        Reveal(Promo, 180);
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
        var updates = CheckUpdates();
        await Task.WhenAll(UpdateCount(), UpdatePosts());
        ReloadButton.IsEnabled = true;
        await updates;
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
        bool animate = MotionOn && WindowState == WindowState.Normal;
        DoubleAnimation? drift = animate
            ? new DoubleAnimation(1, 1.035, TimeSpan.FromSeconds(16))
              { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }
            : null;
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, drift);
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, drift);
        var bob = animate
            ? new DoubleAnimation(-5, 5, TimeSpan.FromSeconds(4.2))
              { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }
            : null;
        if (Car.RenderTransform is TranslateTransform car) car.BeginAnimation(TranslateTransform.YProperty, bob);
        var pulse = animate
            ? new DoubleAnimation(1, 1.07, TimeSpan.FromSeconds(5.5))
              { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }
            : null;
        if (Orb.RenderTransform is ScaleTransform orb)
        {
            orb.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
            orb.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
        }
        ApplySnow();
    }

    void OnState(object sender, EventArgs e)
    {
        BackgroundMotion();
        if (WindowState == WindowState.Minimized && tray != null) Hide();
    }
    void ToggleMotion(object sender, RoutedEventArgs e)
    {
        Store(player with { Motion = Motion.IsChecked == true });
        Motion.IsChecked = player.Motion;
        BackgroundMotion();
    }

    void ToggleSnow(object sender, RoutedEventArgs e)
    {
        Store(player with { Snow = SnowCheck.IsChecked == true });
        SnowCheck.IsChecked = player.Snow;
        ApplySnow();
    }


    sealed class Snowflake
    {
        public Ellipse Shape = null!;
        public double X, Y, Speed, Drift, Phase;
    }

    readonly List<Snowflake> flakes = [];
    DispatcherTimer? snowTimer;
    DateTime snowTick;

    void SetupSnow()
    {
        Snow.Children.Clear();
        flakes.Clear();
        var random = new Random(2026);
        for (int i = 0; i < 72; i++)
        {
            double size = 1.4 + random.NextDouble() * random.NextDouble() * 5.2;
            var shape = new Ellipse
            {
                Width = size, Height = size, Fill = Brushes.White,
                Opacity = .22 + random.NextDouble() * .55, IsHitTestVisible = false
            };
            Snow.Children.Add(shape);
            flakes.Add(new Snowflake
            {
                Shape = shape,
                X = random.NextDouble(), Y = random.NextDouble(),
                Speed = 16 + size * 8 + random.NextDouble() * 14,
                Drift = 5 + random.NextDouble() * 18,
                Phase = random.NextDouble() * Math.PI * 2
            });
        }
    }

    void ApplySnow()
    {
        bool on = SnowOn && WindowState != WindowState.Minimized;
        Snow.Visibility = ShowIf(on);
        if (on)
        {
            if (snowTimer != null) return;
            snowTick = DateTime.UtcNow;
            snowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            snowTimer.Tick += (_, _) => TickSnow();
            snowTimer.Start();
        }
        else
        {
            snowTimer?.Stop();
            snowTimer = null;
        }
    }

    void TickSnow()
    {
        var now = DateTime.UtcNow;
        double dt = Math.Min(.1, (now - snowTick).TotalSeconds);
        snowTick = now;
        double w = Snow.ActualWidth, h = Snow.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double t = now.Ticks / (double)TimeSpan.TicksPerSecond;
        foreach (var f in flakes)
        {
            f.Y += (f.Speed * dt) / h;
            f.X += (Math.Sin(t * .8 + f.Phase) * f.Drift * dt) / w;
            if (f.Y > 1.04) { f.Y = -.04; f.X = Random.Shared.NextSingle(); }
            if (f.X < -.05) f.X = 1.05;
            else if (f.X > 1.05) f.X = -.05;
            Canvas.SetLeft(f.Shape, f.X * w);
            Canvas.SetTop(f.Shape, f.Y * h);
        }
    }

    void Refresh()
    {
        bool installed = Installed, busy = active != null;
        Caption.Text = busy ? "ОТМЕНИТЬ" : installed ? "ИГРАТЬ" : "УСТАНОВИТЬ";
        ActionSub.Text = busy ? (checking ? "Проверка и восстановление" : "Идёт установка") : installed ? "Игра готова к запуску" : $"Архив игры · {Transfer.Size(server.ArchiveBytes)}";
        ActionIcon.Text = busy ? "\uE711" : installed ? "\uE768" : "\uE896";
        FolderCaption.Text = installed ? "Открыть папку игры" : "Игра уже установлена";
        Choose.Visibility = ShowIf(!busy);
        Meter.Visibility = ShowIf(busy);
        Elapsed.Visibility = ShowIf(busy);
        Promo.Visibility = ShowIf(!busy);
        Action.IsEnabled = busy || !OperationInProgress;
        RefreshSettings();
        if (trayCheck != null) trayCheck.Enabled = !OperationInProgress && Directory.Exists(player.Folder);
        if (tray != null && !busy) tray.Text = Title;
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
        if (OperationInProgress) return;
        if (!Installed) { OpenPanel(false); return; }
        if (Nick.Text != player.Nick || !Game.ValidNick(player.Nick))
        { Warn("Перед запуском введите ник и нажмите «Сохранить»."); return; }
        try
        {
            launching = true;
            Refresh();
            Caption.Text = "Запуск…";
            var command = Game.Command(server, player);
            var graphics = player.Graphics ?? new GraphicsOptions(player.Shaders);
            bool enableShaders = graphics.NeedsEnb && GameShaders.ReadyForEnb(player.Folder);
            if (graphics.NeedsEnb && !enableShaders)
                MessageBox.Show(this, "Первый запуск на чистой установке пройдёт без ENB, чтобы игра создала настройки. При следующем запуске ENB будет включён автоматически.", "Sergevsk Online", MessageBoxButton.OK, MessageBoxImage.Information);
            GameShaders.Apply(player.Folder, enableShaders);
            if (player.Graphics != null) GraphicsConfig.Apply(player.Folder, graphics, enableShaders);
            DateTime launchTime = DateTime.UtcNow;
            using var process = Process.Start(command) ?? throw new IOException("Не удалось запустить игру.");
            _ = GameWindow.UpdateTitle(player.Folder, launchTime);
            await Task.Delay(1200);
            WindowState = WindowState.Minimized;
        }
        catch (Exception ex) { Error(ex); }
        finally { launching = false; Refresh(); }
    }

    void Settings(object sender, RoutedEventArgs e) => OpenPanel(true);
    void OpenPanel(bool settings)
    {
        bool available = server.Parts.Length > 0;
        Preferences.Visibility = ShowIf(settings);
        RefreshSettings();
        Cloud.Visibility = ShowIf(available && active == null);
        Local.Visibility = ShowIf(active == null);
        PanelTitle.Text = settings ? "Настройки" : "Установка игры";
        PanelInfo.Text = settings ? "Папка игры\n" + (Directory.Exists(player.Folder) ? player.Folder : "Пока не выбрана")
            : available ? $"Для загрузки и распаковки нужно около {Transfer.Size(server.ArchiveBytes + server.UnpackedBytes + 268435456)}. Выберите источник игры."
            : "Автоматическая загрузка не настроена. Выберите ZIP-архив игры на компьютере — для установки из ZIP нужно 17 ГБ.";
        Overlay.Visibility = Visibility.Visible;
        Main.IsEnabled = false;
        Reveal(Panel, 0);
        Panel.UpdateLayout();
        Panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    void RefreshSettings()
    {
        Preferences.IsEnabled = !OperationInProgress;
        CheckFiles.IsEnabled = Directory.Exists(player.Folder);
        EditF1Help.IsEnabled = Installed;
        bool launcherAvailable = availableUpdates is { } info && Updates.IsNewer(info.Launcher, Updates.CurrentVersion);
        InstallLauncherButton.Visibility = ShowIf(launcherAvailable);
        InstallGameButton.Visibility = ShowIf(availableUpdates is { } game && HasGameUpdate(game));
    }

    bool HasGameUpdate(UpdateInfo info) => Installed &&
        Updates.IsNewer(info.Game, Updates.ParseVersion(Game.ReadVersion(player.Folder) ?? server.GameVersion));

    void ClosePanel() { Overlay.Visibility = Visibility.Collapsed; Main.IsEnabled = true; }
    void OpenGraphics(object sender, RoutedEventArgs e)
    {
        if (OperationInProgress) return;
        var dialog = new GraphicsWindow(player.Graphics ?? new GraphicsOptions(player.Shaders), player.BeforeOptimization)
        { Owner = this };
        if (dialog.ShowDialog() == true)
            Store(player with { Shaders = dialog.Selection.Enb, Graphics = dialog.Selection, BeforeOptimization = dialog.BeforeOptimization });
    }

    void EditHelpOverlay(object sender, RoutedEventArgs e)
    {
        if (OperationInProgress || !Installed) return;
        try { new F1HelpWindow(player.Folder) { Owner = this }.ShowDialog(); }
        catch (Exception ex) { Error(ex); }
    }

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
        var picker = new OpenFolderDialog { Title = "Корневая папка установленной игры" };
        if (picker.ShowDialog(this) != true) return;
        SelectGameFolder(picker.FolderName);
    }

    internal void SelectGameFolder(string folder)
    {
        if (OperationInProgress) return;
        if (Game.Locate(folder) is not string path)
        { Error(new FileNotFoundException("В папке нет gmzstarter_r.exe или файла версии. Выберите корневую папку игры.")); return; }
        if (Store(player with { Folder = path }))
        {
            ClosePanel();
            Refresh();
            _ = CheckUpdates();
        }
    }

    async void FromCloud(object sender, RoutedEventArgs e) => await Install(null);
    async void FromZip(object sender, RoutedEventArgs e)
    {
        if (OperationInProgress) return;
        var picker = new OpenFileDialog { Filter = "Архив игры (*.zip)|*.zip", Title = "Выберите архив Sergevsk Online" };
        if (picker.ShowDialog(this) == true) await Install(picker.FileName);
    }

    async Task Install(string? local)
    {
        if (OperationInProgress) return;
        var source = server;
        if (local == null && source.Parts.Length == 0)
        {
            Error(new InvalidDataException("В server.json не указаны файлы релиза GitHub."));
            return;
        }
        var picker = new OpenFolderDialog { Title = "Где создать папку Sergevsk Online?" };
        if (picker.ShowDialog(this) != true || OperationInProgress) return;
        var parent = picker.FolderName;
        ClosePanel();
        using var cts = active = new CancellationTokenSource();
        var install = new Installer(source, StartMeter(cts, source.ArchiveBytes));
        bool installed = false;
        try
        {
            var path = await Task.Run(() => install.Install(parent, local, cts.Token));
            if (Store(player with { Folder = path })) { Feedback.Text = "Игра установлена"; installed = true; }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { Feedback.Text = "Установка отменена"; }
        catch (OperationCanceledException) { Error(new IOException("Истекло время ожидания. Повторите загрузку в ту же папку.")); }
        catch (Exception ex) { Error(ex); }
        finally { StopMeter(); if (installed) _ = CheckUpdates(); }
    }

    async void ManualCheck(object sender, RoutedEventArgs e) => await CheckUpdates(automatic: false);

    async Task CheckUpdates(bool automatic = true)
    {
        if (OperationInProgress || (automatic && string.IsNullOrWhiteSpace(server.Updates))) return;
        availableUpdates = null;
        await RunUpdate(async () =>
        {
            ShowUpdateStatus("Проверяем версии лаунчера и игры…");
            var info = await Updates.Fetch(server, CancellationToken.None, updateClient)
                ?? throw new InvalidDataException("Канал обновлений не настроен.");
            bool gameAvailable = HasGameUpdate(info);
            bool launcherAvailable = Updates.IsNewer(info.Launcher, Updates.CurrentVersion);
            availableUpdates = info;
            ReportVersions(info);
            if (automatic && gameAvailable && !launcherAvailable)
            {
                await InstallGameUpdate(info);
                ReportVersions(info);
            }
        });
    }

    static string GameVersionLabel(Version version) => version.ToString(version.Build == 0 ? 2 : 3);

    void ReportVersions(UpdateInfo info)
    {
        string launcher = Updates.IsNewer(info.Launcher, Updates.CurrentVersion)
            ? $"Лаунчер: доступна версия {info.Launcher}."
            : $"Лаунчер: актуальная версия {Updates.CurrentVersion}.";
        string current = Game.ReadVersion(player.Folder) ?? server.GameVersion;
        string game = !Installed ? $"Игра: не установлена. Доступна версия {GameVersionLabel(info.Game)}."
            : HasGameUpdate(info) ? $"Игра: доступна версия {GameVersionLabel(info.Game)} (установлена {current})."
            : $"Игра: актуальная версия {current}.";
        ShowUpdateStatus(launcher + "\n" + game);
    }

    void ShowUpdateStatus(string text, bool error = false)
    {
        UpdateStatus.Text = text;
        UpdateStatus.Foreground = error ? Brushes.LightSalmon : Brushes.LightSteelBlue;
        UpdateStatus.Visibility = Visibility.Visible;
    }

    async Task RunUpdate(Func<Task> run)
    {
        if (OperationInProgress) return;
        updatesBusy = true;
        Refresh();
        try { await run(); }
        catch (OperationCanceledException ex)
        {
            bool timedOut = ex.InnerException is TimeoutException;
            ShowUpdateStatus(timedOut ? "Ошибка обновления. Истекло время ожидания." : "Обновление отменено.", timedOut);
        }
        catch (Exception ex)
        {
            string message = $"Ошибка обновления. {ex.Message}";
            ShowUpdateStatus(message, error: true);
            Feedback.Text = message;
        }
        finally { updatesBusy = false; Refresh(); }
    }

    async void ApplyLauncherUpdate(object sender, RoutedEventArgs e)
    {
        if (availableUpdates is not { } info || !Updates.IsNewer(info.Launcher, Updates.CurrentVersion)) return;
        await RunUpdate(async () =>
        {
            if (MessageBox.Show(this, $"Установить лаунчер {info.Launcher}? После установки он перезапустится.",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ClosePanel();
            await InstallLauncherUpdate(info);
        });
    }

    async void ApplyGameUpdate(object sender, RoutedEventArgs e)
    {
        if (availableUpdates is not { } info || !HasGameUpdate(info)) return;
        await RunUpdate(async () =>
        {
            ShowUpdateStatus($"Устанавливаем игру {GameVersionLabel(info.Game)}…");
            ClosePanel();
            await InstallGameUpdate(info);
            ReportVersions(info);
        });
    }

    async Task InstallLauncherUpdate(UpdateInfo info)
    {
        if (active != null) return;
        string process = Environment.ProcessPath ?? "";
        if (!process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(process).StartsWith("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Откройте скачанный EXE лаунчера, чтобы установить обновление.");
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GoMazingLauncher", "update");
        string target = Path.Combine(folder, $"Sergevsk-Online-{info.Launcher}-{Guid.NewGuid():N}.exe");
        using var cts = active = new CancellationTokenSource();
        var progress = StartMeter(cts, 1);
        bool restart = false;
        try
        {
            Directory.CreateDirectory(folder);
            Feedback.Text = $"Загрузка обновления лаунчера {info.Launcher}…";
            await Updates.Download(info.LauncherUri, target, progress, cts.Token, updateClient, info.LauncherSha256);
            var fileVersion = FileVersionInfo.GetVersionInfo(target);
            if (new Version(fileVersion.FileMajorPart, fileVersion.FileMinorPart, fileVersion.FileBuildPart) != info.Launcher)
                throw new InvalidDataException("Версия скачанного лаунчера не совпадает с версией в канале обновлений.");
            SelfUpdate.Launch(target, process);
            restart = true;
        }
        finally
        {
            StopMeter();
            if (restart) Application.Current.Shutdown();
            else
            {
                try { File.Delete(target); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    static readonly Uri Game82Manifest = new("https://raw.githubusercontent.com/gomazz-rp/gomazz-rp.github.io/main/game-8.2.json");

    async Task InstallGameUpdate(UpdateInfo info)
    {
        if (active != null) return;
        string folder = player.Folder;
        if (!Game.Installed(folder)) return;
        var patch = GamePatch.ForVersion(info.Game);
        Server updated = server;
        GameShaders.EnsureGameClosed(folder, "Закройте игру перед установкой обновления.");
        GamePatch? prerequisite = null;
        if (patch != null)
        {
            await patch.ConfirmManifest(info.GameManifestUri, CancellationToken.None, updateClient);
            string version = Game.ReadVersion(folder) ?? server.GameVersion;
            if (!patch.Accepts(version) && patch.Predecessor is { } previous && previous.Accepts(version))
            {
                prerequisite = previous;
                await prerequisite.ConfirmManifest(Game82Manifest, CancellationToken.None, updateClient);
            }
        }
        else
        {
            updated = await Updates.FetchManifest(server, info.GameManifestUri, CancellationToken.None, updateClient);
            if (Updates.ParseVersion(updated.GameVersion) != info.Game)
                throw new InvalidDataException("Версия в манифесте игры не совпадает с версией в канале обновлений.");
        }
        using var cts = active = new CancellationTokenSource();
        var progress = StartMeter(cts, updated.ArchiveBytes);
        try
        {
            Feedback.Text = $"Обновление игры до версии {info.Game}…";
            if (patch != null)
            {
                if (prerequisite != null)
                {
                    Feedback.Text = $"Установка промежуточного обновления {prerequisite.Version}…";
                    await Task.Run(() => prerequisite.DownloadAndApply(folder, server, progress, cts.Token, client: updateClient));
                }
                Feedback.Text = $"Обновление игры до версии {patch.Version}…";
                await Task.Run(() => patch.DownloadAndApply(folder, server, progress, cts.Token, client: updateClient));
                Feedback.Text = $"Игра обновлена до версии {patch.Version}";
            }
            else
            {
                var install = new Installer(updated, progress);
                var path = await Task.Run(() => install.Update(folder, null, cts.Token));
                if (Store(player with { Folder = path })) Feedback.Text = $"Игра обновлена до версии {updated.GameVersion}";
            }
        }
        catch (OperationCanceledException) when (!cts.IsCancellationRequested)
        { throw new IOException("Истекло время ожидания. Повторите загрузку."); }
        finally { StopMeter(); }
    }

    async void VerifyFiles(object sender, RoutedEventArgs e)
    {
        if (OperationInProgress || !Directory.Exists(player.Folder)) return;
        string folder = player.Folder;
        string? version = Game.ReadVersion(folder);
        var patch = GamePatch.ForVersion(version);
        var precedingPatch = patch?.Predecessor;
        if (patch == null && version != null && !version.Equals(server.GameVersion, StringComparison.OrdinalIgnoreCase))
        {
            Error(new InvalidDataException($"В лаунчер встроен каталог для игры {server.GameVersion}. В выбранной папке установлена версия {version}."));
            return;
        }
        string backup = Path.Combine(folder, ".sergevsk-backup-" + Guid.NewGuid().ToString("N"));
        ClosePanel();
        checking = true;
        using var cts = active = new CancellationTokenSource();
        var progress = StartMeter(cts,server.UnpackedBytes);
        try
        {
            var report = await Task.Run(() =>
            {
                var found = Integrity.Verify(folder, server, progress, cts.Token);
                if (precedingPatch != null) found = precedingPatch.Verify(folder, found, cts.Token);
                return patch?.Verify(folder, found, cts.Token) ?? found;
            });
            if (report.Clean)
            {
                Feedback.Text = "Все файлы совпадают с оригиналом";
                MessageBox.Show(this,report.Summary + "\n\nВсе файлы совпадают с оригиналом.", "Проверка файлов");
            }
            else
            {
                string log = report.Save(Path.GetDirectoryName(profilePath)!);
                Feedback.Text = "Обнаружены отличия от оригинала";
                if (MessageBox.Show(this,report.Summary + "\n\nОткрыть отчёт?",
                    "Проверка файлов", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { log } })?.Dispose();
                if (server.Parts.Length == 0 || !report.Missing.Any() && !report.Changed.Any()) return;

                bool replace = report.Changed.Count > 0 && MessageBox.Show(this,
                    $"Заменить изменённые файлы ({report.Changed.Count}) оригиналами? Настройки игры тоже могут измениться. Копии заменённых файлов сохранятся в папке игры.",
                    "Восстановление файлов", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
                if (!replace && (report.Missing.Count == 0 || MessageBox.Show(this,
                    $"Скачать отсутствующие файлы ({report.Missing.Count}) с GitHub?",
                    "Восстановление файлов", MessageBoxButton.YesNo) != MessageBoxResult.Yes)) return;
                Feedback.Text = "Закройте игру перед восстановлением";
                if (MessageBox.Show(this, "Закройте игру, затем нажмите «ОК». Файлы без доступа будут пропущены.",
                    "Восстановление файлов", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                var source = server;
                int restored = await Task.Run(async () =>
                {
                    var baseReport = patch?.WithoutPatchFiles(report) ?? report;
                    var archiveReport = precedingPatch?.WithoutPatchFiles(baseReport) ?? baseReport;
                    int count = await Repair.Restore(folder, source, archiveReport, replace, backup, progress, cts.Token);
                    if (precedingPatch != null)
                        count += await precedingPatch.DownloadAndApply(folder, source, progress, cts.Token, baseReport,
                            replace, backup, updateClient, installedPatch: patch);
                    if (patch != null)
                        count += await patch.DownloadAndApply(folder, source, progress, cts.Token, report,
                            replace, backup, updateClient);
                    return count;
                });
                Feedback.Text = $"Восстановлено файлов: {restored}";
                MessageBox.Show(this, Feedback.Text + (replace ? $"\n\nРезервные копии:\n{backup}" : ""), "Восстановление файлов");
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Feedback.Text = "Операция отменена";
            if (Directory.Exists(backup)) MessageBox.Show(this, $"Резервные копии:\n{backup}", "Восстановление файлов");
        }
        catch (Exception ex)
        {
            Error(Directory.Exists(backup) ? new IOException($"{ex.Message}\n\nРезервные копии:\n{backup}", ex) : ex);
        }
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
        if (tray != null) tray.Text = $"{Title} · {p.Stage} {p.Percent:0}%";
        long left = Math.Max(0,p.Total - p.Done);
        Stage.Text = $"{p.Stage}  ·  {p.Percent:0.0}%";
        Elapsed.Text = $"Прошло  {Rate.Clock(Math.Floor(seconds))}";
        Speed.Text = speed >= 1e6 ? $"{speed / 1e6:0.0} МБ/с" : $"{speed / 1000:0} КБ/с";
        string Size(long bytes) => p.Total >= 1e9 ? Transfer.Size(bytes)
            : p.Total >= 1e6 ? $"{bytes / 1e6:0.00} МБ" : $"{bytes / 1e3:0.00} КБ";
        Amount.Text = $"{(p.Stage == "Загрузка" ? "Скачано" : "Обработано")} {Size(p.Done)} из {Size(p.Total)}";
        LeftBytes.Text = $"Осталось {Size(left)}";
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
        if (MessageBox.Show(this, checking ? "Отменить операцию с файлами?" : "Отменить установку? После очистки временных файлов окно можно будет закрыть.",
                Title, MessageBoxButton.YesNo) == MessageBoxResult.Yes) active.Cancel();
    }

    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Quit(object sender, RoutedEventArgs e) => Close();
    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && !e.Handled) DragMove();
    }
}
