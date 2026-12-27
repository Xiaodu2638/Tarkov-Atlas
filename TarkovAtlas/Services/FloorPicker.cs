using TarkovAtlas.Models;

namespace TarkovAtlas.Services;

/// <summary>
/// Chooses which building level the player is standing on from a capture's
/// world position.
///
/// Height alone is not enough. On Customs the outdoor ground runs up to roughly
/// Y 2.7 and "2nd Floor" starts exactly there, so a hill at Y 5 used to be read
/// as a first-floor building. Reserve is worse: "Bunkers" covers -10000..18 and
/// the synthetic ground entry covers -1000..18, so the ground entry (order 0)
/// always won the overlap and the underground never showed.
///
/// Upstream ships each level as one or more <em>extents</em>: a Y band plus the
/// axis-aligned footprints it covers. Requiring the player's XZ to be inside a
/// footprint is what separates "on the hill outside Dorms" from "inside Dorms".
/// </summary>
public static class FloorPicker
{
    /// <summary>Slack for comparing height bands, matching float noise in the data.</summary>
    private const double Epsilon = 0.001;

    /// <summary>How far above the base layer's top a whole-map band must start
    /// before it is trusted on a map that has footprints. Keeps authoritative
    /// upper decks usable while ignoring bands that merely restate "not the
/// ground". The eftarkov build now emits the site's own ordered bands (their
/// missing upper bound is treated as unbounded), so the old document-global
/// trust heuristic is no longer needed.</summary>
    private const double BaseMargin = 0.5;

    /// <summary>How convincing a candidate is. A footprint hit is proof the
    /// player is inside that building, so it outranks everything.</summary>
    private enum Match
    {
        /// <summary>A band that covers the whole map, with no footprint to test.</summary>
        WholeMap = 0,
        /// <summary>A band whose footprint contains the player.</summary>
        Footprint = 1,
    }

    /// <summary>
    /// Pick the level for a player at world <paramref name="x"/>/<paramref name="z"/>
    /// with height <paramref name="y"/>. Falls back to the map's own artwork when
    /// no level claims the position, and returns null only when there are no
    /// layers at all.
    /// </summary>
    public static MapLayer? Select(IReadOnlyList<MapLayer> layers, double x, double z, double y)
    {
        if (layers.Count == 0) return null;

        MapLayer? baseLayer = null;
        foreach (var layer in layers)
        {
            // An empty image is the map's own artwork: the outdoor ground, and
            // the fallback for every position no building claims.
            if (string.IsNullOrEmpty(layer.Image)) { baseLayer = layer; break; }
        }

        MapLayer? best = null;
        var bestMatch = Match.WholeMap;
        var hasBest = false;
        double bestLo = double.MinValue, bestSpan = double.MaxValue;

        foreach (var layer in layers)
        {
            // The base level is never a candidate here: it has no extents, and
            // its envelope spans the whole map, so it would beat every real deck
            // on the tie-break. Falling back to it is the final step instead.
            if (ReferenceEquals(layer, baseLayer)) continue;

            // Data written before extents existed has only the envelope. Treat
            // it as one map-wide band so old maps keep switching floors.
            if (layer.Extents.Count == 0)
            {
                if (!Covers(layer.MinHeight, layer.MaxHeight, y)) continue;
                Consider(layer, Match.WholeMap,
                         layer.MinHeight ?? double.MinValue,
                         Span(layer.MinHeight, layer.MaxHeight),
                         ref best, ref hasBest, ref bestMatch, ref bestLo, ref bestSpan);
                continue;
            }

            foreach (var extent in layer.Extents)
            {
                if (!Covers(extent.MinHeight, extent.MaxHeight, y)) continue;

                var lo = extent.MinHeight ?? double.MinValue;
                var span = Span(extent.MinHeight, extent.MaxHeight);

                if (extent.IsWholeMap)
                {
                    // build_layers now emits the site's own ordered height bands
                    // for these extents: they apply everywhere after the
                    // site's zones and sample regions. There is no old
                    // tarkov.dev "2..1000 with no footprint" band left to guard
                    // against; the map-wide bands are the site's last resort
                    // before its own base fallback.
                    Consider(layer, Match.WholeMap, lo, span,
                             ref best, ref hasBest, ref bestMatch, ref bestLo, ref bestSpan);
                }
                else
                {
                    if (!Contains(extent, x, z)) continue;
                    Consider(layer, Match.Footprint, lo, span,
                             ref best, ref hasBest, ref bestMatch, ref bestLo, ref bestSpan);
                }
            }
        }

        return best ?? baseLayer;
    }

    /// <summary>Index of <paramref name="layer"/> in <paramref name="layers"/>,
    /// or -1 when it is null or not part of that list. Reference identity is
    /// enough: layer lists are deserialized once and views keep the same
    /// <see cref="MapLayer"/> instance.</summary>
    public static int IndexOfSelected(IReadOnlyList<MapLayer> layers, MapLayer? layer)
    {
        if (layer is null) return -1;
        for (var i = 0; i < layers.Count; i++)
        {
            if (ReferenceEquals(layers[i], layer)) return i;
        }
        return -1;
    }

    /// <summary>
    /// Resolve each marker to the layer it belongs to, with the same
    /// <see cref="Select"/> call the player pin uses, so a loot box and a player
    /// standing next to it always agree on the floor. Returns null when the map
    /// has no layers (nothing to filter); a marker with an unknown height maps
    /// to -1 and stays visible on every floor.
    /// </summary>
    public static int[]? ResolveMarkerLayers(
        IReadOnlyList<MapLayer> layers, IReadOnlyList<IHeightMarker> markers)
    {
        if (layers.Count == 0) return null;
        var result = new int[markers.Count];
        for (var i = 0; i < markers.Count; i++)
        {
            var marker = markers[i];
            if (marker.Y is not { } y)
            {
                result[i] = -1;
                continue;
            }
            result[i] = IndexOfSelected(layers, Select(layers, marker.X, marker.Z, y));
        }
        return result;
    }

    /// <summary>
    /// Whether marker <paramref name="index"/> belongs on the active floor.
    /// -1 means "not bound to a floor" (old data, unparseable position) and a
    /// negative <paramref name="activeIndex"/> means "no floor selected"; both
    /// stay visible so maps without layers and old data behave as they used to.
    /// </summary>
    public static bool ShowsOnFloor(int[]? markerFloors, int index, int activeIndex)
    {
        if (markerFloors is null || activeIndex < 0) return true;
        if (index < 0 || index >= markerFloors.Length) return true;
        return markerFloors[index] < 0 || markerFloors[index] == activeIndex;
    }

    /// <summary>How many markers belong on the active floor, so the legend
    /// badge can agree with the icons actually drawn.</summary>
    public static int CountShown(
        IReadOnlyList<IHeightMarker> markers, int[]? markerFloors, int activeIndex)
    {
        if (markerFloors is null) return markers.Count;
        var shown = 0;
        for (var i = 0; i < markers.Count; i++)
        {
            if (ShowsOnFloor(markerFloors, i, activeIndex)) shown++;
        }
        return shown;
    }

    /// <summary>True when <paramref name="y"/> falls inside the band; a missing
    /// bound means "unbounded on that side".</summary>
    private static bool Covers(double? lo, double? hi, double y) =>
        (lo is null || y >= lo.Value - Epsilon) &&
        (hi is null || y <= hi.Value + Epsilon);

    private static bool Contains(LayerExtent extent, double x, double z)
    {
        foreach (var rect in extent.Bounds)
        {
            if (rect.Length < 4) continue;
            var minX = Math.Min(rect[0], rect[2]);
            var maxX = Math.Max(rect[0], rect[2]);
            var minZ = Math.Min(rect[1], rect[3]);
            var maxZ = Math.Max(rect[1], rect[3]);
            if (x >= minX && x <= maxX && z >= minZ && z <= maxZ) return true;
        }
        return false;
    }

    private static double Span(double? lo, double? hi) =>
        lo is null || hi is null ? double.MaxValue : hi.Value - lo.Value;

    /// <summary>
    /// Stronger match kind wins; then the higher band (decks stack upward); then
    /// the narrower band, which is the more specific answer.
    /// </summary>
    private static void Consider(
        MapLayer layer, Match match, double lo, double span,
        ref MapLayer? best, ref bool hasBest, ref Match bestMatch,
        ref double bestLo, ref double bestSpan)
    {
        if (hasBest)
        {
            if (match < bestMatch) return;
            if (match == bestMatch)
            {
                if (lo < bestLo - Epsilon) return;
                if (Math.Abs(lo - bestLo) <= Epsilon && span >= bestSpan) return;
            }
        }

        best = layer;
        bestMatch = match;
        bestLo = lo;
        bestSpan = span;
        hasBest = true;
    }
}
