using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TarkovAtlas.Models;

namespace TarkovAtlas;

/// <summary>Small chooser shown when a task spans several raid maps.</summary>
public sealed class MapPickWindow : Window
{
    private MapDefinition? _result;

    public MapPickWindow(string questName, IReadOnlyList<MapDefinition> maps)
    {
        Title = "选择地图";
        Width = 460;
        Height = Math.Min(600, 176 + maps.Count * 66);
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush(Palette.AppBg);
        Foreground = Palette.Brush(Palette.TextPrimary);
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        SystemDecorations = SystemDecorations.BorderOnly;

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(24, 20, 24, 16),
        };

        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock
        {
            Text = "这个任务涉及多张地图",
            FontSize = 19,
            FontWeight = FontWeight.SemiBold,
        });
        header.Children.Add(new TextBlock
        {
            Text = questName,
            FontSize = 12.5,
            LineHeight = 19,
            Foreground = Palette.Brush(Palette.TextSecondary),
            TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(header);

        var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 14, 0, 14) };
        foreach (var map in maps)
        {
            var button = new Button
            {
                Classes = { "option" },
                Content = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = map.DisplayName, FontSize = 14.5, FontWeight = FontWeight.SemiBold },
                        new TextBlock
                        {
                            Text = $"{map.NameEn}  ·  {map.Subtitle}",
                            FontSize = 11.5,
                            Foreground = Palette.Brush(Palette.TextMuted),
                        },
                    },
                },
            };
            button.Click += (_, _) =>
            {
                _result = map;
                Close(map);
            };
            list.Children.Add(button);
        }

        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var cancel = new Button
        {
            Content = "取消",
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(18, 7),
        };
        cancel.Click += (_, _) => Close(null);
        Grid.SetRow(cancel, 2);
        root.Children.Add(cancel);

        Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(null);
        };
    }
}
