using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace TarkovAtlas;

/// <summary>
/// In-app picture viewer for task location guides. The image is shown scaled to
/// fit the window (no zoom / pan — a guide picture is read, not navigated).
/// Left/right arrows or the arrow keys page through multiple images.
/// </summary>
public sealed class ImageViewerWindow : Window
{
    private readonly Image _image;
    private readonly TextBlock _status;
    private readonly List<string> _urls;
    private readonly string _caption;
    private readonly Button _prev;
    private readonly Button _next;
    private readonly TextBlock _pager;
    /// <summary>Header line under the caption; shows the page currently on
    /// screen instead of a path frozen at page 0.</summary>
    private TextBlock? _subtitle;

    private Bitmap? _bitmap;
    private int _index;

    public ImageViewerWindow(string caption, string url)
        : this(caption, new[] { url })
    {
    }

    public ImageViewerWindow(string caption, IReadOnlyList<string> urls)
    {
        _caption = caption;
        _urls = urls.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (_urls.Count == 0) _urls.Add("");

        Title = caption;
        Width = 980;
        Height = 720;
        MinWidth = 480;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush(Palette.AppBg);

        _image = new Image
        {
            // Uniform: always show the whole guide, scaled down to fit.
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _status = new TextBlock
        {
            Text = "正在加载…",
            FontSize = 12,
            Foreground = Palette.Brush(Palette.TextSecondary),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        _prev = new Button
        {
            Content = "‹", Width = 36, Height = 32, Padding = new Thickness(0), FontSize = 16,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = false,
        };
        _next = new Button
        {
            Content = "›", Width = 36, Height = 32, Padding = new Thickness(0), FontSize = 16,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = false,
        };
        _pager = new TextBlock
        {
            FontSize = 12,
            Foreground = Palette.Brush(Palette.TextSecondary),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
        };
        _prev.Click += (_, _) => ShowIndex(_index - 1);
        _next.Click += (_, _) => ShowIndex(_index + 1);

        Content = BuildLayout();
        Opened += async (_, _) => await LoadAsync();
        // Every page decodes a fresh 1920x1080 bitmap; a gallery can be 40+
        // pages, so the old one must be released or paging through a task leaks
        // hundreds of MB of native surface.
        Closed += (_, _) => ReleaseBitmap();
        KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Escape: Close(); break;
                case Key.Left: ShowIndex(_index - 1); break;
                case Key.Right: ShowIndex(_index + 1); break;
            }
        };
    }

    private void ReleaseBitmap()
    {
        _image.Source = null;
        try { _bitmap?.Dispose(); } catch { }
        _bitmap = null;
    }

    private Control BuildLayout()
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };

        var subtitle = new TextBlock
        {
            Text = _urls.Count > 0 ? Path.GetFileName(_urls[0]) : "",
            FontSize = 12,
            Foreground = Palette.Brush(Palette.TextMuted),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _subtitle = subtitle;

        var header = new Border
        {
            Background = Palette.Brush(Palette.HeaderBg),
            BorderBrush = Palette.Brush(Palette.DividerBg),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 14),
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock
                    {
                        Text = _caption,
                        FontSize = 16,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Palette.Brush(Palette.TextPrimary),
                    },
                    subtitle,
                },
            },
        };
        root.Children.Add(header);

        var stage = new Border
        {
            Background = Palette.Brush(Palette.SurfaceDeepBg),
            BorderBrush = Palette.Brush(Palette.BorderDim),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Padding = new Thickness(14),
            Margin = new Thickness(16, 14, 16, 4),
            Child = _image,
        };
        Grid.SetRow(stage, 1);
        root.Children.Add(stage);

        var reload = new Button { Content = "重新加载", Padding = new Thickness(14, 7) };
        reload.Click += async (_, _) => await LoadAsync();
        var browser = new Button { Content = "在浏览器打开", Padding = new Thickness(14, 7) };
        browser.Click += (_, _) => OpenInBrowser();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(20, 10, 0, 10),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { reload, browser, _prev, _pager, _next },
        };

        var footerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 10,
        };
        footerGrid.Children.Add(buttons);
        Grid.SetColumn(_status, 1);
        footerGrid.Children.Add(_status);

        var close = new Button { Content = "关闭", Padding = new Thickness(16, 7), Margin = new Thickness(0, 0, 20, 0) };
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 2);
        footerGrid.Children.Add(close);

        var footer = new Border
        {
            Background = Palette.Brush(Palette.HeaderBg),
            BorderBrush = Palette.Brush(Palette.DividerBg),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = footerGrid,
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        return root;
    }

    private async Task LoadAsync()
    {
        // Drop the previous page first: the new decode below replaces it, and a
        // bitmap still referenced by the Image control is never collected.
        ReleaseBitmap();

        if (_urls.Count == 0 || string.IsNullOrWhiteSpace(_urls[_index]))
        {
            ShowError("没有可显示的图片");
            return;
        }

        var source = _urls[_index];
        if (!File.Exists(source))
        {
            ShowError("文件不存在：" + Path.GetFileName(source));
            return;
        }

        try
        {
            _status.Text = "正在加载…";
            _status.Foreground = Palette.Brush(Palette.TextSecondary);
            _prev.IsEnabled = _index > 0;
            _next.IsEnabled = _index < _urls.Count - 1;
            _pager.Text = _urls.Count > 1 ? $"{_index + 1} / {_urls.Count}" : "";
            if (_subtitle is not null) _subtitle.Text = Path.GetFileName(source);

            await using var stream = File.OpenRead(source);
            var decoded = new Bitmap(stream);
            _bitmap = decoded;
            _image.Source = decoded;
            _status.Text = $"{decoded.PixelSize.Width} × {decoded.PixelSize.Height}";
        }
        catch (Exception ex)
        {
            ReleaseBitmap();
            ShowError("加载失败：" + ex.Message);
        }
    }

    private void ShowIndex(int index)
    {
        if (index < 0 || index >= _urls.Count || index == _index) return;
        _index = index;
        _ = LoadAsync();
    }

    private void ShowError(string message)
    {
        _status.Text = message;
        _status.Foreground = Palette.Brush(Palette.DangerText);
    }

    private void OpenInBrowser()
    {
        var source = _urls[_index];
        try
        {
            // Local guide file: hand it to the system image viewer.
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo { FileName = source, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError("无法打开：" + ex.Message);
        }
    }
}
