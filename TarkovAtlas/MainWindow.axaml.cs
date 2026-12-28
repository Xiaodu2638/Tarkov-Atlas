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
    private bool _suppressMapPicker;
    private bool _hasPlayerPosition;
    private bool _manualLayerPick;
    /// <summary>Index into _floorLayers currently selected (-1 = none).</summary>
    private int _selectedFloorIndex = -1;
    /// <summary>Map-only mode: title bar and both panels hidden (F11 / Esc).</summary>
    private bool _mapOnlyMode;

    private AppSettings _settings = new();
    private MapDefinition? _currentMap;
    private OverlayWindow? _overlay;
    private Quest? _selectedQuest;
    private string? _detectedMapKey;
    private bool _initialized;
    private bool _shuttingDown;
    private bool _suppressQuestEvents;
    private TrayIcon? _tray;
    private DispatcherTimer? _persistTimer;
    private DispatcherTimer? _toastTimer;
    private bool _questDrawerOpen;
    private QuestTrackerWindow? _trackerWindow;
    /// <summary>Which list the task drawer shows: "side" or "story".</summary>
    private string _questTab = "side";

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
        MapView.SiteMarkerActivated += OnSiteMarkerActivated;
        MapView.ViewChanged += (_, _) => UpdateZoomText();
        _quests.ProgressChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            RefreshQuestRowStates();
            _trackerWindow?.RefreshFromHost();
        });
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

            MapPickerList.ItemsSource = _repo.Maps;
            ApplyDisplayOptions();

            _suppressQuestEvents = true;
            try
            {
                QuestFollowMapCheck.IsChecked = _settings.QuestFollowsMap;
                StoryHideDoneCheck.IsChecked = _settings.StoryHideDone;
            }
            finally
            {
                _suppressQuestEvents = false;
            }

            QuestList.ItemsSource = _quests.VisibleQuests;
            _quests.HideDoneStories = _settings.StoryHideDone;
            _quests.RefreshStoryView();
            StoryList.ItemsSource = _quests.StoryView;
            _quests.SetStorySelection(_settings.StorySelectedChapter, _settings.StorySelectedObjective);
            ApplyQuestTab();
            UpdateQuestModeButtons();
            UpdateQuestFactionButtons();
            UpdateQuestFilterButtons();
            RefreshQuestCounts();
            _quests.SetFilter(Math.Clamp(_settings.QuestFilter, 0, 2));
            _quests.SetQuery("");
            _quests.SetMap(_settings.SelectedMap, _settings.QuestFollowsMap);

            // Restore the two collapsible panels before the map is chosen so
            // the canvas gets its final width from the start.
            ApplyPanelVisibility();

            var initial = _repo.FindByKey(_settings.SelectedMap) ?? _repo.Maps.FirstOrDefault();
            if (initial is not null)
            {
                SyncMapPickerSelection(initial);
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
            }
            else
            {
                ShowToast("未找到游戏日志，请在设置中指定目录");
            }
        }

        var shotDir = ResolveScreenshotDir();
        if (shotDir is not null)
        {
            _screenshots.StartWatching(shotDir, info => Dispatcher.UIThread.Post(() => _ = OnNewScreenshotAsync(info)));
        }
        else
        {
            ShowToast("截图目录不存在，请在设置中指定");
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

            ShowToast("战局 · " + map.DisplayName);

            if (_settings.AutoSwitchMap)
            {
                SyncMapPickerSelection(map);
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
    // map selection (the map picker flyout in the cold title bar)

    private void CurrentMapButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentMap is not null) SyncMapPickerSelection(_currentMap);
    }

    /// <summary>Select the map in the picker flyout without re-entering
    /// SelectMapAsync (programmatic sync).</summary>
    private void SyncMapPickerSelection(MapDefinition map)
    {
        _suppressMapPicker = true;
        try
        {
            MapPickerList.SelectedItem = map;
            MapPickerList.ScrollIntoView(map);
            CurrentMapText.Text = map.DisplayName;
        }
        finally
        {
            _suppressMapPicker = false;
        }
    }

    /// <summary>Clear the selection when the picker opens so picking the map
    /// that is already current still raises SelectionChanged and closes the
    /// flyout (clicking the selected row is a no-op otherwise).</summary>
    private void CurrentMapFlyout_Opening(object? sender, EventArgs e)
    {
        if (sender is Flyout flyout && flyout.Content is ListBox list) list.SelectedItem = null;
    }

    private async void MapPickerList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _suppressMapPicker) return;
        if (MapPickerList.SelectedItem is MapDefinition map)
        {
            CurrentMapButton.Flyout?.Hide();
            await SelectMapAsync(map, remember: true);
        }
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

        CurrentMapText.Text = map.DisplayName;
        MarkerPanelMapName.Text = map.DisplayName;
        MarkerPanelMeta.Text = map.MetaShort;

        if (mapChanged)
        {
            try
            {
                var bitmap = await Task.Run(() => _repo.GetBitmap(map));
                if (_currentMap?.Key != map.Key) return;
                MapView.SetMap(map, bitmap);
                MapView.ClearFocusPin();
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
        ApplyDisplayOptions();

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
    /// <summary>Short label for a building level, eftarkov style (1层 / 2层 /
    /// 地下1层). Falls back to the layer's own name for named decks (the
    /// Icebreaker decks, the Lab's Technical level).</summary>
    private static string FloorTabLabel(MapLayer layer)
    {
        var name = (layer.Name ?? "").Trim();
        var lower = name.ToLowerInvariant();
        if (lower.StartsWith("ground")) return "1层";
        if (lower.StartsWith("first level")) return "1层";
        if (lower.StartsWith("deck")) return "甲板";
        if (lower.StartsWith("second level")) return "2层";
        if (lower.StartsWith("third level")) return "3层";
        if (lower.StartsWith("underground") || lower.StartsWith("technical")
            || lower.StartsWith("tunnels") || lower.StartsWith("bunkers"))
            return "地下1层";
        if (lower.StartsWith("garage")) return "地下1层";
        if (lower.StartsWith("basement")) return "地下1层";
        var m = System.Text.RegularExpressions.Regex.Match(lower, @"^(\d+)(?:st|nd|rd|th)");
        if (m.Success)
        {
            var n = int.Parse(m.Groups[1].Value);
            return n <= 1 ? "1层" : $"{n}层";
        }
        return name;
    }

    private void RebuildFloorTabs()
    {
        FloorTabs.Children.Clear();
        for (var i = 0; i < _floorLayers.Count; i++)
        {
            var index = i;
            var view = _floorLayers[i];
            var active = i == _selectedFloorIndex;
            var button = new Button
            {
                Content = FloorTabLabel(view.Source ?? new MapLayer { Name = view.Name }),
                FontSize = 12,
                FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
                Padding = new Thickness(12, 6),
                CornerRadius = new CornerRadius(4),
                Background = active
                    ? Palette.Brush(Palette.Accent)
                    : Palette.Brush(Palette.PanelHeaderBg),
                Foreground = active
                    ? Palette.Brush(Palette.TextOnAccent)
                    : Palette.Brush(Palette.TextSecondary),
                BorderThickness = new Thickness(1),
                BorderBrush = active
                    ? Palette.Brush(Palette.Accent)
                    : Palette.Brush(Palette.OverlayChromeBorder),
                Tag = index,
            };
            ToolTip.SetTip(button, view.Name);
            button.Click += (_, _) => SelectFloorTab(index);
            FloorTabs.Children.Add(button);
        }
        FloorTabs.IsVisible = _floorLayers.Count > 1;
    }

    private void SelectFloorTab(int index)
    {
        if (_suppressLayerSelection) return;
        if (index < 0 || index >= _floorLayers.Count || index == _selectedFloorIndex) return;

        // A deliberate pick disables auto-layer until the user switches map (or
        // re-enables it), otherwise the next screenshot would yank the view back.
        _manualLayerPick = true;
        _selectedFloorIndex = index;
        RebuildFloorTabs();
        ApplySelectedFloor();
        SyncOverlayFloor();

        if (_currentMap is not null)
        {
            var name = _floorLayers[index].Name;
            if (!string.IsNullOrWhiteSpace(name))
            {
                _settings.SelectedLayer[_currentMap.Key] = name;
                Persist();
            }
        }
    }

    private void LoadFloorLayers(MapDefinition map)
    {
        try
        {
            if (map.Layers.Count == 0)
            {
                _floorLayers = new List<FloorLayerView>();
                _selectedFloorIndex = -1;
                MapView.Layers = Array.Empty<FloorLayerView>();
                RebuildFloorTabs();
                return;
            }

            // Decoding every floor PNG up-front is what made switching to a
            // multi-deck map (Icebreaker has 16 x 4120x5255 images) feel frozen.
            // Only the label + height range is needed for the tabs; the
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
                _selectedFloorIndex = preferred is null ? -1 : views.IndexOf(preferred);
            }
            finally
            {
                _suppressLayerSelection = false;
            }
            RebuildFloorTabs();
            ApplySelectedFloor();
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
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

        var picked = FloorPicker.Select(_currentMap.Layers, x, z, y);
        if (picked is null) return;

        var match = _floorLayers.FirstOrDefault(v => ReferenceEquals(v.Source, picked));
        if (match is null) return;

        var index = _floorLayers.IndexOf(match);
        if (index < 0 || index == _selectedFloorIndex) return;

        _suppressLayerSelection = true;
        try
        {
            _selectedFloorIndex = index;
        }
        finally
        {
            _suppressLayerSelection = false;
        }
        RebuildFloorTabs();
        ApplySelectedFloor();
        SyncOverlayFloor();
    }

    /// <summary>Keep the little overlay window on the same building level.</summary>
    private void SyncOverlayFloor()
    {
        if (_overlay is null) return;
        var index = _selectedFloorIndex;
        _overlay.SetFloor(index >= 0 && index < _floorLayers.Count ? _floorLayers[index] : null);
    }

    /// <summary>Push the currently selected floor (or all of them) to the canvas.</summary>
    private async void ApplySelectedFloor()
    {
        if (_currentMap is null) { MapView.Layers = Array.Empty<FloorLayerView>(); return; }

        var index = _selectedFloorIndex;
        var view = index >= 0 && index < _floorLayers.Count ? _floorLayers[index] : null;
        if (view is null)
        {
            MapView.Layers = Array.Empty<FloorLayerView>();
            MapView.InvalidateVisual();
            RebuildMarkerPanel();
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
        // A rapid second switch may have moved on while this bitmap decoded.
        if (_selectedFloorIndex != index || !ReferenceEquals(_floorLayers.ElementAtOrDefault(_selectedFloorIndex), view))
            return;
        MapView.Layers = new[] { view };
        MapView.InvalidateVisual();
        // Panel counts follow the deck that is actually drawn, so they have to
        // wait for the same decode the artwork waits for.
        RebuildMarkerPanel();
    }

    private void UpdatePinsForCurrentMap()
    {
        if (_currentMap is null)
        {
            MapView.Pins = Array.Empty<ScreenshotInfo>();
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
    }

    private void OnPinClicked(object? sender, ScreenshotInfo pin)
    {
        HoverCoordText.Text = $"{pin.FileName}  ·  {pin.TimeText}  ·  朝向 {pin.HeadingDegrees:0}°  ·  X {pin.X:0.0}  Y {pin.Y:0.0}  Z {pin.Z:0.0}";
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
            ShowPmcExtracts = _settings.ShowPmcExtracts,
            ShowScavExtracts = _settings.ShowScavExtracts,
            ShowSharedExtracts = _settings.ShowSharedExtracts,
            ShowBosses = _settings.ShowBosses,
            ShowSpawns = _settings.ShowSpawns,
            ShowTransits = _settings.ShowTransits,
            ShowCaches = _settings.ShowCaches,
            ShowQuestMarkers = _settings.ShowQuestMarkers,
            ShowHazards = _settings.ShowHazards,
            ShowBtrs = _settings.ShowBtrs,
            ShowLoot = _settings.ShowLoot,
            ShowPois = _settings.ShowPois,
            HiddenCategoryIds = HiddenLeafIds(),
        };
        MapView.Hazards = _currentMap?.Hazards ?? new List<HazardZone>();
        MapView.InvalidateVisual();
        _overlay?.ApplyDisplayOptions(_settings);
        RebuildMarkerPanel();
    }

    // ------------------------------------------------------------------
    // marker panel (eftarkov-style category rows on the map's left)

    /// <summary>One row in the marker list: label + right-aligned count, optional
    /// indented sub-rows (the three extract factions) and a single on/off.</summary>
    /// <summary>Leaf categories currently switched off for the selected map.</summary>
    private HashSet<string> HiddenLeafIds()
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var site = _currentMap?.Site;
        if (site is null || _currentMap is null) return hidden;
        if (!_settings.HiddenSiteCategories.TryGetValue(_currentMap.Key, out var list) || list is null) return hidden;
        var parents = new HashSet<string>(site.Categories.Where(c => c.ParentId is not null).Select(c => c.ParentId!), StringComparer.Ordinal);
        foreach (var id in list) if (!parents.Contains(id)) hidden.Add(id);
        return hidden;
    }

    private List<SiteCategory> DescendantLeaves(SiteMapData site, SiteCategory node)
    {
        var result = new List<SiteCategory>();
        void Visit(SiteCategory c)
        {
            var kids = site.Categories.Where(k => k.ParentId == c.Id).ToList();
            if (kids.Count == 0) { result.Add(c); return; }
            foreach (var k in kids) Visit(k);
        }
        Visit(node);
        return result;
    }

    /// <summary>The left map panel is the real eftarkov category tree: original names,
    /// order, icons and whole-map static totals. Parents are tri-state switches.</summary>
    private void RebuildMarkerPanel()
    {
        if (MarkerPanel is null) return;
        MarkerItems.Children.Clear();
        if (_currentMap is null) return;
        MarkerPanelMapName.Text = _currentMap.DisplayName;
        MarkerPanelMeta.Text = _currentMap.MetaShort;
        var site = _currentMap.Site;
        if (site is null) return;
        var hidden = HiddenLeafIds();
        foreach (var row in site.Categories)
        {
            var leaves = DescendantLeaves(site, row);
            var shown = leaves.Count(l => !hidden.Contains(l.Id));
            var isLeaf = leaves.Count == 1 && ReferenceEquals(leaves[0], row);
            bool on;
            if (isLeaf) on = shown == 1;
            else on = shown > 0;
            var partial = !isLeaf && shown > 0 && shown < leaves.Count;
            var bmp = LoadLegendIcon(row.Icon);
            // Never present a fabricated icon: rows are backed by a packaged site file.
            if (bmp is null) continue;
            var card = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8 + row.Depth * 18, isLeaf ? 6 : 7, 8, isLeaf ? 6 : 7),
                Background = Avalonia.Media.Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Tag = row,
            };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
            grid.Children.Add(new Image { Source = bmp, Width = isLeaf ? 17 : 19, Height = isLeaf ? 17 : 19,
                Opacity = on ? 1.0 : 0.42, VerticalAlignment = VerticalAlignment.Center });
            var label = new TextBlock
            {
                Text = row.Name,
                FontSize = isLeaf ? 12.5 : 13,
                FontWeight = isLeaf ? FontWeight.Normal : FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 4, 0),
                Foreground = on ? Palette.Brush(Palette.TextPrimary) : Palette.Brush(Palette.TextMuted),
            };
            Grid.SetColumn(label, 1); grid.Children.Add(label);
            var badge = new TextBlock
            {
                Text = row.Count.ToString(),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 6, 0),
                Foreground = on ? Palette.Brush(Palette.TextMuted) : Palette.Brush(Palette.TextDim),
            };
            Grid.SetColumn(badge, 2); grid.Children.Add(badge);
            var state = new TextBlock
            {
                Text = partial ? "−" : (on ? "✓" : "□"),
                FontSize = 12,
                Width = 16,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = on ? Palette.Brush(Palette.Accent) : Palette.Brush(Palette.TextDim),
            };
            Grid.SetColumn(state, 3); grid.Children.Add(state);
            card.Child = grid;
            card.PointerEntered += (_, _) => card.Background = Palette.Brush(Palette.ListHoverBg);
            card.PointerExited += (_, _) => card.Background = Avalonia.Media.Brushes.Transparent;
            card.PointerReleased += (_, _) =>
            {
                if (_currentMap is null || _currentMap.Site is null) return;
                var current = HiddenLeafIds();
                var leafNodes = DescendantLeaves(_currentMap.Site, row);
                var anyShown = leafNodes.Any(l => !current.Contains(l.Id));
                if (anyShown) foreach (var l in leafNodes) current.Add(l.Id);
                else foreach (var l in leafNodes) current.Remove(l.Id);
                if (current.Count == 0) _settings.HiddenSiteCategories.Remove(_currentMap.Key);
                else _settings.HiddenSiteCategories[_currentMap.Key] = current.OrderBy(x => x, StringComparer.Ordinal).ToList();
                ApplyDisplayOptions();
                Persist();
            };
            MarkerItems.Children.Add(card);
        }
    }

    private Dictionary<string, Bitmap?> _legendIconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Loads a legacy legend swatch (stem) or a real packaged site icon (file name).</summary>
    private Bitmap? LoadLegendIcon(string stem)
    {
        if (_legendIconCache.TryGetValue(stem, out var cached)) return cached;
        Bitmap? bmp = null;
        try
        {
            var safe = Path.GetFileName(stem);
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "mapicons", safe);
            if (!File.Exists(path)) path = Path.Combine(AppContext.BaseDirectory, "Assets", "legend", stem + ".png");
            if (File.Exists(path))
            {
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                bmp = new Bitmap(stream);
            }
        }
        catch { bmp = null; }
        _legendIconCache[stem] = bmp;
        return bmp;
    }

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

    /// <summary>
    /// Index of the floor deck the canvas is actually drawing, or -1 while the
    /// whole map is shown. Counts follow this, not the tab selection: the
    /// floor bitmap decodes asynchronously and the selection changes first.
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

    /// <summary>Left vs right panel visibility, including the map-only mode.</summary>
    private void ApplyPanelVisibility()
    {
        var showMarkers = !_mapOnlyMode && _settings.ShowMarkerPanel;
        var showTasks = !_mapOnlyMode && _settings.ShowQuestPanel;
        MarkerPanel.IsVisible = showMarkers;
        MarkerPanelRail.IsVisible = !_mapOnlyMode && !_settings.ShowMarkerPanel;
        SyncQuestDrawer(showTasks);
        // The drawer floats over the map now. Move the map's own top-right and
        // bottom-right chrome clear of it. Their Margin transitions follow the
        // drawer in (and back out) instead of jumping.
        // 12px edge gap + 400px drawer + 8px gap between map chrome and drawer.
        MapTopTools.Margin = showTasks ? new Thickness(0, 12, 420, 0) : new Thickness(0, 12, 12, 0);
        MapZoomBar.Margin = showTasks ? new Thickness(0, 0, 420, 12) : new Thickness(0, 0, 12, 12);
        HeaderBar.IsVisible = !_mapOnlyMode;
    }

    /// <summary>
    /// The quest drawer is laid out inside the 400px column at the map's right
    /// edge but is drawn over the map. It stays in the layout tree even when
    /// closed (transparent, parked past the right edge, hit-test disabled), so
    /// all its rows are realised at startup. Opening is then only a 240ms
    /// slide/fade transition — no list construction on the click path.
    /// </summary>
    private void SyncQuestDrawer(bool show)
    {
        if (show == _questDrawerOpen) return;
        _questDrawerOpen = show;
        // Always visible in the layout tree so the list stays pre-warmed;
        // the closed state is fully transparent, off-edge and click-through.
        QuestDrawer.IsVisible = true;
        QuestDrawer.IsHitTestVisible = show;
        QuestDrawer.Opacity = show ? 1 : 0;
        QuestDrawer.Margin = show ? new Thickness(0, 12, 12, 12) : new Thickness(0, 12, -400, 12);
    }

    private void ToggleMarkerPanel_Click(object? sender, RoutedEventArgs e)
    {
        _settings.ShowMarkerPanel = !_settings.ShowMarkerPanel;
        ApplyPanelVisibility();
        RebuildMarkerPanel();
        Persist();
    }

    private void ToggleMapOnlyMode(bool on)
    {
        if (_mapOnlyMode == on) return;
        _mapOnlyMode = on;
        ApplyPanelVisibility();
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
            SyncMapPickerSelection(latestMap);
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

        SyncMapPickerSelection(target);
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
                SyncMapPickerSelection(map);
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
        // Counts live in the hover line and the locate button; no persistent
        // status strip anymore.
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
    }

    // ------------------------------------------------------------------
    // quests

    private void CloseQuestDrawer_Click(object? sender, RoutedEventArgs e)
    {
        _settings.ShowQuestPanel = false;
        ApplyPanelVisibility();
        Persist();
    }

    private void OpenTaskTracker_Click(object? sender, RoutedEventArgs e)
    {
        if (_trackerWindow is not null)
        {
            _trackerWindow.Activate();
            return;
        }
        try
        {
            var window = new QuestTrackerWindow(_quests, () => _settings, PersistNow,
                SwitchQuestMode, SwitchQuestFaction, () => _trackerWindow = null);
            _trackerWindow = window;
            window.Show(this);
        }
        catch (Exception ex)
        {
            _trackerWindow = null;
            AppPaths.LogCrash(ex);
            ShowToast("任务追踪看板打开失败，详情已写入崩溃日志");
        }
    }

    private void ToggleQuestDrawer_Click(object? sender, RoutedEventArgs e)
    {
        _settings.ShowQuestPanel = !_settings.ShowQuestPanel;
        ApplyPanelVisibility();
        if (_settings.ShowQuestPanel)
        {
            _deferQuestSort = false;
            // Focus after the first slide frame has had a chance to paint; it
            // is not on the critical path for starting the transition.
            Dispatcher.UIThread.Post(() =>
            {
                if (_settings.ShowQuestPanel && !_mapOnlyMode) QuestSearchBox.Focus();
            }, DispatcherPriority.Background);
        }
        Persist();
    }

    private void QuestSearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_initialized || _suppressQuestEvents) return;
        _deferQuestSort = false;
        RefreshQuestScope();
    }

    /// <summary>Two independent lists in the drawer: side tasks and main-story chapters.</summary>
    private void QuestTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tab }) return;
        if (tab != "side" && tab != "story") return;
        if (_questTab == tab) return;
        _questTab = tab;
        _suppressQuestEvents = true;
        try { QuestSearchBox.Text = ""; }
        finally { _suppressQuestEvents = false; }
        ApplyQuestTab();
        if (_initialized)
        {
            _deferQuestSort = false;
            RefreshQuestScope();
        }
    }

    private void ApplyQuestTab()
    {
        var side = _questTab != "story";
        QuestListHost.IsVisible = side;
        StoryListHost.IsVisible = !side;
        QuestSideFilters.IsVisible = side;
        StoryHideDoneCheck.IsVisible = !side;
        QuestSearchBox.Watermark = side
            ? "搜索支线任务（名称 / 商人）"
            : "搜索剧情章节 / 目标";
        StyleTab(QuestSideTabButton, side);
        StyleTab(QuestStoryTabButton, !side);
        RefreshQuestCounts();
    }

    private static void StyleTab(Button button, bool active)
    {
        button.Background = active
            ? Palette.Brush(Palette.Accent)
            : Palette.Brush(Palette.ButtonBg);
        button.Foreground = active
            ? Palette.Brush(Palette.TextOnAccent)
            : Palette.Brush(Palette.TextSecondary);
        button.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
    }

    private void StoryHideDoneCheck_Click(object? sender, RoutedEventArgs e)
    {
        if (!_initialized || _suppressQuestEvents) return;
        _settings.StoryHideDone = StoryHideDoneCheck.IsChecked == true;
        _quests.HideDoneStories = _settings.StoryHideDone;
        _quests.RefreshStoryView();
        Persist();
        RefreshQuestCounts();
        SyncQuestMarkers();
    }

    /// <summary>全部 / 未完成 / 已完成 — the completed view is the progress log.</summary>
    private void QuestFilter_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !int.TryParse(tag, out var filter)) return;
        filter = Math.Clamp(filter, 0, 2);
        if (_settings.QuestFilter == filter) return;
        _settings.QuestFilter = filter;
        Persist();
        UpdateQuestFilterButtons();
        _deferQuestSort = false;
        RefreshQuestScope();
    }

    private void UpdateQuestFilterButtons()
    {
        var active = Math.Clamp(_settings.QuestFilter, 0, 2);
        foreach (var (button, filter) in new[]
                 {
                     (QuestFilterAllButton, 0),
                     (QuestFilterOpenButton, 1),
                     (QuestFilterDoneButton, 2),
                 })
        {
            if (button is null) continue;
            var on = filter == active;
            button.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            button.Opacity = 1.0;
            button.Background = on
                ? Palette.Brush(Palette.Accent)
                : Avalonia.Media.Brushes.Transparent;
            button.Foreground = on
                ? Palette.Brush(Palette.TextOnAccent)
                : Palette.Brush(Palette.TextSecondary);
        }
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
        if (sender is not Button { Tag: string mode }) return;
        SwitchQuestMode(mode);
    }

    private void SwitchQuestMode(string mode)
    {
        var normalized = QuestModes.Normalize(mode);
        if (!QuestModes.All.Contains(normalized)) return;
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
        _trackerWindow?.RefreshFromHost();
        if (_quests.LoadWarning is not null) ShowToast(_quests.LoadWarning);
        // A mode that has never been asked about still needs its character.
        _ = EnsureFactionChosenAsync();
    }

    private void SwitchQuestFaction(string faction)
    {
        var value = QuestFactions.Normalize(faction);
        if (value.Length == 0) return;
        _settings.SetFactionFor(_settings.QuestMode, value);
        _quests.SetFactions(_settings.QuestFaction);
        _deferQuestSort = false;
        UpdateQuestFactionButtons();
        UpdateQuestModeButtons();
        RefreshQuestScope();
        RefreshQuestCounts();
        PersistNow();
        _trackerWindow?.RefreshFromHost();
    }

    /// <summary>Reflect the active raid mode on the panel's three-way switch.</summary>
    private void UpdateQuestModeButtons()
    {
        var active = QuestModes.Normalize(_settings.QuestMode);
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
            button.Opacity = 1.0;
            button.Background = on
                ? Palette.Brush(Palette.Accent)
                : Avalonia.Media.Brushes.Transparent;
            button.Foreground = on
                ? Palette.Brush(Palette.TextOnAccent)
                : Palette.Brush(Palette.TextSecondary);
            ToolTip.SetTip(button, $"切换任务模式（{QuestModes.Label(mode)}）");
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
            button.Opacity = 1.0;
            button.Background = on
                ? Palette.Brush(Palette.Accent)
                : Avalonia.Media.Brushes.Transparent;
            button.Foreground = on
                ? Palette.Brush(Palette.TextOnAccent)
                : Palette.Brush(Palette.TextSecondary);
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
        _trackerWindow?.RefreshFromHost();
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
        if (_questTab == "story")
        {
            _quests.SetStoryQuery(query);
            _quests.RefreshStoryView();
        }
        else
        {
            _quests.SetStoryQuery("");
            _quests.SetQuery(query);
        }
        _quests.SetFilter(Math.Clamp(_settings.QuestFilter, 0, 2));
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
        _settings.StorySelectedObjective = _quests.SelectedStoryObjective;
        Persist();
        SyncQuestMarkers();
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
        var total = _quests.TotalCount;
        var completed = _quests.CompletedCount;
        var shown = _quests.VisibleQuests.Count;
        var storyShown = _quests.StoryView.Count;
        var storyTab = _questTab == "story";
        if (QuestEmptyText is not null)
        {
            QuestEmptyText.IsVisible = !storyTab && shown == 0;
            QuestEmptyText.Text = Math.Clamp(_settings.QuestFilter, 0, 2) switch
            {
                2 => "当前模式 / 阵营还没有标记为已完成的任务",
                1 => "当前模式 / 阵营的任务都已完成",
                _ => "没有匹配的支线任务",
            };
        }
        if (StoryEmptyText is not null) StoryEmptyText.IsVisible = storyTab && storyShown == 0;
        var scope = _quests.Searching || !_settings.QuestFollowsMap
            ? "全部地图"
            : _currentMap?.DisplayName ?? "全部地图";
        QuestPanelTitle.Text = storyTab ? "剧情任务" : "支线任务";
        QuestSectionTitle.Text = $"支线任务  {shown}";
        StorySectionTitle.Text = $"剧情章节  {storyShown}";
        QuestCountText.Text = storyTab
            ? $"主线章节 · {_quests.StoryDoneCount}/{_quests.Chapters.Count} 章已完成 · 目标 {_quests.StoryObjectiveDoneCount} 个已完成"
            : (Math.Clamp(_settings.QuestFilter, 0, 2) == 2
                ? $"全部地图 · 已标记完成 {shown} 条 · 当前范围 {completed}/{total} · 按商人发布"
                : $"{scope} · 显示 {shown} · 已完成 {completed}/{total} · 按商人发布");
        StoryLocationHint.Text = StorySelectionHint();
    }

    private string StorySelectionHint()
    {
        var chapter = _quests.SelectedStoryChapter;
        if (chapter.Length == 0) return "先选一个章节，地图上才会显示它的地点。";
        var title = _quests.Chapters.FirstOrDefault(c =>
            string.Equals(c.Id, chapter, StringComparison.OrdinalIgnoreCase))?.Title ?? chapter;
        var objective = _quests.SelectedStoryObjective;
        return objective.Length == 0
            ? $"地图范围：{title} 的章节地点。点目标上的「只看此处」可进一步缩小。"
            : $"地图范围：{title} · 仅显示所选目标“{_quests.SelectedStoryObjectiveText}”的地点。";
    }

    /// <summary>Selecting a story chapter shows only that chapter's locations on the map.</summary>
    private void StorySelectButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: StoryRow row }) return;
        var next = _quests.SelectedStoryChapter == row.Id ? "" : row.Id;
        _quests.SetStorySelection(next, "");
        _settings.StorySelectedChapter = _quests.SelectedStoryChapter;
        _settings.StorySelectedObjective = "";
        Persist();
        RefreshQuestCounts();
        SyncQuestMarkers();
    }

    /// <summary>Narrow the story map layer to one objective of the selected chapter.</summary>
    private void StoryObjectiveSelectButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: StoryObjective objective }) return;
        var chapter = _quests.FindStoryChapterForObjective(objective.Id)?.Id ?? "";
        if (chapter.Length == 0) return;
        var next = _quests.SelectedStoryChapter == chapter && _quests.SelectedStoryObjective == objective.Id
            ? ""
            : objective.Id;
        _quests.SetStorySelection(chapter, next);
        _settings.StorySelectedChapter = chapter;
        _settings.StorySelectedObjective = _quests.SelectedStoryObjective;
        Persist();
        RefreshQuestCounts();
        SyncQuestMarkers();
        if (next.Length > 0 && !StorySelectionHasMarker())
            ShowToast("该目标没有可显示的地图地点标记；已选中的地点可能属于其他章节步骤");
    }

    private bool StorySelectionHasMarker()
    {
        if (string.IsNullOrEmpty(_quests.SelectedStoryChapter)) return true;
        var site = _currentMap?.Site;
        if (site is null) return true;
        var hidden = HiddenLeafIds();
        return site.Markers.Any(m => m.IsStoryLocation && SiteMarkerRules.IsVisible(
            m, hidden, null, _settings.ShowQuestMarkers,
            _quests.SelectedStoryChapter, _quests.SelectedStoryObjective));
    }

    private void SyncQuestMarkers()
    {
        // Task-owned site points use the same tick boxes (and the same mode /
        // faction scope) as the older avatar marker layer. An unchecked task
        // never contributes a site pin, while every non-task category keeps
        // its own map switches.
        var trackedTaskIds = _settings.ShowQuestMarkers
            ? _quests.TrackedIdsInScope()
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        MapView.TrackedTaskIds = trackedTaskIds;
        _overlay?.SetTrackedTaskIds(trackedTaskIds);

        // Tracked-task markers belong to the current map; the mini-map renders
        // the same set so the overlay is not a blind copy of the base artwork.
        var markers = _currentMap is null || !_settings.ShowQuestMarkers
            ? Array.Empty<QuestMarker>()
            : _quests.BuildMarkers(_currentMap.Key);
        // A checked task that has real site points is already drawn by the
        // authentic site layer (with real icon and site photos). Do not stack
        // a legacy trader avatar on top. Keep the avatar fallback only where
        // the site has no task point for this task / the category is switched off.
        if (_currentMap?.Site is { } site)
        {
            var coveredBySite = site.Markers
                .Where(m => !string.IsNullOrWhiteSpace(m.TaskId))
                .Select(m => m.TaskId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (coveredBySite.Count > 0)
                markers = markers.Where(m => !coveredBySite.Contains(m.QuestId)).ToList();
        }
        MapView.QuestMarkers = markers;
        _overlay?.SetQuestMarkers(markers);
        MapView.StorySelection = (_quests.SelectedStoryChapter, _quests.SelectedStoryObjective);
        _overlay?.SetStorySelection(_quests.SelectedStoryChapter, _quests.SelectedStoryObjective);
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

    /// <summary>Per-row "标记完成 / 取消": reads the quest id from the button
    /// tag and flips completion through the same path the old fixed detail
    /// panel used.</summary>
    private void ToggleQuestRowButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string questId }) return;
        var quest = _quests.FindById(questId);
        if (quest is null) return;
        _selectedQuest = quest;
        var row = _quests.VisibleQuests.FirstOrDefault(r => r.Id == questId);
        if (row is not null)
            row.IsCompleted = !row.IsCompleted;
        else
            _quests.SetCompleted(questId, !_quests.IsCompleted(questId));

        // Re-run the active filter/sort: otherwise a task completed while the
        // hide-done filter is on stays in the list and the click looks ignored.
        _deferQuestSort = false;
        RefreshQuestScope();
    }

    private void QuestMapImageButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string questId }) return;
        var quest = _quests.FindById(questId);
        if (quest is null) return;
        _selectedQuest = quest;
        OpenQuestMapImage();
    }

    private void QuestWikiButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string questId }) return;
        _selectedQuest = _quests.FindById(questId);
        OpenQuestPage();
    }

    private string MapName(string key) => _repo.FindByKey(key)?.DisplayName ?? key;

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

        // Following a story step is also the pick that reveals its map layer.
        var chapter = _quests.FindStoryChapterForObjective(objective.Id);
        if (chapter is not null
            && (_quests.SelectedStoryChapter != chapter.Id || _quests.SelectedStoryObjective != objective.Id))
        {
            _quests.SetStorySelection(chapter.Id, objective.Id);
            _settings.StorySelectedChapter = _quests.SelectedStoryChapter;
            _settings.StorySelectedObjective = _quests.SelectedStoryObjective;
            Persist();
            RefreshQuestCounts();
            SyncQuestMarkers();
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
        SyncMapPickerSelection(map);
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

        OpenMarkerGuide(marker);
    }

    /// <summary>Site point/area click: bundled WebP photographs are local-only; no network fetch.</summary>
    private void OnSiteMarkerActivated(object? sender, SiteMarker marker) => OpenSiteMarkerGuide(marker);

    internal void OpenSiteMarkerGuide(SiteMarker marker, bool topmost = false)
    {
        if (marker is null) return;
        var local = new List<string>();
        if (marker.Photos is { Count: > 0 })
        {
            foreach (var photo in marker.Photos)
            {
                var name = Path.GetFileName(photo);
                if (string.IsNullOrWhiteSpace(name)) continue;
                var path = Path.Combine(AppContext.BaseDirectory, "Assets", "sitemedia", name);
                if (File.Exists(path)) local.Add(path);
            }
        }
        if (local.Count == 0)
        {
            ShowToast(string.IsNullOrWhiteSpace(marker.Title) ? "这个地点暂无本地照片" : marker.Title + " · 暂无本地照片");
            return;
        }
        var caption = string.IsNullOrWhiteSpace(marker.Title) ? "地点照片" : "地点照片 · " + marker.Title;
        var viewer = new ImageViewerWindow(caption, local) { Topmost = topmost };
        WindowChrome.Attach(viewer);
        viewer.Show(this);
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
        _quests.FlushProgress();
        var window = new SettingsWindow(_settings.Clone(), _hotkeys.LastError, backup =>
        {
            // The reset already happened on disk. Reload the live service at
            // once so cancelling the rest of the settings dialogue cannot roll
            // the reset back, in memory or in the board/HUD.
            _quests.Load();
            RefreshQuestScope();
            RefreshQuestCounts();
            _trackerWindow?.RefreshFromHost();
            ShowToast(string.IsNullOrEmpty(backup)
                ? "所选模式进度已重置（此前没有旧进度文件）。"
                : "所选模式进度已重置，旧进度备份在 " + backup);
        });
        WindowChrome.Attach(window);
        var saved = await window.ShowDialog<bool>(this);
        if (!saved) return;
        _settings = window.Settings;
        _settings.Normalize();
        Persist();
        ApplySettings();
        RefreshQuestScope();
        RefreshQuestCounts();
        _trackerWindow?.RefreshFromHost();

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

    private void ZoomInButton_Click(object? sender, RoutedEventArgs e) => MapView.ZoomIn();

    private void ZoomOutButton_Click(object? sender, RoutedEventArgs e) => MapView.ZoomOut();

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.F)
        {
            _settings.ShowQuestPanel = true;
            ApplyPanelVisibility();
            QuestSearchBox.Focus();
            QuestSearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _mapOnlyMode)
        {
            ToggleMapOnlyMode(false);
            e.Handled = true;
        }
        else if (e.Key == Key.F11)
        {
            ToggleMapOnlyMode(!_mapOnlyMode);
            e.Handled = true;
        }
    }

    private void UpdateZoomText() => ZoomText.Text = $"{MapView.Zoom * 100:0}%";

    private void UpdatePinLabels()
    {
        if (_currentMap is null) return;
        var hasPin = GetLatestPin(_currentMap.Key) is not null;
        LocateLatestButton.IsVisible = hasPin;
    }

    private void ShowToast(string message)
    {
        HintText.Text = message;
        ToastBar.IsVisible = true;
        if (_toastTimer is null)
        {
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer?.Stop();
                ToastBar.IsVisible = false;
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
        if (_trackerWindow is not null)
        {
            _trackerWindow.Close();
            _trackerWindow = null;
        }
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
