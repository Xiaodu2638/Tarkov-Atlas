using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TarkovAtlas.Models;
using TarkovAtlas.Services;

namespace TarkovAtlas.Controls;

/// <summary>One visible card on the trader task board. State is the quest's three-way progress.</summary>
public sealed record BoardTaskCard(
    string Id,
    string Title,
    string Subtitle,
    string Tier,
    QuestState State,
    IReadOnlyList<string>? Objectives = null,
    string LevelText = "");

/// <summary>Header of the trader currently shown on the board.</summary>
public sealed record BoardTraderHeader(string Key, string Name, string AvatarSlug, int Count);

/// <summary>
/// Per-trader dependency board: a centred trader portrait with a blue trunk
/// branching into five loyalty columns (LL1–LL4 + core). Cards carry the
/// objective text and a "mark complete" action, mirroring the in-game trader
/// task screen. Drawing is isolated from MapCanvas; layout is computed only
/// when inputs change and rendered for the current pan/zoom.
/// </summary>
public sealed class QuestBoardCanvas : Control
{
    // Model-space dimensions: one model pixel is one DIP at 100%. The view
    // starts at a readable fit so text never shrinks to an unreadable size
    // just because a trader has many tasks further down.
    public const double CardWidth = 252;
    public const double CardGap = 14;
    public const double ColumnGap = 26;
    public const double ColumnInset = 16;
    public const double AvatarSize = 76;
    public const double TopBand = 220;
    public const double ColumnHeaderHeight = 40;
    public const double VerticalPadding = 28;
    public const double MinReadableZoom = 0.65;
    public const double MaxZoom = 1.6;
    private const double FooterHeight = 36;

    private static readonly Color CanvasColor = Color.Parse("#0B0D0F");
    private static readonly Color HeaderColor = Color.Parse("#F0EEE8");
    private static readonly Color MutedColor = Color.Parse("#8B9298");
    private static readonly Color SubtitleColor = Color.Parse("#9BA2A9");
    private static readonly Color ObjectiveColor = Color.Parse("#D6D4CE");
    private static readonly Color IdleFill = Color.Parse("#1C1F22");
    private static readonly Color IdleBorder = Color.Parse("#3B4046");
    private static readonly Color ActiveFill = Color.Parse("#173247");
    private static readonly Color ActiveBorder = Color.Parse("#5BAAE0");
    private static readonly Color ActiveText = Color.Parse("#D9F0FF");
    private static readonly Color DoneFill = Color.Parse("#19342A");
    private static readonly Color DoneBorder = Color.Parse("#5BA57B");
    private static readonly Color DoneText = Color.Parse("#C8E9D3");
    private static readonly Color AccentColor = Color.Parse("#E0B04E");
    private static readonly Color BranchColor = Color.Parse("#2D7BD3");
    private static readonly Color LevelChipColor = Color.Parse("#343A41");
    private static readonly Color ActionColor = Color.Parse("#E3B051");
    private static readonly Color DoneActionColor = Color.Parse("#8FD3A6");

    private readonly Dictionary<(string Text, int Size, uint Color, bool Bold), FormattedText> _textCache = new();
    private readonly Dictionary<string, Rect> _cardRects = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CardModel> _cardModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ColumnView> _columns = new();
    private readonly Dictionary<string, Bitmap?> _avatars = new(StringComparer.OrdinalIgnoreCase);
    private readonly ValueEqualityList<BoardTaskCard> _cards = new();
    private readonly ValueEqualityList<BoardEdge> _edges = new();
    private BoardTraderHeader? _trader;
    private string? _selectedId;
    private double _zoom = 1;
    private double _panX;
    private double _panY;
    private double _contentWidth = CardWidth;
    private double _contentHeight = 220;
    private bool _dragging;
    private Point _dragStart;
    private double _dragPanX;
    private double _dragPanY;
    private string? _pressedCardId;

    public event Action<string>? TaskSelected;
    /// <summary>Zoom changed through a wheel, button, fit or reset (not panning).</summary>
    public event Action? ZoomChanged;
    /// <summary>"Mark complete" in a card footer was clicked; the view owns the actual transition.</summary>
    public event Action<string>? CompleteRequested;

    /// <summary>The canvas fits itself to the viewport until the user zooms or pans.</summary>
    public bool AutoFit { get; private set; } = true;
    public int ZoomPercent => (int)Math.Round(_zoom * 100);

    /// <summary>Exposed for hosts and tests: model-space rectangle of a card, if visible.</summary>
    public bool TryGetCardRect(string id, out Rect rect) => _cardRects.TryGetValue(id, out rect);
    /// <summary>Model-space rectangle of the "mark complete" footer band inside a card.</summary>
    public bool TryGetCompleteRect(string id, out Rect band)
    {
        if (_cardRects.TryGetValue(id, out var rect) && rect.Height > FooterHeight + 8)
        {
            band = new Rect(rect.X + 10, rect.Bottom - FooterHeight - 6, rect.Width - 20, FooterHeight);
            return true;
        }
        band = default;
        return false;
    }
    public double ViewZoom => _zoom;
    public double ViewPanX => _panX;
    public double ViewPanY => _panY;

    private sealed class ColumnView
    {
        public string Tier = "";
        public string Title = "";
        public double X;
        public List<BoardTaskCard> Cards = new();
    }

    private sealed class ValueEqualityList<T> : List<T>
    {
        public bool Replace(IEnumerable<T> source)
        {
            var next = source.ToList();
            if (Count == next.Count && this.SequenceEqual(next)) return false;
            Clear();
            AddRange(next);
            return true;
        }
    }

    /// <summary>Cached measuring/drawing decisions for one card at its current width.</summary>
    private sealed class CardModel
    {
        public List<string> TitleLines = new();
        public string LevelChip = "";
        public double ChipWidth;
        public List<(string Text, bool First)> ObjectiveLines = new();
        public string MoreText = "";
        public double Height;
    }

    public QuestBoardCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    public void SetTrader(BoardTraderHeader? trader)
    {
        if (_trader == trader) return;
        _trader = trader;
        InvalidateVisual();
    }

    public void SetTasks(IEnumerable<BoardTaskCard> cards, IEnumerable<BoardEdge> edges, string? selectedId)
    {
        var changed = _cards.Replace(cards);
        if (_edges.Replace(edges)) changed = true;
        if (_selectedId != selectedId) { _selectedId = selectedId; changed = true; }
        if (!changed) return;
        Layout();
        if (AutoFit && Bounds.Width > 1 && Bounds.Height > 1)
            FitToView(Bounds.Size);
        else
            ZoomChanged?.Invoke();
        InvalidateVisual();
    }

    public void SetSelection(string? selectedId)
    {
        if (_selectedId == selectedId) return;
        _selectedId = selectedId;
        InvalidateVisual();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        if (AutoFit && finalSize.Width > 1 && finalSize.Height > 1) FitToView(finalSize);
        return arranged;
    }

    public void FitToView() => FitToView(Bounds.Size);

    private void FitToView(Size viewport)
    {
        if (viewport.Width <= 1 || viewport.Height <= 1) return;
        AutoFit = true;
        var availableW = Math.Max(1, viewport.Width - 24);
        var availableH = Math.Max(1, viewport.Height - 16);
        // Fit columns to the available width (never above 100%): all five
        // loyalty columns are visible at once and text stays readable. Height is
        // never used to shrink the whole board - a trader with many tasks scrolls
        // or pans vertically instead of turning its cards into a postage stamp.
        _zoom = Math.Clamp(availableW / Math.Max(1, _contentWidth), MinReadableZoom, 1.0);
        _panX = Math.Max(12, (viewport.Width - _contentWidth * _zoom) / 2);
        _panY = _contentHeight * _zoom < viewport.Height - 8
            ? Math.Max(4, (viewport.Height - _contentHeight * _zoom) / 2)
            : 4;
        ZoomChanged?.Invoke();
    }

    public void ResetView()
    {
        FitToView(Bounds.Size);
        InvalidateVisual();
    }

    public void ZoomIn() => ZoomBy(1.12);
    public void ZoomOut() => ZoomBy(1 / 1.12);

    private void ZoomBy(double factor)
    {
        if (Bounds.Width <= 1) return;
        var next = Math.Clamp(_zoom * factor, MinReadableZoom, MaxZoom);
        if (Math.Abs(next - _zoom) < 0.0001) return;
        // Anchor zoom at the viewport centre so the board does not jump.
        var cx = Bounds.Width / 2;
        var cy = Bounds.Height / 2;
        var modelX = (cx - _panX) / _zoom;
        var modelY = (cy - _panY) / _zoom;
        _zoom = next;
        _panX = cx - modelX * _zoom;
        _panY = cy - modelY * _zoom;
        AutoFit = false;
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    public static string TierActionLabel(string? tier) => (tier ?? "").Trim().ToLowerInvariant() switch
    {
        "ll1" => "商人好感 LL1",
        "ll2" => "商人好感 LL2",
        "ll3" => "商人好感 LL3",
        "ll4" => "商人好感 LL4",
        "core" => "核心任务",
        _ => "其他任务",
    };

    /// <summary>Short label used in the detail panel and search matching.</summary>
    public static string TrackerTierLabel(string? tier) => (tier ?? "").Trim().ToLowerInvariant() switch
    {
        "ll1" => "好感 I",
        "ll2" => "好感 II",
        "ll3" => "好感 III",
        "ll4" => "好感 IV",
        "core" => "核心任务",
        _ => "其他任务",
    };

    private void Layout()
    {
        _columns.Clear();
        _cardRects.Clear();
        _cardModels.Clear();
        var order = new[] { "ll1", "ll2", "ll3", "ll4", "core" };
        var hasOther = _cards.Any(c => !order.Contains(c.Tier, StringComparer.OrdinalIgnoreCase));
        var tiers = hasOther ? order.Append("unknown") : order;
        var x = 0.0;
        foreach (var tier in tiers)
        {
            var col = new ColumnView
            {
                Tier = tier,
                Title = TierActionLabel(tier),
                X = x + ColumnInset,
                Cards = _cards.Where(c => string.Equals(c.Tier, tier, StringComparison.OrdinalIgnoreCase)).ToList(),
            };
            _columns.Add(col);
            x += CardWidth + ColumnGap;
        }
        _contentWidth = Math.Max(CardWidth, _columns.Count * (CardWidth + ColumnGap) - ColumnGap + ColumnInset * 2);
        var maxBottom = TopBand + ColumnHeaderHeight + 60;
        foreach (var col in _columns)
        {
            var y = TopBand + ColumnHeaderHeight + 14;
            foreach (var card in col.Cards)
            {
                var model = BuildModel(card);
                _cardModels[card.Id] = model;
                _cardRects[card.Id] = new Rect(col.X, y, CardWidth, model.Height);
                y += model.Height + CardGap;
            }
            maxBottom = Math.Max(maxBottom, y);
        }
        _contentHeight = maxBottom + VerticalPadding;
    }

    private CardModel BuildModel(BoardTaskCard card)
    {
        const double padX = 14;
        var innerW = CardWidth - padX * 2;
        var model = new CardModel { LevelChip = card.LevelText ?? "" };
        model.ChipWidth = model.LevelChip.Length > 0 ? Math.Max(36, Measure(model.LevelChip, 11, true) + 16) : 0;
        var titleW = innerW - (model.ChipWidth > 0 ? model.ChipWidth + 8 : 0) - 2;
        model.TitleLines = WrapLines(string.IsNullOrWhiteSpace(card.Title) ? card.Id : card.Title, 17, titleW, 2);
        const double y0 = 12;
        var y = y0 + model.TitleLines.Count * 23 + 3;
        // subtitle (map names) on its own quiet line
        y += 18;
        if (!string.IsNullOrWhiteSpace(card.Subtitle) && card.Subtitle!.Length > 0) { /* drawn on that line */ }
        var objectives = card.Objectives;
        if (objectives is { Count: > 0 })
        {
            var shown = Math.Min(objectives.Count, 3);
            for (var i = 0; i < shown; i++)
            {
                var lines = WrapLines("• " + objectives[i], 13, innerW, 5);
                foreach (var line in lines)
                {
                    model.ObjectiveLines.Add((line, line == lines[0]));
                    y += 18.5;
                }
                if (i < shown - 1) y += 3;
            }
            if (objectives.Count > shown)
            {
                model.MoreText = $"+ {objectives.Count - shown} 项目标，点击卡片查看详情";
                y += 21;
            }
        }
        else
        {
            model.MoreText = "点击卡片查看目标与详情";
            y += 21;
        }
        y += 10;
        model.Height = Math.Max(150, y + FooterHeight + 10);
        return model;
    }

    /// <summary>Split text into lines by measured width, ending with an ellipsis when truncated.</summary>
    public static List<string> WrapLines(string? text, double size, double maxWidth, int maxLines)
    {
        var clean = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        var lines = new List<string>();
        if (clean.Length == 0) { lines.Add(""); return lines; }
        maxWidth = Math.Max(size * 2, maxWidth);
        var current = "";
        var width = 0.0;
        var index = 0;
        var truncated = false;
        foreach (var ch in clean)
        {
            var advance = Estimate(ch, size);
            if (width > 0 && width + advance > maxWidth)
            {
                lines.Add(current);
                current = "";
                width = 0;
                if (lines.Count == maxLines) { truncated = true; break; }
            }
            current += ch;
            width += advance;
            index++;
        }
        if (!truncated && current.Length > 0)
        {
            if (lines.Count < maxLines) lines.Add(current);
            else truncated = true;
        }
        if (truncated)
        {
            if (lines.Count == 0) lines.Add("");
            var last = lines[^1];
            while (last.Length > 1 && Estimate(last, size) + size > maxWidth) last = last[..^1];
            lines[^1] = last + "…";
        }
        return lines;
    }

    private static double Estimate(char ch, double size) =>
        ch > 0xFF ? size : (char.IsUpper(ch) || char.IsDigit(ch) ? size * 0.64 : ch == ' ' ? size * 0.32 : size * 0.53);

    private static double Estimate(string text, double size) => text.Sum(ch => Estimate(ch, size));

    /// <summary>Approximate advance width of a single line (for chip sizing).</summary>
    private static double Measure(string text, double size, bool bold = false) =>
        text.Sum(ch => Estimate(ch, size)) * (bold ? 1.04 : 1.0);

    private FormattedText Text(string text, double size, Color color, bool bold = false)
    {
        var key = (text ?? "", (int)Math.Round(size * 4), color.ToUInt32(), bold);
        if (_textCache.TryGetValue(key, out var existing)) return existing;
        if (_textCache.Count > 3000) _textCache.Clear();
        var typeface = new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal);
        var created = new FormattedText(text ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            typeface, key.Item2 / 4.0, Palette.Brush(color));
        _textCache[key] = created;
        return created;
    }

    private Bitmap? AvatarFor(string? slug)
    {
        var clean = (slug ?? "").Trim();
        if (clean.Length == 0 || clean.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return null;
        if (_avatars.TryGetValue(clean, out var existing)) return existing;
        Bitmap? bmp = null;
        try
        {
            var path = System.IO.Path.Combine(AppPaths.AssetsDir, "traders", clean + ".png");
            if (System.IO.File.Exists(path)) bmp = new Bitmap(path);
        }
        catch { }
        _avatars[clean] = bmp;
        return bmp;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var size = Bounds.Size;
        if (size.Width <= 1 || size.Height <= 1) return;
        context.FillRectangle(Palette.Brush(CanvasColor), new Rect(size));
        DrawBackdrop(context, size);
        using (context.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_panX, _panY)))
        {
            if (_trader is not null) DrawTraderHeader(context);
            if (_columns.Count > 0) DrawBranch(context);
            DrawColumns(context);
            // Prerequisite links only between visible cards; drawn before cards so
            // the arrowhead disappears under the card edge instead of over text.
            DrawEdges(context);
            var clipTop = TopBand + ColumnHeaderHeight;
            foreach (var col in _columns)
            {
                using (context.PushClip(new Rect(col.X - 2, clipTop, CardWidth + 4, Math.Max(0, _contentHeight - clipTop))))
                {
                    foreach (var card in col.Cards)
                    {
                        if (!_cardRects.TryGetValue(card.Id, out var rect)) continue;
                        DrawCard(context, card, rect, string.Equals(card.Id, _selectedId, StringComparison.OrdinalIgnoreCase));
                    }
                }
            }
        }
    }

    private void DrawBackdrop(DrawingContext context, Size viewport)
    {
        // Subtle square grid echoing the in-game task screen, anchored to model
        // space so it moves with the cards while panning.
        var step = 34 * _zoom;
        if (step < 18) return;
        var pen = new Pen(Palette.Brush(Color.Parse("#15191D")), 1);
        var startX = _panX % step;
        if (startX < 0) startX += step;
        for (var gx = startX; gx < viewport.Width; gx += step)
            context.DrawLine(pen, new Point(gx, 0), new Point(gx, viewport.Height));
        var startY = _panY % step;
        if (startY < 0) startY += step;
        for (var gy = startY; gy < viewport.Height; gy += step)
            context.DrawLine(pen, new Point(0, gy), new Point(viewport.Width, gy));
    }

    private double VisibleCentreX()
    {
        var left = (0 - _panX) / _zoom;
        var right = (Bounds.Width - _panX) / _zoom;
        var centre = _contentWidth / 2;
        if (right - left < _contentWidth)
            centre = Math.Clamp(centre, left + AvatarSize / 2 + 16, Math.Max(left + AvatarSize / 2 + 16, right - AvatarSize / 2 - 16));
        return centre;
    }

    private void DrawTraderHeader(DrawingContext context)
    {
        var trader = _trader!;
        var centreX = VisibleCentreX();
        var avatarRect = new Rect(centreX - AvatarSize / 2, 16, AvatarSize, AvatarSize);
        var avatar = AvatarFor(trader.AvatarSlug);
        if (avatar is not null)
        {
            using (context.PushClip(new RoundedRect(avatarRect, 10)))
                context.DrawImage(avatar, new Rect(0, 0, avatar.PixelSize.Width, avatar.PixelSize.Height), avatarRect);
        }
        else
        {
            context.DrawRectangle(Palette.Brush(Color.Parse("#26323D")), null, new RoundedRect(avatarRect, 10));
            var initial = Text(string.IsNullOrEmpty(trader.Name) ? "?" : trader.Name[..1], 34, HeaderColor, true);
            context.DrawText(initial, new Point(avatarRect.X + (avatarRect.Width - initial.Width) / 2, avatarRect.Y + (avatarRect.Height - initial.Height) / 2));
        }
        context.DrawRectangle(null, new Pen(Palette.Brush(Color.Parse("#3E8EE6")), 2), new RoundedRect(new Rect(avatarRect.X - 3, avatarRect.Y - 3, avatarRect.Width + 6, avatarRect.Height + 6), 13));
        var name = Text(trader.Name, 16, HeaderColor, true);
        var count = Text($"{trader.Count} 项任务", 11.5, MutedColor);
        context.DrawText(name, new Point(centreX - name.Width / 2, avatarRect.Bottom + 6));
        context.DrawText(count, new Point(centreX - count.Width / 2, avatarRect.Bottom + 29));
    }

    private void DrawBranch(DrawingContext context)
    {
        if (_columns.Count == 0) return;
        var centreX = VisibleCentreX();
        var busY = TopBand - 36;
        var trunkTop = 16 + AvatarSize + 6 + 22 + 20;
        var pen = new Pen(Palette.Brush(BranchColor), 2.2);
        context.DrawLine(pen, new Point(centreX, trunkTop), new Point(centreX, busY));
        var first = _columns[0].X + CardWidth / 2;
        var last = _columns[^1].X + CardWidth / 2;
        context.DrawLine(pen, new Point(first, busY), new Point(last, busY));
        foreach (var col in _columns)
        {
            var cx = col.X + CardWidth / 2;
            context.DrawLine(pen, new Point(cx, busY), new Point(cx, TopBand - 2));
            context.DrawEllipse(Palette.Brush(Color.Parse("#7DBBFF")), null, new Point(cx, busY), 3.2, 3.2);
        }
    }

    private void DrawColumns(DrawingContext context)
    {
        foreach (var col in _columns)
        {
            var chipRect = new Rect(col.X, TopBand, CardWidth, ColumnHeaderHeight - 10);
            context.DrawRectangle(Palette.Brush(Color.Parse("#121A22")), new Pen(Palette.Brush(Color.Parse("#1E3A56")), 1), new RoundedRect(chipRect, 6));
            // Header text is centred by measured width so a full-width column reads
            // as the tier label alone, like the in-game screen.
            var label = Text(col.Title, 13, Color.Parse("#B7CBDD"), true);
            context.DrawText(label, new Point(chipRect.X + (chipRect.Width - label.Width) / 2, chipRect.Y + (chipRect.Height - label.Height) / 2));
            if (col.Cards.Count == 0)
            {
                var empty = Text("此等级暂无匹配任务", 12.5, MutedColor);
                var box = new Rect(col.X + 12, TopBand + ColumnHeaderHeight + 34, CardWidth - 24, 54);
                context.DrawRectangle(Palette.Brush(Color.FromArgb(0xAA, 0x14, 0x16, 0x18)), null, new RoundedRect(box, 8));
                context.DrawText(empty, new Point(box.X + (box.Width - empty.Width) / 2, box.Y + (box.Height - empty.Height) / 2));
            }
            else
            {
                var count = Text($"{col.Cards.Count}", 11, MutedColor);
                context.DrawText(count, new Point(col.X + CardWidth - count.Width - 4, TopBand - 15));
            }
        }
    }

    private void DrawEdges(DrawingContext context)
    {
        var normalPen = new Pen(Palette.Brush(Color.FromArgb(0xB0, 0x5C, 0x6D, 0x7B)), 1.4);
        var hotPen = new Pen(Palette.Brush(AccentColor), 2.1);
        foreach (var edge in _edges)
        {
            if (!_cardRects.TryGetValue(edge.From, out var from) || !_cardRects.TryGetValue(edge.To, out var to)) continue;
            var selected = string.Equals(edge.From, _selectedId, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(edge.To, _selectedId, StringComparison.OrdinalIgnoreCase);
            var pen = selected ? hotPen : normalPen;
            var arrowBrush = selected ? Palette.Brush(AccentColor) : Palette.Brush(Color.Parse("#6B7D8B"));
            // Same-column prerequisites (the common case in the in-game screen)
            // chain vertically through the card centres; cross-column ones curve
            // through the gutter with an arrowhead at the dependent card.
            if (Math.Abs(from.X - to.X) < 0.5 && Math.Abs(from.Width - to.Width) < 0.5)
            {
                var down = to.Y > from.Y;
                var x = from.X + from.Width / 2;
                var startY = down ? from.Bottom : from.Top;
                var endY = down ? to.Top : to.Bottom;
                if ((down && endY <= startY) || (!down && endY >= startY)) continue;
                context.DrawLine(pen, new Point(x, startY), new Point(x, endY));
                var dir = down ? 1 : -1;
                var arrow = new StreamGeometry();
                using (var g = arrow.Open())
                {
                    g.BeginFigure(new Point(x, endY), true);
                    g.LineTo(new Point(x - 5, endY - dir * 8));
                    g.LineTo(new Point(x + 5, endY - dir * 8));
                    g.EndFigure(true);
                }
                context.DrawGeometry(arrowBrush, null, arrow);
                continue;
            }
            var forward = to.X > from.X;
            var start = new Point(forward ? from.Right : from.Left, from.Center.Y);
            var end = new Point(forward ? to.Left : to.Right, to.Center.Y);
            var bend = Math.Max(24, Math.Abs(end.X - start.X) * 0.45) * (forward ? 1 : -1);
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(start, false);
                g.CubicBezierTo(new Point(start.X + bend, start.Y), new Point(end.X - bend, end.Y), end);
                g.EndFigure(false);
            }
            context.DrawGeometry(null, pen, geo);
            var tip = new StreamGeometry();
            using (var tg = tip.Open())
            {
                tg.BeginFigure(end, true);
                tg.LineTo(new Point(end.X - (forward ? 8 : -8), end.Y - 4.5));
                tg.LineTo(new Point(end.X - (forward ? 8 : -8), end.Y + 4.5));
                tg.EndFigure(true);
            }
            context.DrawGeometry(arrowBrush, null, tip);
        }
    }

    private void DrawCard(DrawingContext context, BoardTaskCard card, Rect rect, bool selected)
    {
        var fill = card.State == QuestState.Completed ? DoneFill : card.State == QuestState.InProgress ? ActiveFill : IdleFill;
        var border = card.State == QuestState.Completed ? DoneBorder : card.State == QuestState.InProgress ? ActiveBorder : IdleBorder;
        var titleColor = card.State == QuestState.Completed ? DoneText : card.State == QuestState.InProgress ? ActiveText : HeaderColor;
        using (context.PushClip(rect))
        {
            context.DrawRectangle(Palette.Brush(fill), null, new RoundedRect(rect, 9));
            // A 4px state rail on the left keeps status readable without relying on
            // fill alone; selected cards get an amber outline over it.
            context.DrawRectangle(Palette.Brush(card.State == QuestState.Completed ? Color.Parse("#7CC594") :
                card.State == QuestState.InProgress ? Color.Parse("#69B7EC") : Color.Parse("#4F565D")), null,
                new RoundedRect(new Rect(rect.X, rect.Y + 10, 4, rect.Height - 20), 2));
            var stroke = selected ? new Pen(Palette.Brush(AccentColor), 2.2) : new Pen(Palette.Brush(border), 1);
            context.DrawRectangle(null, stroke, new RoundedRect(rect, 9));

            const double padX = 14;
            if (!_cardModels.TryGetValue(card.Id, out var model)) model = BuildModel(card);
            var y = rect.Y + 12;
            foreach (var line in model.TitleLines)
            {
                context.DrawText(Text(line, 17, titleColor, true), new Point(rect.X + padX, y));
                y += 23;
            }
            if (model.ChipWidth > 0)
            {
                var chip = new Rect(rect.Right - padX - model.ChipWidth, rect.Y + 11, model.ChipWidth, 22);
                context.DrawRectangle(Palette.Brush(LevelChipColor), null, new RoundedRect(chip, 4));
                var chipText = Text(model.LevelChip, 11, Color.Parse("#C6CDD4"), true);
                context.DrawText(chipText, new Point(chip.X + (chip.Width - chipText.Width) / 2, chip.Y + (chip.Height - chipText.Height) / 2));
            }
            y += 3;
            if (!string.IsNullOrWhiteSpace(card.Subtitle))
            {
                context.DrawText(Text(card.Subtitle, 12, SubtitleColor), new Point(rect.X + padX, y));
            }
            y += 18;
            if (model.ObjectiveLines.Count > 0)
            {
                for (var i = 0; i < model.ObjectiveLines.Count; i++)
                {
                    var (line, first) = model.ObjectiveLines[i];
                    context.DrawText(Text(line, 13, ObjectiveColor), new Point(rect.X + padX, y));
                    y += 18.5;
                    var nextIsNewItem = i + 1 < model.ObjectiveLines.Count && model.ObjectiveLines[i + 1].First;
                    if (first && nextIsNewItem) y += 3;
                }
            }
            if (model.MoreText.Length > 0)
            {
                var more = Text(model.MoreText, 12, MutedColor);
                context.DrawText(more, new Point(rect.X + padX, y));
            }
            var footerTop = rect.Bottom - FooterHeight - 8;
            context.DrawLine(new Pen(Palette.Brush(Color.FromArgb(0xCC, border.R, border.G, border.B)), 1), new Point(rect.X + padX, footerTop), new Point(rect.Right - padX, footerTop));
            var completed = card.State == QuestState.Completed;
            var footer = completed ? "已完成 ✓"
                : card.State == QuestState.InProgress ? "标记完成 · 进行中" : "标记完成";
            var action = Text(footer, 12.5, completed ? DoneActionColor : ActionColor, true);
            context.DrawText(action, new Point(rect.X + (rect.Width - action.Width) / 2, footerTop + (rect.Bottom - footerTop - action.Height) / 2 - 2));
        }
    }

    private string? HitCard(Point screenPoint)
    {
        if (_zoom <= 0) return null;
        var p = new Point((screenPoint.X - _panX) / _zoom, (screenPoint.Y - _panY) / _zoom);
        foreach (var (id, rect) in _cardRects)
            if (rect.Contains(p)) return id;
        return null;
    }

    private string? HitComplete(Point screenPoint)
    {
        if (_zoom <= 0) return null;
        var p = new Point((screenPoint.X - _panX) / _zoom, (screenPoint.Y - _panY) / _zoom);
        foreach (var (id, rect) in _cardRects)
        {
            if (!rect.Contains(p)) continue;
            // Footer band is the bottom 44 model pixels of the card; clicking there
            // requests completion, clicking elsewhere selects the card.
            return p.Y >= rect.Bottom - FooterHeight - 8 ? id : null;
        }
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        Focus();
        var hit = HitCard(point.Position);
        if (hit is null)
        {
            _dragging = true;
            _dragStart = point.Position;
            _dragPanX = _panX;
            _dragPanY = _panY;
            e.Pointer.Capture(this);
            Cursor = new Cursor(StandardCursorType.SizeAll);
        }
        else
        {
            _dragStart = point.Position;
            _dragging = false;
            _pressedCardId = hit;
            e.Pointer.Capture(this);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (!_dragging) Cursor = new Cursor(HitCard(e.GetPosition(this)) is null ? StandardCursorType.Arrow : StandardCursorType.Hand);
            return;
        }
        var point = e.GetPosition(this);
        if (_dragging)
        {
            _panX = _dragPanX + point.X - _dragStart.X;
            _panY = _dragPanY + point.Y - _dragStart.Y;
            // Let the user pan freely in either direction while empty space is
            // visible, but never lose the board entirely off-screen: at least 24
            // viewport pixels of the scaled content must stay in view.
            var contentW = _contentWidth * _zoom;
            var contentH = _contentHeight * _zoom;
            if (contentW > Bounds.Width) _panX = Math.Clamp(_panX, Bounds.Width - contentW - 24, 24);
            else _panX = Math.Clamp(_panX, Math.Min(12, Bounds.Width - contentW - 12), Math.Max(12, Bounds.Width - 12));
            if (contentH > Bounds.Height) _panY = Math.Clamp(_panY, Bounds.Height - contentH - 8, 8);
            else _panY = Math.Clamp(_panY, Math.Min(4, Bounds.Height - contentH - 4), Math.Max(4, Bounds.Height - 4));
            AutoFit = false;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        var point = e.GetPosition(this);
        if (_dragging)
        {
            _dragging = false;
            _pressedCardId = null;
            e.Pointer.Capture(null);
            Cursor = new Cursor(HitCard(point) is null ? StandardCursorType.Arrow : StandardCursorType.Hand);
        }
        else
        {
            var hit = HitCard(point);
            // Release captures the id BEFORE Capture(null): losing capture can
            // synchronously raise PointerCaptureLost, whose handler clears the
            // pressed id. Reading it afterwards made every click miss.
            var pressed = _pressedCardId;
            _pressedCardId = null;
            e.Pointer.Capture(null);
            if (pressed is not null && hit is not null && string.Equals(hit, pressed, StringComparison.OrdinalIgnoreCase)
                && Math.Abs(point.X - _dragStart.X) + Math.Abs(point.Y - _dragStart.Y) < 5)
            {
                if (HitComplete(point) is { } complete)
                {
                    CompleteRequested?.Invoke(complete);
                }
                else
                {
                    _selectedId = hit;
                    TaskSelected?.Invoke(hit);
                }
            }
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
        _pressedCardId = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ZoomBy(e.Delta.Y > 0 ? 1.12 : 1 / 1.12);
            e.Handled = true;
        }
        else if (e.Delta.Y != 0)
        {
            var minY = Math.Min(0, Bounds.Height - _contentHeight * _zoom - 8);
            _panY = Math.Clamp(_panY + e.Delta.Y * 56, minY, 8);
            AutoFit = false;
            InvalidateVisual();
            e.Handled = true;
        }
    }
}

/// <summary>A directed prerequisite link. The board deduplicates mirrored pairs.</summary>
public readonly record struct BoardEdge(string From, string To);
