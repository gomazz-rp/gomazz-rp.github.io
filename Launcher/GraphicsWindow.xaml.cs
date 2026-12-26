using System.Windows;

namespace GoMazing;

public partial class GraphicsWindow : Window
{
    static readonly int?[] Limits = [null, 30, 45, 60, 90, 120];
    internal GraphicsOptions Selection { get; private set; }
    internal GraphicsOptions? BeforeOptimization { get; private set; }

    internal GraphicsWindow(GraphicsOptions current, GraphicsOptions? beforeOptimization)
    {
        InitializeComponent();
        Selection = current;
        BeforeOptimization = beforeOptimization;
        Display(current);
    }

    void Display(GraphicsOptions options)
    {
        Enb.IsChecked = options.Enb;
        Bloom.SelectedIndex = options.Bloom switch { true => 2, false => 1, _ => 0 };
        Fps.SelectedIndex = Math.Max(0, Array.IndexOf(Limits, options.FpsLimit));
        Bloom.IsEnabled = options.Enb;
    }

    GraphicsOptions Read() => new(Enb.IsChecked == true,
        Bloom.SelectedIndex switch { 2 => true, 1 => false, _ => null }, Limits[Math.Max(0, Fps.SelectedIndex)]);

    void OnEnbChanged(object sender, RoutedEventArgs e)
    {
        if (Bloom != null) Bloom.IsEnabled = Enb.IsChecked == true;
    }

    void Optimize(object sender, RoutedEventArgs e)
    {
        BeforeOptimization ??= Read();
        Display(GraphicsOptions.Optimized);
        Notice.Text = "Пресет выбран. Сохраните настройки, чтобы применить его при следующем запуске игры.";
    }

    void Restore(object sender, RoutedEventArgs e)
    {
        Display(BeforeOptimization ?? new GraphicsOptions());
        BeforeOptimization = null;
        Notice.Text = "Настройки восстановлены. Сохраните их, чтобы применить при следующем запуске игры.";
    }

    void Save(object sender, RoutedEventArgs e)
    {
        Selection = Read();
        DialogResult = true;
    }
}
