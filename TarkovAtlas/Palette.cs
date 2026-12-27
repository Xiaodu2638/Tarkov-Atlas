using Avalonia.Media;

namespace TarkovAtlas;

/// <summary>
/// Single source of truth for the app's colours.
///
/// The XAML resources in <c>App.axaml</c> cover the controls declared in markup,
/// but the code-behind windows (map picker, image viewer, scan window) draw their
/// own trees and used to repeat raw hex literals. Keeping one palette here means
/// a colour change is a one-line edit instead of a hunt through six files.
///
/// Theme: warm neutral graphite with bone-white text and a single amber accent.
/// Keep in sync with the SolidColorBrush resources in App.axaml.
/// </summary>
public static class Palette
{
    // Surfaces (deep → raised)
    public static readonly Color AppBg = Color.Parse("#090A0B");
    public static readonly Color PanelBg = Color.Parse("#131415");
    public static readonly Color PanelBg2 = Color.Parse("#18191B");
    public static readonly Color CardBg = Color.Parse("#18191B");
    public static readonly Color CanvasBg = Color.Parse("#070808");
    public static readonly Color CompactBg = Color.Parse("#070808");
    public static readonly Color InputBg = Color.Parse("#0E0F10");
    public static readonly Color DialogBg = Color.Parse("#0F1011");
    public static readonly Color OverlayPanelBg = Color.Parse("#EB101112");
    public static readonly Color TooltipBg = Color.Parse("#F7141516");

    // Lines
    public static readonly Color BorderSoft = Color.Parse("#2B2D30");
    public static readonly Color BorderStrong = Color.Parse("#3E4145");
    public static readonly Color BorderDim = Color.Parse("#1E2022");
    public static readonly Color BorderPanel = Color.Parse("#303235");

    // Text
    public static readonly Color TextPrimary = Color.Parse("#ECEAE4");
    public static readonly Color TextSecondary = Color.Parse("#B4B1A9");
    public static readonly Color TextMuted = Color.Parse("#86847C");
    public static readonly Color TextDim = Color.Parse("#77756E");

    // Semantic
    public static readonly Color Accent = Color.Parse("#D6A84B");
    public static readonly Color AccentHover = Color.Parse("#E7BC64");
    public static readonly Color AccentSoft = Color.Parse("#33291A");

    // Chrome (headers, dividers, button states, list selection)
    public static readonly Color HeaderBg = Color.Parse("#0E0F10");
    public static readonly Color DividerBg = Color.Parse("#222426");
    public static readonly Color ButtonBg = Color.Parse("#1E2022");
    public static readonly Color ButtonHoverBg = Color.Parse("#2A2D30");
    public static readonly Color ButtonPressedBg = Color.Parse("#151617");
    public static readonly Color SurfaceBg = Color.Parse("#0D0E0F");
    public static readonly Color SurfaceDeepBg = Color.Parse("#08090A");
    public static readonly Color SurfaceRaisedBg = Color.Parse("#1B1D1F");
    public static readonly Color PanelDeepBg = Color.Parse("#0C0D0E");
    public static readonly Color PanelHeaderBg = Color.Parse("#1A1C1E");
    public static readonly Color OverlayChromeBorder = Color.Parse("#3A3D41");
    public static readonly Color ListHoverBg = Color.Parse("#202224");
    public static readonly Color ListSelectedBg = Color.Parse("#2B2E31");
    public static readonly Color ListSelectedHoverBg = Color.Parse("#33363A");
    public static readonly Color CardAltBg = Color.Parse("#26282B");
    public static readonly Color TextOnAccent = Color.Parse("#1A1408");
    public static readonly Color Danger = Color.Parse("#D4665A");
    public static readonly Color DangerText = Color.Parse("#E79588");
    public static readonly Color Success = Color.Parse("#7CBF92");
    public static readonly Color SuccessBg = Color.Parse("#16241B");
    public static readonly Color SuccessBorder = Color.Parse("#2C4736");
    public static readonly Color DangerBg = Color.Parse("#2A1917");
    public static readonly Color DangerBorder = Color.Parse("#5A2F29");

    // Map markers
    public static readonly Color ExtractPmc = Color.Parse("#5FD68A");
    public static readonly Color ExtractScav = Color.Parse("#E0C063");
    public static readonly Color ExtractShared = Color.Parse("#67B2E8");
    public static readonly Color Boss = Color.Parse("#E06052");
    public static readonly Color BossHalo = Color.Parse("#33E06052");
    public static readonly Color SpawnPmc = Color.Parse("#667FA8E0");
    public static readonly Color SpawnScav = Color.Parse("#66D08A5A");
    public static readonly Color Transit = Color.Parse("#B07FD8");
    public static readonly Color CacheFill = Color.Parse("#CC3A2A12");
    public static readonly Color CacheStroke = Color.Parse("#F2C98A");
    // Player position: a warm grey-white navigation arrow with a dark outline,
    // dark enough to read on snow maps and light enough on night/basement maps.
    public static readonly Color Player = Color.Parse("#E4E1D7");
    public static readonly Color PlayerDark = Color.Parse("#1C1D1F");
    public static readonly Color PlayerShadow = Color.Parse("#A6000000");
    public static readonly Color Label = Color.Parse("#F2F0EA");
    public static readonly Color LabelShadow = Color.Parse("#F2050607");
    public static readonly Color QuestLabel = Color.Parse("#F1E5C7");
    public static readonly Color QuestMarkerFill = Color.Parse("#F2D6A84B");
    public static readonly Color QuestMarkerStroke = Color.Parse("#FFF6E7C4");
    public static readonly Color MarkerShadow = Color.Parse("#99040506");
    public static readonly Color Empty = Color.Parse("#7F7D76");
    public static readonly Color Muted = Color.Parse("#A09E96");
    public static readonly Color Dot = Color.Parse("#D6A84B");
    public static readonly Color Pin = Color.Parse("#E0523D");
    public static readonly Color PinStroke = Color.Parse("#FFF5E6");
    public static readonly Color PinShadow = Color.Parse("#33000000");
    public static readonly Color ExtractFill = Color.Parse("#E00D0E0F");
    public static readonly Color SpawnFill = Color.Parse("#33252729");
    public static readonly Color TransitFill = Color.Parse("#E00D0E0F");
    public static readonly Color BossEmptyStroke = Color.Parse("#FFE8DF");
    public static readonly Color BossInitial = Color.Parse("#1A1408");
    public static readonly Color PlayerPanelBorder = Color.Parse("#59E4E1D7");
    public static readonly Color FocusHalo = Color.Parse("#44D6A84B");
    public static readonly Color HazardGlyph = Color.Parse("#0D0E0F");

    // Loot container marker colours (物资点) — one per container category.
    public static readonly Color LootWeapon = Color.Parse("#E0B24A");
    public static readonly Color LootJacket = Color.Parse("#8AC77A");
    public static readonly Color LootDrawer = Color.Parse("#9A8BD6");
    public static readonly Color LootSafe = Color.Parse("#E08A5A");
    public static readonly Color LootMedical = Color.Parse("#6FC3E0");
    public static readonly Color LootTool = Color.Parse("#C7A16B");
    public static readonly Color LootCrate = Color.Parse("#B08A62");
    public static readonly Color LootBody = Color.Parse("#8C9AA6");
    public static readonly Color LootOther = Color.Parse("#9E9E9E");

    public static readonly Color MinefieldFill = Color.Parse("#33E0523D");
    public static readonly Color MinefieldStroke = Color.Parse("#CCE0523D");
    public static readonly Color SniperFill = Color.Parse("#33E0A23D");
    public static readonly Color SniperStroke = Color.Parse("#CCE0A23D");
    public static readonly Color HazardFill = Color.Parse("#33D06FE0");
    public static readonly Color HazardStroke = Color.Parse("#CCD06FE0");

    // Raid status pill
    public static readonly Color StatusLiveBg = Color.Parse("#16241B");
    public static readonly Color StatusLiveBorder = Color.Parse("#2C4736");
    public static readonly Color StatusLiveText = Color.Parse("#A9D0B6");
    public static readonly Color StatusIdleText = Color.Parse("#A09E96");
    public static readonly Color StatusErrorText = Color.Parse("#D4665A");

    /// <summary>Opaque brush for a palette colour (cached per colour).</summary>
    public static IBrush Brush(Color color)
    {
        if (!_brushes.TryGetValue(color, out var brush))
        {
            brush = new SolidColorBrush(color);
            _brushes[color] = brush;
        }
        return brush;
    }

    private static readonly Dictionary<Color, IBrush> _brushes = new();
}
