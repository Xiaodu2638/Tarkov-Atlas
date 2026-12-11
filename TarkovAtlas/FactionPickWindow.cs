using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TarkovAtlas.Models;

namespace TarkovAtlas;

/// <summary>
/// One-time "which PMC do you play?" chooser.
///
/// BEAR and USEC receive different task chains for the same story beats
/// (枪匠 - AKM vs 枪匠 - M4A1, 纺织业, 人靠衣装, 猎人之路 - 管理者 …), so the task
/// list cannot be filtered correctly until the side is known. It is asked once
/// per raid mode, because each mode is a separate character.
///
/// Built in code like <see cref="MapPickWindow"/>: no XAML, so it stays out of
/// the XAML compilation path that the repo has been bitten by before.
/// </summary>
public sealed class FactionPickWindow : Window
{
    public FactionPickWindow(string modeLabel)
    {
        Title = "选择阵营";
        Width = 470;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush(Palette.InputBg);
        Foreground = Palette.Brush(Palette.TextPrimary);
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        SystemDecorations = SystemDecorations.BorderOnly;

        var root = new StackPanel { Margin = new Thickness(20, 16), Spacing = 12 };

        root.Children.Add(new TextBlock
        {
            Text = $"你的 {modeLabel} 角色是哪个阵营？",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(new TextBlock
        {
            Text = "BEAR 和 USEC 会拿到不同的任务链（枪匠 - AKM / 枪匠 - M4A1、纺织业、"
                 + "人靠衣装……同名不同线）。选了对面的阵营，列表里就会少一半你实际要做的任务。\n"
                 + "每个模式（PVP / PVP S / PVE）的角色各自独立；之后可以在任务抽屉里随时切换。",
            FontSize = 10.5,
            Foreground = Palette.Brush(Palette.TextSecondary),
            TextWrapping = TextWrapping.Wrap,
        });

        foreach (var (value, title, detail) in new[]
                 {
                     (QuestFactions.Bear, "BEAR",
                      "俄方雇佣兵 · 任务线偏 Prapor / Skier 与机械师的 AK 系列"),
                     (QuestFactions.Usec, "USEC",
                      "西方雇佣兵 · 任务线偏 Peacekeeper 与机械师的 M4 / MPX 系列"),
                 })
        {
            var option = value;
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 10),
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold },
                        new TextBlock
                        {
                            Text = detail,
                            FontSize = 9.5,
                            Foreground = Palette.Brush(Palette.TextDim),
                            TextWrapping = TextWrapping.Wrap,
                        },
                    },
                },
            };
            button.Click += (_, _) => Close(option);
            root.Children.Add(button);
        }

        root.Children.Add(new TextBlock
        {
            Text = "直接关掉窗口会先按 BEAR 处理，随时可以在任务抽屉里改。",
            FontSize = 9.5,
            Foreground = Palette.Brush(Palette.TextMuted),
            TextWrapping = TextWrapping.Wrap,
        });

        Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(null);
        };
    }
}
