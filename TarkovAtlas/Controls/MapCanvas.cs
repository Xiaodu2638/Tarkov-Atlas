using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TarkovAtlas.Models;
using TarkovAtlas.Services;

namespace TarkovAtlas.Controls;

/// <summary>Rendering options shared by the main view and the overlay.</summary>
    public sealed class MapDisplayOptions
{
    public bool ShowLabels { get; set; } = true;
    public bool ShowExtracts { get; set; } = true;
    /// <summary>Per-faction extract switches (eftarkov-style independent rows).</summary>
    public bool ShowPmcExtracts { get; set; } = true;
    public bool ShowScavExtracts { get; set; } = true;
    public bool ShowSharedExtracts { get; set; } = true;
    public bool ShowBosses { get; set; } = true;
    public bool ShowSpawns { get; set; }
    public bool ShowTransits { get; set; }
    /// <summary>Draw buried stash / cache spots (物资埋藏点).</summary>
    public bool ShowCaches { get; set; } = true;
    /// <summary>Master switch for loot container markers (物资点).</summary>
    public bool ShowLoot { get; set; } = true;
    public bool ShowQuestMarkers { get; set; } = true;
    /// <summary>Draw minefield / sniper danger polygons.</summary>
    public bool ShowHazards { get; set; } = true;
    /// <summary>Draw BTR taxi stops (BTR 站点).</summary>
    public bool ShowBtrs { get; set; } = true;
    /// <summary>Master switch for puzzle-item markers (解谜道具).</summary>
    public bool ShowPois { get; set; } = true;
    /// <summary>Active task mode (pvp / pvps / pve). Site markers are drawn only
    /// when their own mode list contains the corresponding site mode
    /// (pvps maps to the site's "season" set). Empty keeps all pins.</summary>
    public string QuestMode { get; set; } = "";
    /// <summary>Leaf site categories switched off for the current map (empty = all on).</summary>
    public HashSet<string> HiddenCategoryIds { get; set; } = new(StringComparer.Ordinal);

    public MapDisplayOptions Clone()
    {
        var copy = (MapDisplayOptions)MemberwiseClone();
        copy.HiddenCategoryIds = new HashSet<string>(HiddenCategoryIds ?? new HashSet<string>(), StringComparer.Ordinal);
        return copy;
    }
}

public sealed class MapCanvas : Control
{
    /// <summary>Legend swatch kinds, resolved to the same colours the canvas draws.</summary>
    public enum SwatchKind
    {
        ExtractPmc, Boss, SpawnPmc, Transit, CacheStroke, MinefieldStroke, Label, QuestMarkerStroke,
    }

    /// <summary>Resolve a legend swatch colour (frozen, shared with the canvas).</summary>
    public static IBrush PaletteBrush(SwatchKind kind) => kind switch
    {
        SwatchKind.ExtractPmc => Palette.Brush(Palette.ExtractPmc),
        SwatchKind.Boss => Palette.Brush(Palette.Boss),
        SwatchKind.SpawnPmc => Palette.Brush(Palette.SpawnPmc),
        SwatchKind.Transit => Palette.Brush(Palette.Transit),
        SwatchKind.CacheStroke => Palette.Brush(Palette.CacheStroke),
        SwatchKind.MinefieldStroke => Palette.Brush(Palette.MinefieldStroke),
        SwatchKind.Label => Palette.Brush(Palette.Label),
        SwatchKind.QuestMarkerStroke => Palette.Brush(Palette.QuestMarkerStroke),
        _ => Palette.Brush(Palette.Muted),
    };

    private static readonly Typeface LabelTypeface = new("Microsoft YaHei UI");

    private static readonly IBrush LabelBrush = Palette.Brush(Palette.Label);
    private static readonly IBrush LabelShadow = Palette.Brush(Palette.LabelShadow);
    private static readonly IBrush EmptyBrush = Palette.Brush(Palette.Empty);
    private static readonly IBrush PinBrush = Palette.Brush(Palette.Pin);
    private static readonly IBrush PinStroke = Palette.Brush(Palette.PinStroke);
    private static readonly IBrush PlayerBrush = Palette.Brush(Palette.Player);
    private static readonly IBrush PlayerDark = Palette.Brush(Palette.PlayerDark);
    private static readonly IBrush AccentBrush = Palette.Brush(Palette.Accent);
    private static readonly IBrush PanelBrush = Palette.Brush(Palette.OverlayPanelBg);
    private static readonly IBrush MutedBrush = Palette.Brush(Palette.Muted);
    private static readonly IBrush BorderBrush = Palette.Brush(Palette.BorderStrong);

    private static readonly IBrush ExtractPmc = Palette.Brush(Palette.ExtractPmc);
    private static readonly IBrush ExtractScav = Palette.Brush(Palette.ExtractScav);
    private static readonly IBrush ExtractShared = Palette.Brush(Palette.ExtractShared);
    private static readonly IBrush BossBrush = Palette.Brush(Palette.Boss);
    private static readonly IBrush BossHalo = Palette.Brush(Palette.BossHalo);
    private static readonly IBrush SpawnPmcBrush = Palette.Brush(Palette.SpawnPmc);
    private static readonly IBrush SpawnScavBrush = Palette.Brush(Palette.SpawnScav);
    private static readonly IBrush TransitBrush = Palette.Brush(Palette.Transit);
    /// <summary>Buried stash / cache markers (物资埋藏点).</summary>
    private static readonly IBrush CacheFill = Palette.Brush(Palette.CacheFill);
    private static readonly IBrush CacheStroke = Palette.Brush(Palette.CacheStroke);
    private static readonly Pen CachePen = new(CacheStroke, 1.5);

    // Per-frame brushes/pens used to be allocated for every marker; on Streets
    // that was hundreds of allocations per mouse-move. All of these are frozen
    // by convention and safe to share.
    private static readonly IBrush MarkerShadow = Palette.Brush(Palette.MarkerShadow);
    private static readonly IBrush QuestMarkerFill = Palette.Brush(Palette.QuestMarkerFill);
    private static readonly IBrush QuestMarkerStroke = Palette.Brush(Palette.QuestMarkerStroke);
    private static readonly IBrush ExtractFill = Palette.Brush(Palette.ExtractFill);
    private static readonly IBrush SpawnFill = Palette.Brush(Palette.SpawnFill);
    private static readonly IBrush TransitFill = Palette.Brush(Palette.TransitFill);
    private static readonly IBrush BossEmptyStroke = Palette.Brush(Palette.BossEmptyStroke);
    private static readonly IBrush BossInitial = Palette.Brush(Palette.BossInitial);
    private static readonly IBrush PinShadow = Palette.Brush(Palette.PinShadow);
    private static readonly IBrush PlayerShadowBrush = Palette.Brush(Palette.PlayerShadow);
    private static readonly IBrush PlayerPanelBorder = Palette.Brush(Palette.PlayerPanelBorder);
    private static readonly IBrush QuestLabelBrush = Palette.Brush(Palette.QuestLabel);
    private static readonly IBrush FocusHalo = Palette.Brush(Palette.FocusHalo);

    private static readonly Pen ExtractPmcPen = new(ExtractPmc, 2);
    private static readonly Pen ExtractScavPen = new(ExtractScav, 2);
    private static readonly Pen ExtractSharedPen = new(ExtractShared, 2);
    private static readonly Pen BossRingPen = new(BossBrush, 1.4);
    private static readonly Pen BossEmptyPen = new(BossEmptyStroke, 1.2);
    private static readonly Pen SpawnPmcPen = new(SpawnPmcBrush, 1);
    private static readonly Pen SpawnScavPen = new(SpawnScavBrush, 1);
    private static readonly Pen TransitPen = new(TransitBrush, 1.6);
    private static readonly Pen QuestMarkerPen = new(QuestMarkerStroke, 1.6);
    private static readonly Pen ActivePinPen = new(PinStroke, 2);
    private static readonly Pen PinPen = new(PinStroke, 1.2);
    /// <summary>Dark rounded rim of the player's navigation arrow.</summary>
    private static readonly Pen PlayerOutlinePen = new(PlayerDark, 1.8, null, PenLineCap.Round, PenLineJoin.Round);
    private static readonly Pen PlayerPanelPen = new(PlayerPanelBorder, 1);
    private static readonly Pen BorderPen = new(BorderBrush, 1);
    /// <summary>Rim of the round mini-map (only drawn when CircularCutout is on).</summary>
    private static readonly Pen CutoutRimPen = new(BorderBrush, 1.5);
    private static readonly Pen AccentPen = new(AccentBrush, 2);

    /// <summary>
    /// Player navigation arrow in local coordinates: tip at the top, two swept
    /// wings and a concave notch in the tail. Drawn through a per-frame rotation
    /// matrix so the silhouette itself is built once. The shape's centroid sits
    /// near (0,0), so it pivots around the player's position without drifting.
    /// </summary>
    private static readonly StreamGeometry PlayerArrowGeometry = BuildPlayerArrowGeometry();

    private static StreamGeometry BuildPlayerArrowGeometry()
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(0, -18), true);
            g.LineTo(new Point(11.5, 12.5));
            g.LineTo(new Point(0, 5.5));
            g.LineTo(new Point(-11.5, 12.5));
            g.EndFigure(true);
        }
        return geo;
    }

    private readonly Dictionary<string, Bitmap?> _avatarCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Folder, string Slug, int Size), Bitmap?> _circleCache = new();
    private readonly Dictionary<(string Text, double Size, IBrush Brush), FormattedText> _textCache = new();
    private readonly Dictionary<(IBrush Brush, double Width), Pen> _penCache = new();
    private readonly Dictionary<int, Geometry> _diamondCache = new();
    /// <summary>Reused kind→icon map for <see cref="DrawLoot"/> (cleared per frame).</summary>
    private readonly Dictionary<string, Bitmap?> _lootIconCache = new(StringComparer.OrdinalIgnoreCase);

    // Marker→floor binding, resolved once per map: the canvas repaints every
    // frame and FloorPicker.Select walks every layer footprint, so resolving
    // inside the draw loops would cost far more than the draw itself.
    private MapDefinition? _markerFloorMap;
    private int[]? _lootFloors;
    private int[]? _spawnFloors;
    private int[]? _cacheFloors;

    private Bitmap? _bitmap;
    private MapDefinition? _map;
    private double _fit = 1;
    private double _zoom = 1;
    private Vector _pan;
    private Point _origin;
    private bool _panning;
    private Point _dragStart;
    private Vector _panStart;

    // Downscaled copy of the base artwork. Zoomed out, the viewport covers a
    // small fraction of a 5600 px image and the rasteriser re-samples the whole
    // texture every drag frame; drawing a pre-shrunk mip is the difference
    // between smooth panning and visible stutter.
    private Bitmap? _mipBitmap;
    private Bitmap? _mipSource;
    private double _mipFactor = 1;
    /// <summary>Mip of the floor overlay; swapped whenever the base mip swaps
    /// so a deck change rebuilds both together.</summary>
    private Bitmap? _floorMipBitmap;
    private Bitmap? _floorMipSource;
    private double _floorMipFactor = 1;

    public MapCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        RenderOptions.SetEdgeMode(this, EdgeMode.Antialias);
    }

    public MapDefinition? Map => _map;
    public double Zoom => _zoom;
    public bool Compact { get; set; }

    /// <summary>
    /// Clip the compact (overlay) drawing to the inscribed circle, leaving the
    /// four corners fully transparent. The window itself stays a square box -
    /// only the map drawing changes silhouette, so nothing about placement,
    /// dragging or DPI changes. Only honoured in <see cref="Compact"/> mode:
    /// the main window is a map viewport, not a badge.
    /// </summary>
    public bool CircularCutout { get; set; }

    /// <summary>
    /// The circle the compact map is clipped to, in control coordinates. Shared
    /// by <see cref="Render"/> and the overlay's pointer filtering so a click in
    /// a transparent corner is treated as a miss, not as a map gesture.
    /// </summary>
    public Rect CutoutRect()
    {
        var side = Math.Min(Bounds.Width, Bounds.Height);
        // Deflate by a pixel so the 1.5 px outline sits inside the control and
        // is not clipped in half at the top/left edge.
        return new Rect((Bounds.Width - side) / 2, (Bounds.Height - side) / 2, side, side)
            .Deflate(1.0);
    }

    /// <summary>True when <paramref name="point"/> is inside the round cut-out.</summary>
    public bool IsInsideCutout(Point point)
    {
        if (!CircularCutout || Bounds.Width <= 2 || Bounds.Height <= 2) return true;
        var r = CutoutRect();
        var radius = r.Width / 2;
        if (radius <= 0) return true;
        var dx = point.X - (r.X + radius);
        var dy = point.Y - (r.Y + radius);
        return dx * dx + dy * dy <= radius * radius;
    }
    public IReadOnlyList<FloorLayerView> Layers { get; set; } = Array.Empty<FloorLayerView>();
    public IReadOnlyList<HazardZone> Hazards { get; set; } = Array.Empty<HazardZone>();
    public MapDisplayOptions Options { get; set; } = new();
    public IReadOnlyList<ScreenshotInfo> Pins { get; set; } = Array.Empty<ScreenshotInfo>();
    public IReadOnlyList<QuestMarker> QuestMarkers { get; set; } = Array.Empty<QuestMarker>();
    /// <summary>Tracked task ids in the active mode/faction scope (supplied by the host).</summary>
    public HashSet<string> TrackedTaskIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Story map selection supplied by the host; empty hides story locations.</summary>
    public string SelectedStoryChapter { get; set; } = "";
    public string SelectedStoryObjective { get; set; } = "";
    /// <summary>Convenience tuple so the host updates both story filters together.</summary>
    public (string Chapter, string Objective) StorySelection
    {
        get => (SelectedStoryChapter, SelectedStoryObjective);
        set
        {
            SelectedStoryChapter = value.Chapter ?? "";
            SelectedStoryObjective = value.Objective ?? "";
        }
    }
    public ScreenshotInfo? ActivePin { get; set; }

    public event EventHandler<ScreenshotInfo>? PinClicked;
    /// <summary>Raised when the user clicks a quest marker on the map.</summary>
    public event EventHandler<QuestMarker>? MarkerClicked;
    /// <summary>A site point/area marker was clicked (carries its bundled photo names).</summary>
    public event EventHandler<SiteMarker>? SiteMarkerActivated;

    private readonly List<(QuestMarker Marker, Rect Box)> _markerHits = new();
    private readonly List<(SiteMarker Marker, Rect HitBox, Point[]? Polygon)> _siteHits = new();
    private readonly Dictionary<string, Bitmap?> _siteIconCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IBrush> _siteBrushes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IPen> _sitePens = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Rect> _siteLabelPlaced = new();
    private (double X, double Z, string Label)? _focusPin;
    /// <summary>
    /// Extra objective pins for a task jump: a single quest can have several
    /// zones on one map, so the view marks all of them and centres on the
    /// first. Each entry is labelled 1/2/3… in draw order.
    /// </summary>
    private List<(double X, double Z, string Label)>? _focusPins;
    public event EventHandler<(double X, double Z)>? CursorGameMoved;
    /// <summary>Raised after the zoom level changed, so the UI can update its label.</summary>
    public event EventHandler? ViewChanged;

    public void SetMap(MapDefinition? map, Bitmap? bitmap)
    {
        var changed = !ReferenceEquals(map, _map);
        _map = map;
        _bitmap = bitmap;
        // RenderTargetBitmaps hold native surfaces: clearing the slot without
        // Dispose leaked one 1400x700(-ish) mip per map switch (PickDrawBitmap
        // only disposes on the replace path, never here).
        if (!ReferenceEquals(_mipSource, bitmap))
        {
            _mipBitmap?.Dispose();
            _mipBitmap = null;
            _mipSource = null;
            _mipFactor = 1;
        }
        if (changed)
        {
            // Floor decks change with the layer combo, not just with the map;
            // the floor mip slot has to drop its stale source whenever the map
            // changes. A re-SetMap of the SAME map (the overlay does this on
            // every new screenshot) must NOT rebuild it, or every screenshot
            // pays a fresh RenderTargetBitmap while zoomed out. PickDrawBitmap
            // already rebuilds on a deck swap because the source reference
            // differs, so clearing only on map change is safe.
            if (_floorMipBitmap is not null)
            {
                _floorMipBitmap.Dispose();
                _floorMipBitmap = null;
            }
            _floorMipSource = null;
            _floorMipFactor = 1;
            _floorMipFailed = null;
            _mipFailed = null;
            _zoom = 1;
            _pan = default;
            // Raw portraits/icons are native surfaces too: clearing the map
            // without disposing them leaked one texture set per map switch.
            // Circle thumbnails derived from these are dealt with below; the
            // shared-raw case (rasterisation failure) is skipped there so the
            // same bitmap is never disposed twice.
            var rawSeen = new HashSet<Bitmap>();
            foreach (var b in _avatarCache.Values)
            {
                if (b is null || !rawSeen.Add(b)) continue;
                try { b.Dispose(); } catch { }
            }
            _avatarCache.Clear();
            // LoadCircle caches RenderTargetBitmaps (native surfaces). Only
            // dispose those: on the rasterisation-failure path the cached
            // value IS the raw bitmap shared with _avatarCache, and Avalonia
            // bitmaps double-free loudly.
            foreach (var b in _circleCache.Values)
                if (b is RenderTargetBitmap)
                    b.Dispose();
            _circleCache.Clear();
            _markerHits.Clear();
            _siteHits.Clear();
            foreach (var b in _siteIconCache.Values)
                if (b is not null) { try { b.Dispose(); } catch { } }
            _siteIconCache.Clear();
            _markerFloorMap = null;
            _lootFloors = null;
            _spawnFloors = null;
            _cacheFloors = null;
            _focusPin = null;
            _focusPins = null;
            Hazards = map?.Hazards ?? new List<HazardZone>();
            _hazardCache = null;
            _hazardCacheMap = null;
        }
        InvalidateVisual();
    }

    public void ResetView()
    {
        _zoom = 1;
        _pan = default;
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ZoomIn() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1.3);
    public void ZoomOut() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1 / 1.3);
    public void SetZoom(double zoom) => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), zoom / Math.Max(0.0001, _zoom));

    /// <summary>
    /// While dragging, bilinear sampling is indistinguishable from HighQuality
    /// but much cheaper for a 6-30 MP base image; restore the sharp filter when
    /// the gesture ends.
    /// </summary>
    private void SetInteractiveQuality(bool interactive) =>
        RenderOptions.SetBitmapInterpolationMode(this,
            interactive ? BitmapInterpolationMode.LowQuality : BitmapInterpolationMode.HighQuality);

    /// <summary>
    /// Screen point (control-relative) that <see cref="FocusOn"/> lands the game
    /// position on. The mini-map sets this to the mouse cursor after a wheel zoom
    /// so a fresh screenshot re-pins the player to the spot the user was looking
    /// at instead of snapping back to the middle. Null = control centre.
    /// </summary>
    public Point? FocusAnchor { get; set; }

    /// <summary>Center the view on a game position at the given zoom.</summary>
    public void FocusOn(double gameX, double gameZ, double zoom = 3.2)
    {
        if (_map is null || !_map.HasValidAffine || Bounds.Width <= 0) return;
        EnsureLayout();
        _zoom = Math.Clamp(zoom, 0.35, 32);
        var p = _map.GameToImage(gameX, gameZ);
        var scale = _fit * _zoom;
        var anchor = FocusAnchor ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        // Screen(p) = W/2 + (p - boxCentre)*scale + pan  =>  solve for pan.
        var box = FitBox();
        _pan = new Vector(
            anchor.X - Bounds.Width / 2 - (p.X - (box.X + box.Width / 2)) * scale,
            anchor.Y - Bounds.Height / 2 - (p.Y - (box.Y + box.Height / 2)) * scale);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Drop a labelled pin at a game position (task/story jump target). When
    /// <paramref name="focus"/> is set, the view is also centred on that spot at
    /// the standard jump zoom, so a jump is always one call.
    /// </summary>
    public void SetFocusPin(double gameX, double gameZ, string label, bool focus = false, double zoom = 3.2)
    {
        _focusPin = (gameX, gameZ, label ?? "");
        _focusPins = null;
        if (focus) FocusOn(gameX, gameZ, zoom);
        else InvalidateVisual();
    }

    /// <summary>
    /// Mark every objective zone of one jump at once. The view centres on the
    /// centroid of all pins and picks a zoom that fits the whole group, so a
    /// task with several far-apart points is readable in one jump.
    /// </summary>
    public void SetFocusPins(IReadOnlyList<(double X, double Z, string Label)> pins, double zoom = 0)
    {
        if (pins.Count == 0)
        {
            ClearFocusPin();
            return;
        }
        _focusPins = pins.ToList();
        _focusPin = (pins[0].X, pins[0].Z, pins[0].Label);

        // Centroid of the group (not the first point) so the whole group frames.
        var cx = pins.Average(p => p.X);
        var cz = pins.Average(p => p.Z);

        if (zoom <= 0 && _map is not null && _fit > 0 && Bounds.Width > 1 && Bounds.Height > 1)
        {
            // Largest half-extent from the centroid, in game metres.
            var spread = pins.Max(p => Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Z - cz) * (p.Z - cz)));
            spread = Math.Max(spread, 25.0);
            // pixels per metre at zoom 1 = _fit * |affine a|
            var pxPerMetre1 = Math.Abs(_map.Affine[0]) * _fit;
            if (pxPerMetre1 > 1e-9)
            {
                var targetPxPerMetre = (Math.Min(Bounds.Width, Bounds.Height) * 0.45) / spread;
                zoom = Math.Clamp(targetPxPerMetre / pxPerMetre1, 0.5, 12);
            }
            else
            {
                zoom = 3.2;
            }
        }
        if (zoom <= 0) zoom = 3.2;

        FocusOn(cx, cz, zoom);
    }

    public void ClearFocusPin()
    {
        if (_focusPin is null && _focusPins is null) return;
        _focusPin = null;
        _focusPins = null;
        InvalidateVisual();
    }

    /// <summary>Center on a game position while keeping the current zoom.</summary>
        /// <summary>The artwork rect the view fits, in image pixels.</summary>
    private Rect FitBox() => _map is null || !_map.HasContent
        ? new Rect(0, 0, _map?.Width ?? 1, _map?.Height ?? 1)
        : new Rect(_map.ContentMinX, _map.ContentMinZ,
            _map.ContentMaxX - _map.ContentMinX, _map.ContentMaxZ - _map.ContentMinZ);

    private void EnsureLayout()
    {
        if (_map is null || Bounds.Width <= 1 || Bounds.Height <= 1) return;
        // The round cut-out already insets the drawing by its own curvature, so
        // the extra pad only exists to keep the north/south arcs from touching
        // the artwork.
        var pad = Compact ? (CircularCutout ? 6 : 0) : 22;
        // Fit the drawn artwork, not the baked canvas: Icebreaker's hull fills a
        // fifth of its tile canvas, so fitting the canvas showed a tiny ship in
        // a black field.
        var box = FitBox();
        _fit = Math.Min((Bounds.Width - pad * 2) / Math.Max(1, box.Width),
                        (Bounds.Height - pad * 2) / Math.Max(1, box.Height));
        _fit = Math.Max(0.0001, _fit);
        _origin = new Point(
            Bounds.Width / 2 - (box.X + box.Width / 2) * Scale + _pan.X,
            Bounds.Height / 2 - (box.Y + box.Height / 2) * Scale + _pan.Y);
    }

    private double Scale => _fit * _zoom;

    private Point ImageToScreen(Point p) => new(_origin.X + p.X * Scale, _origin.Y + p.Y * Scale);

    private Point ScreenToImage(Point s) => new((s.X - _origin.X) / Scale, (s.Y - _origin.Y) / Scale);

    /// <summary>
    /// Draw only the part of <paramref name="bitmap"/> that lands inside the
    /// control. Avalonia still uploads the full texture, but the rasteriser no
    /// longer resamples 15-30 megapixels on every pan frame.
    /// </summary>
    private void DrawBitmapCropped(DrawingContext context, Bitmap bitmap, Rect dest)
    {
        var pixel = bitmap.PixelSize;
        if (pixel.Width <= 0 || pixel.Height <= 0 || dest.Width <= 0 || dest.Height <= 0) return;

        var visible = dest.Intersect(new Rect(Bounds.Size));
        if (visible.Width <= 0 || visible.Height <= 0) return;

        var sx = (visible.X - dest.X) / dest.Width * pixel.Width;
        var sy = (visible.Y - dest.Y) / dest.Height * pixel.Height;
        var sw = visible.Width / dest.Width * pixel.Width;
        var sh = visible.Height / dest.Height * pixel.Height;

        // Guard against sub-pixel rounding pushing the source rect past the edge.
        if (sx < 0) { sw += sx; sx = 0; }
        if (sy < 0) { sh += sy; sy = 0; }
        if (sx + sw > pixel.Width) sw = pixel.Width - sx;
        if (sy + sh > pixel.Height) sh = pixel.Height - sy;
        if (sw <= 0 || sh <= 0) return;

        var source = new Rect(sx, sy, sw, sh);
        context.DrawImage(bitmap, source, visible);
    }

    /// <summary>Memoised FormattedText: labels and marker captions were rebuilt
    /// (including glyph shaping) on every single frame.</summary>
    private FormattedText Text(string text, double size, IBrush brush)
    {
        var key = (text, Math.Round(size, 1), brush);
        if (_textCache.TryGetValue(key, out var cached)) return cached;
        var created = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            LabelTypeface, key.Item2, brush);
        // Keep the cache bounded; maps rarely have more than a few hundred
        // distinct labels, but zooming changes sizes constantly.
        if (_textCache.Count > 2048) _textCache.Clear();
        _textCache[key] = created;
        return created;
    }

    private Pen CachedPen(IBrush brush, double width)
    {
        var key = (brush, Math.Round(width, 2));
        if (_penCache.TryGetValue(key, out var pen)) return pen;
        if (_penCache.Count > 64) _penCache.Clear();
        pen = new Pen(brush, key.Item2);
        _penCache[key] = pen;
        return pen;
    }

    /// <summary>Diamond geometry of a given half-size, reused for every extract.</summary>
    private Geometry Diamond(double size)
    {
        var bucket = (int)Math.Round(size * 4);
        if (_diamondCache.TryGetValue(bucket, out var cached)) return cached;
        var s = bucket / 4.0;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(0, -s), true);
            g.LineTo(new Point(s, 0));
            g.LineTo(new Point(0, s));
            g.LineTo(new Point(-s, 0));
            g.EndFigure(true);
        }
        _diamondCache[bucket] = geometry;
        return geometry;
    }

    /// <summary>
    /// Pick the bitmap to sample for the current zoom. Above ~0.5 screen px per
    /// source px the native image is fine; below that the view is a downscale
    /// anyway, so hand the rasteriser a pre-shrunk copy built once and cached
    /// until the map changes. <paramref name="isFloor"/> selects the mip slot:
    /// base and floor overlay are cached separately so drawing a deck does not
    /// invalidate the base mip every frame.
    /// Floors follow the same single threshold as the base: a 5600x5300 deck is
    /// a 113 MB texture and sampling it full-size per drag frame is exactly the
    /// stutter this cache exists to prevent (the old "deep zoom may skip the
    /// mip" exemption made every non-ground floor lag while panning; the flicker
    /// it was added for came from the wrong return slot, fixed below).
    /// </summary>
    private const double MipBuildScale = 0.5;

    private Bitmap PickDrawBitmap(Bitmap source, bool isFloor = false)
    {
        if (Scale >= MipBuildScale) return source;

        var mipSource = isFloor ? _floorMipSource : _mipSource;
        var mipBitmap = isFloor ? _floorMipBitmap : _mipBitmap;
        var mipFactor = isFloor ? _floorMipFactor : _mipFactor;

        // Quantise to halves so the mip is rebuilt a couple of times per zoom
        // gesture instead of on every frame.
        var bucket = Scale < 0.25 ? 0.25 : 0.5;
        if (ReferenceEquals(mipSource, source) && mipBitmap is not null
            && Math.Abs(mipFactor - bucket) < 0.001)
            return mipBitmap;

        var w = Math.Max(1, (int)Math.Round(source.PixelSize.Width * bucket));
        var h = Math.Max(1, (int)Math.Round(source.PixelSize.Height * bucket));
        try
        {
            var rtb = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96));
            using (var ctx = rtb.CreateDrawingContext())
            {
                ctx.DrawImage(source,
                    new Rect(0, 0, source.PixelSize.Width, source.PixelSize.Height),
                    new Rect(0, 0, w, h));
            }
            if (isFloor)
            {
                _floorMipBitmap?.Dispose();
                _floorMipBitmap = rtb;
                _floorMipSource = source;
                _floorMipFactor = bucket;
            }
            else
            {
                _mipBitmap?.Dispose();
                _mipBitmap = rtb;
                _mipSource = source;
                _mipFactor = bucket;
            }
        }
        catch
        {
            // Mip build failed: fall back to the full image for THIS slot only,
            // and remember the failure so we do not retry every frame.
            if (isFloor) _floorMipFailed = source;
            else _mipFailed = source;
            return source;
        }
        return isFloor ? _floorMipBitmap! : _mipBitmap!;
    }

    /// <summary>Sources whose mip build failed — never retried.</summary>
    private Bitmap? _mipFailed;
    private Bitmap? _floorMipFailed;

    public override void Render(DrawingContext context)
    {
        // Round mini-map: fill + clip to the inscribed circle, then let the whole
        // existing draw path run inside that clip. Nothing below has to know
        // about the silhouette, and the square path is byte-for-byte the old
        // behaviour (no extra pushes, no extra passes).
        var circle = Compact && CircularCutout && Bounds.Width > 2 && Bounds.Height > 2;
        var cutout = circle ? CutoutRect() : default;

        // PushedState is a struct, so the "no clip" arm has to be nullable.
        using (circle ? context.PushGeometryClip(new EllipseGeometry(cutout))
                      : (DrawingContext.PushedState?)null)
        {
            if (circle) context.DrawEllipse(CompactBackground, null, cutout);
            else context.FillRectangle(Compact ? CompactBackground : CanvasBackground, new Rect(Bounds.Size));

            if (_map is null || _bitmap is null)
            {
                if (!Compact)
                {
                    var text = new FormattedText(
                        _map is null ? "选择一张地图" : "无法加载地图图片",
                        CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        LabelTypeface, 18, EmptyBrush);
                    context.DrawText(text, new Point((Bounds.Width - text.Width) / 2, (Bounds.Height - text.Height) / 2));
                }
                return;
            }

            EnsureLayout();
            _markerHits.Clear();
            _siteHits.Clear();
            _siteLabelPlaced.Clear();
            var dest = new Rect(_origin.X, _origin.Y, _map.Width * Scale, _map.Height * Scale);

            // Zoomed out, the viewport covers a small slice of a 5600 px bitmap and
            // the rasteriser re-samples the whole texture every drag frame. Drawing
            // a pre-shrunk copy keeps pixels identical but makes panning smooth.
            var floor = Layers.FirstOrDefault(l => l.Bitmap is not null);
            // Same "remember the failure, never retry" guard the floor slot uses:
            // without it a failing base mip rebuilt (and threw) on every frame.
            var baseBitmap = _mipFailed == _bitmap ? _bitmap : PickDrawBitmap(_bitmap);
            // Each site floor is a complete opaque sheet. Draw exactly one of
            // them: the base when the selected layer has no image, otherwise
            // only the selected overlay (never a dimmed base underneath).
            var floorBitmap = floor is null || _floorMipFailed == floor.Bitmap
                ? floor?.Bitmap
                : PickDrawBitmap(floor.Bitmap!, isFloor: true);

            if (floor is null)
                DrawBitmapCropped(context, baseBitmap, dest);
            else
                DrawBitmapCropped(context, floorBitmap!, dest);

            if (!Compact)
                context.DrawRectangle(null, BorderPen, dest);

            if (_map.Site is not null)
            {
                DrawSiteAreas(context);
                DrawSitePoints(context);
                // The floating mini-map also draws captions; its zoom gates,
                // width cap and stricter collision rules live in MapCanvas.
                DrawSiteLabels(context);
            }
            // Tracked task objectives stay an app layer on top of the static site map.
            if (Options.ShowQuestMarkers) DrawQuestMarkers(context);

            DrawFocusPin(context);
            DrawPins(context);
            DrawActivePlayer(context, large: !Compact);

            if (!Compact)
            {
                DrawScaleBar(context);
                DrawCompass(context);
            }
        }

        // The rim goes OUTSIDE the clip: a 1.5 px stroke centred on the clip edge
        // would otherwise be cut to its inner half.
        if (circle) context.DrawEllipse(null, CutoutRimPen, cutout);
    }

    // ------------------------------------------------------------------
    // markers

    /// <summary>Shared zoom gate for room-level markers (loot containers and
    /// buried caches). The value depends on the map: outdoor maps keep 4x
    /// (<see cref="MapDefinition.LootZoomGate"/>), small maps use 2x
    /// (<see cref="MapDefinition.LootZoomGateSmall"/>) because 4x there is
    /// already a full-screen close-up.</summary>
    private double LootGate => _map?.LootGate ?? MapDefinition.LootZoomGate;

    /// <summary>
    /// The overlay (Compact) squeezes the whole map into a small window, so icon
    /// sizes tuned against the main window's ~700 px map area dwarf the
    /// buildings there. Every marker class multiplies its side length by the
    /// canvas short side relative to that reference. Deep zoom still grows the
    /// icons through the zoom curve; this only fixes the overview footprint.
    /// </summary>
    private double CompactShrink =>
        !Compact ? 1.0
                 : Math.Clamp(Math.Min(Bounds.Width, Bounds.Height) / 700.0, 0.30, 1.0);

    /// <summary>
    /// Icon side length for a marker class. Pure sqrt(zoom) scaling only covers
    /// ~1:1.6 across the whole 0.35x–32x zoom range, so the old clamps kept
    /// icons near their full size even when the map itself shrank to a postage
    /// stamp — at fit-zoom the extract/transit glyphs dwarfed the buildings.
    /// This scales the base size with a gentler power of the zoom and caps it at
    /// the old upper bound: small zoom => clearly smaller glyphs, deep zoom =>
    /// same readable maximum as before.
    /// </summary>
    private double MarkerIcon(double baseSize, double maxSize, double minSize = 9)
        => Math.Clamp(baseSize * Math.Pow(_zoom, 0.45) * CompactShrink,
                      minSize * CompactShrink, maxSize);

    private bool ExtractVisible(ExtractPoint e) => e.Faction switch
    {
        "pmc" => Options.ShowPmcExtracts,
        "scav" => Options.ShowScavExtracts,
        "shared" => Options.ShowSharedExtracts,
        _ => true,
    };

    private void DrawExtracts(DrawingContext context)
    {
        if (_map is null || _zoom < 0.5) return;
        // Diamond fallback + artwork icon both follow the shared zoom curve.
        var size = Math.Clamp(4.0 * Math.Pow(_zoom, 0.45), 4.0, 11);
        var diamond = Diamond(size);
        var iconSide = MarkerIcon(17.0, 32, 10);
        foreach (var e in _map.Extracts)
        {
            if (!ExtractVisible(e)) continue;
            var s = Project(e.X, e.Z);
            if (!OnScreen(s, 40)) continue;

            var brush = e.Faction == "scav" ? ExtractScav : e.Faction == "shared" ? ExtractShared : ExtractPmc;
            var pen = e.Faction == "scav" ? ExtractScavPen : e.Faction == "shared" ? ExtractSharedPen : ExtractPmcPen;
            var icon = LoadCached("legend", e.Faction == "scav" ? "extract-scav"
                : e.Faction == "shared" ? "extract-shared" : "extract-pmc");
            if (icon is not null)
            {
                context.DrawImage(icon, new Rect(s.X - iconSide / 2, s.Y - iconSide / 2, iconSide, iconSide));
            }
            else
            {
                using (context.PushTransform(Matrix.CreateTranslation(s.X, s.Y)))
                    context.DrawGeometry(ExtractFill, pen, diamond);
            }

            // 小窗同样要能读出「这是什么撤离点」；字号略收一档适配 ~390px 画布。
            if (_zoom >= 1.15)
            {
                var fs = Compact ? 8.5 : 10.5;
                var label = Text(e.Name, fs, brush);
                var pos = new Point(s.X - label.Width / 2, s.Y + iconSide / 2 + 3);
                context.DrawText(Text(e.Name, fs, LabelShadow), new Point(pos.X + 1, pos.Y + 1));
                context.DrawText(label, pos);
            }
        }
    }

    private void DrawBosses(DrawingContext context)
    {
        if (_map is null || _zoom < 0.7) return;
        // ONE avatar per boss at its primary (densest) spawn; the translucent
        // circle is the roam range covering all raw points. A carpet of the
        // same portrait told nothing the circle doesn't show better.
        var placed = new List<Rect>();
        // Per-frame, not a field: a boss name must be drawn on every frame it
        // qualifies for, not only on the first one after the zoom crossed the
        // label gate (the old field set was never cleared, so the caption
        // vanished for the rest of the session).
        var labelled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var boss in _map.Bosses)
        {
            var pts = boss.Points;
            if (pts.Count == 0) continue;
            var primary = boss.Primary ?? pts[0];
            var cx = primary.X;
            var cz = primary.Z;
            var radiusGame = pts.Max(p => Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Z - cz) * (p.Z - cz)));
            // Range: cover all points, minimum 30 m (avatar-scale); cap at
            // 170 m so one stray upstream point can never paint a map blob.
            var rangeM = Math.Clamp(radiusGame, 30.0, 170.0);

            var centre = Project(cx, cz);
            if (!OnScreen(centre, 220)) continue;

            var mPerPx = Math.Abs(_map.Affine[0]);
            var rangePx = rangeM * mPerPx * Scale;
            context.DrawEllipse(BossHalo, BossRingPen, centre, rangePx, rangePx);

            // Avatar rides the circle centre.
            var r = Math.Clamp(9.0 * Math.Sqrt(_zoom), 9, 20);
            var avatar = LoadCircle("bosses", boss.AvatarSlug, (int)Math.Round(r * 2));
            if (avatar is not null)
            {
                var side = (int)Math.Round(r * 2);
                context.DrawImage(avatar, new Rect(0, 0, side, side),
                    new Rect(centre.X - r, centre.Y - r, r * 2, r * 2));
                context.DrawEllipse(null, BossRingPen, centre, r, r);
            }
            else
            {
                context.DrawEllipse(BossHalo, null, centre, r + 7, r + 7);
                context.DrawEllipse(BossBrush, BossEmptyPen, centre, r, r);
                var initial = string.IsNullOrEmpty(boss.Name) ? "?" : boss.Name[..1].ToUpperInvariant();
                var itxt = Text(initial, r, BossInitial);
                context.DrawText(itxt, new Point(centre.X - itxt.Width / 2, centre.Y - itxt.Height / 2));
            }

            if (Compact || _zoom < 0.85) continue;
            var showLabel = labelled.Add(boss.Mob);
            if (!showLabel) continue;
            var size = _zoom >= 1.7 ? 10.5 : 9;
            var txt = Text(BossLabel(boss), size, BossBrush);
            // The caption belongs NEXT TO the portrait, not outside the roam
            // ring: a wide ring (Kollontay's covers most of Streets) pushed the
            // name hundreds of pixels away, so "boss name + spawn chance" read
            // as an unrelated floating label.
            var gap = 4.0;
            var candidates = new[]
            {
                new Point(centre.X + r + gap, centre.Y - txt.Height / 2),              // right
                new Point(centre.X - r - gap - txt.Width, centre.Y - txt.Height / 2),  // left
                new Point(centre.X - txt.Width / 2, centre.Y + r + gap),               // below
                new Point(centre.X - txt.Width / 2, centre.Y - r - gap - txt.Height),  // above
            };
            var box = new Rect(candidates[0].X, candidates[0].Y, txt.Width + 2, txt.Height + 2);
            foreach (var cand in candidates)
            {
                var probe = new Rect(cand.X, cand.Y, txt.Width + 2, txt.Height + 2);
                if (!placed.Any(b => b.Intersects(probe)))
                {
                    box = probe;
                    break;
                }
            }
            placed.Add(box);
            var shadow = Text(BossLabel(boss), size, LabelShadow);
            context.DrawText(shadow, new Point(box.X + 1, box.Y + 1));
            context.DrawText(txt, new Point(box.X, box.Y));
        }
    }

    /// <summary>
    /// Boss caption: name plus the upstream spawn chance when the snapshot
    /// carries one (markers.json ships "chance" for every boss). The chance is
    /// the whole point of a spawn marker, so it rides on the label instead of
    /// hiding in a tooltip the canvas cannot show.
    /// </summary>
    private static string BossLabel(BossSpawn boss)
    {
        if (boss.Chance is <= 0 or > 1) return boss.Name;
        return $"{boss.Name} {boss.Chance * 100:0}%";
    }

    private static readonly IBrush CanvasBackground = Palette.Brush(Palette.HazardGlyph);
    private static readonly IBrush CompactBackground = Palette.Brush(Palette.CompactBg);

    private static readonly IBrush MinefieldFill = Palette.Brush(Palette.MinefieldFill);
    private static readonly IBrush MinefieldStroke = Palette.Brush(Palette.MinefieldStroke);
    private static readonly IBrush SniperFill = Palette.Brush(Palette.SniperFill);
    private static readonly IBrush SniperStroke = Palette.Brush(Palette.SniperStroke);
    private static readonly IBrush HazardFill = Palette.Brush(Palette.HazardFill);
    private static readonly IBrush HazardStroke = Palette.Brush(Palette.HazardStroke);
    private static readonly IBrush HazardGlyph = Palette.Brush(Palette.HazardGlyph);

    // Polygon outlines are cached in *image* coordinates (independent of pan
    // and zoom) and transformed at draw time. Rebuilding 330 StreamGeometry
    // objects on every frame was the main reason panning felt laggy.
    private List<(Geometry Geometry, IBrush Fill, IBrush Stroke)>? _hazardCache;
    private List<(double X, double Z)>? _hazardMarkers;
    private MapDefinition? _hazardCacheMap;

    private void DrawHazards(DrawingContext context)
    {
        if (_map is null || _zoom < 0.7) return;

        if (!ReferenceEquals(_hazardCacheMap, _map))
        {
            _hazardCache = new List<(Geometry, IBrush, IBrush)>();
            _hazardMarkers = new List<(double X, double Z)>();
            foreach (var zone in Hazards)
            {
                if (zone.Points.Count < 3) continue;

                if (HazardRules.IsAreaLevel(zone, _map))
                {
                    // Area-level trigger (e.g. the Labyrinth's 53 x 58 m box).
                    // A filled polygon here covers the whole map, so keep only
                    // a warning marker at its centre.
                    var cx = zone.Points.Average(p => p.X);
                    var cz = zone.Points.Average(p => p.Z);
                    _hazardMarkers.Add((cx, cz));
                    continue;
                }

                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    var first = _map.GameToImage(zone.Points[0].X, zone.Points[0].Z);
                    g.BeginFigure(new Point(first.X, first.Y), true);
                    for (var i = 1; i < zone.Points.Count; i++)
                    {
                        var p = _map.GameToImage(zone.Points[i].X, zone.Points[i].Z);
                        g.LineTo(new Point(p.X, p.Y));
                    }
                    g.EndFigure(true);
                }

                var (fill, stroke) = zone.Type switch
                {
                    "minefield" => (MinefieldFill, MinefieldStroke),
                    "sniper" => (SniperFill, SniperStroke),
                    _ => (HazardFill, HazardStroke),
                };
                _hazardCache.Add((geo, fill, stroke));
            }
            _hazardCacheMap = _map;
        }

        if (_hazardCache is null) return;

        using (context.PushTransform(Matrix.CreateScale(Scale, Scale) *
                                     Matrix.CreateTranslation(_origin.X, _origin.Y)))
        {
            foreach (var (geometry, fill, stroke) in _hazardCache)
                context.DrawGeometry(fill, CachedPen(stroke, 1.4 / Math.Max(0.0001, Scale)), geometry);
        }

        if (_hazardMarkers is null) return;
        foreach (var (x, z) in _hazardMarkers)
        {
            var s = Project(x, z);
            if (OnScreen(s, 30)) DrawHazardWarning(context, s);
        }
    }

    /// <summary>Small "!" badge used for hazards too large to draw as an area.</summary>
    private void DrawHazardWarning(DrawingContext context, Point s)
    {
        var r = Math.Clamp(6.5 * Math.Sqrt(_zoom), 5.5, 9.5);
        context.DrawEllipse(HazardStroke, CachedPen(HazardGlyph, 1.2), s, r, r);

        var bang = Text("!", r * 1.7, HazardGlyph);
        context.DrawText(bang, new Point(s.X - bang.Width / 2, s.Y - bang.Height / 2));

        if (_zoom < 1.15 || Compact) return;
        var label = Text("危险区", 10.5, HazardStroke);
        var pos = new Point(s.X - label.Width / 2, s.Y + r + 3);
        context.DrawText(Text("危险区", 10.5, LabelShadow), new Point(pos.X + 1, pos.Y + 1));
        context.DrawText(label, pos);
    }

    /// <summary>
    /// Resolve loot / spawn / cache markers to layers once per map, so the draw
    /// loops only compare an index. A re-SetMap of the same map (the overlay
    /// does this on every screenshot) keeps the arrays.
    /// </summary>
    private void EnsureMarkerFloors()
    {
        if (_map is null)
        {
            _markerFloorMap = null;
            _lootFloors = null;
            _spawnFloors = null;
            _cacheFloors = null;
            return;
        }
        if (ReferenceEquals(_markerFloorMap, _map)) return;
        _markerFloorMap = _map;
        _lootFloors = FloorPicker.ResolveMarkerLayers(_map.Layers, _map.Loot);
        _spawnFloors = FloorPicker.ResolveMarkerLayers(_map.Layers, _map.Spawns);
        _cacheFloors = FloorPicker.ResolveMarkerLayers(_map.Layers, _map.Caches);
    }

    /// <summary>
    /// Index of the deck currently drawn, or -1 when the whole map is shown.
    /// Read from <see cref="Layers"/> (the deck actually on screen) rather than
    /// the combo box, so markers and artwork swap in the same frame: the owner
    /// only replaces Layers after the floor bitmap has decoded.
    /// </summary>
    private int ActiveFloorIndex()
    {
        if (_map is null || Layers.Count != 1) return -1;
        return FloorPicker.IndexOfSelected(_map.Layers, Layers[0].Source);
    }

    private void DrawSpawns(DrawingContext context)
    {
        if (_map is null) return;
        // Every spawn point in the shipped data is a PMC spawn. Draw the same red
        // skull the legend row uses instead of the old 2–3.4 px ring, and keep it
        // visible at fit zoom: the layer is opt-in, so the icon is the point.
        var iconSide = MarkerIcon(16.0, 26, 10);
        var skull = LoadCached("legend", "spawn-pmc");
        EnsureMarkerFloors();
        var active = ActiveFloorIndex();
        for (var i = 0; i < _map.Spawns.Count; i++)
        {
            if (!FloorPicker.ShowsOnFloor(_spawnFloors, i, active)) continue;
            var sp = _map.Spawns[i];
            var s = Project(sp.X, sp.Z);
            if (!OnScreen(s, iconSide)) continue;
            if (skull is not null)
            {
                context.DrawImage(skull, new Rect(s.X - iconSide / 2, s.Y - iconSide / 2, iconSide, iconSide));
            }
            else
            {
                // Asset missing: keep a red marker rather than dropping the point.
                var r = Math.Clamp(2.2 * Math.Sqrt(_zoom), 2.0, 3.4);
                context.DrawEllipse(SpawnFill, SpawnPmcPen, s, r, r);
            }
        }
    }

    private void DrawTransits(DrawingContext context)
    {
        if (_map is null || _zoom < 0.5) return;
        // Same curve as extracts: tiny at overview zoom, full size when close.
        var iconSide = MarkerIcon(17.0, 30, 10);
        var transitIcon = LoadCached("legend", "transit");
        foreach (var t in _map.Transits)
        {
            var s = Project(t.X, t.Z);
            if (!OnScreen(s, 30)) continue;
            if (transitIcon is not null)
                context.DrawImage(transitIcon, new Rect(s.X - iconSide / 2, s.Y - iconSide / 2, iconSide, iconSide));
            else
                context.DrawRectangle(TransitFill, TransitPen,
                    new Rect(s.X - iconSide * 0.28, s.Y - iconSide * 0.28, iconSide * 0.56, iconSide * 0.56));

            if (_zoom < 1.1) continue;
            // 转移点名字在主图和悬浮窗都要显示（Compact 的聚落标签依然关闭）。
            // Dest stores the raw map key ("reserve") - print the localized
            // name so the label matches every other map reference.
            var dest = MapNames.Display(t.Dest);
            var fs = Compact ? 8.5 : 10;
            var label = Text(dest, fs, TransitBrush);
            var pos = new Point(s.X - label.Width / 2, s.Y + iconSide / 2 + 3);
            context.DrawText(Text(dest, fs, LabelShadow), new Point(pos.X + 1, pos.Y + 1));
            context.DrawText(label, pos);
        }
    }

    /// <summary>
    /// BTR taxi stops (BTR 站点). A wheel glyph: ring plus three spokes, so it
    /// reads apart from the transit square at a glance.
    /// </summary>
    private void DrawBtrs(DrawingContext context)
    {
        if (_map is null || _map.Btrs.Count == 0 || _zoom < 0.5) return;
        // Same curve as extracts/transits: shrinks with the overview zoom.
        var iconSide = MarkerIcon(19.0, 30, 11);
        var btrIcon = LoadCached("legend", "btr-model");
        // 站点名字主图与悬浮窗都显示（与撤离点/转移点一致）。
        var showLabel = _zoom >= 1.1;
        var labelFs = Compact ? 8.5 : 10;
        foreach (var stop in _map.Btrs)
        {
            var s = Project(stop.X, stop.Z);
            if (!OnScreen(s, 30)) continue;

            // Bare icon (same artwork as the legend row); no backing ring —
            // the transit-coloured halo around it read as a highlight that
            // wasn't asked for.
            if (btrIcon is not null)
            {
                context.DrawImage(btrIcon, new Rect(s.X - iconSide / 2, s.Y - iconSide / 2, iconSide, iconSide));
            }
            else
            {
                // Fallback wheel glyph when the artwork is missing.
                var r = Math.Clamp(6.0 * Math.Sqrt(_zoom), 5.5, 10);
                context.DrawEllipse(TransitFill, TransitPen, s, r, r);
                context.DrawLine(TransitPen, s, new Point(s.X + r * 0.7, s.Y - r * 0.4));
                context.DrawLine(TransitPen, s, new Point(s.X - r * 0.7, s.Y - r * 0.4));
                context.DrawLine(TransitPen, s, new Point(s.X, s.Y + r * 0.8));
            }

            if (!showLabel) continue;
            var label = Text(stop.Name, labelFs, TransitBrush);
            var pos = new Point(s.X - label.Width / 2, s.Y + iconSide / 2 + 3);
            context.DrawText(Text(stop.Name, labelFs, LabelShadow), new Point(pos.X + 1, pos.Y + 1));
            context.DrawText(label, pos);
        }
    }

    /// <summary>
    /// Loot container markers (物资点). Sourced from tarkov.dev's lootContainer
    /// table; each kind (weapon-box, safe, jacket, drawer, medcase, ...) has its
    /// own colour and can be switched off individually from the legend.
    /// Only rendered from the map's loot gate on (4x outdoors, 2x on small
    /// maps): at smaller scales the icons always clotted into noise no matter
    /// how they were thinned, so they stay hidden entirely until the user is
    /// close enough for room-level reading.
    /// </summary>
    private void DrawLoot(DrawingContext context)
    {
        if (_map is null || _map.Loot.Count == 0) return;
        if (_zoom < LootGate) return;

        // Same artwork the legend rows use, so what you toggle is what you see.
        var iconSide = Math.Clamp(16.0 * Math.Sqrt(_zoom), 13, 22);

        // Kind→bitmap resolved once per frame through a reusable field: Streets
        // alone carries 6000+ containers over ~20 kinds, and allocating (plus
        // growing) a fresh dictionary on every pan frame was pure GC churn.
        var iconCache = _lootIconCache;
        iconCache.Clear();
        EnsureMarkerFloors();
        var active = ActiveFloorIndex();
        for (var i = 0; i < _map.Loot.Count; i++)
        {
            if (!FloorPicker.ShowsOnFloor(_lootFloors, i, active)) continue;
            var item = _map.Loot[i];
            var s = Project(item.X, item.Z);
            if (!OnScreen(s, 20)) continue;

            if (!iconCache.TryGetValue(item.Kind, out var icon))
            {
                icon = LoadCached("legend", LootKindIconFor(item.Kind));
                iconCache[item.Kind] = icon;
            }
            if (icon is not null)
            {
                context.DrawImage(icon, new Rect(s.X - iconSide / 2, s.Y - iconSide / 2, iconSide, iconSide));
            }
            else
            {
                context.DrawEllipse(LootBrushFor(item.Kind),
                    CachedPen(MarkerShadow, 1.2), s, iconSide * 0.3, iconSide * 0.3);
            }
        }
    }

    /// <summary>Legend icon stem per loot kind — mirrors MainWindow.LootKindIcon
    /// (kept in sync by datacheck: every stem must exist in Assets/legend).</summary>
    private static string LootKindIconFor(string kind) => kind switch
    {
        "duffle-bag" => "loot-duffle-bag",
        "drawer" or "filing-cabinet" => "loot-drawer",
        "weapon-box" or "weapon-rack" or "plastic-suitcase" => "loot-weapon-box",
        "toolbox" => "loot-toolbox",
        "jacket" => "loot-jacket",
        "pc-block" => "loot-pc-block",
        "grenade-box" => "loot-grenade-box",
        "dead-scav" or "civilian-body" or "scav-body" or "lab-technician-body" or "pmc-body" => "loot-dead-scav",
        "technical-supply-crate" => "loot-technical-crate",
        "medical-supply-crate" => "loot-medical-crate",
        "medcase" or "medbag" => "loot-medbox",
        "safe" or "bank-safe" or "cash-register" or "bank-cash-register" => "loot-safe",
        "ration-supply-crate" => "loot-ration-crate",
        "wooden-crate" or "wooden-ammo-box" => "loot-ammo-box",
        "shturmans-stash" => "boss-shturman",
        _ => "loot-toolbox",
    };

    /// <summary>Fill colour per loot container kind (stable, distinguishable).</summary>
    public static IBrush LootBrushFor(string kind) => kind switch
    {
        "weapon-box" or "weapon-rack" => Palette.Brush(Palette.LootWeapon),
        "jacket" => Palette.Brush(Palette.LootJacket),
        "drawer" or "filing-cabinet" => Palette.Brush(Palette.LootDrawer),
        "safe" or "bank-safe" => Palette.Brush(Palette.LootSafe),
        "medcase" or "medbag" => Palette.Brush(Palette.LootMedical),
        "toolbox" => Palette.Brush(Palette.LootTool),
        "wooden-crate" or "wooden-ammo-box" => Palette.Brush(Palette.LootCrate),
        "dead-scav" or "civilian-body" or "pmc-body" => Palette.Brush(Palette.LootBody),
        _ => Palette.Brush(Palette.LootOther),
    };

    /// <summary>
    /// Buried stash spots (物资埋藏点). Same ammo-box artwork as the legend row
    /// (the amber ring was dropped: it doubled the marker's footprint and made
    /// caches shout over every other icon).
    /// Shares the loot zoom gate: caches are room-level detail too, and a field
    /// of 60+ amber boxes at fit-zoom was noise.
    /// </summary>
    private void DrawCaches(DrawingContext context)
    {
        if (_map is null) return;
        if (_zoom < LootGate) return;
        if (_map.Caches.Count == 0) return;

        // Match the loot-container icon size (16 * sqrt(zoom)) so caches don't
        // read as a bigger class of marker than regular loot.
        var iconSide = Math.Clamp(16.0 * Math.Sqrt(_zoom), 13, 22);
        var cacheIcon = LoadCached("legend", "loot-ammo-box");
        var showLabel = !Compact;   // gate is already a close-up: always readable there
        EnsureMarkerFloors();
        var active = ActiveFloorIndex();
        for (var i = 0; i < _map.Caches.Count; i++)
        {
            if (!FloorPicker.ShowsOnFloor(_cacheFloors, i, active)) continue;
            var c = _map.Caches[i];
            var s = Project(c.X, c.Z);
            if (!OnScreen(s, 24)) continue;

            if (cacheIcon is not null)
            {
                context.DrawImage(cacheIcon, new Rect(s.X - iconSide / 2, s.Y - iconSide / 2, iconSide, iconSide));
            }
            else
            {
                var r = Math.Clamp(5.2 * Math.Sqrt(_zoom), 4.5, 9);
                context.DrawEllipse(CacheFill, CachePen, s, r, r);
                context.DrawLine(CachePen,
                    new Point(s.X - r * 0.45, s.Y + r * 0.45),
                    new Point(s.X + r * 0.45, s.Y - r * 0.45));
            }

            if (!showLabel) continue;
            var cacheLabel = Text("埋藏点", 9.5, CacheStroke);
            var pos = new Point(s.X - cacheLabel.Width / 2, s.Y + iconSide / 2 + 3);
            context.DrawText(Text("埋藏点", 9.5, LabelShadow), new Point(pos.X + 1, pos.Y + 1));
            context.DrawText(cacheLabel, pos);
        }
    }

    /// <summary>
    /// Puzzle items (解谜道具). Always drawn: they are the main reason to open
    /// the Labyrinth map. Labels are de-overlapped, because dozens of identical
    /// "钥匙"/"布偶" captions stacked into an unreadable block otherwise.
    /// </summary>
    private void DrawPois(DrawingContext context)
    {
        if (_map is null || _map.Pois.Count == 0 || !Options.ShowPois) return;

        var iconSide = MarkerIcon(15.0, 26, 9);
        var placed = new List<Rect>();
        var showLabel = !Compact && _zoom >= 0.85;
        // Same artwork per kind as the legend's 道具 rows.
        var iconCache = new Dictionary<string, Bitmap?>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in _map.Pois)
        {
            var s = Project(p.X, p.Z);
            if (!OnScreen(s, 30)) continue;

            if (!iconCache.TryGetValue(p.Kind, out var icon))
            {
                icon = LoadCached("legend", PoiKindIconFor(p.Kind));
                iconCache[p.Kind] = icon;
            }
            if (icon is not null)
            {
                context.DrawImage(icon, new Rect(s.X - iconSide / 2, s.Y - iconSide / 2, iconSide, iconSide));
            }
            else
            {
                context.DrawEllipse(CacheFill, CachePen, s, iconSide * 0.3, iconSide * 0.3);
                context.DrawLine(CachePen, new Point(s.X - iconSide * 0.3, s.Y), new Point(s.X + iconSide * 0.3, s.Y));
                context.DrawLine(CachePen, new Point(s.X, s.Y - iconSide * 0.3), new Point(s.X, s.Y + iconSide * 0.3));
            }

            if (!showLabel || string.IsNullOrWhiteSpace(p.Text)) continue;

            var label = Text(p.Text, 10, CacheStroke);
            var pos = new Point(s.X - label.Width / 2, s.Y + iconSide / 2 + 2);
            var box = new Rect(pos.X - 2, pos.Y - 1, label.Width + 4, label.Height + 2);
            // Skip captions that would collide with one already drawn this
            // frame; the icon dot still marks the item.
            if (placed.Any(q => q.Intersects(box))) continue;
            placed.Add(box);

            context.DrawText(Text(p.Text, 10, LabelShadow), new Point(pos.X + 1, pos.Y + 1));
            context.DrawText(label, pos);
        }
    }

    /// <summary>Legend icon stem per POI kind — mirrors MainWindow.PoiKindIcon.</summary>
    private static string PoiKindIconFor(string kind) => kind switch
    {
        "钥匙" => "key-cultist-1",
        "解除陷阱" => "lock",
        "喷灯" or "阀门手轮" => "loot-toolbox",
        _ => "lock",
    };

    private void DrawQuestMarkers(DrawingContext context)
    {
        if (_map is null || QuestMarkers.Count == 0) return;

        // Tracked tasks only — a handful of markers at most — so the avatar is
        // drawn at every zoom ("常驻") instead of degrading to a dot when the
        // user zooms out and losing the task on the map.
        var radius = Compact ? 11.0 : Math.Clamp(11 * Math.Sqrt(_zoom), 10, 16);
        // Task names ride along with the avatar from the moment the avatar is
        // drawn — a bare portrait does not tell the user WHICH task it marks.
        // At far zoom the names stack into noise, so keep those gated. The
        // overlay is hit-test-invisible and has no tooltip, so it needs the
        // caption even more than the main map; it just uses a smaller size.
        // The mini-map also gates task names by its own zoom: below the gate the
        // avatars stay, avoiding a wall of overlapping captions at overview.
        var showName = Compact
            ? _zoom >= CompactLabelRules.TaskNameMinZoom
            : _zoom >= 0.55;
        var seen = new HashSet<(string Quest, int X, int Y)>();
        foreach (var marker in QuestMarkers)
        {
            var s = Project(marker.X, marker.Z);
            if (!OnScreen(s, 70)) continue;

            // The same quest often has several objectives at the same spot.
            if (!seen.Add((marker.QuestId, (int)Math.Round(s.X / 4), (int)Math.Round(s.Y / 4))))
                continue;

            _markerHits.Add((marker, new Rect(s.X - radius, s.Y - radius, radius * 2, radius * 2)));

            context.DrawEllipse(MarkerShadow, null, new Point(s.X + 1, s.Y + 2), radius + 1, radius + 1);
            context.DrawEllipse(QuestMarkerFill, QuestMarkerPen, s, radius, radius);

            var avatar = LoadCircle("traders", marker.TraderSlug, (int)Math.Round((radius - 2) * 2));
            if (avatar is not null)
            {
                var side = (int)Math.Round((radius - 2) * 2);
                var rect = new Rect(s.X - radius + 2, s.Y - radius + 2, radius * 2 - 4, radius * 2 - 4);
                context.DrawImage(avatar, new Rect(0, 0, side, side), rect);
            }
            else
            {
                var initial = string.IsNullOrEmpty(marker.TraderName) ? "?" : marker.TraderName[..1].ToUpperInvariant();
                var txt = Text(initial, radius, BossInitial);
                context.DrawText(txt, new Point(s.X - txt.Width / 2, s.Y - txt.Height / 2));
            }

            if (showName)
            {
                DrawQuestMarkerName(context, marker.QuestName, s, radius, marker);
            }
        }
    }

    /// <summary>
    /// Caption beside a task pin. The main map has room for the full title; the
    /// overlay squeezes the whole map into ~260-390 px, so it uses a smaller
    /// size, clips long titles, and flips to the left of the pin when the right
    /// edge would cut the text off.
    /// </summary>
    private void DrawQuestMarkerName(DrawingContext context, string name, Point s, double radius,
        QuestMarker? questOwner = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return;

        var size = Compact ? CompactLabelRules.TaskCaptionFontSize : 10.5;
        if (Compact)
        {
            DrawCompactQuestMarkerName(context, name, s, radius, size, questOwner);
            return;
        }
        // A compact window is narrow; without a cap one long title spans most
        // of the map and hides the pins it should be annotating.
        var txt = Text(name, size, QuestLabelBrush);

        var gap = radius + 4;
        var x = s.X + gap;
        var pos = new Point(x, s.Y - txt.Height / 2);

        context.DrawText(Text(name, size, LabelShadow), new Point(pos.X + 1, pos.Y + 1));
        context.DrawText(txt, pos);
    }

    /// <summary>
    /// Legacy (no site point) tracked-task caption on the mini-map: truncate to
    /// the mini-map width budget, then try right / left / below / above of the
    /// avatar and skip when every candidate would collide or leave the cut-out.
    /// Never let the caption sit on a pin, a site caption or another name.
    /// </summary>
    private void DrawCompactQuestMarkerName(DrawingContext context, string name, Point s,
        double radius, double size, QuestMarker? questOwner)
    {
        if (!Compact || _zoom < CompactLabelRules.TaskNameMinZoom) return;
        var maxText = CompactLabelRules.MaxCaptionWidth(true, Bounds.Width) - 8;
        var label = ShortenToWidth(name, size, maxText);
        var txt = Text(label, size, QuestLabelBrush);
        var w = txt.Width + 4;
        var th = txt.Height + 2;
        var gap = radius + 5;
        var candidates = new[]
        {
            new Point(s.X + gap, s.Y - txt.Height / 2),
            new Point(s.X - gap - txt.Width, s.Y - txt.Height / 2),
            new Point(s.X - txt.Width / 2, s.Y + gap),
            new Point(s.X - txt.Width / 2, s.Y - gap - txt.Height),
        };
        foreach (var pos in candidates)
        {
            var box = new Rect(pos.X - 2, pos.Y - 1, w, th);
            if (CompactChipBlocked(box, questOwner: questOwner)) continue;
            _siteLabelPlaced.Add(box);
            // A small dark back plate keeps the fallback name readable on the
            // bright/dark artwork just like the site task chips.
            context.DrawRectangle(SiteFill("#0E0F10", 0xCC, "#0E0F10"),
                SitePen("#D6A84B", "#D6A84B", 190),
                new RoundedRect(new Rect(pos.X - 2, pos.Y - 1, w, th), 2));
            context.DrawText(txt, pos);
            return;
        }
    }

    /// <summary>
    /// Trim a title until it fits <paramref name="maxWidth"/> at the given font
    /// size, appending an ellipsis. Measures with the same memoised FormattedText
    /// the caller draws with, so the two never disagree. Titles that already fit
    /// return uncut without any allocation beyond the single measure.
    /// </summary>
    private string ShortenToWidth(string text, double size, double maxWidth)
    {
        if (!double.IsFinite(maxWidth) || maxWidth <= 0) return text;
        if (text.Length <= 1) return text;
        if (Text(text, size, QuestLabelBrush).Width <= maxWidth) return text;

        var lo = 1;
        var hi = text.Length;
        // Binary search the longest prefix that still fits with the ellipsis.
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (Text(text[..mid] + "…", size, QuestLabelBrush).Width <= maxWidth) lo = mid;
            else hi = mid - 1;
        }
        return text[..lo] + "…";
    }

    /// <summary>Load a portrait from Assets/{folder}/{slug}.png, memoised.</summary>
    private Bitmap? LoadCached(string folder, string slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        var key = folder + "/" + slug;
        if (_avatarCache.TryGetValue(key, out var cached)) return cached;
        Bitmap? bmp = null;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", folder, slug + ".png");
            if (File.Exists(path))
            {
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                bmp = new Bitmap(stream);
            }
        }
        catch
        {
            bmp = null;
        }
        _avatarCache[key] = bmp;
        return bmp;
    }

    /// <summary>
    /// Circular avatar thumbnail, rasterised once per (slug, pixel size). This
    /// replaces a geometry clip layer per boss/marker per frame.
    /// </summary>
    private Bitmap? LoadCircle(string folder, string slug, int pixelSize)
    {
        if (string.IsNullOrWhiteSpace(slug) || pixelSize <= 0) return null;
        pixelSize = Math.Clamp(pixelSize, 8, 96);
        var key = (folder, slug, pixelSize);
        if (_circleCache.TryGetValue(key, out var cached)) return cached;

        var source = LoadCached(folder, slug);
        if (source is null)
        {
            _circleCache[key] = null;
            return null;
        }

        Bitmap circle;
        try
        {
            var target = new RenderTargetBitmap(new PixelSize(pixelSize, pixelSize), new Vector(96, 96));
            using (var ctx = target.CreateDrawingContext())
            {
                using (ctx.PushGeometryClip(new EllipseGeometry(new Rect(0, 0, pixelSize, pixelSize))))
                {
                    ctx.DrawImage(source,
                        new Rect(0, 0, source.PixelSize.Width, source.PixelSize.Height),
                        new Rect(0, 0, pixelSize, pixelSize));
                }
            }
            circle = target;
        }
        catch
        {
            circle = source;
        }

        _circleCache[key] = circle;
        return circle;
    }

    // ------------------------------------------------------------------
    // eftarkov site layer: real category icons, site colours, polygons
    // ------------------------------------------------------------------

    private bool SiteVisible(SiteMarker m) => SiteMarkerRules.IsVisible(
        m, Options.HiddenCategoryIds, TrackedTaskIds, Options.ShowQuestMarkers,
        SelectedStoryChapter, SelectedStoryObjective, Options.QuestMode);

    /// <summary>Deck key of the baked layer actually on screen, or null for a whole-map view.</summary>
    private string? ActiveSiteFloorKey()
    {
        var active = ActiveFloorIndex();
        return active < 0 ? null : _map?.Layers.ElementAtOrDefault(active)?.FloorKey;
    }

    private bool SiteIsOtherFloor(string floor) =>
        SiteMarkerRules.IsOtherFloor(floor, ActiveSiteFloorKey());

    private Bitmap? LoadSiteIcon(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        var name = Path.GetFileName(file);
        if (_siteIconCache.TryGetValue(name, out var cached)) return cached;
        Bitmap? bmp = null;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "mapicons", name);
            if (File.Exists(path))
            {
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                bmp = new Bitmap(stream);
            }
        }
        catch { bmp = null; }
        _siteIconCache[name] = bmp;
        return bmp;
    }

    private static Color SiteColor(string? text, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            try { return Color.Parse(text); } catch { }
        }
        try { return Color.Parse(fallback); } catch { return Color.FromRgb(0xf5, 0x9e, 0x0b); }
    }

    private IBrush SiteFill(string? hex, byte alpha, string fallback)
    {
        var key = (hex ?? string.Empty) + "|fill|" + alpha;
        if (_siteBrushes.TryGetValue(key, out var b)) return b;
        var c = SiteColor(hex, fallback);
        var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        _siteBrushes[key] = brush;
        return brush;
    }

    private IPen SitePen(string? hex, string fallback, byte alpha = 235)
    {
        var key = (hex ?? string.Empty) + "|pen|" + alpha + "|" + (Compact ? "c" : "n");
        if (_sitePens.TryGetValue(key, out var p)) return p;
        var c = SiteColor(hex, fallback);
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)), Compact ? 1.15 : 1.9)
        { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round };
        _sitePens[key] = pen;
        return pen;
    }

    private static readonly IBrush SiteOutline = Brushes.White;
    private IPen? _siteOutlinePen;
    private IPen SiteOutlinePen => _siteOutlinePen ??= new Pen(SiteOutline, 1.6)
        { LineJoin = PenLineJoin.Round, LineCap = PenLineCap.Round };

    private StreamGeometry? BuildSitePolygon(List<List<double>>? area, out Point[] points)
    {
        points = Array.Empty<Point>();
        if (area is null || area.Count < 3 || _map is null) return null;
        var pts = new List<Point>(area.Count);
        foreach (var pair in area)
        {
            if (pair is null || pair.Count < 2) continue;
            var x = pair[0]; var y = pair[1];
            if (!double.IsFinite(x) || !double.IsFinite(y)) continue;
            pts.Add(ImageToScreen(new Point(x, y)));
        }
        if (pts.Count < 3) return null;
        // Screen-space polygon: any point outside the viewport just clips naturally.
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(pts[0], true);
            for (var i = 1; i < pts.Count; i++) g.LineTo(pts[i]);
            g.EndFigure(true);
        }
        points = pts.ToArray();
        return geo;
    }

    private void DrawSiteAreas(DrawingContext context)
    {
        if (_map?.Site is not { } site) return;
        // Off-floor geometry stays visible but subdued, beneath the selected
        // deck. One shape at a time: the polygon and any attached regions each
        // carry their own floor, so they can straddle two floors.
        for (var otherPass = true; ; otherPass = false)
        {
            foreach (var m in site.Markers)
            {
                if (!m.IsArea || !SiteVisible(m) || SiteIsOtherFloor(m.Floor) != otherPass) continue;
                var geo = BuildSitePolygon(m.Area, out var points);
                if (geo is null) continue;
                var color = string.IsNullOrWhiteSpace(m.Color) ? "#f59e0b" : m.Color;
                DrawSiteAreaShape(context, geo, color, "#f59e0b", 52, 235, otherPass);
                var box = new Rect(points.Min(p => p.X), points.Min(p => p.Y),
                    points.Max(p => p.X) - points.Min(p => p.X), points.Max(p => p.Y) - points.Min(p => p.Y));
                _siteHits.Add((m, box, points));
                if (m.Attached is not { Count: > 0 }) continue;
                foreach (var a in m.Attached)
                {
                    if (SiteIsOtherFloor(a.Floor) != otherPass) continue;
                    var ag = BuildSitePolygon(a.Area, out _);
                    if (ag is null) continue;
                    var ac = string.IsNullOrWhiteSpace(a.Color) ? "#f50a0a" : a.Color;
                    DrawSiteAreaShape(context, ag, ac, "#f50a0a", 44, 225, otherPass);
                }
            }
            if (!otherPass) break;
        }
    }

    private void DrawSiteAreaShape(DrawingContext context, StreamGeometry geo, string color,
        string fallback, byte fillAlpha, byte strokeAlpha, bool dimmed)
    {
        using (context.PushOpacity(dimmed ? SiteMarkerRules.OtherFloorOpacity : 1.0))
            context.DrawGeometry(SiteFill(color, fillAlpha, fallback), SitePen(color, fallback, strokeAlpha), geo);
    }

    private void DrawSitePoints(DrawingContext context)
    {
        if (_map?.Site is not { } site) return;
        for (var otherPass = true; ; otherPass = false)
        {
            foreach (var m in site.Markers)
            {
                if (m.IsLabel || !SiteVisible(m) || SiteIsOtherFloor(m.Floor) != otherPass) continue;
                var s = ImageToScreen(new Point(m.Px, m.Py));
                var h = MarkerIcon(26.0, 42.0, 12.0);
                var R = h * 0.40;
                if (!OnScreen(s, h + 8)) continue;
                var cx = s.X; var cy = s.Y - h + R;
                // A boss site is a whole spawn AREA, not just its centroid;
                // keep the polygon/zone underneath (drawn by DrawSiteAreas),
                // and place the face at the area anchor.
                var isBoss = !string.IsNullOrWhiteSpace(m.Boss);
                var isTask = !string.IsNullOrWhiteSpace(m.TaskId);
                var portrait = isBoss ? LoadCircle("bosses", m.Boss, (int)Math.Round(R * 2.25))
                    : isTask ? LoadCircle("traders", m.Trader, (int)Math.Round(R * 2.25))
                    : null;
                if (isBoss || isTask)
                {
                    // A portrait is already a recognisable pin: no location-pin
                    // roof on top of it, just a ring + soft shadow so the boss
                    // or the task giver's face is what the eye lands on.
                    using (context.PushOpacity(otherPass ? SiteMarkerRules.OtherFloorOpacity : 1.0))
                    {
                        if (portrait is not null)
                        {
                            var pr = R * 1.16;
                            var shadow = isBoss
                                ? (m.Boss == "black-division-icebreaker" ? "#8F242D" : "#8F1D17")
                                : "#8F28341F";
                            var ring = isBoss ? "#E8A59D" : "#F0D6A84B";
                            context.DrawEllipse(SiteFill(shadow, 0xCC, "#8F1D17"), null, new Point(cx + 1, cy + 1.5), pr + 1.5, pr + 1.5);
                            context.DrawImage(portrait, new Rect(0, 0, portrait.PixelSize.Width, portrait.PixelSize.Height),
                                new Rect(cx - pr, cy - pr, pr * 2, pr * 2));
                            context.DrawEllipse(null, SitePen(ring, "#E8EDF2", 248), new Point(cx, cy), pr, pr);
                        }
                        else
                        {
                            // No artwork bundled for this id: keep a readable
                            // claimable mark, never silently drop the marker.
                            context.DrawEllipse(BossHalo, SiteOutlinePen, new Point(cx, cy), R, R);
                            var initial = (isBoss ? m.Title : "任务").Trim();
                            var fallback = Text(initial.Length > 0 ? initial[..1].ToUpperInvariant() : "?", R, BossInitial);
                            context.DrawText(fallback, new Point(cx - fallback.Width / 2, cy - fallback.Height / 2));
                        }
                    }
                    _siteHits.Add((m, new Rect(cx - R * 1.16 - 3, cy - R * 1.16 - 3,
                        R * 2.32 + 6, R * 2.32 + 6), null));
                    continue;
                }
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(s, true);
                    g.CubicBezierTo(new Point(cx - R * 0.65, s.Y - h * 0.28), new Point(cx - R, cy + R * 0.72), new Point(cx - R, cy));
                    g.ArcTo(new Point(cx + R, cy), new Size(R, R), 0, false, SweepDirection.Clockwise, true);
                    g.CubicBezierTo(new Point(cx + R, cy + R * 0.72), new Point(cx + R * 0.65, s.Y - h * 0.28), s);
                    g.EndFigure(true);
                }
                var color = string.IsNullOrWhiteSpace(m.Color) ? "#f59e0b" : m.Color;
                using (context.PushOpacity(otherPass ? SiteMarkerRules.OtherFloorOpacity : 1.0))
                {
                    context.DrawGeometry(SiteFill(color, 255, "#f59e0b"), SiteOutlinePen, geo);
                    var icon = LoadSiteIcon(m.Icon);
                    if (icon is not null)
                    {
                        var side = R * 1.22;
                        context.DrawImage(icon, new Rect(cx - side / 2, cy - side / 2, side, side));
                    }
                    else
                    {
                        context.DrawEllipse(SiteOutline, null, new Point(cx, cy), R * 0.30, R * 0.30);
                    }
                }
                _siteHits.Add((m, new Rect(cx - R - 2, s.Y - h - 2, R * 2 + 4, h + 4), null));
            }
            if (!otherPass) break;
        }
    }

    private void DrawSiteLabels(DrawingContext context)
    {
        if (_map?.Site is not { } site) return;
        _siteLabelPlaced.Clear();
        var showTaskNames = CompactLabelRules.ShowsTaskNames(Compact, _zoom);
        var showExitNames = CompactLabelRules.ShowsExitNames(Compact, _zoom);
        var showMapCaptions = CompactLabelRules.ShowsMapCaptions(Compact, _zoom)
            && Options.ShowLabels;

        // On the mini-map, navigation captions (extract/transit/task names)
        // get first pick of the tiny cut-out. Geographic captions fill only
        // the space they leave. The main map keeps its original order.
        if (Compact)
        {
            if (showExitNames) DrawExitNames(context, site);
            if (showTaskNames) DrawTaskNames(context, site);
        }

        // Place the current floor's captions first so a dimmed other-floor
        // caption cannot push them out; draw the dimmed ones underneath.
        var activeLabels = new List<(SiteMarker Label, string Caption, FormattedText Text, Point Position)>();
        var dimmedLabels = new List<(SiteMarker Label, string Caption, FormattedText Text, Point Position)>();
        for (var otherPass = false; showMapCaptions; otherPass = true)
        {
            // Mini-map shows only the active floor's geographic captions
            // (other-floor pins stay dimmed), so two decks of names never
            // stack in a tiny window.
            if (!CompactLabelRules.ShowsFloorPass(Compact, otherPass, navigationCaption: false)) break;
            foreach (var label in site.Markers)
            {
                if (!label.IsLabel || label.Title.Length == 0 || !SiteVisible(label)
                    || SiteIsOtherFloor(label.Floor) != otherPass) continue;
                if (!TryPlaceSiteLabel(label, out var placed)) continue;
                (otherPass ? dimmedLabels : activeLabels).Add((label, placed.Caption, placed.Text, placed.Position));
            }
            if (otherPass) break;
        }
        DrawPlacedSiteLabels(context, dimmedLabels, dimmed: true);
        DrawPlacedSiteLabels(context, activeLabels, dimmed: false);

        // Extracts and transits used to carry only the pictogram. Their names
        // are essential on the floor view (and for transit destinations), so
        // write them beside the pin. Use a plate + leader, and collision-test
        // against map captions and every other marker caption already placed.
        if (!Compact)
        {
            if (showExitNames) DrawExitNames(context, site);
            if (showTaskNames) DrawTaskNames(context, site);
        }
    }

    /// <summary>
    /// Caption chips for task portrait pins. Only checked/tracked tasks pass
    /// SiteVisible, so an untracked task never leaks its name. Each chip shows
    /// the full task name from the quest database (the site's own title can be
    /// abbreviated) and is positioned with the same below/above/right/left
    /// collision search as extract and transit names. Other-floor names use
    /// the same 35% opacity as their pins.
    /// </summary>
    private void DrawTaskNames(DrawingContext context, SiteMapData site)
    {
        if (Compact && _zoom < CompactLabelRules.TaskNameMinZoom) return;
        var current = new List<(SiteMarker M, FormattedText Text, Point Position)>();
        var dimmed = new List<(SiteMarker M, FormattedText Text, Point Position)>();
        var seen = new HashSet<(string Name, int X, int Y)>();
        var h = MarkerIcon(26.0, 42.0, 12.0);
        var R = h * 0.40;
        foreach (var pass in new[] { false, true })
        {
            // Mini-map: task names stay on the active floor only; the dim
            // pins of other floors remain (extract names are the exception).
            if (!CompactLabelRules.ShowsFloorPass(Compact, pass, navigationCaption: false)) continue;
            foreach (var m in site.Markers)
            {
                if (string.IsNullOrWhiteSpace(m.TaskId) || !SiteVisible(m)
                    || SiteIsOtherFloor(m.Floor) != pass) continue;
                var caption = m.TaskCaption;
                if (caption.Length == 0) continue;
                var s = ImageToScreen(new Point(m.Px, m.Py));
                if (!OnScreen(s, h + 220)) continue;
                if (!seen.Add((caption, (int)Math.Round(s.X / 6), (int)Math.Round(s.Y / 6)))) continue;
                var fs = Compact ? CompactLabelRules.TaskCaptionFontSize : 10.0;
                var text = Text(caption, fs, LabelBrush);
                if (Compact)
                {
                    // Fit the whole chip (text + 8 DIP padding) in the overlay
                    // width budget. ShortenToWidth measures with the same
                    // memoised FormattedText the draw call uses.
                    caption = ShortenToWidth(caption, fs,
                        CompactLabelRules.MaxCaptionWidth(true, Bounds.Width) - 8);
                    text = Text(caption, fs, LabelBrush);
                }
                var w = text.Width + 8;
                var th = text.Height + 3;
                var candidates = new[]
                {
                    new Point(s.X - w / 2, s.Y + 3),
                    new Point(s.X - w / 2, s.Y - h - th - 1),
                    new Point(s.X + R + 4, s.Y - th / 2),
                    new Point(s.X - R - 4 - w, s.Y - th / 2),
                };
                Point? chosen = null;
                foreach (var cand in candidates)
                {
                    var box = new Rect(cand.X - 2, cand.Y - 1, w + 4, th + 2);
                    if (CaptionBoxBlocked(box, m)) continue;
                    chosen = cand;
                    break;
                }
                if (chosen is null && Compact)
                {
                    // Mini-map: never stack arbitrary captions over each other.
                    // A busy point keeps its portrait and drops only the
                    // caption that would smear into its neighbours.
                    continue;
                }
                if (chosen is null)
                {
                    // Several tracked tasks can share one objective point
                    // (extra objectives at the same map pin). Keep every name
                    // readable by stacking the later ones under the first.
                    for (var step = 1; step <= 12; step++)
                    {
                        var stacked = new Point(candidates[0].X, candidates[0].Y + step * (th + 3));
                        var box = new Rect(stacked.X - 2, stacked.Y - 1, w + 4, th + 2);
                        if (_siteLabelPlaced.Any(b => b.Intersects(box))) continue;
                        chosen = stacked;
                        break;
                    }
                }
                var pos = chosen ?? candidates[0];
                _siteLabelPlaced.Add(Compact
                    ? new Rect(pos.X - 2, pos.Y - 1, w + 4, th + 2)
                    : new Rect(pos.X, pos.Y, w, th));
                (pass ? dimmed : current).Add((m, text, pos));
            }
        }
        DrawTaskNameLayer(context, dimmed, dimmed: true);
        DrawTaskNameLayer(context, current, dimmed: false);
    }

    private void DrawTaskNameLayer(DrawingContext context,
        IReadOnlyList<(SiteMarker M, FormattedText Text, Point Position)> rows,
        bool dimmed)
    {
        using var _ = context.PushOpacity(dimmed ? SiteMarkerRules.OtherFloorOpacity : 1.0);
        foreach (var (m, text, pos) in rows)
        {
            var w = text.Width + 8;
            var th = text.Height + 3;
            // Amber plate/outline ties the chip to the task pin while keeping
            // the text high-contrast over bright concrete or dark asphalt.
            context.DrawRectangle(SiteFill("#0E0F10", 0xEB, "#0E0F10"),
                SitePen("#D6A84B", "#D6A84B", 215),
                new RoundedRect(new Rect(pos.X, pos.Y, w, th), 3));
            context.DrawText(text, new Point(pos.X + 4, pos.Y + 1));
            var s = ImageToScreen(new Point(m.Px, m.Py));
            var chipCentre = new Point(pos.X + w / 2, pos.Y + th / 2);
            if (Math.Abs(chipCentre.Y - (s.Y + 3 + th / 2)) > 4)
            {
                var start = new Point(Math.Clamp(s.X, pos.X, pos.X + w), pos.Y + th / 2);
                context.DrawLine(SitePen("#D6A84B", "#D6A84B", 150), start, new Point(s.X, s.Y));
            }
        }
    }

    /// <summary>
    /// Caption chips for every visible extract/transit pin. The pin centre is
    /// the data coordinate; the chip sits below it and never moves the pin.
    /// Current-floor chips get first pick; off-floor chips are stacked later
    /// and use the same 35% opacity as their pin. Text plates make names
    /// readable on bright and dark parts of the map artwork alike.
    /// </summary>
    private void DrawExitNames(DrawingContext context, SiteMapData site)
    {
        if (Compact && _zoom < CompactLabelRules.ExitNameMinZoom) return;
        var current = new List<(SiteMarker M, FormattedText Text, Point Position)>();
        var dimmed = new List<(SiteMarker M, FormattedText Text, Point Position)>();
        var seen = new HashSet<(string Name, int X, int Y)>();
        var h = MarkerIcon(26.0, 42.0, 12.0);
        var R = h * 0.40;
        foreach (var pass in new[] { false, true })
        {
            // Active-floor chips get first pick. Unlike task names and
            // geographic captions, extract/transit names are navigation
            // captions and also stay on the mini-map for other floors: the
            // off-floor pin is still drawn dimmed, and without its chip it
            // cannot be identified (Woods' ZB-014/ZB-016 live on the bunker
            // deck but are read from the ground-floor overlay).
            if (!CompactLabelRules.ShowsFloorPass(Compact, pass, navigationCaption: true)) continue;
            foreach (var m in site.Markers)
            {
                if (!m.IsExtractOrTransit || !SiteVisible(m) || SiteIsOtherFloor(m.Floor) != pass) continue;
                var caption = m.Caption;
                if (caption.Length == 0) continue;
                var s = ImageToScreen(new Point(m.Px, m.Py));
                if (!OnScreen(s, h + 160)) continue;
                if (!seen.Add((caption, (int)Math.Round(s.X / 6), (int)Math.Round(s.Y / 6)))) continue;
                var fs = Compact ? CompactLabelRules.ExitCaptionFontSize : 10.0;
                var text = Text(caption, fs, LabelBrush);
                if (Compact)
                {
                    // Fit the whole chip (text + 8 DIP padding) in the overlay
                    // width budget, with the shared ellipsis helper.
                    caption = ShortenToWidth(caption, fs,
                        CompactLabelRules.MaxCaptionWidth(true, Bounds.Width) - 8);
                    text = Text(caption, fs, LabelBrush);
                }
                var w = text.Width + 8;
                var th = text.Height + 3;
                // Prefer under the pin; alternate below/above/right/left when
                // rooms are dense. Compact pins are shorter than the player
                // marker's reserved square, so the four hugging slots can all
                // be blocked when the player stands on the extract. The shared
                // rule keeps extending those directions outward in that case.
                // Every candidate is still collision-tested in screen space.
                var origins = CompactLabelRules.ExitCaptionCandidates(s.X, s.Y, w, th, h, R);
                var candidates = new Point[origins.Length];
                for (var i = 0; i < origins.Length; i++)
                    candidates[i] = new Point(origins[i].X, origins[i].Y);
                Point? chosen = null;
                foreach (var cand in candidates)
                {
                    var box = new Rect(cand.X - 2, cand.Y - 1, w + 4, th + 2);
                    if (CaptionBoxBlocked(box, m)) continue;
                    chosen = cand;
                    break;
                }
                if (chosen is not { } pos)
                {
                    // Mini-map: skip rather than smear an extract name over
                    // its neighbours when every candidate is occupied.
                    if (Compact) continue;
                    // Every preferred slot is busy (e.g. Factory): keep the
                    // caption with the pin instead of dropping it entirely.
                    pos = candidates[0];
                }
                _siteLabelPlaced.Add(Compact
                    ? new Rect(pos.X - 2, pos.Y - 1, w + 4, th + 2)
                    : new Rect(pos.X, pos.Y, w, th));
                (pass ? dimmed : current).Add((m, text, pos));
            }
        }
        DrawExitNameLayer(context, dimmed, dimmed: true);
        DrawExitNameLayer(context, current, dimmed: false);
    }

    private void DrawExitNameLayer(DrawingContext context,
        IReadOnlyList<(SiteMarker M, FormattedText Text, Point Position)> rows,
        bool dimmed)
    {
        using var _ = context.PushOpacity(dimmed ? SiteMarkerRules.OtherFloorOpacity : 1.0);
        foreach (var (m, text, pos) in rows)
        {
            var s = ImageToScreen(new Point(m.Px, m.Py));
            var w = text.Width + 8;
            var th = text.Height + 3;
            var transit = m.CategoryPath.EndsWith(" - 转移点", StringComparison.Ordinal);
            // A dark plate makes every name legible over light snow and dark
            // asphalt; the thin border uses the site's colour family.
            context.DrawRectangle(SiteFill("#0E0F10", 0xEB, "#0E0F10"),
                SitePen(transit ? "#B07FD8" : "#4E5156", "#B4B1A9", 205),
                new RoundedRect(new Rect(pos.X, pos.Y, w, th), 3));
            context.DrawText(text, new Point(pos.X + 4, pos.Y + 1));
            // A tiny leader joins chip and pin when the chip had to flip left
            // or right; below/above are obviously adjacent and need no line.
            var chipCentre = new Point(pos.X + w / 2, pos.Y + th / 2);
            if (Math.Abs(chipCentre.Y - (s.Y + 3 + th / 2)) > 4)
            {
                var start = new Point(Math.Clamp(s.X, pos.X, pos.X + w), pos.Y + th / 2);
                context.DrawLine(SitePen("#4E5156", "#B4B1A9", 150), start, new Point(s.X, s.Y));
            }
        }
    }

    private bool TryPlaceSiteLabel(SiteMarker label,
        out (string Caption, FormattedText Text, Point Position) placed)
    {
        placed = default;
        if (_map is null) return false;
        var s = ImageToScreen(new Point(label.Px, label.Py));
        if (Compact)
        {
            if (_zoom < CompactLabelRules.MapCaptionMinZoom || !Options.ShowLabels) return false;
            if (!OnScreen(s, 90)) return false;
            var cap = label.Title;
            var fs = CompactLabelRules.MapCaptionFontSize;
            var caption = ShortenToWidth(cap, fs,
                CompactLabelRules.MaxCaptionWidth(true, Bounds.Width) - 6);
            var txt = Text(caption, fs, LabelBrush);
            // Centre on the site's anchor, but nudge inwards when the centred
            // label would be cut off by the window edges.
            var px = Math.Clamp(s.X - txt.Width / 2, 3, Math.Max(3, Bounds.Width - txt.Width - 3));
            var py = Math.Clamp(s.Y - txt.Height / 2, 3, Math.Max(3, Bounds.Height - txt.Height - 3));
            var compactPos = new Point(px, py);
            var bx = new Rect(px - 2, py - 1, txt.Width + 4, txt.Height + 2);
            if (CompactChipBlocked(bx)) return false;
            _siteLabelPlaced.Add(bx);
            placed = (caption, txt, compactPos);
            return true;
        }
        if (s.X < -140 || s.Y < -40 || s.X > Bounds.Width + 140 || s.Y > Bounds.Height + 40) return false;
        var fontSize = Math.Clamp(11 + 90 / 100.0 * 2.4, 10.5, 16);
        var text = Text(label.Title, fontSize, LabelBrush);
        var pos = new Point(s.X - text.Width / 2, s.Y - text.Height / 2);
        var box = new Rect(pos.X - 2, pos.Y - 1, text.Width + 4, text.Height + 2);
        if (CaptionBoxBlocked(box)) return false;
        _siteLabelPlaced.Add(box);
        placed = (label.Title, text, pos);
        return true;
    }

    private void DrawPlacedSiteLabels(DrawingContext context,
        IReadOnlyList<(SiteMarker Label, string Caption, FormattedText Text, Point Position)> labels, bool dimmed)
    {
        using var _ = context.PushOpacity(dimmed ? SiteMarkerRules.OtherFloorOpacity : 1.0);
        foreach (var (label, caption, text, pos) in labels)
        {
            var fontSize = Compact
                ? CompactLabelRules.MapCaptionFontSize
                : Math.Clamp(11 + 90 / 100.0 * 2.4, 10.5, 16);
            context.DrawText(Text(caption, fontSize, LabelShadow), new Point(pos.X + 1.4, pos.Y + 1.4));
            context.DrawText(text, pos);
        }
    }

    /// <summary>
    /// Overlap test used by compact-mode captions. It checks already placed
    /// captions plus every visible pin (site points, areas, legacy quest
    /// avatars and the active player) so a name never lands on top of a
    /// pictogram. The main map keeps its original caption-only test.
    /// </summary>
    private bool CaptionBoxBlocked(Rect box, SiteMarker? owner = null) =>
        Compact ? CompactChipBlocked(box, siteOwner: owner)
                : _siteLabelPlaced.Any(b => b.Intersects(box));

    private bool CompactChipBlocked(Rect box, SiteMarker? siteOwner = null, QuestMarker? questOwner = null)
    {
        if (_siteLabelPlaced.Any(b => b.Intersects(box))) return true;
        // Keep captions inside the control bounds; nothing past the rim can
        // be read, and clipping would leave half-words.
        if (box.X < 1 || box.Y < 1 || box.Right > Bounds.Width - 1 || box.Bottom > Bounds.Height - 1) return true;
        // A round mini-map clips at its inscribed circle: reject chips whose
        // corners would be cut off by the rim (only when the window is round).
        if (CircularCutout
            && (!IsInsideCutout(new Point(box.X, box.Y))
                || !IsInsideCutout(new Point(box.Right, box.Y))
                || !IsInsideCutout(new Point(box.X, box.Bottom))
                || !IsInsideCutout(new Point(box.Right, box.Bottom)))) return true;
        // Pin artwork is an obstacle. Area polygons are not: they cover most
        // of a room and are background fill, not a glyph competing for space.
        if (_siteHits.Any(h => !h.Marker.IsArea
                              && !ReferenceEquals(h.Marker, siteOwner)
                              && h.HitBox.Intersects(box))) return true;
        if (_markerHits.Any(h => !ReferenceEquals(h.Marker, questOwner) && h.Box.Intersects(box))) return true;
        // Legacy task avatars are painted after captions; reserve their circles
        // up front so a caption never lands under one of them either.
        if (_map is not null)
        {
            foreach (var qm in QuestMarkers)
            {
                if (ReferenceEquals(qm, questOwner) || !OnScreen(Project(qm.X, qm.Z), 70)) continue;
                var qp = Project(qm.X, qm.Z);
                if (new Rect(qp.X - 12, qp.Y - 12, 24, 24).Intersects(box)) return true;
            }
        }
        if (_focusPin is not null)
        {
            var fp = Project(_focusPin.Value.X, _focusPin.Value.Z);
            if (new Rect(fp.X - 13, fp.Y - 13, 26, 26).Intersects(box)) return true;
        }
        if (_focusPins is { Count: > 1 })
        {
            for (var i = 1; i < _focusPins.Count; i++)
            {
                var fp = Project(_focusPins[i].X, _focusPins[i].Z);
                if (new Rect(fp.X - 10, fp.Y - 10, 20, 20).Intersects(box)) return true;
            }
        }
        var player = ActivePin ?? (Pins.Count > 0 ? Pins[^1] : null);
        if (player is not null)
        {
            var pp = Project(player.X, player.Z);
            if (new Rect(pp.X - 16, pp.Y - 16, 32, 32).Intersects(box)) return true;
        }
        return false;
    }

    private Point Project(double x, double z)
    {
        var p = _map!.GameToImage(x, z);
        return ImageToScreen(new Point(p.X, p.Y));
    }

    private bool OnScreen(Point s, double margin) =>
        s.X >= -margin && s.Y >= -margin && s.X <= Bounds.Width + margin && s.Y <= Bounds.Height + margin;

    // ------------------------------------------------------------------
    // labels / player / chrome

    private List<Rect>? _labelPlaced;

    /// <summary>Labels belonging to the deck currently drawn: no floor => all,
    /// unknown floor (null) => all decks.</summary>
    private bool LabelOnActiveFloor(MapLabel label)
    {
        var active = ActiveFloorIndex();
        if (active < 0) return true;
        var activeLayer = _map?.Layers.ElementAtOrDefault(active);
        if (!string.IsNullOrEmpty(label.FloorKey) && activeLayer is not null
            && !string.IsNullOrEmpty(activeLayer.FloorKey))
            return label.FloorKey == activeLayer.FloorKey;
        return label.Floor is not { } floor || floor == active;
    }

    private void DrawLabels(DrawingContext context)
    {
        if (_map is null || _zoom < 1.05) return;
        _labelPlaced ??= new List<Rect>();
        _labelPlaced.Clear();
        foreach (var label in _map.Labels)
        {
            if (label.Text.Length == 0) continue;
            if (!LabelOnActiveFloor(label)) continue;
            // Site labels carry no per-label artwork size; their uniform Size is
            // above the old 80 gate so every 「地图标注」 shows from 1.05x on.
            if (_zoom < 1.9 && label.Size < 80) continue;

            var s = label.Px is { } px && label.Py is { } py
                ? ImageToScreen(new Point(px, py))
                : Project(label.X, label.Z);
            if (s.X < -140 || s.Y < -40 || s.X > Bounds.Width + 140 || s.Y > Bounds.Height + 40) continue;

            var fontSize = Math.Clamp(11 + label.Size / 100.0 * 2.4, 10.5, 16);
            var text = Text(label.Text, fontSize, LabelBrush);
            var pos = new Point(s.X - text.Width / 2, s.Y - text.Height / 2);
            // The site filters many small labels (e.g. the Lab has 60 per deck),
            // so skip a caption that would sit on top of one already drawn.
            var box = new Rect(pos.X - 2, pos.Y - 1, text.Width + 4, text.Height + 2);
            if (_labelPlaced.Any(b => b.Intersects(box))) continue;
            _labelPlaced.Add(box);
            context.DrawText(Text(label.Text, fontSize, LabelShadow), new Point(pos.X + 1.4, pos.Y + 1.4));
            context.DrawText(text, pos);
        }
    }

    private void DrawFocusPin(DrawingContext context)
    {
        if (_map is null) return;

        // Secondary objective pins of the same jump: same crosshair styling,
        // but numbered instead of labelled so they never fight for space.
        if (_focusPins is { Count: > 1 })
        {
            for (var i = 1; i < _focusPins.Count; i++)
            {
                var (px, pz, _) = _focusPins[i];
                var ps = Project(px, pz);
                if (!OnScreen(ps, 80)) continue;
                context.DrawEllipse(FocusHalo, null, ps, 13, 13);
                context.DrawEllipse(null, AccentPen, ps, 8, 8);
                var num = Text((i + 1).ToString(CultureInfo.InvariantCulture), 9, QuestLabelBrush);
                context.DrawText(num, new Point(ps.X - num.Width / 2, ps.Y - num.Height / 2));
            }
        }

        if (_focusPin is not { } pin) return;
        var s = Project(pin.X, pin.Z);
        if (!OnScreen(s, 80)) return;

        // Pulsing-looking target: a hollow ring plus crosshair, so a jumped-to
        // objective is obvious even when several quest markers overlap it.
        context.DrawEllipse(FocusHalo, null, s, 17, 17);
        context.DrawEllipse(null, AccentPen, s, 11, 11);
        context.DrawLine(AccentPen, new Point(s.X - 18, s.Y), new Point(s.X - 5, s.Y));
        context.DrawLine(AccentPen, new Point(s.X + 5, s.Y), new Point(s.X + 18, s.Y));
        context.DrawLine(AccentPen, new Point(s.X, s.Y - 18), new Point(s.X, s.Y - 5));
        context.DrawLine(AccentPen, new Point(s.X, s.Y + 5), new Point(s.X, s.Y + 18));

        if (Compact || _zoom < 0.8 || string.IsNullOrWhiteSpace(pin.Label)) return;
        var txt = Text(pin.Label, 11, QuestLabelBrush);
        var box = new Rect(s.X + 16, s.Y - txt.Height / 2 - 4, txt.Width + 12, txt.Height + 8);
        context.DrawRectangle(PanelBrush, BorderPen, box, 4, 4);
        context.DrawText(txt, new Point(box.X + 6, box.Y + 4));
    }

    private void DrawPins(DrawingContext context)
    {
        if (_map is null || Compact) return;
        var index = 0;
        foreach (var pin in Pins)
        {
            index++;
            var s = Project(pin.X, pin.Z);
            if (!OnScreen(s, 30)) continue;
            var active = ReferenceEquals(pin, ActivePin);
            var r = active ? 7.0 : 5.2;
            context.DrawEllipse(PinShadow, null, new Point(s.X + 1, s.Y + 2), r + 2, r + 2);
            context.DrawEllipse(PinBrush, active ? ActivePinPen : PinPen, s, r, r);
            if (active || _zoom >= 1.8)
            {
                var txt = Text(index.ToString(CultureInfo.InvariantCulture), 9, Brushes.White);
                context.DrawText(txt, new Point(s.X - txt.Width / 2, s.Y - txt.Height / 2));
            }
        }
    }

    private void DrawActivePlayer(DrawingContext context, bool large)
    {
        if (_map is null) return;
        var pin = ActivePin ?? (Pins.Count > 0 ? Pins[^1] : null);
        if (pin is null) return;
        var s = Project(pin.X, pin.Z);
        if (!OnScreen(s, 60)) return;

        // Warm bone-white GPS arrow with a dark rounded outline. It stays put at
        // the player's map position and rotates to face the heading.
        var headingRad = pin.HeadingDegrees * Math.PI / 180.0;
        var dir = _map.GameVectorToImage(Math.Sin(headingRad), Math.Cos(headingRad), pin.X, pin.Z);
        var len = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
        double nx, ny;
        if (len > 1e-6 && !double.IsNaN(len) && !double.IsInfinity(len))
        {
            nx = dir.X / len;
            ny = dir.Y / len;
        }
        else
        {
            // No usable heading yet: point straight up rather than vanish.
            nx = 0;
            ny = -1;
        }

        // Forward is local -Y (maps to n), so local +Y maps to -n and local +X
        // maps to the right-hand perpendicular r = (-ny, nx).
        var rx = -ny;
        var ry = nx;
        var scale = large ? 1.0 : 0.8;

        // Offset silhouette underneath: a crisp shadow that anchors the light
        // arrow on bright snow as well as on dark basement maps.
        using (context.PushTransform(new Matrix(rx * scale, ry * scale, -nx * scale, -ny * scale, s.X + 1.4, s.Y + 2.4)))
            context.DrawGeometry(PlayerShadowBrush, null, PlayerArrowGeometry);
        using (context.PushTransform(new Matrix(rx * scale, ry * scale, -nx * scale, -ny * scale, s.X, s.Y)))
            context.DrawGeometry(PlayerBrush, PlayerOutlinePen, PlayerArrowGeometry);

        if (large)
        {
            var txt = Text($"你  {pin.X:0}, {pin.Z:0}", 12, PlayerBrush);
            var box = new Rect(s.X + 16, s.Y - 32, txt.Width + 16, txt.Height + 8);
            context.DrawRectangle(PanelBrush, PlayerPanelPen, new RoundedRect(box, 5));
            context.DrawText(txt, new Point(box.X + 8, box.Y + 4));
        }
    }

    private void DrawScaleBar(DrawingContext context)
    {
        if (_map is null || !_map.HasValidAffine) return;
        // The correction makes scale vary across the canvas. Estimate the local
        // Jacobian at the image centre from two tiny corrected world steps.
        var centre = _map.ImageToGame(_map.Width / 2.0, _map.Height / 2.0);
        if (!double.IsFinite(centre.X) || !double.IsFinite(centre.Z)) return;
        const double h = 1.0;
        var east = _map.GameToImage(centre.X + h, centre.Z);
        var north = _map.GameToImage(centre.X, centre.Z + h);
        var centreImg = _map.GameToImage(centre.X, centre.Z);
        var j11 = (east.X - centreImg.X) / h;
        var j21 = (east.Y - centreImg.Y) / h;
        var j12 = (north.X - centreImg.X) / h;
        var j22 = (north.Y - centreImg.Y) / h;
        var det = Math.Abs(j11 * j22 - j12 * j21);
        if (!double.IsFinite(det) || det < 1e-12) return;
        // A game unit step maps to sqrt(|det J|) image pixels.
        var imagePixelsPerMetre = Math.Sqrt(det);
        var metersPerImagePixel = 1.0 / imagePixelsPerMetre;
        var metersPerScreenPixel = metersPerImagePixel / Math.Max(0.0001, Scale);
        if (!double.IsFinite(metersPerScreenPixel) || metersPerScreenPixel <= 0) return;

        var nice = NiceNumber(metersPerScreenPixel * 110);
        var barWidth = nice / metersPerScreenPixel;
        if (barWidth < 35 || barWidth > 220) return;

        var x = 22.0;
        var y = Bounds.Height - 28;
        var label = Text($"{nice:0} m", 11, MutedBrush);
        context.DrawRectangle(PanelBrush, null, new RoundedRect(new Rect(x - 8, y - 22, barWidth + 42, 40), 6));
        context.DrawLine(AccentPen, new Point(x, y), new Point(x + barWidth, y));
        context.DrawLine(AccentPen, new Point(x, y - 4), new Point(x, y + 4));
        context.DrawLine(AccentPen, new Point(x + barWidth, y - 4), new Point(x + barWidth, y + 4));
        context.DrawText(label, new Point(x + barWidth + 8, y - label.Height / 2));
    }

    private static double NiceNumber(double value)
    {
        var exp = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1, value))));
        var f = value / exp;
        var nice = f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10;
        return nice * exp;
    }

    private void DrawCompass(DrawingContext context)
    {
        var center = new Point(Bounds.Width - 36, 36);
        context.DrawEllipse(PanelBrush, BorderPen, center, 19, 19);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(center.X, center.Y - 12), true);
            g.LineTo(new Point(center.X - 5, center.Y + 3));
            g.LineTo(new Point(center.X, center.Y));
            g.LineTo(new Point(center.X + 5, center.Y + 3));
            g.EndFigure(true);
        }
        context.DrawGeometry(AccentBrush, null, geo);
        var n = Text("N", 9, MutedBrush);
        context.DrawText(n, new Point(center.X - n.Width / 2, center.Y + 4));
    }

    // ------------------------------------------------------------------
    // input

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var factor = e.Delta.Y > 0 ? 1.18 : 1 / 1.18;
        ZoomAt(e.GetPosition(this), factor);
        e.Handled = true;
    }

    private void ZoomAt(Point screen, double factor)
    {
        if (_map is null) return;
        // Anchor invariant: the image point under the cursor stays under the
        // cursor. The required origin after zoom is screen - before * newScale;
        // _pan is the offset from the default (fit-box-centred) origin, and
        // origin moves 1:1 with _pan, so shift _pan by the origin difference.
        var before = ScreenToImage(screen);
        _zoom = Math.Clamp(_zoom * factor, 0.35, 32);
        EnsureLayout();
        var required = new Vector(screen.X - before.X * Scale, screen.Y - before.Y * Scale);
        _pan += required - _origin;
        EnsureLayout();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Wheel zoom anchored on an explicit control point. The mini-map routes its
    /// wheel gesture through this (its canvas is hit-test-invisible, so the
    /// built-in handler never fires), keeping the map spot under the cursor
    /// fixed instead of snapping the view back to the player.
    /// </summary>
    public void ZoomAtPoint(Point screen, double factor) => ZoomAt(screen, factor);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsMiddleButtonPressed) return;

        var pos = e.GetPosition(this);
        if (e.ClickCount == 2 && !Compact)
        {
            ZoomAt(pos, 1.6);
            e.Handled = true;
            return;
        }

        var marker = HitTestMarker(pos);
        if (marker is not null)
        {
            MarkerClicked?.Invoke(this, marker);
            e.Handled = true;
            return;
        }

        var siteMarker = HitTestSiteMarker(pos);
        if (siteMarker is not null)
        {
            SiteMarkerActivated?.Invoke(this, siteMarker);
            e.Handled = true;
            return;
        }

        var hit = HitTestPin(pos);
        if (hit is not null)
        {
            ActivePin = hit;
            PinClicked?.Invoke(this, hit);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        _panning = true;
        _dragStart = pos;
        _panStart = _pan;
        SetInteractiveQuality(true);
        e.Pointer.Capture(this);
        Cursor = new Cursor(StandardCursorType.SizeAll);
        e.Handled = true;
    }

    /// <summary>
    /// Public hit test for hosts that forward pointer input to this canvas (the
    /// overlay's canvas is hit-test-invisible, so its window does the lookup).
    /// </summary>
    public QuestMarker? HitTestQuestMarker(Point screen) => HitTestMarker(screen);

    /// <summary>Overlay hosts forward to this after the tracked-task hit test missed.</summary>
    public SiteMarker? HitTestSiteMarker(Point screen)
    {
        for (var i = _siteHits.Count - 1; i >= 0; i--)
        {
            var hit = _siteHits[i];
            if (hit.Polygon is { Length: >= 3 } poly)
            {
                if (PointInPolygon(poly, screen)) return hit.Marker;
            }
            else if (hit.HitBox.Contains(screen)) return hit.Marker;
        }
        return null;
    }

    private static bool PointInPolygon(Point[] poly, Point p)
    {
        var inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            var a = poly[i]; var b = poly[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) &&
                p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }

    private QuestMarker? HitTestMarker(Point screen)
    {
        foreach (var (marker, box) in _markerHits)
            if (box.Contains(screen)) return marker;
        return null;
    }

    private ScreenshotInfo? HitTestPin(Point screen)
    {
        if (_map is null || Compact) return null;
        foreach (var pin in Pins.Reverse())
        {
            var s = Project(pin.X, pin.Z);
            var dx = s.X - screen.X;
            var dy = s.Y - screen.Y;
            if (Math.Sqrt(dx * dx + dy * dy) <= 14) return pin;
        }
        return null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);

        if (_panning)
        {
            PanTo(pos);
            e.Handled = true;
            return;
        }
        UpdateCursorGame(pos);
    }

    private void PanTo(Point pos)
    {
        _pan = _panStart + (pos - _dragStart);
        InvalidateVisual();
    }

    private void UpdateCursorGame(Point pos)
    {
        if (_map is null) return;
        EnsureLayout();
        var img = ScreenToImage(pos);
        var game = _map.ImageToGame(img.X, img.Y);
        if (double.IsFinite(game.X) && double.IsFinite(game.Z))
            CursorGameMoved?.Invoke(this, game);
    }

    // ------------------------------------------------------------------
    // host-driven panning: the overlay's canvas is hit-test-invisible (its
    // window forwards gestures), so expose the same drag-pan the built-in
    // pointer handlers implement. Begin once on press, feed positions while
    // captured, End on release.

    public void BeginHostPan(Point pos)
    {
        _panning = true;
        _dragStart = pos;
        _panStart = _pan;
        SetInteractiveQuality(true);
    }

    public void MoveHostPan(Point pos)
    {
        if (_panning) PanTo(pos);
    }

    public void EndHostPan()
    {
        if (!_panning) return;
        _panning = false;
        SetInteractiveQuality(false);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panning)
        {
            _panning = false;
            SetInteractiveQuality(false);
            Cursor = new Cursor(StandardCursorType.Hand);
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_panning) Cursor = new Cursor(StandardCursorType.Hand);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Add:
            case Key.OemPlus:
                ZoomIn();
                e.Handled = true;
                break;
            case Key.Subtract:
            case Key.OemMinus:
                ZoomOut();
                e.Handled = true;
                break;
            case Key.Home:
            case Key.D0:
                ResetView();
                e.Handled = true;
                break;
        }
    }
}
