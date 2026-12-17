using System.Data;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using FastFind.App.Services;
using FastFind.App.ViewModels;
using FastFind.Core.Duplicates;
using FastFind.Core.Search;
using Microsoft.VisualBasic.FileIO;

namespace FastFind.App.Views;

public partial class QuickLookWindow : Window
{
    private readonly FileTabViewModel _tab;
    private int _position;
    private CancellationTokenSource? _load;
    private double _zoom = 1;
    private Point _drag;
    private bool _playing;
    private const int TextLimit = 256 * 1024;

    public QuickLookWindow(FileTabViewModel tab, FileRow first)
    {
        InitializeComponent();
        _tab = tab;
        _position = first.Position;
        Loaded += (_, _) => Display(first);
        Closed += (_, _) => { _load?.Cancel(); Media.Close(); };
        Media.MediaEnded += (_, _) => { Media.Stop(); _playing = false; Play.Content = "Replay"; };
        Media.MediaFailed += (_, e) => { Notice.Text = e.ErrorException.Message; Play.Visibility = Visibility.Collapsed; };
    }

    private void Step(int delta)
    {
        var results = _tab.Results;
        int next = _position + delta;
        while (next >= 0 && next < results.Count)
        {
            var row = results[next];
            if (!row.IsDeleted) { _position = next; Display(row); return; }
            next += delta;
        }
    }

    private async void Display(FileRow row)
    {
        _load?.Cancel();
        var ct = (_load = new()).Token;
        Media.Close();
        _playing = false;
        CanvasHost.Visibility = ZoomControls.Visibility = Media.Visibility = Play.Visibility =
            Text.Visibility = Table.Visibility = Visibility.Collapsed;
        Picture.Source = null;
        Table.ItemsSource = null;
        Text.Clear();
        Heading.Text = row.Name;
        Location.Text = row.FullPath;
        Location.ToolTip = row.FullPath;
        Details.Text = $"{_position + 1:N0} / {_tab.Results.Count:N0}   ·   {SizeParser.Format(row.Size)}   ·   {row.Modified:g}";
        Hint.Text = "← →  Browse    ·    F11  Full screen    ·    Space or Esc  Close";
        Notice.Text = "Loading…";
        _zoom = 1;
        try
        {
            var attributes = await Task.Run(() => File.GetAttributes(row.FullPath), ct);
            if (ct.IsCancellationRequested) return;
            if (DuplicateFinder.IsOnlineOnly(attributes) || attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                Notice.Text = "Online-only items and links are skipped.";
                return;
            }
            Notice.Text = "";
            string ext = row.Extension.ToLowerInvariant();
            if (!row.IsDirectory && ext is "mp4" or "m4v" or "wmv" or "mp3" or "wma" or "wav" or "m4a" or "avi" or "mov")
            {
                Media.Visibility = Play.Visibility = Visibility.Visible;
                Media.Source = new Uri(row.FullPath);
                Play.Content = "Play";
                Notice.Text = "Press Play to preview media";
                return;
            }
            object? preview = await Task.Run(() => Read(row, ct), ct);
            if (ct.IsCancellationRequested) return;
            switch (preview)
            {
                case string text:
                    Text.Text = text;
                    Text.ScrollToHome();
                    Text.Visibility = Visibility.Visible;
                    break;
                case DataTable table:
                    Table.ItemsSource = table.DefaultView;
                    Table.Visibility = Visibility.Visible;
                    Hint.Text = "First 500 rows    ·    ← → Browse    ·    Space or Esc Close";
                    break;
                case BitmapSource image: ShowImage(image); break;
                default:
                    var thumb = await ShellThumbnails.GetAsync(row.FullPath, 1024, _ => { }, ct);
                    if (ct.IsCancellationRequested) return;
                    if (thumb is BitmapSource bitmap) ShowImage(bitmap);
                    else Notice.Text = "No preview available";
                    break;
            }
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Notice.Text = ex.Message; }
    }

    internal static object? Read(FileRow row, CancellationToken ct)
    {
        string path = row.FullPath, ext = row.Extension.ToLowerInvariant();
        ct.ThrowIfCancellationRequested();
        if (row.IsDirectory || ext == "zip")
        {
            var data = new DataTable();
            data.Columns.Add("Name");
            data.Columns.Add("Bytes", typeof(long));
            if (row.IsDirectory)
            {
                foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos().Take(500))
                {
                    ct.ThrowIfCancellationRequested();
                    data.Rows.Add(entry.Name + (entry is DirectoryInfo ? "\\" : ""), (entry as FileInfo)?.Length);
                }
            }
            else
            {
                using var archive = ZipFile.OpenRead(path);
                foreach (var entry in archive.Entries.Take(500)) data.Rows.Add(entry.FullName, entry.Length);
            }
            return data;
        }
        if (ext is "jpg" or "jpeg" or "png" or "gif" or "bmp" or "tif" or "tiff" or "webp" or "heic" or "heif" or "avif" or "ico")
        {
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 0;
            var info = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            int width = info.PixelWidth, height = info.PixelHeight;
            stream.Position = 0;
            if (Math.Max(width, height) > 4096)
            {
                if (width > height) image.DecodePixelWidth = 4096;
                else image.DecodePixelHeight = 4096;
            }
            image.EndInit();
            image.Freeze();
            return image;
        }
        if (!PreviewPane.TextExtensions.Contains(ext) && ext != "") return null;
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var chars = new char[TextLimit + 1];
        int n = reader.ReadBlock(chars, 0, chars.Length);
        string text = new(chars, 0, Math.Min(n, TextLimit));
        if (text.Contains('\0')) return null;
        if (n > TextLimit) return text + "\n… (preview truncated)";
        try
        {
            if (ext == "json")
            {
                using var json = JsonDocument.Parse(text);
                return JsonSerializer.Serialize(json.RootElement, new JsonSerializerOptions { WriteIndented = true });
            }
            if (ext == "xml" && !text.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)) return XDocument.Parse(text).ToString();
            if (ext is "csv" or "tsv")
            {
                var data = new DataTable();
                using var csv = new TextFieldParser(new StringReader(text));
                csv.SetDelimiters(ext == "csv" ? "," : "\t");
                while (!csv.EndOfData && data.Rows.Count < 500)
                {
                    ct.ThrowIfCancellationRequested();
                    var fields = csv.ReadFields();
                    if (fields == null || fields.Length > 128) return text;
                    while (data.Columns.Count < fields.Length) data.Columns.Add($"Column {data.Columns.Count + 1}");
                    data.Rows.Add(fields);
                }
                return data;
            }
        }
        catch (Exception ex) when (ex is JsonException or System.Xml.XmlException or MalformedLineException) { }
        return text;
    }

    private void ShowImage(BitmapSource image)
    {
        Picture.Source = image;
        CanvasHost.Visibility = ZoomControls.Visibility = Visibility.Visible;
        Details.Text += $"   ·   {image.PixelWidth} × {image.PixelHeight} preview";
        Scale(1);
    }

    private void Scale(double zoom)
    {
        _zoom = Math.Clamp(zoom, .25, 8);
        if (Picture.Source is not BitmapSource image || CanvasHost.ActualWidth < 2) return;
        double fit = Math.Min(1, Math.Min(CanvasHost.ActualWidth / image.PixelWidth, CanvasHost.ActualHeight / image.PixelHeight));
        Picture.Width = image.PixelWidth * fit * _zoom;
        Picture.Height = image.PixelHeight * fit * _zoom;
        Hint.Text = $"{_zoom:P0} of fit   ·   Wheel to zoom   ·   Drag to pan   ·   Space to close";
    }

    private void PanStart(object sender, MouseButtonEventArgs e)
    {
        _drag = e.GetPosition(CanvasHost);
        Picture.CaptureMouse();
    }
    private void Pan(object sender, MouseEventArgs e)
    {
        if (!Picture.IsMouseCaptured) return;
        var point = e.GetPosition(CanvasHost);
        CanvasHost.ScrollToHorizontalOffset(CanvasHost.HorizontalOffset + _drag.X - point.X);
        CanvasHost.ScrollToVerticalOffset(CanvasHost.VerticalOffset + _drag.Y - point.Y);
        _drag = point;
    }
    private void PanEnd(object sender, MouseButtonEventArgs e) => Picture.ReleaseMouseCapture();
    private void Wheel(object sender, MouseWheelEventArgs e) { Scale(_zoom * (e.Delta > 0 ? 1.2 : 1 / 1.2)); e.Handled = true; }
    private void Resized(object sender, SizeChangedEventArgs e) => Scale(_zoom);
    private void Fit(object sender, RoutedEventArgs e) => Scale(1);
    private void ZoomIn(object sender, RoutedEventArgs e) => Scale(_zoom * 1.2);
    private void ZoomOut(object sender, RoutedEventArgs e) => Scale(_zoom / 1.2);
    private void Previous(object sender, RoutedEventArgs e) => Step(-1);
    private void Next(object sender, RoutedEventArgs e) => Step(1);
    private void CopyImage(object sender, RoutedEventArgs e)
    {
        try { if (Picture.Source is BitmapSource image) Clipboard.SetImage(image); }
        catch (Exception ex) { Hint.Text = ex.Message; }
    }
    private void TogglePlayback(object sender, RoutedEventArgs e)
    {
        Notice.Text = "";
        if (_playing) Media.Pause(); else Media.Play();
        _playing = !_playing;
        Play.Content = _playing ? "Pause" : "Play";
    }
    private void FullScreen(object sender, RoutedEventArgs e)
    {
        bool enter = WindowStyle != WindowStyle.None;
        WindowStyle = enter ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        WindowState = enter ? WindowState.Maximized : WindowState.Normal;
    }
    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space: case Key.Escape: Close(); break;
            case Key.Left: Step(-1); break;
            case Key.Right: Step(1); break;
            case Key.F11: FullScreen(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }
}
