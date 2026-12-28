using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using TarkovAtlas.Services;

namespace TarkovAtlas.Controls;

/// <summary>One visible card on the prerequisites board. State is the quest's three-way progress.</summary>
public sealed record BoardTaskCard(string Id, string Title, string Subtitle, string Tier, QuestState State);

/// <summary>
/// Dependency board for the task tracker. Drawing is isolated from MapCanvas:
/// this control lays cards out only when its inputs change, then renders cached
/// formatted text, state colours and prerequisite curves for the current pan/zoom.
/// </summary>
public sealed class QuestBoardCanvas : Control
{
    private const double CardWidth = 212;
    private const double CardHeight = 78;
    private const double CardGap = 10;
    private const double ColumnGap = 48;
    private const double HeaderHeight = 58;
    private const double VerticalPadding = 24;

    private static readonly Color CanvasColor = Color.Parse("#0C0E10");
    private static readonly Color ColumnColor = Color.Parse("#111315");
    private static readonly Color HeaderColor = Color.Parse("#ECEAE4");
    private static readonly Color MutedColor = Color.Parse("#86847C");
    private static readonly Color SubtitleColor = Color.Parse("#A7A9AD");
    private static readonly Color IdleFill = Color.Parse("#1B1D20");
    private static readonly Color IdleBorder = Color.Parse("#393D42");
    private static readonly Color ActiveFill = Color.Parse("#172B3B");
    private static readonly Color ActiveBorder = Color.Parse("#4B9BCF");
    private static readonly Color ActiveText = Color.Parse("#D9F0FF");
    private static readonly Color DoneFill = Color.Parse("#172A20");
    private static readonly Color DoneBorder = Color.Parse("#438360");
    private static readonly Color DoneText = Color.Parse("#C3E5CF");
    private static readonly Color AccentColor = Color.Parse("#D6A84B");
    private static readonly Color EdgeColor = Color.Parse("#52616C");

    private readonly Dictionary<(string Text, int Size, uint Color, bool Bold), FormattedText> _textCache = new();
    private readonly Dictionary<string, Rect> _cardRects = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ColumnView> _columns = new();
    private readonly ValueEqualityList<BoardTaskCard> _cards = new();
    private readonly ValueEqualityList<BoardEdge> _edges = new();
    private string? _selectedId;
    private double _zoom = 1;
    private double _panX;
    private double _panY;
    private double _contentWidth = CardWidth;
    private double _contentHeight = 180;
    private bool _dragging;
    private Point _dragStart;
    private double _dragPanX;
    private double _dragPanY;

    public event Action<string>? TaskSelected;
    /// <summary>Zoom changed through a wheel, button, fit or reset (not panning).</summary>
    public event Action? ZoomChanged;

    /// <summary>The canvas fits itself to the viewport until the user zooms or pans.</summary>
    public bool AutoFit { get; private set; } = true;
    public int ZoomPercent => (int)Math.Round(_zoom * 100);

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

    public QuestBoardCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    public void SetTasks(IEnumerable<BoardTaskCard> cards, IEnumerable<BoardEdge> edges, string? selectedId)
    {
        var changed = _cards.Replace(cards);
        if (_edges.Replace(edges)) changed = true;
        if (_selectedId != selectedId) { _selectedId = selectedId; changed = true; }
        if (!changed) return;
        Layout();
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
        var availableH = Math.Max(1, viewport.Height - 24);
        _zoom = Math.Clamp(Math.Min(availableW / Math.Max(1, _contentWidth), availableH / Math.Max(1, _contentHeight)), 0.25, 1.0);
        _panX = (viewport.Width - _contentWidth * _zoom) / 2;
        _panY = Math.Max(6, (viewport.Height - _contentHeight * _zoom) / 2);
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
        var next = Math.Clamp(_zoom * factor, 0.25, 1.0);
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

    private void Layout()
    {
        _columns.Clear();
        _cardRects.Clear();
        var order = new[] { "ll1", "ll2", "ll3", "ll4", "core" };
        var hasOther = _cards.Any(c => !order.Contains(c.Tier, StringComparer.OrdinalIgnoreCase));
        foreach (var tier in order)
        {
            _columns.Add(new ColumnView
            {
                Tier = tier,
                Title = TrackerTierLabel(tier),
                X = _columns.Count * (CardWidth + ColumnGap),
                Cards = _cards.Where(c => string.Equals(c.Tier, tier, StringComparison.OrdinalIgnoreCase)).ToList(),
            });
        }
        if (hasOther)
        {
            _columns.Add(new ColumnView
            {
                Tier = "unknown",
                Title = "其他任务",
                X = _columns.Count * (CardWidth + ColumnGap),
                Cards = _cards.Where(c => !order.Contains(c.Tier, StringComparer.OrdinalIgnoreCase)).ToList(),
            });
        }
        _contentWidth = _columns.Count == 0 ? CardWidth : _columns.Count * CardWidth + (_columns.Count - 1) * ColumnGap;
        var maxRows = _columns.Count == 0 ? 0 : _columns.Max(c => c.Cards.Count);
        _contentHeight = HeaderHeight + Math.Max(1, maxRows) * (CardHeight + CardGap) + VerticalPadding;
        foreach (var col in _columns)
        {
            for (var i = 0; i < col.Cards.Count; i++)
                _cardRects[col.Cards[i].Id] = new Rect(col.X, HeaderHeight + i * (CardHeight + CardGap), CardWidth, CardHeight);
        }
    }

    public static string TrackerTierLabel(string? tier) => (tier ?? "").Trim().ToLowerInvariant() switch
    {
        "ll1" => "好感 I",
        "ll2" => "好感 II",
        "ll3" => "好感 III",
        "ll4" => "好感 IV",
        "core" => "核心任务",
        _ => "其他任务",
    };

    private FormattedText Text(string text, double size, Color color, bool bold = false)
    {
        var key = (text ?? "", (int)Math.Round(size * 4), color.ToUInt32(), bold);
        if (_textCache.TryGetValue(key, out var existing)) return existing;
        if (_textCache.Count > 2400) _textCache.Clear();
        var typeface = new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal);
        var created = new FormattedText(text ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            typeface, key.Item2 / 4.0, Palette.Brush(color));
        _textCache[key] = created;
        return created;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var size = Bounds.Size;
        if (size.Width <= 1 || size.Height <= 1) return;
        context.FillRectangle(Palette.Brush(CanvasColor), new Rect(size));
        using (context.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_panX, _panY)))
        {
            foreach (var col in _columns)
            {
                var rows = Math.Max(1, col.Cards.Count);
                var bg = new Rect(col.X - 8, 8, CardWidth + 16, HeaderHeight + rows * (CardHeight + CardGap) + VerticalPadding - 8);
                context.DrawRectangle(Palette.Brush(ColumnColor), new Pen(Palette.Brush(Color.Parse("#1D2023")), 1), new RoundedRect(bg, 10));
                context.DrawText(Text(col.Title, 16, HeaderColor, true), new Point(col.X + 2, 17));
                var count = Text($"{col.Cards.Count} 项", 11, MutedColor);
                context.DrawText(count, new Point(col.X + CardWidth - count.Width - 2, 22));
                if (col.Cards.Count == 0)
                {
                    var empty = Text("无匹配", 12, MutedColor);
                    context.DrawText(empty, new Point(col.X + (CardWidth - empty.Width) / 2, HeaderHeight + 22));
                }
            }

            DrawEdges(context);

            foreach (var col in _columns)
            {
                foreach (var card in col.Cards)
                {
                    if (!_cardRects.TryGetValue(card.Id, out var rect)) continue;
                    DrawCard(context, card, rect, string.Equals(card.Id, _selectedId, StringComparison.OrdinalIgnoreCase));
                }
            }
        }
    }

    private void DrawEdges(DrawingContext context)
    {
        var normalPen = new Pen(Palette.Brush(Color.FromArgb(0xB8, EdgeColor.R, EdgeColor.G, EdgeColor.B)), 1.35);
        var hotPen = new Pen(Palette.Brush(AccentColor), 2.1);
        foreach (var edge in _edges)
        {
            if (!_cardRects.TryGetValue(edge.From, out var from) || !_cardRects.TryGetValue(edge.To, out var to)) continue;
            var selected = string.Equals(edge.From, _selectedId, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(edge.To, _selectedId, StringComparison.OrdinalIgnoreCase);
            var pen = selected ? hotPen : normalPen;
            var start = new Point(from.Right, from.Center.Y);
            var end = new Point(to.Left, to.Center.Y);
            if (to.Left >= from.Right)
            {
                var bend = Math.Max(24, (end.X - start.X) * 0.48);
                DrawCurve(context, pen, start, end, bend);
            }
            else
            {
                // Backward or same-column dependency: loop through the inter-column gutter.
                var gutterY = to.Bottom + 12;
                using (var ctx = context.PushTransform(Matrix.CreateTranslation(0, 0)))
                {
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        g.BeginFigure(new Point(from.Right, from.Center.Y), false);
                        g.CubicBezierTo(new Point(from.Right + 38, from.Center.Y), new Point(to.Left - 38, gutterY), end);
                        g.EndFigure(false);
                    }
                    context.DrawGeometry(null, pen, geo);
                }
            }
            // Small arrow head at the dependent task's left edge.
            var arrow = new StreamGeometry();
            using (var g = arrow.Open())
            {
                g.BeginFigure(end, true);
                g.LineTo(new Point(end.X - 6, end.Y - 3.5));
                g.LineTo(new Point(end.X - 6, end.Y + 3.5));
                g.EndFigure(true);
            }
            context.DrawGeometry(selected ? Palette.Brush(AccentColor) : Palette.Brush(EdgeColor), null, arrow);
        }
    }

    private static void DrawCurve(DrawingContext context, IPen pen, Point start, Point end, double bend)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(start, false);
            g.CubicBezierTo(new Point(start.X + bend, start.Y), new Point(end.X - bend, end.Y), end);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geo);
    }

    private void DrawCard(DrawingContext context, BoardTaskCard card, Rect rect, bool selected)
    {
        var fill = card.State == QuestState.Completed ? DoneFill : card.State == QuestState.InProgress ? ActiveFill : IdleFill;
        var border = card.State == QuestState.Completed ? DoneBorder : card.State == QuestState.InProgress ? ActiveBorder : IdleBorder;
        var titleColor = card.State == QuestState.Completed ? DoneText : card.State == QuestState.InProgress ? ActiveText : HeaderColor;
        var stroke = selected ? new Pen(Palette.Brush(AccentColor), 2) : new Pen(Palette.Brush(border), 1);
        context.DrawRectangle(Palette.Brush(fill), stroke, new RoundedRect(rect, 7));
        if (selected)
        {
            var glow = new Rect(rect.X - 2, rect.Y - 2, rect.Width + 4, rect.Height + 4);
            context.DrawRectangle(Palette.Brush(Color.Parse("#44D6A84B")), new Pen(Palette.Brush(Color.Parse("#77D6A84B")), 1), new RoundedRect(glow, 9));
            context.DrawRectangle(Palette.Brush(fill), new Pen(Palette.Brush(AccentColor), 2), new RoundedRect(rect, 7));
        }
        // A 3px state rail makes colour-only status readable at small zoom.
        context.DrawRectangle(Palette.Brush(card.State == QuestState.Completed ? Color.Parse("#7CBF92") :
            card.State == QuestState.InProgress ? Color.Parse("#67B5E8") : Color.Parse("#4A4F55")), null,
            new RoundedRect(new Rect(rect.X + 1, rect.Y + 11, 3, rect.Height - 22), 1.5));

        var lines = WrapTitle(string.IsNullOrWhiteSpace(card.Title) ? card.Id : card.Title, 17, CardWidth - 30);
        var y = rect.Y + 10;
        foreach (var line in lines)
        {
            context.DrawText(Text(line, 17, titleColor, true), new Point(rect.X + 14, y));
            y += 21;
        }
        var stateText = card.State == QuestState.Completed ? "已完成" : card.State == QuestState.InProgress ? "进行中" : "";
        var subtitle = card.Subtitle ?? "";
        double maxSubWidth = CardWidth - 28;
        if (stateText.Length > 0)
        {
            var tag = Text(stateText, 10, card.State == QuestState.Completed ? Color.Parse("#8FD3A6") : Color.Parse("#7FC5F3"));
            context.DrawText(tag, new Point(rect.Right - tag.Width - 11, rect.Y + 9));
            maxSubWidth -= tag.Width + 5;
        }
        maxSubWidth = Math.Max(30, maxSubWidth);
        while (subtitle.Length > 1 && Text(subtitle, 11, SubtitleColor).Width > maxSubWidth)
            subtitle = subtitle[..^2] + "…";
        context.DrawText(Text(subtitle, 11, SubtitleColor), new Point(rect.X + 14, rect.Bottom - 21));
        if (card.State == QuestState.Completed && card.State != QuestState.InProgress)
        {
            // Tracker's completed state also marks the card's lower-left rail.
            context.DrawRectangle(Palette.Brush(Color.Parse("#7CBF92")), null, new RoundedRect(new Rect(rect.X + 1, rect.Bottom - 13, 3, 4), 1));
        }
    }

    private static string[] WrapTitle(string title, double size, double maxWidth)
    {
        var clean = title.Replace("\r", " ").Replace("\n", " ").Trim();
        var lines = new List<string>();
        var current = "";
        double width = 0;
        foreach (var ch in clean)
        {
            var advance = ch > 0xFF ? size : (char.IsUpper(ch) || char.IsDigit(ch) ? size * 0.66 : ch == ' ' ? size * 0.32 : size * 0.54);
            if (current.Length > 0 && width + advance > maxWidth)
            {
                lines.Add(current);
                current = "";
                width = 0;
                if (lines.Count == 2) break;
            }
            current += ch;
            width += advance;
        }
        if (lines.Count < 2 && current.Length > 0) lines.Add(current);
        else if (lines.Count == 2)
        {
            // Remaining characters were dropped; make truncation explicit.
            while (current.Length > 0 && width > maxWidth - size * 0.66) { current = current[..^1]; width -= size * 0.55; }
            var last = lines[1];
            while (last.Length > 1 && Estimate(last, size) + size > maxWidth) last = last[..^1];
            lines[1] = last + "…";
        }
        return lines.Take(2).ToArray();
    }

    private static double Estimate(string text, double size) => text.Sum(ch => ch > 0xFF ? size : (char.IsUpper(ch) || char.IsDigit(ch) ? size * 0.66 : ch == ' ' ? size * 0.32 : size * 0.54));

    private string? HitCard(Point screenPoint)
    {
        if (_zoom <= 0) return null;
        var x = (screenPoint.X - _panX) / _zoom;
        var y = (screenPoint.Y - _panY) / _zoom;
        foreach (var (id, rect) in _cardRects)
            if (rect.Contains(new Point(x, y))) return id;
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
            var dx = point.X - _dragStart.X;
            var dy = point.Y - _dragStart.Y;
            _panX = _dragPanX + dx;
            _panY = _dragPanY + dy;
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
                _selectedId = hit;
                TaskSelected?.Invoke(hit);
            }
        }
    }

    private string? _pressedCardId;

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
            _panY += e.Delta.Y * 36;
            AutoFit = false;
            InvalidateVisual();
            e.Handled = true;
        }
    }
}

/// <summary>A directed prerequisite link. The board deduplicates mirrored pairs.</summary>
public readonly record struct BoardEdge(string From, string To);
