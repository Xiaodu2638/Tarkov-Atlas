using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using TarkovAtlas.Controls;
using TarkovAtlas.Models;
using TarkovAtlas.Services;

namespace TarkovAtlas;

/// <summary>
/// Borderless square mini-map that stays glued to the right edge of the screen
/// and re-centres itself on the player's latest screenshot position.
/// </summary>
public partial class OverlayWindow : Window, IOverlayState
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct WinPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out WinPoint lpPoint);

    private readonly MainWindow _owner;
    private bool _locked;
    private bool _allowClose;
    private bool _suppressSettings;
    private bool _dragging;
    private bool _dragIsPan;
    // Right-drag window move: cursor grab offset in PHYSICAL pixels. Both
    // GetCursorPos and Window.Position are physical, so no DPI math is needed.
    private int _grabOffsetX;
    private int _grabOffsetY;
    private double _opacity = 0.9;
    private double _zoom = 2.4;
    private MapDefinition? _map;
    private ScreenshotInfo? _player;


    public OverlayWindow(MainWindow owner, AppSettings settings)
    {
        _owner = owner;
        InitializeComponent();
        Root.PointerPressed += OnRootPointerPressed;
        Root.PointerMoved += OnRootPointerMoved;
        Root.PointerReleased += OnRootPointerReleased;
        Root.PointerWheelChanged += OnRootWheel;
        Closing += OnClosing;
        ApplySettings(settings);
    }

    public event EventHandler? SettingsChanged;
    public event EventHandler? VisibilityChanged;
    public bool IsLocked => _locked;
    public double OverlayOpacityValue => _opacity;
    public double OverlayZoomValue => _zoom;

    public void ApplySettings(AppSettings settings)
    {
        _suppressSettings = true;
        try
        {
            _zoom = Math.Clamp(settings.OverlayZoom, 0.5, 12);
            _opacity = Math.Clamp(settings.OverlayOpacity, 0.25, 1.0);
            Root.Opacity = _opacity;
            Width = Math.Clamp(settings.OverlaySize, MinWidth, 900);
            Height = Width;
            ApplyShape(OverlayShapes.IsCircle(settings.OverlayShape));
            OverlayMap.Options = BuildOptions(settings);
            PlaceWindow(settings);
            SetLocked(settings.OverlayLocked, raiseEvent: false);
            Recenter();
        }
        finally
        {
            _suppressSettings = false;
        }
    }

    /// <summary>
    /// Square vs round silhouette. The window box stays square either way; the
    /// circle is the canvas clipping its drawing to the inscribed circle, so the
    /// corners turn transparent and the desktop shows through.
    /// </summary>
    private void ApplyShape(bool circle)
    {
        OverlayMap.CircularCutout = circle;
        // The hint line is drawn by the window, not the canvas, so it has to be
        // pulled in on its own: at the top edge of a circle only the middle
        // ~72% of the width is inside the rim, and the vertical ceiling is the
        // circle's sagitta at that width.
        if (HintText is null) return;
        var side = Width;
        HintText.MaxWidth = circle ? Math.Max(120, side * 0.72) : double.PositiveInfinity;
        HintText.Margin = new Thickness(0, circle ? Math.Max(10, side * 0.095) : 6, 0, 0);
        HintText.TextTrimming = circle
            ? Avalonia.Media.TextTrimming.CharacterEllipsis
            : Avalonia.Media.TextTrimming.None;
        OverlayMap.InvalidateVisual();
    }

    private static MapDisplayOptions BuildOptions(AppSettings settings) => new()
    {
        // 跟随主图的「地图标注」开关；~260 DIP 小窗的可读性由 MapCanvas 里
        // CompactLabelRules 的缩放门槛、宽度截断与避让控制，而不是一刀切关掉。
        // 撤离点 / 转移点 / 任务名称另受各自的门槛控制，不受这个开关影响。
        ShowLabels = settings.ShowLabels,
        ShowExtracts = settings.ShowExtracts,
        ShowPmcExtracts = settings.ShowPmcExtracts,
        ShowScavExtracts = settings.ShowScavExtracts,
        ShowSharedExtracts = settings.ShowSharedExtracts,
        ShowBosses = settings.ShowBosses,
        // 出生点和其它点位同一策略：跟随主图开关，而不是写死关掉。
        // 之前写死 false，导致主图勾了「PMC 出生点」小地图上依然一片空白。
        ShowSpawns = settings.ShowSpawns,
        ShowTransits = settings.ShowTransits,
        ShowCaches = settings.ShowCaches,
        ShowQuestMarkers = settings.ShowQuestMarkers,
        ShowHazards = settings.ShowHazards,
        // Default-true switches must follow the main window's toggles too:
        // omitting them made the mini-map always paint BTR stops and loot
        // containers (plus kinds the legend switched off), and DrawLoot's
        // 6000+ point loop ran over hidden kinds every frame.
        ShowBtrs = settings.ShowBtrs,
        ShowLoot = settings.ShowLoot,
        ShowPois = settings.ShowPois,
        QuestMode = settings.QuestMode,
    };

    private void PlaceWindow(AppSettings settings)
    {
        // Restore the exact position (so the mini-map can stay on a second
        // monitor); fall back to the anchor preset on the primary screen.
        var saved = settings.OverlayScreenX is int sx && settings.OverlayScreenY is int sy
            ? new PixelPoint(sx, sy)
            : (PixelPoint?)null;
        var screen = (saved is { } point ? Screens.ScreenFromPoint(point) : null) ?? Screens.Primary;
        var area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        var scaling = screen?.Scaling ?? 1.0;
        var w = (int)Math.Round(Width * scaling);
        var h = (int)Math.Round(Height * scaling);

        int x, y;
        if (saved is { } pos)
        {
            x = pos.X;
            y = pos.Y;
        }
        else
        {
            x = area.Right - w - (int)Math.Round(settings.OverlayOffsetX * scaling);
            y = settings.OverlayAnchor switch
            {
                "top" => area.Y + (int)Math.Round(settings.OverlayOffsetY * scaling),
                "bottom" => area.Bottom - h - (int)Math.Round(settings.OverlayOffsetY * scaling),
                _ => area.Y + (area.Height - h) / 2 + (int)Math.Round(settings.OverlayOffsetY * scaling),
            };
        }

        x = Math.Clamp(x, area.X, Math.Max(area.X, area.Right - w));
        y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - h));
        Position = new PixelPoint(x, y);
    }

    public void SetMap(MapDefinition map, Bitmap bitmap)
    {
        _map = map;
        OverlayMap.SetMap(map, bitmap);
        // SetMap resets the canvas to 1x when the MAP REFERENCE changes. The
        // main window reloads the bitmap on each switch, so without restoring
        // the user's saved overlay zoom here the mini-map silently fell back
        // to overview (below every caption gate). Re-apply _zoom before the
        // recenter below, exactly as ApplySettings does.
        OverlayMap.SetZoom(_zoom);
        Recenter();
    }

    /// <summary>Show the same building level the main window picked.</summary>
    public void SetFloor(FloorLayerView? layer)
    {
        _floorName = layer?.Name;
        OverlayMap.Layers = layer is null ? Array.Empty<FloorLayerView>() : new[] { layer };
        UpdateHint();
        OverlayMap.InvalidateVisual();
    }

    /// <summary>
    /// Name of the deck currently drawn, or null when the map has no layers.
    /// Kept so the hint line can say which floor the cut-out belongs to.
    /// </summary>
    private string? _floorName;

    /// <summary>
    /// Nearest extract plus which deck is shown, refreshed on every new
    /// screenshot. Both answers are already in memory (map extracts and the
    /// selected floor), so the mini-map stops being a bare picture: "which
    /// floor am I on" and "where is the closest way out" are the two things a
    /// floating map is meant to answer mid-raid.
    /// </summary>
    private void UpdateHint()
    {
        if (HintText is null) return;
        if (_map is null)
        {
            HintText.Text = "";
            return;
        }
        if (_player is null)
        {
            HintText.Text = _floorName is { Length: > 0 } ? $"{_map.DisplayName} · {_floorName}" : _map.DisplayName;
            return;
        }

        var parts = new List<string>(3) { _map.DisplayName };
        if (_floorName is { Length: > 0 }) parts.Add(_floorName);

        var nearest = NearestExtract(_player.X, _player.Z);
        if (nearest is { } hit)
            parts.Add($"{hit.Extract.Name} {hit.Meters:0}m");

        HintText.Text = string.Join("  ·  ", parts);
    }

    /// <summary>Closest extract the player's faction can use, with its distance.</summary>
    private (ExtractPoint Extract, double Meters)? NearestExtract(double x, double z)
    {
        if (_map is null) return null;
        var opt = OverlayMap.Options;
        (ExtractPoint, double)? best = null;
        foreach (var e in _map.Extracts)
        {
            // Respect the per-faction extract switches: pointing a PMC at a
            // gate the user has hidden is worse than showing nothing.
            var usable = e.Faction switch
            {
                "pmc" => opt.ShowPmcExtracts,
                "scav" => opt.ShowScavExtracts,
                "shared" => opt.ShowSharedExtracts,
                _ => true,
            };
            if (!usable) continue;
            var dx = e.X - x;
            var dz = e.Z - z;
            var meters = Math.Sqrt(dx * dx + dz * dz);
            if (best is not null && meters >= best.Value.Item2) continue;
            best = (e, meters);
        }
        return best is { } b ? (b.Item1, b.Item2) : null;
    }

    /// <summary>
    /// Tracked-task markers for the current map. The mini-map used to draw the
    /// artwork only: <see cref="MapCanvas.QuestMarkers"/> was never pushed here,
    /// so the overlay silently dropped every trader-avatar task pin.
    /// </summary>
    public void SetQuestMarkers(IReadOnlyList<QuestMarker> markers)
    {
        OverlayMap.QuestMarkers = markers;
        OverlayMap.InvalidateVisual();
    }

    /// <summary>The floating map shows the same task-owned site points as the main map.</summary>
    public void SetTrackedTaskIds(IEnumerable<string> trackedTaskIds)
    {
        OverlayMap.TrackedTaskIds = new HashSet<string>(trackedTaskIds, StringComparer.OrdinalIgnoreCase);
        OverlayMap.InvalidateVisual();
    }

    /// <summary>Show only the story chapter / objective the user selected in the main window.</summary>
    public void SetStorySelection(string chapterId, string objectiveId)
    {
        OverlayMap.SelectedStoryChapter = chapterId ?? "";
        OverlayMap.SelectedStoryObjective = objectiveId ?? "";
        OverlayMap.InvalidateVisual();
    }

    public void SetPlayer(ScreenshotInfo? pin)
    {
        _player = pin;
        OverlayMap.ActivePin = pin;
        // A fresh player coordinate means the user wants to see where they are:
        // drop the cursor zoom anchor so Recenter aligns the player back to the
        // middle of the cut-out. Zoom gestures in between keep their anchor.
        OverlayMap.FocusAnchor = null;
        Recenter();
    }

    /// <summary>Mirror the main window's display toggles onto the mini-map.</summary>
    public void ApplyDisplayOptions(AppSettings settings)
    {
        var options = BuildOptions(settings);
        if (_map is not null && settings.HiddenSiteCategories.TryGetValue(_map.Key, out var hidden) && hidden is { Count: > 0 })
            options.HiddenCategoryIds = new HashSet<string>(hidden, StringComparer.Ordinal);
        OverlayMap.Options = options;
        // The extract filter changed the nearest-exit answer, so refresh the line.
        UpdateHint();
        OverlayMap.InvalidateVisual();
    }

    /// <summary>Keep the player position in the middle of the cut-out.</summary>
    private void Recenter()
    {
        if (_map is null || _player is null)
        {
            UpdateHint();
            OverlayMap.InvalidateVisual();
            return;
        }
        OverlayMap.FocusOn(_player.X, _player.Z, _zoom);
        UpdateHint();
        OverlayMap.InvalidateVisual();
    }

    public void ShowOverlay()
    {
        if (!IsVisible) Show();
        Topmost = true;
        SetLocked(_locked, raiseEvent: false);
        Recenter();
        // Pop-in without the snap: fade the whole window content in.
        Root.Opacity = 0;
        UiFx.FadeIn(Root, UiFx.Normal);
        VisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void HideOverlay()
    {
        if (IsVisible)
        {
            UiFx.FadeOutAndCollapse(Root, UiFx.Fast);
            Root.Opacity = _opacity;   // restore for the next open
            Hide();
        }
        VisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AllowClose() => _allowClose = true;

    public void SetLocked(bool locked, bool raiseEvent = true)
    {
        _locked = locked;
        Root.IsHitTestVisible = !locked;
        UpdateClickThrough(locked);
        if (raiseEvent) RaiseSettingsChanged();
    }

    private void RaiseSettingsChanged()
    {
        if (_suppressSettings) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateClickThrough(bool locked)
    {
        try
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return;
            var style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
            style |= WsExToolWindow;
            if (locked) style |= WsExTransparent;
            else style &= ~WsExTransparent;
            SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style));

            // SetWindowLongPtr alone only caches the new style; without a
            // SWP_FRAMECHANGED refresh the window keeps its old hit-testing, so
            // unlocking did not actually restore mouse input.
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }
        catch
        {
            // Non-Windows platforms fall back to Avalonia hit testing.
        }
    }

    /// <summary>
    /// Mouse-wheel zoom for the floating map, anchored on the cursor: the map
    /// spot under the pointer stays under it (like the main window), instead of
    /// the old behaviour that snapped the view back onto the player every tick.
    /// The cursor position is kept as the re-centre anchor, so the next
    /// screenshot still aligns the player onto the spot the user was looking at.
    /// </summary>
    private void OnRootWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_locked) return;
        var factor = e.Delta.Y > 0 ? 1.15 : 1 / 1.15;
        var before = OverlayMap.Zoom;

        var pos = e.GetPosition(OverlayMap);
        OverlayMap.ZoomAtPoint(pos, factor);
        OverlayMap.FocusAnchor = pos;

        // Track the canvas zoom exactly: FocusOn below must keep whatever level
        // the user scrolled to, or the next screenshot would snap the view.
        _zoom = OverlayMap.Zoom;
        if (Math.Abs(_zoom - before) < 0.0001) return;
        HintText.Text = _map is null ? "" : _map.DisplayName;
        RaiseSettingsChanged();
        e.Handled = true;
    }

    /// <summary>
    /// Two gestures on the mini-map:
    ///   left-drag  - pan the map itself (same feel as the main window);
    ///   right-drag - move the floating window (it used to resize, which fought
    ///                with the wheel zoom and made the small map hard to place).
    /// A manual pan is temporary by design: the next screenshot re-centres on
    /// the player (SetPlayer clears the anchors), which is the whole point of
    /// the follow-the-player overlay.
    /// </summary>
    /// <remarks>
    /// BeginMoveDrag only fires for the left button (the Win32 backend checks
    /// the mouse state), so the right-drag move is driven by hand. It samples
    /// the physical cursor via GetCursorPos and keys the window position off a
    /// grab offset captured on press. DIP deltas (e.GetPosition relative to the
    /// already-moved window) made a re-baselined/press-baseline scheme lag to
    /// ~40% of the cursor; physical coords dodge the whole DPI trap.
    /// </remarks>
    private void OnRootPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_locked) return;
        // A round mini-map has four transparent corners. A press there must not
        // start a pan or a window move: the user is looking at the desktop, not
        // at the map, and dragging a window that looks circular from a corner
        // reads as a bug.
        if (!OverlayMap.IsInsideCutout(e.GetPosition(OverlayMap))) return;
        var point = e.GetCurrentPoint(this);
        var left = point.Properties.IsLeftButtonPressed;
        if (!left && !point.Properties.IsRightButtonPressed) return;

        // A task pin on the mini-map opens the same coordinate-scoped guide as
        // the main map. Do this before starting a pan; the canvas itself is
        // hit-test-invisible, so its public hit test is the only way in.
        // ClickCount guards a double click from spawning two viewers.
        if (left && e.ClickCount == 1)
        {
            var marker = OverlayMap.HitTestQuestMarker(e.GetPosition(OverlayMap));
            if (marker is not null)
            {
                _owner.OpenMarkerGuide(marker, topmost: true);
                e.Handled = true;
                return;
            }
            var site = OverlayMap.HitTestSiteMarker(e.GetPosition(OverlayMap));
            if (site is not null)
            {
                _owner.OpenSiteMarkerGuide(site, topmost: true);
                e.Handled = true;
                return;
            }
        }

        _dragging = true;
        _dragIsPan = left;
        if (left)
        {
            OverlayMap.BeginHostPan(point.Position);
        }
        else if (GetCursorPos(out var c))
        {
            _grabOffsetX = c.X - Position.X;
            _grabOffsetY = c.Y - Position.Y;
        }
        e.Pointer.Capture(Root);
        Cursor = new Cursor(StandardCursorType.SizeAll);
        e.Handled = true;
    }

    private void StepWindow()
    {
        if (GetCursorPos(out var c))
            Position = new PixelPoint(c.X - _grabOffsetX, c.Y - _grabOffsetY);
    }

    private void OnRootPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging) return;
        if (_dragIsPan)
            OverlayMap.MoveHostPan(e.GetPosition(this));
        else
            StepWindow();
        e.Handled = true;
    }

    private void OnRootPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (_dragIsPan)
        {
            OverlayMap.EndHostPan();
        }
        else
        {
            StepWindow();
            RaiseSettingsChanged();            // persist the new spot
        }
        Cursor = new Cursor(StandardCursorType.Hand);
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        HideOverlay();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }
}
