using Driftcheck.Mcp.Devices;
using Driftcheck.Mcp.Figma;
using SkiaSharp;

namespace Driftcheck.Mcp.Comparison;

public sealed record IconComparisonItem(
    string Name,
    string Status,
    string? FigmaSize,
    string? AppSize,
    string? FigmaColors,
    string? AppColors,
    string Summary,
    byte[]? FigmaPng,
    byte[]? AppPng);

public sealed partial class ScreenComparer
{
    static (List<IconComparisonItem> Items, string? SheetPath) BuildIconComparisons(
        DesignFrame design,
        ShapeComparison shapes,
        ShapeContext c,
        string unit,
        string outputPath)
    {
        var items = new List<IconComparisonItem>();
        var checksByNode = new Dictionary<DesignElement, ShapeCheck>(ReferenceEqualityComparer.Instance);
        foreach (var k in shapes.Checks)
            if (k.Design.Shape == ShapeKind.Icon)
                checksByNode.TryAdd(k.Design, k);

        // Collect all non-chrome Figma icons (including ones ShapeProbe couldn't separate from their background).
        var figmaIcons = (design.Shapes ?? [])
            .Where(s => s.Shape == ShapeKind.Icon && !IsDeviceChrome(s, design))
            .OrderBy(s => s.Bounds.Y)
            .ThenBy(s => s.Bounds.X)
            .ToList();

        // Deduplicate overlapping icon wrappers in Figma.
        var dedupedFigma = new List<DesignElement>();
        foreach (var icon in figmaIcons)
        {
            if (dedupedFigma.Any(prev => ShapeProbe.Overlap(prev.Bounds, icon.Bounds) > 0.85))
                continue;
            dedupedFigma.Add(icon);
        }

        var runtimeIcons = c.RuntimeViews
            .Where(v => v.Props.Icon is not null)
            .OrderBy(v => v.Bounds.Y)
            .ThenBy(v => v.Bounds.X)
            .ToList();

        var matchedRuntime = new HashSet<RuntimeView>(ReferenceEqualityComparer.Instance);
        var pairMap = new Dictionary<DesignElement, RuntimeView?>(ReferenceEqualityComparer.Instance);

        // Match Figma icons to Frida runtime icons globally by geometry + size + visual similarity.
        var designH = design.Bounds.Height * c.Scale;
        var screenH = c.ScreenBitmap.Height * c.PxToUnit;
        var candidates = new List<(DesignElement Figma, RuntimeView App, double Score)>();
        foreach (var f in dedupedFigma)
        {
            var fb = f.Bounds.Scale(c.Scale);
            var fBottomDist = designH - (fb.Y + fb.Height);
            var isBottomAnchored = fBottomDist < 120;

            foreach (var r in runtimeIcons)
            {
                var rb = r.Bounds;

                // Size sanity check (within 2.3x in each dimension).
                var wRatio = Math.Max(fb.Width, rb.Width) / Math.Max(1, Math.Min(fb.Width, rb.Width));
                var hRatio = Math.Max(fb.Height, rb.Height) / Math.Max(1, Math.Min(fb.Height, rb.Height));
                if (wRatio > 2.3 || hRatio > 2.3) continue;

                // Horizontal distance considering left, right, centered, and proportional anchors.
                var xDist = new[]
                {
                    Math.Abs(fb.X - rb.X),
                    Math.Abs((fb.X + c.ExtraWidth) - rb.X),
                    Math.Abs((fb.X + c.ExtraWidth / 2) - rb.X),
                    Math.Abs(fb.X * (c.ScreenBitmap.Width * c.PxToUnit / Math.Max(1, design.Bounds.Width * c.Scale)) - rb.X),
                }.Min();
                if (xDist > 42) continue;

                // Vertical distance: bottom-anchored (navbar) vs top/content flow.
                double yDist;
                if (isBottomAnchored)
                {
                    var rBottomDist = screenH - (rb.Y + rb.Height);
                    // Account for Android nav bar (~48 dp) vs iOS home indicator (~34 dp)
                    yDist = Math.Min(Math.Abs(fBottomDist - rBottomDist), Math.Abs(fBottomDist - (rBottomDist - 14)));
                    if (yDist > 75) continue;
                }
                else
                {
                    // Allow for status bar difference and optional hidden sections (e.g. search bar ~50 dp)
                    yDist = Math.Min(Math.Abs((fb.Y + c.Dy) - rb.Y), Math.Abs(fb.Y - rb.Y));
                    if (yDist > 90) continue;
                }

                // Prefer visually similar icons and closer sizes so e.g. Flag matches Flag and Arrow matches Arrow.
                var visDiff = ShapeProbe.Difference(
                    c.DesignBitmap, f.Bounds.Scale(c.DesignPxPerUnit),
                    c.ScreenBitmap, rb.Scale(1 / c.PxToUnit));
                var sizePenalty = Math.Abs(fb.Width - rb.Width) + Math.Abs(fb.Height - rb.Height);
                var score = xDist * 1.5 + yDist * 0.8 + sizePenalty * 1.5 + visDiff * 140.0;
                candidates.Add((f, r, score));
            }
        }

        foreach (var (f, r, _) in candidates.OrderBy(x => x.Score))
        {
            if (pairMap.ContainsKey(f) || matchedRuntime.Contains(r)) continue;
            pairMap[f] = r;
            matchedRuntime.Add(r);
        }

        // Build final IconComparisonItem list for all Figma icons.
        foreach (var fIcon in dedupedFigma)
        {
            var label = checksByNode.TryGetValue(fIcon, out var chk) ? chk.Label : ShapeLabel(fIcon, design.Elements);
            var fb = fIcon.Bounds.Scale(c.Scale);
            var figmaSize = $"{F(fb.Width)}×{F(fb.Height)} {unit}";
            var figmaColorsList = fIcon.IconColors ?? (fIcon.Fill is { } single ? [single] : null);
            var figmaColors = figmaColorsList is { Count: > 0 }
                ? string.Join(", ", figmaColorsList.Select(col => col.Hex))
                : null;

            var figmaCropRect = ClampRect(fIcon.Bounds.Inflate(4).Scale(c.DesignPxPerUnit), c.DesignBitmap.Width, c.DesignBitmap.Height);
            var figmaPng = CropToPngBytes(c.DesignBitmap, figmaCropRect);

            pairMap.TryGetValue(fIcon, out var rv);
            if (rv is null)
            {
                items.Add(new IconComparisonItem(
                    label, "missing", figmaSize, null, figmaColors, null,
                    "Missing in app", figmaPng, null));
                continue;
            }

            var appBox = rv.Bounds;
            var appSize = $"{F(appBox.Width)}×{F(appBox.Height)} {unit}";
            var appIcon = rv.Props.Icon!;
            var appColors = appIcon.Colors.Count > 0
                ? string.Join(", ", appIcon.Colors.Select(col => col.Hex)) + (appIcon.Gradient ? " + gradient" : "")
                : null;

            var appCropRect = ClampRect(appBox.Inflate(4).Scale(1 / c.PxToUnit), c.ScreenBitmap.Width, c.ScreenBitmap.Height);
            var appPng = CropToPngBytes(c.ScreenBitmap, appCropRect);

            var iconDiffs = new List<string>();
            if (Math.Abs(fb.Width - appBox.Width) > c.Tolerance || Math.Abs(fb.Height - appBox.Height) > c.Tolerance)
                iconDiffs.Add($"size: {F(fb.Width)}×{F(fb.Height)} -> {F(appBox.Width)}×{F(appBox.Height)}");

            if (!appIcon.Gradient && figmaColorsList is { Count: > 0 } && appIcon.Colors.Count > 0)
            {
                if (figmaColorsList.Count == 1)
                {
                    if (appIcon.Colors.All(col => col.DistanceTo(figmaColorsList[0]) > c.ColorTolerance))
                        iconDiffs.Add($"color: {figmaColorsList[0].Hex} -> {appColors}");
                }
                else
                {
                    var allFigma = figmaColorsList.All(fc => appIcon.Colors.Any(ac => ac.DistanceTo(fc) <= c.ColorTolerance));
                    var allApp = appIcon.Colors.All(ac => figmaColorsList.Any(fc => fc.DistanceTo(ac) <= c.ColorTolerance));
                    if (!allFigma || !allApp)
                        iconDiffs.Add($"colors: {figmaColors} -> {appColors}");
                }
            }

            // Visual glyph/shape diff between the two cropped bitmaps.
            var visualDiff = ShapeProbe.Difference(
                c.DesignBitmap, fIcon.Bounds.Scale(c.DesignPxPerUnit),
                c.ScreenBitmap, appBox.Scale(1 / c.PxToUnit));
            if (visualDiff > ImageDifference)
                iconDiffs.Add($"visual: {visualDiff:P0} different");

            var status = iconDiffs.Count == 0 ? "ok" : "differs";
            var summary = iconDiffs.Count == 0 ? "Matches Figma" : string.Join(" · ", iconDiffs);

            items.Add(new IconComparisonItem(
                label, status, figmaSize, appSize, figmaColors, appColors,
                summary, figmaPng, appPng));
        }

        // Extra icons present in the app (Frida) that were not matched to any Figma icon.
        foreach (var v in runtimeIcons.Where(v => !matchedRuntime.Contains(v)))
        {
            var icon = v.Props.Icon!;
            var appSize = $"{F(v.Bounds.Width)}×{F(v.Bounds.Height)} {unit}";
            var appColors = icon.Colors.Count > 0
                ? string.Join(", ", icon.Colors.Select(col => col.Hex)) + (icon.Gradient ? " + gradient" : "")
                : null;
            var appCropRect = ClampRect(v.Bounds.Inflate(4).Scale(1 / c.PxToUnit), c.ScreenBitmap.Width, c.ScreenBitmap.Height);
            var appPng = CropToPngBytes(c.ScreenBitmap, appCropRect);
            var cls = v.Props.ClassName.Split('.').Last();
            var label = $"{cls} (x={F(v.Bounds.X)}, y={F(v.Bounds.Y)})";

            items.Add(new IconComparisonItem(
                label, "extra", null, appSize, null, appColors,
                "Present in app, not matched to Figma", null, appPng));
        }

        if (items.Count == 0)
            return (items, null);

        WriteIconsSideBySideSheet(items, outputPath);
        return (items, outputPath);
    }

    static SKRectI ClampRect(Rect r, int maxW, int maxH)
    {
        var left = Math.Clamp((int)Math.Floor(r.X), 0, Math.Max(0, maxW - 1));
        var top = Math.Clamp((int)Math.Floor(r.Y), 0, Math.Max(0, maxH - 1));
        var right = Math.Clamp((int)Math.Ceiling(r.X + r.Width), left + 1, maxW);
        var bottom = Math.Clamp((int)Math.Ceiling(r.Y + r.Height), top + 1, maxH);
        return new SKRectI(left, top, right, bottom);
    }

    static byte[]? CropToPngBytes(SKBitmap source, SKRectI rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return null;
        using var subset = new SKBitmap(rect.Width, rect.Height);
        if (!source.ExtractSubset(subset, rect)) return null;
        using var data = subset.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }

    static void WriteIconsSideBySideSheet(IReadOnlyList<IconComparisonItem> items, string path)
    {
        const int width = 920;
        const int headerH = 54;
        const int rowH = 112;
        const int pad = 16;
        const int tile = 84;
        const int colFigmaX = pad;
        const int colAppX = colFigmaX + tile + 14;
        const int colInfoX = colAppX + tile + 20;

        var totalH = headerH + items.Count * rowH + pad;
        using var bmp = new SKBitmap(width, totalH);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(246, 247, 249));

        using var typeface = SKTypeface.FromFamilyName("Helvetica", SKFontStyle.Normal) ?? SKTypeface.Default;
        using var typefaceBold = SKTypeface.FromFamilyName("Helvetica", SKFontStyle.Bold) ?? SKTypeface.Default;
        using var fontHeader = new SKFont(typefaceBold, 14);
        using var fontTitle = new SKFont(typefaceBold, 15);
        using var fontBody = new SKFont(typeface, 13);
        using var fontBadge = new SKFont(typefaceBold, 11);

        using var paintHeaderBg = new SKPaint { Color = new SKColor(255, 255, 255) };
        using var paintRowBg = new SKPaint { Color = new SKColor(255, 255, 255) };
        using var paintBorder = new SKPaint { Color = new SKColor(224, 228, 234), Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
        using var paintTileBg = new SKPaint { Color = new SKColor(244, 245, 247) };
        using var paintText = new SKPaint { Color = new SKColor(20, 23, 28), IsAntialias = true };
        using var paintMuted = new SKPaint { Color = new SKColor(100, 107, 118), IsAntialias = true };
        using var paintMissingStroke = new SKPaint
        {
            Color = new SKColor(212, 52, 59),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2,
            PathEffect = SKPathEffect.CreateDash([6, 4], 0),
        };

        // Header bar
        canvas.DrawRect(0, 0, width, headerH, paintHeaderBg);
        canvas.DrawLine(0, headerH - 1, width, headerH - 1, paintBorder);
        canvas.DrawText("FIGMA", colFigmaX + 18, 32, SKTextAlign.Left, fontHeader, paintMuted);
        canvas.DrawText("APP", colAppX + 26, 32, SKTextAlign.Left, fontHeader, paintMuted);
        canvas.DrawText($"ICONS SIDE-BY-SIDE ({items.Count})", colInfoX, 32, SKTextAlign.Left, fontHeader, paintText);

        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var y = headerH + i * rowH;
            var cardRect = SKRect.Create(pad / 2f, y + 6, width - pad, rowH - 12);
            canvas.DrawRoundRect(cardRect, 8, 8, paintRowBg);
            canvas.DrawRoundRect(cardRect, 8, 8, paintBorder);

            var tileY = y + (rowH - tile) / 2f;

            void DrawTile(float tx, byte[]? pngBytes, string emptyLabel, bool isMissing)
            {
                var r = SKRect.Create(tx, tileY, tile, tile);
                canvas.DrawRoundRect(r, 8, 8, paintTileBg);
                if (pngBytes is { Length: > 0 })
                {
                    using var iconBmp = SKBitmap.Decode(pngBytes);
                    if (iconBmp is not null)
                    {
                        var inner = tile - 12f;
                        var s = Math.Min(inner / iconBmp.Width, inner / iconBmp.Height);
                        var dw = iconBmp.Width * s;
                        var dh = iconBmp.Height * s;
                        var dst = SKRect.Create(tx + (tile - dw) / 2f, tileY + (tile - dh) / 2f, dw, dh);
                        using var img = SKImage.FromBitmap(iconBmp);
                        canvas.DrawImage(img, dst, sampling);
                    }
                    canvas.DrawRoundRect(r, 8, 8, paintBorder);
                }
                else
                {
                    canvas.DrawRoundRect(r, 8, 8, isMissing ? paintMissingStroke : paintBorder);
                    using var p = new SKPaint { Color = isMissing ? new SKColor(212, 52, 59) : new SKColor(120, 128, 140), IsAntialias = true };
                    canvas.DrawText(emptyLabel, tx + tile / 2f, tileY + tile / 2f + 4, SKTextAlign.Center, fontBadge, p);
                }
            }

            DrawTile(colFigmaX, item.FigmaPng, "NONE", false);
            DrawTile(colAppX, item.AppPng, item.Status == "missing" ? "MISSING" : "NONE", item.Status == "missing");

            // Status pill
            var (badgeBg, badgeFg, badgeText) = item.Status switch
            {
                "ok" => (new SKColor(230, 247, 238), new SKColor(19, 145, 90), "MATCH"),
                "differs" => (new SKColor(254, 241, 229), new SKColor(224, 102, 15), "DIFF"),
                "missing" => (new SKColor(253, 233, 235), new SKColor(212, 52, 59), "MISSING"),
                _ => (new SKColor(238, 228, 255), new SKColor(112, 56, 200), "EXTRA IN APP"),
            };

            var badgeW = fontBadge.MeasureText(badgeText) + 16;
            var badgeRect = SKRect.Create(colInfoX, y + 18, badgeW, 20);
            using var paintBadgeBg = new SKPaint { Color = badgeBg, IsAntialias = true };
            using var paintBadgeFg = new SKPaint { Color = badgeFg, IsAntialias = true };
            canvas.DrawRoundRect(badgeRect, 10, 10, paintBadgeBg);
            canvas.DrawText(badgeText, colInfoX + 8, y + 32, SKTextAlign.Left, fontBadge, paintBadgeFg);

            // Title next to badge
            var titleX = colInfoX + badgeW + 10;
            var maxTitleW = width - pad - titleX;
            canvas.DrawText(Truncate(item.Name, fontTitle, maxTitleW), titleX, y + 33, SKTextAlign.Left, fontTitle, paintText);

            // Size & color line
            var sizeLine = $"Figma: {item.FigmaSize ?? "—"}   |   App: {item.AppSize ?? "—"}";
            canvas.DrawText(Truncate(sizeLine, fontBody, width - pad - colInfoX), colInfoX, y + 58, SKTextAlign.Left, fontBody, paintMuted);

            // Summary / diff line
            var summaryColor = item.Status is "missing" or "differs" ? badgeFg : paintMuted.Color;
            using var paintSummary = new SKPaint { Color = summaryColor, IsAntialias = true };
            canvas.DrawText(Truncate(item.Summary, fontBody, width - pad - colInfoX), colInfoX, y + 80, SKTextAlign.Left, fontBody, paintSummary);
        }

        using var encoded = bmp.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, encoded.ToArray());
    }

    static string Truncate(string text, SKFont font, float maxWidth)
    {
        if (font.MeasureText(text) <= maxWidth) return text;
        var s = text;
        while (s.Length > 3 && font.MeasureText(s + "…") > maxWidth)
            s = s[..^1];
        return s + "…";
    }
}
