using System.Buffers.Binary;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace GoMazing;

public partial class F1HelpWindow : Window
{
    const long MaxPngBytes = 16 * 1024 * 1024;
    readonly string target;
    readonly string original;

    public F1HelpWindow(string gameFolder)
    {
        target = Path.Combine(gameFolder, "gomazing", "f1_help_overlay.png");
        original = target + ".original";
        InitializeComponent();
        try
        {
            Refresh("Предпросмотр текущей подсказки");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or NotSupportedException)
        {
            Status.Text = "Не удалось открыть текущее изображение. " + ex.Message;
            RestoreButton.IsEnabled = File.Exists(original);
        }
    }

    void Refresh(string message)
    {
        Preview.Source = File.Exists(target) ? Decode(ReadPng(target), checkSize: false) : null;
        RestoreButton.IsEnabled = File.Exists(original);
        Status.Text = Preview.Source == null ? "Файл подсказки отсутствует. Выберите PNG, чтобы установить её." : message;
    }

    static byte[] ReadPng(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxPngBytes)
            throw new InvalidDataException("Выберите PNG размером до 16 МБ.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    static BitmapSource Decode(byte[] bytes, bool checkSize)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (bytes.Length < 33 || !bytes.AsSpan(0, 8).SequenceEqual(signature) ||
            !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Выберите корректное изображение PNG.");
        int width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
        int height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
        if (checkSize && (width != 1920 || height != 1080))
            throw new InvalidDataException("Для подсказки нужен PNG с размерами 1920 × 1080.");
        if (width is < 1 or > 4096 || height is < 1 or > 4096)
            throw new InvalidDataException("Размер изображения превышает предел предпросмотра.");
        using var input = new MemoryStream(bytes);
        var png = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return png.Frames[0];
    }

    internal void Replace(string source)
    {
        byte[] bytes = ReadPng(source);
        var image = Decode(bytes, checkSize: true);
        Write(bytes, File.Exists(original) ? null : original);
        Preview.Source = image;
        RestoreButton.IsEnabled = File.Exists(original);
        Status.Text = "Подсказка заменена. Проверьте её по F1 после запуска игры.";
    }

    internal void Restore()
    {
        byte[] bytes = ReadPng(original);
        var image = Decode(bytes, checkSize: false);
        Write(bytes, null);
        Preview.Source = image;
        Status.Text = "Исходная подсказка восстановлена.";
    }

    void Write(byte[] bytes, string? backup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            if (File.Exists(target))
                File.Replace(temporary, target, backup);
            else
                File.Move(temporary, target);
        }
        finally { File.Delete(temporary); }
    }

    void ChooseImage(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Изображение PNG (*.png)|*.png", Title = "Выберите подсказку F1" };
        if (dialog.ShowDialog(this) != true) return;
        try { Replace(dialog.FileName); }
        catch (Exception ex) { ShowError(ex); }
    }

    void RestoreImage(object sender, RoutedEventArgs e)
    {
        try { Restore(); }
        catch (Exception ex) { ShowError(ex); }
    }

    void ShowError(Exception ex) => MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
}
