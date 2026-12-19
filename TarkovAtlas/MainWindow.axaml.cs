using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TarkovAtlas.Controls;
using TarkovAtlas.Models;
using TarkovAtlas.Services;

namespace TarkovAtlas;

public partial class MainWindow : Window
{
    private readonly MapRepository _repo = new();
    private readonly SettingsService _settingsService = new();
    private readonly QuestService _quests = new();
    private readonly ScreenshotService _screenshots = new();
    private readonly GameLogService _logs = new();
    private readonly GlobalHotkeyService _hotkeys = new();
    private readonly LocalGuideService _localGuides = new();
    // ObservableCollection, not List<T>: the ListBox is bound once and only sees
    // the items that exist at binding time, so a plain List left the sidebar
    // empty (the filter filled it afterwards without any change notification).
    private readonly ObservableCollection<MapDefinition> _visibleMaps = new();
    private readonly Dictionary<string, List<ScreenshotInfo>> _shotsByMap = new(StringComparer.OrdinalIgnoreCase);
    // Imported screenshot ledger: the game name has only minute precision and
    // delete-after-import lets the same name return as a fresh capture, so
    // re-import is keyed by FileTime, not path alone.
    private readonly ScreenshotImportLedger _knownShots = new();
    private List<FloorLayerView> _floorLayers = new();
    // World position of the newest capture. X/Z are needed as well as Y: the
    // floor picker tests the player against each level's footprints, because a
    // Customs hill at Y 5 is not "2nd Floor" and a Reserve bunker at Y -8 is not
    // "Ground".
    private double _lastPlayerX;
    private double _lastPlayerZ;
    private double _lastPlayerY;
    private bool _suppressLayerSelection;
    private bool _hasPlayerPosition;
    private bool _manualLayerPick;

    private AppSettings _settings = new();
    private MapDefinition? _currentMap;
    private OverlayWindow? _overlay;
    private Quest? _selectedQuest;
    private string? _detectedMapKey;
    private bool _initialized;
    private bool _shuttingDown;
    private bool _suppressMapSelection;
    private bool _suppressQuestEvents;
    private TrayIcon? _tray;
    private DispatcherTimer? _persistTimer;
    private DispatcherTimer? _toastTimer;
    private readonly string _defaultHint = "滚轮缩放  ·  左键拖拽  ·  双击放大  ·  0 复位";

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            var icon = Path.Combine(AppPaths.AssetsDir, "TarkovAtlas.ico");
            if (File.Exists(icon)) Icon = new WindowIcon(icon);
        }
        catch { }

        Opened += OnOpened;
        Closing += OnClosing;
        KeyDown += OnWindowKeyDown;
        MapView.CursorGameMoved += OnCursorGameMoved;
        MapView.PinClicked += OnPinClicked;
        MapView.MarkerClicked += OnMarkerClicked;
        MapView.ViewChanged += (_, _) => UpdateZoomText();
        _quests.ProgressChanged += (_, _) => Dispatcher.UIThread.Post(RefreshQuestRowStates);
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            _settings = _settingsService.Load();
            _settings.Normalize();
            _repo.Load();
            // Faction must be installed BEFORE SetMode: the mode switch derives
            // the active faction from this map (each mode is its own character).
            _quests.SetFactions(_settings.QuestFaction);
            _quests.SetMode(_settings.QuestMode);
            _quests.Load();

            MapCountText.Text = $"{_repo.Maps.Count} 张";
            MapList.ItemsSource = _visibleMaps;
            ApplyMapFilter("");
            MapView.PoiKindsHidden = _settings.HiddenPoiKinds;
            ApplyDisplayOptions();

            _suppressQuestEvents = true;
            try
            {
                QuestFilterBox.SelectedIndex = Math.Clamp(_settings.QuestFilter, 0, 2);
                QuestFollowMapCheck.IsChecked = _settings.QuestFollowsMap;
            }
            finally
            {
                _suppressQuestEvents = false;
            }

            QuestList.ItemsSource = _quests.VisibleQuests;
            _quests.HideDoneStories = _settings.StoryHideDone;
            StoryHideDoneCheck.IsChecked = _settings.StoryHideDone;
            _quests.RefreshStoryView();
            StoryList.ItemsSource = _quests.StoryView;
            UpdateQuestModeButtons();
            UpdateQuestFactionButtons();
            RefreshQuestCounts();
            _quests.SetFilter(_settings.QuestFilter);
            _quests.SetQuery("");
            _quests.SetMap(_settings.SelectedMap, _settings.QuestFollowsMap);

            var initial = _repo.FindByKey(_settings.SelectedMap) ?? _repo.Maps.FirstOrDefault();
            if (initial is not null)
            {
                SelectMapListItem(initial);
                await SelectMapAsync(initial, remember: false);
            }

            StartServices();
            InitTrayIcon();

            if (_quests.LoadWarning is not null) ShowToast(_quests.LoadWarning);

            // Ask for the faction once per raid mode. Runs after the first map
            // load so the modal lands on a populated window instead of a blank one.
            await EnsureFactionChosenAsync();

            if (_settings.OverlayVisibleOnStartup) ShowOverlay(true);
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            ShowToast("启动时出错: " + ex.Message);
        }
    }

    private void StartServices()
    {
        _hotkeys.Update(_settings.OverlayHotkey, _settings.OverlayLockHotkey);
        _hotkeys.OverlayToggleRequested += (_, _) => ToggleOverlay();
        _hotkeys.LockToggleRequested += (_, _) => ToggleOverlayLock();
        _hotkeys.Install();

        if (_settings.AutoDetect)
        {
            var logDir = GameLogService.ResolveLogDirectory(_settings.LogsPath);
            if (logDir is not null)
            {
                _settings.LogsPath = logDir;
                _logs.MapDetected += OnMapDetected;
                _logs.Start(logDir);
                LogStatusText.Text = "日志：" + logDir;
            }
            else
            {
                LogStatusText.Text = "日志：未找到，请在设置中指定";
                RaidStatusText.Text = "日志未连接";
                RaidStatusDot.Fill = Palette.Brush(Palette.StatusErrorText);
            }
        }
        else
        {
            RaidStatusText.Text = "自动识别已关闭";
            RaidStatusDot.Fill = Palette.Brush(Palette.TextDim);
        }

        var shotDir = ResolveScreenshotDir();
        if (shotDir is not null)
        {
            _screenshots.StartWatching(shotDir, info => Dispatcher.UIThread.Post(() => _ = OnNewScreenshotAsync(info)));
            ScreenshotStatusText.Text = "截图：" + shotDir;
        }
        else
        {
            ScreenshotStatusText.Text = "截图：目录不存在";
        }

        if (_settings.ScanOnStartup) _ = ScanScreenshotsAsync(quiet: true);
    }

    private string? ResolveScreenshotDir()
    {
        if (!string.IsNullOrWhiteSpace(_settings.ScreenshotsPath) && Directory.Exists(_settings.ScreenshotsPath))
            return _settings.ScreenshotsPath;
        if (Directory.Exists(AppPaths.DefaultScreenshotsDir))
        {
            _settings.ScreenshotsPath = AppPaths.DefaultScreenshotsDir;
            return _settings.ScreenshotsPath;
        }
        return null;
    }

    private void OnMapDetected(object? sender, MapDetectedEventArgs e)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            _detectedMapKey = e.MapKey;
            var map = _repo.FindByKey(e.MapKey);
            if (map is null) return;

            RaidStatusText.Text = "战局 · " + map.DisplayName;
            RaidStatusPill.Background = Palette.Brush(Palette.StatusLiveBg);
            RaidStatusPill.BorderBrush = Palette.Brush(Palette.StatusLiveBorder);
            RaidStatusDot.Fill = Palette.Brush(Palette.Success);
            LogStatusText.Text = "日志：已识别 " + e.LocationId;

            if (_settings.AutoSwitchMap)
            {
                SelectMapListItem(map);
                await SelectMapAsync(map, remember: true);
            }

            // A fresh raid re-arms auto-layer: a floor picked by hand during the
            // previous raid must not suppress this one (same-map raids never hit
            // SelectMapAsync's mapChanged reset). Then re-pick from the freshest
            // known height so the floor is right before the next screenshot lands.
            if (_currentMap?.Key == e.MapKey)
            {
                _manualLayerPick = false;
                var latest = GetLatestPin(e.MapKey);
                if (latest is not null) AutoSelectLayerForPosition(latest.X, latest.Z, latest.Y);
            }
        });
    }

    // ------------------------------------------------------------------
    // map selection

    private void ApplyMapFilter(string query)
    {
        query = (query ?? "").Trim();
        _visibleMaps.Clear();
        foreach (var map in _repo.Maps)
        {
            if (query.Length == 0 ||
                map.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                map.NameEn.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                map.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                _visibleMaps.Add(map);
            }
        }
        MapCountText.Text = query.Length == 0 ? $"{_repo.Maps.Count} 张" : $"{_visibleMaps.Count} / {_repo.Maps.Count}";
    }

    private void SelectMapListItem(MapDefinition map)
    {
        if (!_visibleMaps.Contains(map))
        {
            ApplyMapFilter("");
        }
        _suppressMapSelection = true;
        MapList.SelectedItem = map;
        MapList.ScrollIntoView(map);
        _suppressMapSelection = false;
    }

    private async void MapList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _suppressMapSelection) return;
        if (MapList.SelectedItem is MapDefinition map)
            await SelectMapAsync(map, remember: true);
    }

    private async Task SelectMapAsync(MapDefinition map, bool remember)
    {
        var mapChanged = _currentMap?.Key != map.Key;
        _currentMap = map;

        // The screenshot position is only meaningful for the map it was
        // captured on; carrying it across maps could pick a floor from another
        // building.
        if (mapChanged)
        {
            _hasPlayerPosition = false;
            _lastPlayerX = 0;
            _lastPlayerZ = 0;
            _lastPlayerY = 0;
            _manualLayerPick = false;
        }

        MapTitle.Text = map.DisplayName;
        MapSubtitle.Text = map.NameEn.ToUpperInvariant();
        MapDescription.Text = map.Description;
        MapSourceText.Text = $"{map.Extracts.Count} 撤离点  ·  {map.Bosses.Count} Boss";

        if (mapChanged)
        {
            try
            {
                var bitmap = await Task.Run(() => _repo.GetBitmap(map));
                if (_currentMap?.Key != map.Key) return;
                MapView.SetMap(map, bitmap);
                MapView.ClearFocusPin();
                MapView.PoiKindsHidden = _settings.HiddenPoiKinds;
                MapView.Opacity = 0;
                UiFx.FadeIn(MapView, UiFx.Normal);
                LoadFloorLayers(map);
                _overlay?.SetMap(map, bitmap);
                SyncOverlayFloor();
                UpdateZoomText();
            }
            catch (Exception ex)
            {
                AppPaths.LogCrash(ex);
                ShowToast("地图图片加载失败: " + ex.Message);
            }
        }

        UpdatePinsForCurrentMap();
        RefreshQuestScope();
        SyncOverlayPlayer();
        RebuildLegend();

        if (remember) RememberMap(map);
    }

    private void RememberMap(MapDefinition map)
    {
        _settings.SelectedMap = map.Key;
        Persist();
    }

    /// <summary>
    /// Resolve which building levels are available for the map and hand the
    /// selected one to the canvas. Levels are baked into the base image's pixel
    /// grid, so no extra transform is needed.
    /// </summary>
    private void LoadFloorLayers(MapDefinition map)
    {
        try
        {
            if (map.Layers.Count == 0)
            {
                _floorLayers = new List<FloorLayerView>();
                MapView.Layers = Array.Empty<FloorLayerView>();
                if (LayerComboBox is not null)
                {
                    LayerComboBox.ItemsSource = null;
                    LayerComboBox.IsVisible = false;
                }
                return;
            }

            // Decoding every floor PNG up-front is what made switching to a
            // multi-deck map (Icebreaker has 16 x 4120x5255 images) feel frozen.
            // Only the label + height range is needed for the combo box; the
            // bitmap is fetched on demand by ApplySelectedFloor().
            var views = map.Layers
                .OrderBy(l => l.Order)
                .Select(l => new FloorLayerView
                {
                    Name = l.Name,
                    Order = l.Order,
                    MinHeight = l.MinHeight,
                    MaxHeight = l.MaxHeight,
                    Source = l,
                })
                .ToList();

            _floorLayers = views;
            if (LayerComboBox is null) return;

            LayerComboBox.ItemsSource = views.Select(v => v.Name).ToList();
            LayerComboBox.IsVisible = views.Count > 1;

            // Auto-layer (on by default) wins over a remembered pick, so a fresh
            // screenshot immediately shows the floor the player is actually on.
            FloorLayerView? preferred = null;
            if (_settings.AutoLayer && _hasPlayerPosition)
            {
                var picked = FloorPicker.Select(map.Layers, _lastPlayerX, _lastPlayerZ, _lastPlayerY);
                if (picked is not null)
                    preferred = views.FirstOrDefault(v => ReferenceEquals(v.Source, picked));
            }

            if (preferred is null && _settings.SelectedLayer.TryGetValue(map.Key, out var saved))
            {
                // A stale saved pick ("2nd Floor" remembered before the Ground
                // entry existed) must not shadow the real ground floor.
                var savedView = views.FirstOrDefault(v => v.Name == saved);
                if (savedView is not null && savedView.Source?.Image is not "")
                    preferred = savedView;
            }

            preferred ??= views.FirstOrDefault();

            _suppressLayerSelection = true;
            try
            {
                LayerComboBox.SelectedIndex = preferred is null ? -1 : views.IndexOf(preferred);
            }
            finally
            {
                _suppressLayerSelection = false;
            }
            ApplySelectedFloor();
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
        }
    }

    /// <summary>Manual floor switch: remember the choice for this map.</summary>
    private void LayerComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressLayerSelection) return;

        // A deliberate pick disables auto-layer for this map until the user
        // switches map (or re-enables it), otherwise the next screenshot would
        // yank the view back to another floor.
        _manualLayerPick = true;
        ApplySelectedFloor();
        SyncOverlayFloor();

        if (_currentMap is null || LayerComboBox.SelectedIndex < 0) return;
        var name = LayerComboBox.SelectedItem as string;
        if (!string.IsNullOrWhiteSpace(name))
        {
            _settings.SelectedLayer[_currentMap.Key] = name;
            Persist();
        }
    }

    /// <summary>
    /// Pick the floor that matches a fresh player position (auto layer mode).
    /// Only engages when the map actually has layered artwork. X/Z matter
    /// because height alone cannot tell a hillside from a building: the picker
    /// tests the player against each level's real footprint.
    /// </summary>
    private void AutoSelectLayerForPosition(double x, double z, double y)
    {
        _lastPlayerX = x;
        _lastPlayerZ = z;
        _lastPlayerY = y;
        _hasPlayerPosition = true;

        if (!_settings.AutoLayer || _manualLayerPick || _currentMap is null || _floorLayers.Count < 2) return;
        if (LayerComboBox is null) return;

        var picked = FloorPicker.Select(_currentMap.Layers, x, z, y);
        if (picked is null) return;

        var match = _floorLayers.FirstOrDefault(v => ReferenceEquals(v.Source, picked));
        if (match is null) return;

        var index = _floorLayers.IndexOf(match);
        if (index < 0 || index == LayerComboBox.SelectedIndex) return;

        _suppressLayerSelection = true;
        try
        {
            LayerComboBox.SelectedIndex = index;
        }
        finally
        {
            _suppressLayerSelection = false;
        }
        ApplySelectedFloor();
        SyncOverlayFloor();
    }

    /// <summary>Keep the little overlay window on the same building level.</summary>
    private void SyncOverlayFloor()
    {
        if (_overlay is null) return;
        var index = LayerComboBox?.SelectedIndex ?? -1;
        _overlay.SetFloor(index >= 0 && index < _floorLayers.Count ? _floorLayers[index] : null);
    }

    /// <summary>Push the currently selected floor (or all of them) to the canvas.</summary>
    private async void ApplySelectedFloor()
    {
        if (_currentMap is null) { MapView.Layers = Array.Empty<FloorLayerView>(); return; }

        var index = LayerComboBox.SelectedIndex;
        var view = index >= 0 && index < _floorLayers.Count ? _floorLayers[index] : null;
        if (view is null)
        {
            MapView.Layers = Array.Empty<FloorLayerView>();
            MapView.InvalidateVisual();
            RebuildLegend();
            return;
        }

        // Decode off the UI thread: icebreaker floors are 60-175 MB PNGs and
        // synchronous decoding is what made rapid floor switching freeze.
        if (view.Bitmap is null && view.Source is not null)
        {
            var request = view;
            try
            {
                var bmp = await _repo.GetLayerBitmapAsync(request.Source);
                if (view.Bitmap is null) view.Bitmap = bmp;
            }
            catch (Exception ex)
            {
                AppPaths.LogCrash(ex);
            }
        }
        MapView.Layers = new[] { view };
        MapView.InvalidateVisual();
        // Legend counts follow the deck that is actually drawn, so they have to
        // wait for the same decode the artwork waits for.
        RebuildLegend();
    }

    private void UpdatePinsForCurrentMap()
    {
        if (_currentMap is null)
        {
            MapView.Pins = Array.Empty<ScreenshotInfo>();
            PinCountText.Text = "0 个截图点";
            LocateLatestButton.IsVisible = false;
            UpdateGuessedMapBanner();
            return;
        }

        var pins = GetPins(_currentMap.Key);
        MapView.Pins = pins;
        MapView.ActivePin = GetLatestPin(_currentMap.Key);
        UpdatePinLabels();
        UpdateGuessedMapBanner();
        MapView.InvalidateVisual();
    }

    private List<ScreenshotInfo> GetPins(string mapKey)
    {
        if (!_shotsByMap.TryGetValue(mapKey, out var list)) return new List<ScreenshotInfo>();
        return list.OrderBy(p => p.CapturedAt == default ? p.FileTime : p.CapturedAt).ToList();
    }

    private ScreenshotInfo? GetLatestPin(string mapKey)
    {
        if (!_shotsByMap.TryGetValue(mapKey, out var list) || list.Count == 0) return null;
        return list.OrderByDescending(p => p.CapturedAt == default ? p.FileTime : p.CapturedAt).First();
    }

    private void OnCursorGameMoved(object? sender, (double X, double Z) point)
    {
        var text = $"X {point.X,8:0.0}   Z {point.Z,8:0.0}";
        HoverCoordText.Text = "游戏坐标  " + text;
        CursorCoordText.Text = text;
        HoverExtraText.Text = _currentMap is null ? "" : $"{_currentMap.DisplayName} · {_currentMap.Difficulty}难度";
    }

    private void OnPinClicked(object? sender, ScreenshotInfo pin)
    {
        HoverExtraText.Text = $"{pin.FileName}  ·  {pin.TimeText}  ·  朝向 {pin.HeadingDegrees:0}°";
        HoverCoordText.Text = $"X {pin.X:0.0}   Y {pin.Y:0.0}   Z {pin.Z:0.0}";
        MapView.ActivePin = pin;
        MapView.InvalidateVisual();
        SyncOverlayPlayer();
    }

    // ------------------------------------------------------------------
    // display options

    private void ApplyDisplayOptions()
    {
        MapView.Options = new MapDisplayOptions
        {
            ShowLabels = _settings.ShowLabels,
            ShowExtracts = _settings.ShowExtracts,
            ExtractFilter = _settings.ExtractFilter,
            ShowBosses = _settings.ShowBosses,
            ShowSpawns = _settings.ShowSpawns,
            ShowTransits = _settings.ShowTransits,
            ShowCaches = _settings.ShowCaches,
            ShowQuestMarkers = _settings.ShowQuestMarkers,
            ShowHazards = _settings.ShowHazards,
            ShowBtrs = _settings.ShowBtrs,
            ShowLoot = _settings.ShowLoot,
            LootKindsHidden = _settings.HiddenLootKinds,
            PoiKindsHidden = _settings.HiddenPoiKinds,
        };
        MapView.Hazards = _currentMap?.Hazards ?? new List<HazardZone>();
        MapView.InvalidateVisual();
        _overlay?.ApplyDisplayOptions(_settings);
        RebuildLegend();
    }

    // ------------------------------------------------------------------
    // legend panel

    /// <summary>One checkable row in the legend: swatch + label + count.</summary>
    private sealed class LegendRow
    {
        public required string Label { get; init; }
        public required IBrush Swatch { get; init; }
        /// <summary>Toolbox artwork icon (Assets/legend/{Icon}.png); wins over the swatch dot when set.</summary>
        public string? Icon { get; init; }
        public required Func<bool> Get { get; init; }
        public required Action<bool> Set { get; init; }
        public int Count { get; init; }
        /// <summary>Group heading the row renders under (点位 / 物资 / 环境 / 道具).</summary>
        public required string Group { get; init; }
        /// <summary>Nested mutually-exclusive choices rendered under the row.</summary>
        public IReadOnlyList<LegendChoice>? Choices { get; init; }
    }

    /// <summary>A mutually-exclusive sub-option of a legend row.</summary>
    private sealed class LegendChoice
    {
        public required string Key { get; init; }
        public required string Label { get; init; }
        public required Func<bool> IsSelected { get; init; }
        public required Action Select { get; init; }
    }

    /// <summary>POI kind → display name (kept in sync with build_data's kinds).</summary>
    private static readonly Dictionary<string, string> PoiKindLabels = new()
    {
        ["钥匙"] = "钥匙",
        ["解除陷阱"] = "密室陷阱",
        ["喷灯"] = "BBQ-S43 喷灯",
        ["阀门手轮"] = "阀门手轮",
    };

    /// <summary>Chinese display label for a loot container normalizedName.</summary>
    private static string LootKindLabel(string kind) => kind switch
    {
        "duffle-bag" => "旅行包",
        "weapon-box" => "武器箱",
        "weapon-rack" => "武器架",
        "jacket" => "夹克",
        "drawer" => "抽屉",
        "filing-cabinet" => "档案柜",
        "safe" => "保险箱",
        "bank-safe" => "银行保险柜",
        "medcase" => "医疗箱",
        "medbag" => "医疗包",
        "toolbox" => "工具箱",
        "wooden-crate" => "木箱",
        "wooden-ammo-box" => "弹药箱",
        "grenade-box" => "手榴弹箱",
        "dead-scav" => "尸体(Scav)",
        "civilian-body" => "尸体(平民)",
        "pmc-body" => "尸体(PMC)",
        "cash-register" => "收银机",
        "bank-cash-register" => "银行收银机",
        "plastic-suitcase" => "塑料手提箱",
        "technical-supply-crate" => "技术物资箱",
        "medical-supply-crate" => "医疗物资箱",
        "ration-supply-crate" => "配给物资箱",
        "pc-block" => "电脑机箱",
        "shturmans-stash" => "Shturman 藏匿点",
        _ => kind,
    };

    /// <summary>Icon stem for each loot container kind (Assets/legend/*.png).</summary>
    private static string LootKindIcon(string kind) => kind switch
    {
        "duffle-bag" => "loot-duffle-bag",
        "drawer" or "filing-cabinet" => "loot-drawer",
        "weapon-box" or "weapon-rack" => "loot-weapon-box",
        "toolbox" => "loot-toolbox",
        "jacket" => "loot-jacket",
        "pc-block" => "loot-pc-block",
        "grenade-box" => "loot-grenade-box",
        "dead-scav" or "civilian-body" or "scav-body"
            or "lab-technician-body" or "pmc-body" => "loot-dead-scav",
        "technical-supply-crate" => "loot-technical-crate",
        "medical-supply-crate" => "loot-medical-crate",
        "medcase" or "medbag" => "loot-medbox",
        "safe" or "bank-safe" or "cash-register" or "bank-cash-register" => "loot-safe",
        "ration-supply-crate" => "loot-ration-crate",
        "wooden-crate" or "wooden-ammo-box" => "loot-ammo-box",
        "plastic-suitcase" => "loot-weapon-box",
        _ => "loot-toolbox",
    };

    /// <summary>Icon stem for a POI kind (Assets/legend/*.png); null = dot only.</summary>
    private static string? PoiKindIcon(string kind) => kind switch
    {
        "钥匙" => "key-cultist-1",
        "解除陷阱" => "lock",
        "喷灯" => "loot-toolbox",
        "阀门手轮" => "loot-toolbox",
        _ => null,
    };

    /// <summary>
    /// Index of the floor deck the canvas is actually drawing, or -1 while the
    /// whole map is shown. Counts follow this, not the combo selection: the
    /// floor bitmap decodes asynchronously and the combo changes first.
    /// </summary>
    private int ActiveFloorIndex()
    {
        if (_currentMap is null || MapView.Layers.Count != 1) return -1;
        return FloorPicker.IndexOfSelected(_currentMap.Layers, MapView.Layers[0].Source);
    }

    /// <summary>Markers of <paramref name="points"/> that belong on the drawn floor.</summary>
    private static int CountOnFloor(
        MapDefinition map, IReadOnlyList<IHeightMarker> points, int activeFloor)
        => FloorPicker.CountShown(
            points, FloorPicker.ResolveMarkerLayers(map.Layers, points), activeFloor);

    /// <summary>Per-kind loot counts for the drawn floor; kinds absent on this
    /// floor are missing (callers read 0), so the legend badge drops to blank
    /// while the row stays available to switch that kind back on.</summary>
    private static Dictionary<string, int> CountLootOnFloor(MapDefinition map, int activeFloor)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var floors = FloorPicker.ResolveMarkerLayers(map.Layers, map.Loot);
        for (var i = 0; i < map.Loot.Count; i++)
        {
            if (!FloorPicker.ShowsOnFloor(floors, i, activeFloor)) continue;
            var kind = map.Loot[i].Kind;
            counts[kind] = counts.TryGetValue(kind, out var n) ? n + 1 : 1;
        }
        return counts;
    }

    /// <summary>Collect the legend rows for the current map's display state.</summary>
    private List<LegendRow> CollectLegendRows()
    {
        var map = _currentMap;
        var activeFloor = ActiveFloorIndex();
        const string points = "点位";
        const string env = "环境";
        const string items = "道具";
        const string loot = "物资";
        // Only offer toggles for marker sets this map actually has — a BTR
        // toggle on The Lab or a cache toggle on Factory is dead weight.
        var rows = new List<LegendRow>();
        if (map is null || map.Extracts.Count > 0)
        {
            rows.Add(new()
            {
                Label = "撤离点", Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.ExtractPmc),
                Icon = "extract-pmc", Group = points,
                Get = () => _settings.ShowExtracts, Set = v => _settings.ShowExtracts = v, Count = map?.Extracts.Count ?? 0,
                Choices = new[]
                {
                    new LegendChoice { Key = "all", Label = "全部",
                        IsSelected = () => _settings.ExtractFilter == "all",
                        Select = () => { _settings.ExtractFilter = "all"; ApplyDisplayOptions(); Persist(); } },
                    new LegendChoice { Key = "pmc", Label = "PMC",
                        IsSelected = () => _settings.ExtractFilter == "pmc",
                        Select = () => { _settings.ExtractFilter = "pmc"; ApplyDisplayOptions(); Persist(); } },
                    new LegendChoice { Key = "scav", Label = "Scav",
                        IsSelected = () => _settings.ExtractFilter == "scav",
                        Select = () => { _settings.ExtractFilter = "scav"; ApplyDisplayOptions(); Persist(); } },
                    new LegendChoice { Key = "shared", Label = "共享",
                        IsSelected = () => _settings.ExtractFilter == "shared",
                        Select = () => { _settings.ExtractFilter = "shared"; ApplyDisplayOptions(); Persist(); } },
                },
            });
        }
        if (map is null || map.Bosses.Count > 0)
        {
            rows.Add(new()
            {
                Label = "Boss 刷点", Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.Boss),
                Icon = "boss-shturman",
                Group = points,
                Get = () => _settings.ShowBosses, Set = v => _settings.ShowBosses = v, Count = map?.Bosses.Sum(b => b.Points.Count) ?? 0,
            });
        }
        if (map is null || map.Spawns.Count > 0)
        {
            rows.Add(new()
            {
                Label = "PMC 出生点", Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.SpawnPmc),
                Icon = "spawn-pmc",
                Group = points,
                Get = () => _settings.ShowSpawns, Set = v => _settings.ShowSpawns = v,
                Count = map is null ? 0 : CountOnFloor(map, map.Spawns, activeFloor),
            });
        }
        if (map is null || map.Transits.Count > 0)
        {
            rows.Add(new()
            {
                Label = "转移点", Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.Transit),
                Icon = "transit", Group = points,
                Get = () => _settings.ShowTransits, Set = v => _settings.ShowTransits = v, Count = map?.Transits.Count ?? 0,
            });
        }
        if (map is null || map.Btrs.Count > 0)
        {
            rows.Add(new()
            {
                Label = "BTR 站点", Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.Transit),
                Icon = "btr-model",
                Group = points,
                Get = () => _settings.ShowBtrs, Set = v => _settings.ShowBtrs = v, Count = map?.Btrs.Count ?? 0,
            });
        }
        // Tracked-task markers: the row is only offered once at least one task
        // is tracked, so the toggle never reads as a broken no-op.
        if (_quests.TrackedCount > 0)
        {
            var trackedCount = _quests.TrackedCount;
            rows.Add(new()
            {
                Label = "任务标记", Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.QuestMarkerStroke),
                Group = points,
                Get = () => _settings.ShowQuestMarkers, Set = v => { _settings.ShowQuestMarkers = v; SyncQuestMarkers(); },
                Count = _currentMap is null ? 0 : _quests.BuildMarkers(_currentMap.Key).Count,
                Choices = trackedCount > 0
                    ? new[]
                    {
                        new LegendChoice { Key = "tracked", Label = $"追踪 {trackedCount}",
                            IsSelected = () => true,
                            Select = () => { if (QuestDrawer is { IsVisible: false }) ToggleQuestDrawer(); } },
                    }
                    : null,
            });
        }
        // Buried caches belong to the loot group: they are room-level detail
        // like containers, share the per-map zoom gate (4x outdoors, 2x on
        // small maps), and sat oddly among the always-visible 点位 rows.
        if (map is null || map.Caches.Count > 0)
        {
            rows.Add(new()
            {
                Label = "物资埋藏点", Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.CacheStroke),
                Icon = "loot-ammo-box",
                Group = loot,
                Get = () => _settings.ShowCaches, Set = v => _settings.ShowCaches = v,
                Count = map is null ? 0 : CountOnFloor(map, map.Caches, activeFloor),
            });
        }
        if (map is not null)
        {
            // Loot containers: one row per container category present on the map,
            // so e.g. weapon boxes can be shown while jackets stay hidden. Row
            // membership and order stay map-wide (a kind does not vanish because
            // the current floor has none); only the badge follows the floor.
            var lootOnFloor = CountLootOnFloor(map, activeFloor);
            foreach (var group in map.Loot.GroupBy(l => l.Kind).OrderByDescending(g => g.Count()))
            {
                var kind = group.Key;
                var count = group.Count();
                if (count < 3) continue;  // single stray containers are noise
                var k = kind;
                rows.Add(new()
                {
                    Label = LootKindLabel(kind),
                    Swatch = MapCanvas.LootBrushFor(kind),
                    Icon = LootKindIcon(kind),
                    Group = loot,
                    Get = () => !_settings.HiddenLootKinds.Contains(k),
                    Set = v =>
                    {
                        if (v) _settings.HiddenLootKinds.Remove(k);
                        else if (!_settings.HiddenLootKinds.Contains(k)) _settings.HiddenLootKinds.Add(k);
                    },
                    Count = lootOnFloor.GetValueOrDefault(kind),
                });
            }
        }
        if (map is null || map.Hazards.Count > 0)
        {
            rows.Add(new()
            {
                Label = "危险区", Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.MinefieldStroke),
                Icon = "hazard",
                Group = env,
                Get = () => _settings.ShowHazards, Set = v => _settings.ShowHazards = v, Count = map?.Hazards.Count ?? 0,
            });
        }
        if (map is null || map.Labels.Count > 0)
        {
            rows.Add(new()
            {
                Label = "地名", Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.Label),
                Icon = "label",
                Group = env,
                Get = () => _settings.ShowLabels, Set = v => _settings.ShowLabels = v, Count = map?.Labels.Count ?? 0,
            });
        }

        if (map is not null && map.Pois.Count > 0)
        {
            foreach (var group in map.Pois.GroupBy(p => p.Kind).OrderBy(g => g.Key, StringComparer.CurrentCulture))
            {
                var kind = group.Key;
                var label = PoiKindLabels.GetValueOrDefault(kind, kind);
                rows.Add(new LegendRow
                {
                    Label = label,
                    Swatch = MapCanvas.PaletteBrush(MapCanvas.SwatchKind.QuestMarkerStroke),
                    Icon = PoiKindIcon(kind),
                    Group = items,
                    Get = () => !_settings.HiddenPoiKinds.Contains(kind),
                    Set = v =>
                    {
                        if (v) _settings.HiddenPoiKinds.Remove(kind);
                        else if (!_settings.HiddenPoiKinds.Contains(kind)) _settings.HiddenPoiKinds.Add(kind);
                        MapView.PoiKindsHidden = _settings.HiddenPoiKinds;
                        _overlay?.ApplyDisplayOptions(_settings);
                    },
                    Count = group.Count(),
                });
            }
        }
        return rows;
    }

    /// <summary>Re-render the docked legend from the current display state.
    /// Card rows (whole-row click target, icon left, count pill right) under
    /// group headings; closed categories fade to 40% opacity instead of an
    /// empty checkbox.</summary>
    private void RebuildLegend()
    {
        var show = _settings.ShowLegend && _currentMap is not null;
        if (show && !LegendPanel.IsVisible)
        {
            UiFx.FadeIn(LegendPanel, UiFx.Normal);
        }
        else if (!show && LegendPanel.IsVisible)
        {
            UiFx.FadeOutAndCollapse(LegendPanel, UiFx.Normal);
        }
        if (!LegendPanel.IsVisible) { LegendItems.Children.Clear(); return; }

        var rows = CollectLegendRows();
        LegendItems.Children.Clear();
        var lastGroup = "";
        foreach (var row in rows)
        {
            if (row.Group != lastGroup)
            {
                lastGroup = row.Group;
                LegendItems.Children.Add(new TextBlock
                {
                    Text = lastGroup,
                    FontSize = 9.5,
                    FontWeight = FontWeight.SemiBold,
                    LetterSpacing = 1.2,
                    Foreground = Palette.Brush(Palette.TextMuted),
                    Margin = new Thickness(2, 8, 0, 3),
                });
            }

            var card = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6),
                Background = Palette.Brush(Palette.CardAltBg),
                MinHeight = 32,
            };
            var on = row.Get();
            card.Opacity = on ? 1.0 : 0.4;

            var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var iconBitmap = row.Icon is null ? null : LoadLegendIcon(row.Icon);
            Control icon;
            if (iconBitmap is not null)
            {
                icon = new Border
                {
                    // thin outline around the artwork so mixed icon styles sit
                    // on one even baseline
                    BorderBrush = Palette.Brush(Palette.BorderStrong),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(1),
                    Child = new Image
                    {
                        Source = iconBitmap, Width = 17, Height = 17,
                        Stretch = Stretch.Uniform,
                    },
                };
            }
            else
            {
                icon = new Border
                {
                    Width = 12, Height = 12, CornerRadius = new CornerRadius(6),
                    Background = row.Swatch,
                    BorderBrush = Palette.Brush(Palette.BorderStrong),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }
            Grid.SetColumn(icon, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(icon);

            var label = new TextBlock
            {
                Text = row.Label, FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(label, 1);
            panel.Children.Add(label);

            if (row.Count > 0)
            {
                var badge = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(7, 1),
                    Background = Palette.Brush(Palette.ButtonBg),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = row.Count.ToString(), FontSize = 9.5,
                        Foreground = Palette.Brush(Palette.TextMuted),
                    },
                };
                Grid.SetColumn(badge, 2);
                panel.Children.Add(badge);
            }

            card.Child = panel;
            card.Cursor = new Cursor(StandardCursorType.Hand);
            card.PointerEntered += (_, _) => card.Background = Palette.Brush(Palette.ListHoverBg);
            card.PointerExited += (_, _) => card.Background = Palette.Brush(Palette.CardAltBg);
            card.PointerReleased += (_, _) =>
            {
                row.Set(!row.Get());
                RebuildLegend();   // re-render: opacity + badge states refresh
                ApplyDisplayOptions();
                Persist();
            };
            LegendItems.Children.Add(card);

            // Nested mutually-exclusive choices (e.g. 撤离点类型) render as a
            // compact chip row directly under the parent card.
            if (row.Choices is { Count: > 0 } choices)
            {
                var chips = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Margin = new Thickness(10, 2, 0, 2),
                };
                foreach (var choice in choices)
                {
                    var selected = choice.IsSelected();
                    var chip = new Border
                    {
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(9, 2),
                        Background = selected
                            ? Palette.Brush(Palette.Accent)
                            : Palette.Brush(Palette.ButtonBg),
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Child = new TextBlock
                        {
                            Text = choice.Label,
                            FontSize = 9.5,
                            Foreground = selected
                                ? Palette.Brush(Palette.TextOnAccent)
                                : Palette.Brush(Palette.TextSecondary),
                        },
                    };
                    chip.PointerReleased += (_, _) =>
                    {
                        choice.Select();
                        RebuildLegend();
                    };
                    chips.Children.Add(chip);
                }
                LegendItems.Children.Add(chips);
            }
        }
    }

    private Dictionary<string, Bitmap?> _legendIconCache = new(StringComparer.OrdinalIgnoreCase);

    private Bitmap? LoadLegendIcon(string stem)
    {
        if (_legendIconCache.TryGetValue(stem, out var cached)) return cached;
        Bitmap? bmp = null;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "legend", stem + ".png");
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
        _legendIconCache[stem] = bmp;
        return bmp;
    }

    /// <summary>Top-right "图例" button: toggles the docked legend on/off.
    /// Every marker switch now lives inside the legend itself.</summary>
    private void DisplayMenuButton_Click(object? sender, RoutedEventArgs e)
    {
        _settings.ShowLegend = !_settings.ShowLegend;
        ApplyDisplayOptions();
        Persist();
    }

    /// <summary>Same as <see cref="ToggleItem"/> but keeps the menu open on click.</summary>
    private static MenuItem ToggleMenuItem(string header, bool isChecked, Action<bool> onChange)
    {
        var item = ToggleItem(header, isChecked, onChange);
        item.StaysOpenOnClick = true;
        return item;
    }

    private static MenuItem ToggleItem(string header, bool isChecked, Action<bool> onChange)
    {
        var item = new MenuItem
        {
            Header = header,
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = isChecked,
        };
        item.Click += (_, _) => onChange(item.IsChecked);
        return item;
    }

    /// <summary>
    /// Debounced save: the overlay raises this on every wheel notch and every
    /// drag release, and a synchronous JSON write per notch stuttered.
    /// </summary>
    private void Persist()
    {
        if (_persistTimer is null)
        {
            _persistTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _persistTimer.Tick += (_, _) => PersistNow();
        }
        _persistTimer.Stop();
        _persistTimer.Start();
    }

    /// <summary>Write immediately (shutdown, and anything that must not be lost).</summary>
    private void PersistNow()
    {
        _persistTimer?.Stop();
        _settingsService.Save(_settings);
    }

    // ------------------------------------------------------------------
    // screenshots

    private async Task ScanScreenshotsAsync(bool quiet = false)
    {
        var dir = ResolveScreenshotDir();
        if (dir is null)
        {
            ScreenshotStatusText.Text = "截图：目录不存在";
            if (!quiet) ShowToast("未找到截图目录，请在设置中指定");
            return;
        }

        if (!quiet) ShowToast("正在扫描截图目录…");
        var files = await Task.Run(() => _screenshots.Scan(dir));
        var imported = 0;
        var deleted = 0;
        MapDefinition? latestMap = null;
        ScreenshotInfo? latestInfo = null;
        var latestTime = DateTime.MinValue;

        // Scan returns newest-first; import oldest-first so the newest
        // capture is the one left on the map (AddScreenshotInternal replaces).
        var ordered = files.OrderBy(f => f.CapturedAt == default ? f.FileTime : f.CapturedAt).ToList();
        foreach (var info in ordered)
        {
            if (!ShouldImportScreenshot(info)) continue;
            MarkScreenshotImported(info);
            AssignScreenshotMap(info);
            AddScreenshotInternal(info);
            imported++;

            var time = info.CapturedAt == default ? info.FileTime : info.CapturedAt;
            if (time > latestTime)
            {
                latestTime = time;
                latestInfo = info;
                latestMap = _repo.FindByKey(info.MapKey);
            }

            // Deferred too: see OnNewScreenshotAsync. The toast reports the
            // count that WILL be cleaned.
            if (_settings.DeleteScreenshotsAfterScan)
            {
                var path = info.FilePath;
                _ = Task.Delay(ScreenshotService.DeleteGrace)
                    .ContinueWith(_ => _screenshots.TryDeleteAfterImport(path));
                deleted++;
            }
        }

        UpdatePinsForCurrentMap();
        UpdateScreenshotCount();

        if (!quiet)
        {
            var msg = imported == 0
                ? "没有发现新的截图坐标"
                : $"已导入 {imported} 个坐标" + (deleted > 0 ? $"，清理 {deleted} 张截图" : "");
            ShowToast(msg);
        }

        // Switch map first, then pick the floor: LoadFloorLayers runs inside
        // SelectMapAsync and only trusts a height applied afterwards.
        if (latestMap is not null && _settings.AutoSwitchMap && latestMap.Key != _currentMap?.Key)
        {
            SelectMapListItem(latestMap);
            await SelectMapAsync(latestMap, remember: true);
        }

        if (latestInfo is not null && latestMap?.Key == _currentMap?.Key)
            AutoSelectLayerForPosition(latestInfo.X, latestInfo.Z, latestInfo.Y);
        SyncOverlayPlayer();
    }

    private void AssignScreenshotMap(ScreenshotInfo info)
    {
        var candidates = _repo.Maps.Where(m => m.Contains(info.X, info.Z, 25)).ToList();
        if (_detectedMapKey is not null && candidates.Any(m => m.Key == _detectedMapKey))
        {
            info.MapKey = _detectedMapKey;
            return;
        }
        if (candidates.Count == 1)
        {
            info.MapKey = candidates[0].Key;
            return;
        }
        if (_currentMap is not null && candidates.Any(m => m.Key == _currentMap.Key))
        {
            info.MapKey = _currentMap.Key;
            info.MapWasGuessed = true;
            return;
        }
        info.MapKey = _currentMap?.Key ?? _settings.SelectedMap;
        info.MapWasGuessed = true;
    }

    private bool ShouldImportScreenshot(ScreenshotInfo info) => _knownShots.ShouldImport(info);

    private void MarkScreenshotImported(ScreenshotInfo info) => _knownShots.MarkImported(info);

    // ------------------------------------------------------------------
    // guessed-map banner

    /// <summary>True while the banner offers to correct the inferred map.</summary>
    private bool _guessedBannerDismissed;

    /// <summary>
    /// The capture name carries no map id, so overlapping map bounds can only be
    /// resolved by guessing (see <see cref="AssignScreenshotMap"/>). A wrong
    /// guess silently mis-drives the floor picker, the task list and the
    /// mini-map, so say so and offer the correction instead of hiding it.
    /// </summary>
    private void UpdateGuessedMapBanner()
    {
        if (GuessedMapBar is null) return;
        var latest = _currentMap is null ? null : GetLatestPin(_currentMap.Key);
        var guessed = latest is { MapWasGuessed: true };
        if (!guessed) _guessedBannerDismissed = false;
        if (!guessed || _guessedBannerDismissed)
        {
            if (GuessedMapBar.IsVisible) UiFx.FadeOutAndCollapse(GuessedMapBar, UiFx.Fast);
            return;
        }

        if (GuessedMapBox.ItemCount == 0)
        {
            GuessedMapBox.ItemsSource = _repo.Maps.Select(m => m.DisplayName).ToList();
        }
        if (_currentMap is not null && GuessedMapBox.SelectedIndex < 0)
        {
            var index = _repo.Maps.ToList().IndexOf(_currentMap);
            if (index >= 0)
            {
                // Programmatic sync: must not look like the user picked a map.
                var was = _suppressGuessedMapSelect;
                _suppressGuessedMapSelect = true;
                try { GuessedMapBox.SelectedIndex = index; }
                finally { _suppressGuessedMapSelect = was; }
            }
        }
        GuessedMapText.Text = $"地图按坐标推断为 {_currentMap?.DisplayName}，不对就改：";
        if (!GuessedMapBar.IsVisible) UiFx.FadeIn(GuessedMapBar, UiFx.Fast);
    }

    private bool _suppressGuessedMapSelect;

    /// <summary>Move the newest capture to the map the user picked by hand.</summary>
    private async void GuessedMapBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _suppressGuessedMapSelect) return;
        if (_currentMap is null || GuessedMapBox.SelectedIndex < 0) return;
        var target = _repo.Maps[GuessedMapBox.SelectedIndex];
        var latest = GetLatestPin(_currentMap.Key);
        if (latest is null || target.Key == _currentMap.Key) return;

        // The pin belongs to the new map now: a guessed position that was filed
        // under the wrong key must not keep drawing there.
        _shotsByMap.Remove(_currentMap.Key);
        latest.MapKey = target.Key;
        latest.MapWasGuessed = false;
        ScreenshotService.RememberLatest(_shotsByMap, latest);
        _guessedBannerDismissed = true;

        SelectMapListItem(target);
        await SelectMapAsync(target, remember: true);
        AutoSelectLayerForPosition(latest.X, latest.Z, latest.Y);
        SyncOverlayPlayer();
        UpdateGuessedMapBanner();
        ShowToast($"截图点已改到 {target.DisplayName}");
    }

    private void GuessedMapDismiss_Click(object? sender, RoutedEventArgs e)
    {
        _guessedBannerDismissed = true;
        UpdateGuessedMapBanner();
    }

    /// <summary>One pin per map: the latest capture replaces the old one.
    /// Old trail dots cluttered the mini-map and the "current position" is
    /// the only thing the screenshot flow is for.</summary>
    private void AddScreenshotInternal(ScreenshotInfo info)
        => ScreenshotService.RememberLatest(_shotsByMap, info);

    private async Task OnNewScreenshotAsync(ScreenshotInfo info)
    {
        if (!_settings.ScanScreenshots) return;
        if (!ShouldImportScreenshot(info)) return;
        MarkScreenshotImported(info);

        AssignScreenshotMap(info);
        AddScreenshotInternal(info);
        UpdateScreenshotCount();

        // Render first, delete later: the pin/overlay update below must not
        // wait on file I/O, and the game may still hold the file open right
        // after writing it. The grace delay also keeps us from deleting a
        // capture the game is about to replace under the same minute-precision
        // name.
        if (_settings.AutoSwitchMap && info.MapKey != _currentMap?.Key)
        {
            var map = _repo.FindByKey(info.MapKey);
            if (map is not null)
            {
                SelectMapListItem(map);
                await SelectMapAsync(map, remember: true);
            }
        }
        else if (_currentMap?.Key == info.MapKey)
        {
            UpdatePinsForCurrentMap();
        }

        AutoSelectLayerForPosition(info.X, info.Z, info.Y);

        SyncOverlayPlayer();
        ShowToast($"新截图已定位: X {info.X:0.0}  Z {info.Z:0.0}");

        if (_settings.DeleteScreenshotsAfterScan)
            _ = Task.Delay(ScreenshotService.DeleteGrace)
                .ContinueWith(_ => _screenshots.TryDeleteAfterImport(info.FilePath));
    }

    private void UpdateScreenshotCount()
    {
        var count = _shotsByMap.Values.Sum(v => v.Count);
        ScreenshotStatusText.Text = $"截图：{count} 个坐标点";
    }

    private void ScanScreenshotsButton_Click(object? sender, RoutedEventArgs e) => _ = ScanScreenshotsAsync();

    private void LocateLatestButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentMap is null) return;
        var latest = GetLatestPin(_currentMap.Key);
        if (latest is null) return;
        MapView.ActivePin = latest;
        MapView.FocusOn(latest.X, latest.Z, 4.0);
        MapView.InvalidateVisual();
    }

    // ------------------------------------------------------------------
    // overlay

    private void OverlayButton_Click(object? sender, RoutedEventArgs e) => ToggleOverlay();

    private void ToggleOverlay() => ShowOverlay(_overlay is not { IsVisible: true });

    private void ShowOverlay(bool visible)
    {
        try
        {
            if (_overlay is null)
            {
                _overlay = new OverlayWindow(this, _settings.Clone());
                _overlay.SettingsChanged += (_, _) =>
                {
                    if (_overlay is null) return;
                    _settings.OverlayWidthFrom(_overlay);
                    Persist();
                };
                _overlay.VisibilityChanged += (_, _) =>
                {
                    if (_overlay is { IsVisible: false })
                    {
                        _settings.OverlayVisibleOnStartup = false;
                        Persist();
                    }
                    UpdateOverlayUi();
                };
                _overlay.Closed += (_, _) =>
                {
                    if (!_shuttingDown) _overlay = null;
                    UpdateOverlayUi();
                };
            }

            if (_currentMap is not null)
            {
                _overlay.SetMap(_currentMap, _repo.GetBitmap(_currentMap));
                _overlay.SetPlayer(GetLatestPin(_currentMap.Key));
                SyncOverlayFloor();
                // The overlay is created lazily, so it misses every marker sync
                // that happened while it did not exist.
                SyncQuestMarkers();
            }

            if (visible)
            {
                _overlay.ShowOverlay();
                _settings.OverlayVisibleOnStartup = true;
            }
            else
            {
                _overlay.HideOverlay();
                _settings.OverlayVisibleOnStartup = false;
            }
            Persist();
            UpdateOverlayUi();
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            ShowToast("悬浮地图打开失败: " + ex.Message);
        }
    }

    private void ToggleOverlayLock()
    {
        if (_overlay is null || !_overlay.IsVisible) return;
        _overlay.SetLocked(!_overlay.IsLocked);
        _settings.OverlayLocked = _overlay.IsLocked;
        Persist();
    }

    private void SyncOverlayPlayer()
    {
        if (_overlay is null || _currentMap is null) return;
        try
        {
            _overlay.SetMap(_currentMap, _repo.GetBitmap(_currentMap));
            _overlay.SetPlayer(GetLatestPin(_currentMap.Key));
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
        }
    }

    private void UpdateOverlayUi()
    {
        var visible = _overlay is { IsVisible: true };
        TitleOverlayButton.Content = visible ? "隐藏悬浮" : "悬浮地图";
        MapOverlayButton.Content = visible ? "隐藏悬浮" : "悬浮";
    }

    // ------------------------------------------------------------------
    // quests

    private void QuestToggleButton_Click(object? sender, RoutedEventArgs e) => ToggleQuestDrawer();

    private void ToggleQuestDrawer()
    {
        var open = !QuestDrawer.IsVisible || QuestDrawer.Width < 200;
        if (open)
        {
            _deferQuestSort = false;
            RefreshQuestScope();
            UiFx.AnimateWidth(QuestDrawer, 400);
            UiFx.FadeIn(QuestDrawer, UiFx.Normal);
            QuestSearchBox.Focus();
        }
        else
        {
            UiFx.AnimateWidth(QuestDrawer, 0);
            UiFx.FadeOutAndCollapse(QuestDrawer, UiFx.Normal);
        }
    }

    private void CloseQuestDrawer_Click(object? sender, RoutedEventArgs e)
    {
        UiFx.AnimateWidth(QuestDrawer, 0);
        UiFx.FadeOutAndCollapse(QuestDrawer, UiFx.Normal);
    }

    private void QuestSearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_initialized || _suppressQuestEvents) return;
        _deferQuestSort = false;
        RefreshQuestScope();
    }

    private void QuestFilterBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _suppressQuestEvents) return;
        _settings.QuestFilter = Math.Clamp(QuestFilterBox.SelectedIndex, 0, 2);
        Persist();
        _deferQuestSort = false;
        RefreshQuestScope();
    }

    private void QuestFollowMapCheck_Click(object? sender, RoutedEventArgs e)
    {
        if (!_initialized || _suppressQuestEvents) return;
        _settings.QuestFollowsMap = QuestFollowMapCheck.IsChecked == true;
        Persist();
        _deferQuestSort = false;
        RefreshQuestScope();
    }

    /// <summary>
    /// Switch the task system's raid mode (PVP / PVP S / PVE). Each mode has its
    /// own checklist file, so this reloads progress, re-filters the roster and
    /// re-pushes tracked markers. Map and display settings are unaffected.
    /// </summary>
    private void QuestMode_Click(object? sender, RoutedEventArgs e)
    {
        // Reached from the header flyout (MenuItem.Tag) and the drawer buttons
        // (Button.Tag); both carry the mode string in Tag.
        var mode = sender switch
        {
            Button b => b.Tag as string,
            MenuItem m => m.Tag as string,
            _ => null,
        };
        if (mode is null) return;

        var normalized = QuestModes.Normalize(mode);
        if (normalized == _settings.QuestMode) return;

        _settings.QuestMode = normalized;
        Persist();
        // SetMode re-derives CurrentFaction from the per-mode faction map, so a
        // mode switch silently swaps BEAR for USEC when that is what the other
        // mode is set to.
        _quests.SetMode(normalized);
        _deferQuestSort = false;
        UpdateQuestModeButtons();
        RefreshQuestScope();
        RefreshQuestCounts();
        if (_quests.LoadWarning is not null) ShowToast(_quests.LoadWarning);
        // A mode that has never been asked about still needs its character.
        _ = EnsureFactionChosenAsync();
    }

    /// <summary>
    /// Reflect the active raid mode on both switchers: the header pill (with its
    /// flyout menu) and the drawer's three-way button row.
    /// </summary>
    private void UpdateQuestModeButtons()
    {
        var active = QuestModes.Normalize(_settings.QuestMode);

        // Header pill: label + dot.
        if (HeaderModeText is not null) HeaderModeText.Text = QuestModes.Label(active);
        if (HeaderModeDot is not null)
        {
            HeaderModeDot.Fill = Palette.Brush(active switch
            {
                QuestModes.Pve => Palette.Success,
                QuestModes.Pvps => Palette.Accent,
                _ => Palette.Accent,
            });
        }
        if (HeaderModeButton is not null)
        {
            var faction = QuestFactions.Label(_settings.FactionFor(active));
            ToolTip.SetTip(HeaderModeButton,
                $"当前任务模式：{QuestModes.Label(active)} · {faction}（切换后任务进度独立保存）");
        }
        foreach (var (item, mode) in new[]
                 {
                     (HeaderModePvpItem, QuestModes.Pvp),
                     (HeaderModePvpsItem, QuestModes.Pvps),
                     (HeaderModePveItem, QuestModes.Pve),
                 })
        {
            if (item is null) continue;
            item.FontWeight = mode == active ? FontWeight.SemiBold : FontWeight.Normal;
        }

        // Drawer three-way switch.
        foreach (var (button, mode) in new[]
                 {
                     (QuestModePvpButton, QuestModes.Pvp),
                     (QuestModePvpsButton, QuestModes.Pvps),
                     (QuestModePveButton, QuestModes.Pve),
                 })
        {
            if (button is null) continue;
            var on = mode == active;
            button.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            button.Opacity = on ? 1.0 : 0.55;
            button.Background = on
                ? Palette.Brush(Palette.Accent)
                : Avalonia.Media.Brushes.Transparent;
            button.Foreground = on
                ? Palette.Brush(Palette.TextOnAccent)
                : Palette.Brush(Palette.TextMuted);
        }

        UpdateQuestFactionButtons();
    }

    /// <summary>
    /// Reflect the active mode's faction on the drawer's two-way switch. The
    /// faction belongs to the MODE, so this is re-run after a mode switch too.
    /// </summary>
    private void UpdateQuestFactionButtons()
    {
        var active = QuestFactions.Normalize(_settings.FactionFor(_settings.QuestMode));
        foreach (var (button, faction) in new[]
                 {
                     (QuestFactionBearButton, QuestFactions.Bear),
                     (QuestFactionUsecButton, QuestFactions.Usec),
                 })
        {
            if (button is null) continue;
            var on = faction == active;
            button.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            button.Opacity = on ? 1.0 : 0.5;
            button.Background = on
                ? Palette.Brush(Palette.Accent)
                : Avalonia.Media.Brushes.Transparent;
            button.Foreground = on
                ? Palette.Brush(Palette.TextOnAccent)
                : Palette.Brush(Palette.TextMuted);
        }
    }

    /// <summary>
    /// Switch the current mode's player faction. Progress is NOT touched: the
    /// checklist file belongs to the mode, and both variants of a chain are
    /// still tickable - only what the list shows changes.
    /// </summary>
    private void QuestFaction_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string faction) return;

        var value = QuestFactions.Normalize(faction);
        if (value.Length == 0) return;
        if (value == _settings.FactionFor(_settings.QuestMode)) return;

        _settings.SetFactionFor(_settings.QuestMode, value);
        _quests.SetFactions(_settings.QuestFaction);
        _deferQuestSort = false;
        UpdateQuestFactionButtons();
        UpdateQuestModeButtons();
        RefreshQuestScope();
        RefreshQuestCounts();
        Persist();
    }

    /// <summary>
    /// Ask for the faction once per raid mode and persist the answer. Closing
    /// the dialog without picking keeps BEAR (the default) so the list is never
    /// left unfiltered forever; the toast says where to change it.
    /// </summary>
    private async Task EnsureFactionChosenAsync()
    {
        if (_settings.FactionFor(_settings.QuestMode).Length > 0)
        {
            UpdateQuestFactionButtons();
            return;
        }

        string? picked;
        try
        {
            var dialog = new FactionPickWindow(QuestModes.Label(_settings.QuestMode));
            WindowChrome.Attach(dialog);
            picked = await dialog.ShowDialog<string?>(this);
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            picked = null;
        }

        var value = QuestFactions.Normalize(picked);
        var fallback = value.Length == 0;
        _settings.SetFactionFor(_settings.QuestMode, fallback ? QuestFactions.Bear : value);
        _quests.SetFactions(_settings.QuestFaction);
        UpdateQuestFactionButtons();
        UpdateQuestModeButtons();
        _deferQuestSort = false;
        RefreshQuestScope();
        RefreshQuestCounts();
        PersistNow();

        if (fallback)
            ShowToast($"已先按 BEAR 处理；任务抽屉里可以改成 USEC（{QuestModes.Label(_settings.QuestMode)} 单独记）");
    }

    /// <summary>Recompute the quest list for the current map + search + filter.
    /// A jump sets <see cref="_deferQuestSort"/> so every refresh caused by the
    /// map switch keeps the current row order; the next user-driven refresh
    /// (filter, search, drawer open) resets it and re-sorts normally.</summary>
    private bool _deferQuestSort;

    private void RefreshQuestScope()
    {
        if (_currentMap is null) return;
        var query = QuestSearchBox.Text ?? "";
        _quests.SetMap(_currentMap.Key, _settings.QuestFollowsMap);
        _quests.SetQuery(query);
        _quests.SetFilter(Math.Clamp(QuestFilterBox.SelectedIndex, 0, 2));
        if (_deferQuestSort)
        {
            // Keep row order: just re-bind tracking/completion state.
            foreach (var row in _quests.VisibleQuests)
                row.RefreshState(_quests.IsCompleted(row.Id), _quests.IsTracked(row.Id));
            RefreshQuestCounts();
            SyncQuestMarkers();
            return;
        }
        _quests.Apply();
        RefreshQuestCounts();
        SyncQuestMarkers();
    }

    /// <summary>主轴章节勾选：写回进度文件并刷新计数。</summary>
    private void StoryCheckBox_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: StoryRow row } box) return;
        _quests.SetStoryDone(row.Id, box.IsChecked == true);
        RefreshQuestCounts();

        // With 「隐藏已完成」 on, the row has to leave the list. Post it so the
        // click finishes on a live container instead of being torn down inside
        // the handler.
        if (_quests.HideDoneStories) Dispatcher.UIThread.Post(_quests.RefreshStoryView);
    }

    /// <summary>「隐藏已完成」：只过滤剧情列表，不改任何进度数据。</summary>
    private void StoryHideDone_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box) return;
        _quests.HideDoneStories = box.IsChecked == true;
        _settings.StoryHideDone = _quests.HideDoneStories;
        _quests.RefreshStoryView();
        Persist();
    }

    /// <summary>
    /// Branch option clicked (门票 · 选择你要做的结局). Writing the row's pick
    /// persists it and re-resolves every dependent chapter's objective list.
    /// </summary>
    private void StoryChoice_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: StoryChoiceOption option } button) return;

        // The RadioButton lives inside the option ItemsControl, so its
        // DataContext is the OPTION, not the row. Follow the back-reference the
        // service set while building rows.
        var row = option.Owner ?? button.DataContext as StoryRow;
        if (row is null) return;

        // A RadioButton can be clicked off; a branch has no "unset" state once
        // the user has committed, so put it straight back.
        if (button.IsChecked != true)
        {
            button.IsChecked = true;
            return;
        }

        row.SelectedChoice = option.Value;
        RefreshQuestCounts();
    }

    /// <summary>剧情子目标勾选：写回进度，章节状态由 service 反推。</summary>
    private void StoryObjectiveCheckBox_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: StoryObjective objective } box) return;
        _quests.SetStoryObjectiveDone(objective.Id, box.IsChecked == true);
        RefreshQuestCounts();

        // Hide-done folds the ticked objective away; post so the click finishes
        // on a live container.
        if (_quests.HideDoneStories) Dispatcher.UIThread.Post(_quests.RefreshStoryView);
    }

    private void RefreshQuestCounts()
    {
        if (QuestEmptyText is not null)
            QuestEmptyText.IsVisible = _quests.VisibleQuests.Count == 0;
        var total = _quests.TotalCount;
        var completed = _quests.CompletedCount;
        var shown = _quests.VisibleQuests.Count;
        var scope = _quests.Searching || !_settings.QuestFollowsMap
            ? "全部地图"
            : _currentMap?.DisplayName ?? "全部地图";
        QuestCountText.Text = $"{scope} · 显示 {shown} · 已完成 {completed}/{total}";
        QuestStatusText.Text = $"任务 {completed}/{total} · 追踪 {_quests.TrackedCount}";
        // DatabaseDate is the stamp written into quests.json at build time; the
        // literal that used to live here was stuck on 2026-10-27 while the
        // shipped snapshot was a month newer.
        var stamp = string.IsNullOrWhiteSpace(_quests.DatabaseDate) ? "" : $"{_quests.DatabaseDate} · ";
        QuestDatabaseText.Text = $"{total} 个任务 · {stamp}本地化";
        if (StoryCountText is not null)
            StoryCountText.Text = $"剧情进度 {_quests.StoryDoneCount}/{_quests.Chapters.Count}";
        if (StoryProgressBar is not null)
        {
            StoryProgressBar.Maximum = Math.Max(1, _quests.Chapters.Count);
            StoryProgressBar.Value = _quests.StoryDoneCount;
        }
    }

    private void SyncQuestMarkers()
    {
        // Tracked-task markers belong to the current map; the mini-map renders
        // the same set so the overlay is not a blind copy of the base artwork.
        var markers = _currentMap is null || !_settings.ShowQuestMarkers
            ? Array.Empty<QuestMarker>()
            : _quests.BuildMarkers(_currentMap.Key);
        MapView.QuestMarkers = markers;
        _overlay?.SetQuestMarkers(markers);
        MapView.InvalidateVisual();
    }

    /// <summary>Row-level refresh after a progress change so the checkbox
    /// states stay truthful without re-sorting the list out from under the
    /// user's cursor. The full sort re-runs on the next map/filter/search
    /// change (see <see cref="RefreshQuestScope"/>).</summary>
    private void RefreshQuestRowStates()
    {
        foreach (var row in _quests.VisibleQuests)
            row.RefreshState(_quests.IsCompleted(row.Id), _quests.IsTracked(row.Id));
        RefreshQuestCounts();
        SyncQuestMarkers();
    }

    private void QuestList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (QuestList.SelectedItem is not QuestRow row)
        {
            _selectedQuest = null;
            QuestDetailTitle.Text = "选择一个任务";
            QuestDetailMeta.Text = "";
            QuestObjectiveList.ItemsSource = null;
            SetQuestMapButtonState(null);
            return;
        }

        _selectedQuest = row.Quest;
        QuestDetailTitle.Text = row.Title;
        QuestDetailMeta.Text = $"{row.Giver}  ·  {row.LevelText}  ·  {row.MapsText}";
        SetQuestMapButtonState(row.Quest);
        QuestObjectiveList.ItemsSource = row.Quest.Objectives
            .Select(o =>
            {
                var maps = o.Zones.Select(z => z.Map).Distinct().ToList();
                var prefix = maps.Count == 0 ? "" : $"[{string.Join("/", maps.Select(MapName))}] ";
                return prefix + o.Text;
            })
            .ToList();
    }

    /// <summary>Enable the 任务地点图 button only when the quest ships local
    /// artwork; the tooltip says why it is disabled (or how many pages). No
    /// click-to-discover.</summary>
    private void SetQuestMapButtonState(Quest? quest)
    {
        if (OpenQuestMapImageButton is null) return;
        var has = quest is not null && _localGuides.HasLocalImages(quest.Id);
        OpenQuestMapImageButton.IsEnabled = has;
        ToolTip.SetTip(OpenQuestMapImageButton, quest is null
            ? "先选择一个任务"
            : has
                ? "查看该任务的地点标注图"
                : "该任务没有本地地点图");
    }

    private string MapName(string key) => _repo.FindByKey(key)?.DisplayName ?? key;

    private void ToggleSelectedQuestButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedQuest is null) return;
        var row = _quests.VisibleQuests.FirstOrDefault(r => r.Id == _selectedQuest.Id);
        if (row is not null)
            row.IsCompleted = !row.IsCompleted;
        else
            _quests.SetCompleted(_selectedQuest.Id, !_quests.IsCompleted(_selectedQuest.Id));

        // Re-run the active filter/sort: otherwise a task completed while the
        // "未完成" filter is on stays in the list and the click looks ignored.
        _deferQuestSort = false;
        RefreshQuestScope();
    }

    /// <summary>Jump to the task's map (prompt when it spans several maps).</summary>
    private async void QuestJumpButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string questId }) return;
        var quest = _quests.FindById(questId);
        if (quest is null) return;
        var maps = quest.ZoneMaps
            .Select(_repo.FindByKey)
            .Where(m => m is not null)
            .Select(m => m!)
            .ToList();

        // Objectives without coordinates still name the raid(s) they happen on;
        // fall back to that list so hand-in/visit tasks keep a jump button.
        if (maps.Count == 0)
        {
            maps = quest.Maps
                .Select(_repo.FindByKey)
                .Where(m => m is not null)
                .Select(m => m!)
                .DistinctBy(m => m.Key)
                .ToList();
        }

        if (maps.Count == 0)
        {
            ShowToast("该任务没有关联地图（击杀/交付类任务）");
            return;
        }

        MapDefinition? target;
        if (maps.Count == 1)
        {
            target = maps[0];
        }
        else
        {
            target = await PickMapAsync(quest, maps);
            if (target is null) return;
        }

        // The map switch inside NavigateToAsync refreshes the quest list; keep
        // the current sort until the next user-driven refresh, otherwise the
        // promoted tracked task scrolls the list and the next jump click
        // lands on the wrong row.
        _deferQuestSort = true;
        await NavigateToAsync(target, remember: true);
        if (!_quests.IsTracked(quest.Id)) _quests.SetTracked(quest.Id, true);

        // ProgressChanged already re-synced the row states without re-sorting
        // (see RefreshQuestRowStates), so the list keeps its scroll position.

        // A task often scatters several zones across one map; mark every one of
        // them and centre on the group so nothing needs a second search.
        // Kill-area objectives only carry a polygon anchor, not a real place:
        // jumping there would drop a confident-looking pin in the middle of a
        // 1 km kill zone. The map still opens; it just gets no point pins.
        var zones = quest.PointZonesFor(target.Key).ToList();
        if (zones.Count > 0)
        {
            var seen = new HashSet<(int, int)>();
            var pins = zones
                .Where(z => seen.Add(((int)Math.Round(z.X), (int)Math.Round(z.Z))))
                .Select((z, i) => (z.X, z.Z, i == 0 ? quest.Title : ""))
                .ToList();
            MapView.SetFocusPins(pins);
            ShowToast($"已跳转到 {target.DisplayName}" + (pins.Count > 1 ? $"（{pins.Count} 个任务点）" : ""));
        }
        else
        {
            // Either no coordinates at all (hand-in tasks) or only a kill
            // area polygon (which is not a point): say which, instead of
            // silently drawing nothing.
            MapView.ClearFocusPin();
            var hasKillArea = quest.ObjectivesFor(target.Key).Any(o => o.IsKillArea && o.Zones.Count > 0);
            ShowToast(hasKillArea
                ? $"已跳转到 {target.DisplayName}（该任务是击杀区域，不显示单点标点）"
                : $"已跳转到 {target.DisplayName}（该任务没有具体地点坐标）");
        }
    }

    /// <summary>Jump to the map (and calibrated marker) of one story objective.</summary>
    private async void StoryJumpButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: StoryObjective objective }) return;
        var target = _repo.FindByKey(objective.Map);
        if (target is null)
        {
            ShowToast("该目标没有关联地图");
            return;
        }

        await NavigateToAsync(target, remember: true);

        if (objective.HasCoordinates)
        {
            MapView.SetFocusPin(objective.X, objective.Z, objective.Text, focus: true);
            ShowToast($"已跳转到 {target.DisplayName} 的目标位置");
        }
        else
        {
            MapView.ClearFocusPin();
            ShowToast($"已跳转到 {target.DisplayName}（该目标无精确坐标）");
        }
    }

    /// <summary>
    /// Switch the sidebar selection and load a map. Every jump action (task,
    /// story objective, list click) goes through here so the selection state,
    /// the list highlight and the async load cannot drift apart.
    /// </summary>
    private async Task NavigateToAsync(MapDefinition map, bool remember)
    {
        SelectMapListItem(map);
        await SelectMapAsync(map, remember);
    }


    private async Task<MapDefinition?> PickMapAsync(Quest quest, IReadOnlyList<MapDefinition> maps)
    {
        var dialog = new MapPickWindow(quest.Name, maps);
        WindowChrome.Attach(dialog);
        return await dialog.ShowDialog<MapDefinition?>(this);
    }

    /// <summary>大傻哥 (eftarkov.com) task page: /task/{id}.</summary>
    private const string WikiPageBase = "https://www.eftarkov.com/task/";

    private void OpenWikiButton_Click(object? sender, RoutedEventArgs e) => OpenQuestPage();

    /// <summary>Show the task's annotated location map inside the app.</summary>
    private void OpenQuestMapImageButton_Click(object? sender, RoutedEventArgs e) => OpenQuestMapImage();

    private void OpenQuestPage()
    {
        var id = _selectedQuest?.Id;
        if (string.IsNullOrWhiteSpace(id))
        {
            ShowToast("请先选择一个任务");
            return;
        }

        OpenExternalUrl(WikiPageBase + id);
    }

    /// <summary>
    /// Show the task's guide pictures (the annotated location shots), not the
    /// wiki cover art. Falls back to the cover when the page has no guide image.
    /// </summary>
    private async void OpenQuestMapImage()
    {
        var quest = _selectedQuest;
        if (quest is null || string.IsNullOrWhiteSpace(quest.Id))
        {
            ShowToast("请先选择一个任务");
            return;
        }

        var caption = string.IsNullOrWhiteSpace(quest.Name) ? quest.Id : quest.Name;

        // Bundled local guides only: the toolbox assets are hand-verified and
        // the wiki scrape has proven unreliable (wrong/cover images), so no
        // network fallback when the quest ships with local artwork.
        var local = _localGuides.GetLocalImages(quest.Id);
        if (local.Count > 0)
        {
            var viewer = new ImageViewerWindow("任务地点图 · " + caption, local);
            WindowChrome.Attach(viewer);
            viewer.Show(this);
            return;
        }

        ShowToast("这个任务没有本地地点图");
    }

    /// <summary>Clicking a quest marker selects the task and opens its guide pictures.</summary>
    private void OnMarkerClicked(object? sender, QuestMarker marker)
    {
        if (marker is null || string.IsNullOrWhiteSpace(marker.QuestId)) return;

        var quest = _quests.FindById(marker.QuestId);
        if (quest is null) return;

        _selectedQuest = quest;
        QuestDetailTitle.Text = quest.Title;
        QuestDetailMeta.Text = $"{quest.Trader}  ·  {quest.LevelText}  ·  {quest.MapsText}";
        SetQuestMapButtonState(quest);

        OpenMarkerGuide(marker);
    }

    /// <summary>
    /// Open the guide pictures owned by one map marker. The marker's page list
    /// is coordinate-scoped; if it is empty, or if none of those files exist,
    /// fall back to the whole gallery so a click never goes nowhere. Shared by
    /// the main map and the floating mini-map.
    /// </summary>
    internal void OpenMarkerGuide(QuestMarker marker, bool topmost = false)
    {
        if (marker is null || string.IsNullOrWhiteSpace(marker.QuestId)) return;

        var quest = _quests.FindById(marker.QuestId);
        if (quest is null) return;

        var local = marker.GuidePages is { Count: > 0 }
            ? _localGuides.GetLocalImages(quest.Id, marker.GuidePages)
            : _localGuides.GetLocalImages(quest.Id);

        // A build can point at pages that were later pruned from the bundle.
        // Fall back rather than swallowing the click.
        if (local.Count == 0 && marker.GuidePages is { Count: > 0 })
            local = _localGuides.GetLocalImages(quest.Id);

        if (local.Count == 0)
        {
            ShowToast("这个任务没有本地地点图");
            return;
        }

        var viewer = new ImageViewerWindow("任务地点图 · " + quest.Title, local)
        {
            Topmost = topmost,
        };
        WindowChrome.Attach(viewer);
        viewer.Show(this);
    }

    private void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast("无法打开浏览器: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------
    // settings

    private async void SettingsButton_Click(object? sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_settings.Clone(), _hotkeys.LastError);
        WindowChrome.Attach(window);
        var saved = await window.ShowDialog<bool>(this);
        if (!saved) return;
        _settings = window.Settings;
        _settings.Normalize();
        Persist();
        ApplySettings();

        // An import rewrote the progress files on disk; reload them so the
        // checklist, the counts and the map markers all agree with the file.
        if (window.ProgressImported)
        {
            _quests.SetMode(_settings.QuestMode);
            _quests.Load();
            RefreshQuestScope();
            RefreshQuestCounts();
            if (_quests.LoadWarning is not null) ShowToast(_quests.LoadWarning);
        }
    }

    private async void ApplySettings()
    {
        ApplyDisplayOptions();
        _hotkeys.Update(_settings.OverlayHotkey, _settings.OverlayLockHotkey);
        _hotkeys.Install();

        _logs.Stop();
        _logs.MapDetected -= OnMapDetected;
        _logs.MapDetected += OnMapDetected;
        if (_settings.AutoDetect) _logs.Start(_settings.LogsPath);
        else
        {
            RaidStatusText.Text = "自动识别已关闭";
            RaidStatusDot.Fill = Palette.Brush(Palette.TextDim);
        }

        _screenshots.StopWatching();
        var shotDir = ResolveScreenshotDir();
        if (shotDir is not null)
        {
            _screenshots.StartWatching(shotDir, info => Dispatcher.UIThread.Post(() => _ = OnNewScreenshotAsync(info)));
            _settings.ScreenshotsPath = shotDir;
        }

        _suppressQuestEvents = true;
        try
        {
            QuestFollowMapCheck.IsChecked = _settings.QuestFollowsMap;
        }
        finally
        {
            _suppressQuestEvents = false;
        }

        _overlay?.ApplySettings(_settings);
        SyncOverlayPlayer();
        RefreshQuestScope();
        await ScanScreenshotsAsync(quiet: true);
        ShowToast("设置已保存");
    }

    // ------------------------------------------------------------------
    // window chrome

    private void HeaderBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual visual && visual.FindAncestorOfType<Button>() is not null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        BeginMoveDrag(e);
    }

    private void MinimizeButton_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object? sender, RoutedEventArgs e) => Close();

    private void MapSearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_initialized) return;
        ApplyMapFilter(MapSearchBox.Text ?? "");
    }

    private void ResetViewButton_Click(object? sender, RoutedEventArgs e) => MapView.ResetView();

    private void ZoomInButton_Click(object? sender, RoutedEventArgs e) => MapView.ZoomIn();

    private void ZoomOutButton_Click(object? sender, RoutedEventArgs e) => MapView.ZoomOut();

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.F)
        {
            MapSearchBox.Focus();
            MapSearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && QuestDrawer.IsVisible)
        {
            UiFx.AnimateWidth(QuestDrawer, 0);
            UiFx.FadeOutAndCollapse(QuestDrawer, UiFx.Normal);
            e.Handled = true;
        }
    }

    private void UpdateZoomText() => ZoomText.Text = $"{MapView.Zoom * 100:0}%";

    private void UpdatePinLabels()
    {
        if (_currentMap is null) return;
        LocateLatestButton.IsVisible = GetLatestPin(_currentMap.Key) is not null;
        PinCountText.Text = $"{GetPins(_currentMap.Key).Count} 个截图点";
    }

    private void ShowToast(string message)
    {
        HintText.Text = message;
        UiFx.FadeIn(HintText, UiFx.Fast);
        if (_toastTimer is null)
        {
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer?.Stop();
                HintText.Text = _defaultHint;
            };
        }
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // × minimizes to the tray instead of exiting; real exit is the tray
        // menu's 退出 (or a platform Exit()). On that path CancelClose is
        // false and the teardown below runs as before.
        if (!_shuttingDown)
        {
            e.Cancel = true;
            WindowState = WindowState.Minimized;
            Hide();
            return;
        }

        _settings.SelectedMap = _currentMap?.Key ?? _settings.SelectedMap;
        if (_overlay is not null)
        {
            _settings.OverlayWidthFrom(_overlay);
            _settings.OverlayLocked = _overlay.IsLocked;
            _settings.OverlayOpacity = _overlay.OverlayOpacityValue;
            _overlay.AllowClose();
            _overlay.Close();
        }
        _tray?.Dispose();
        _tray = null;
        PersistNow();
        _hotkeys.Dispose();
        _logs.Dispose();
        _screenshots.Dispose();
        _quests.FlushProgress();
    }

    /// <summary>Tray icon: click restores the window, menu has 打开 / 退出.</summary>
    private void InitTrayIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppPaths.AssetsDir, "TarkovAtlas.ico");
            var appIcon = File.Exists(iconPath) ? new WindowIcon(iconPath) : null;
            _tray = new TrayIcon { Icon = appIcon, ToolTipText = "Tarkov Atlas", IsVisible = true };
            _tray.Clicked += (_, _) => RestoreFromTray();

            var menu = new NativeMenu();
            var open = new NativeMenuItem("打开");
            open.Click += (_, _) => RestoreFromTray();
            var quit = new NativeMenuItem("退出");
            quit.Click += (_, _) => ExitApplication();
            menu.Add(open);
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(quit);
            _tray.Menu = menu;
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);   // tray is optional; never block startup
        }
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApplication()
    {
        _shuttingDown = true;
        Close();
        if (Application.Current?.ApplicationLifetime
            is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }
}
