namespace Haoduoyu.OriginalUi.Policy;

public readonly record struct ChromeRect(double X, double Y, double Width, double Height)
{
    public bool Valid => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Width) &&
        double.IsFinite(Height) && Width >= 0 && Height >= 0;
    public bool Overlaps(ChromeRect other, double gap = 2) => X < other.X + other.Width + gap &&
        X + Width > other.X - gap && Y < other.Y + other.Height + gap && Y + Height > other.Y - gap;
}

public readonly record struct HeaderlessChromeLayout(ChromeRect? Controls, ChromeRect? Drag)
{
    public const double ButtonWidth = 44;
    public const double ButtonHeight = 28;
    public const double Edge = 5;

    public static bool IsRegionClear(ChromeRect region, double width, double height, IReadOnlyList<ChromeRect>? occupied) =>
        region.Valid && double.IsFinite(width) && double.IsFinite(height) && region.Width > 0 && region.Height > 0 &&
        region.X >= Edge && region.Y >= Edge && region.X + region.Width <= width - Edge &&
        region.Y + region.Height <= height - Edge && occupied is { Count: <= 2048 } &&
        occupied.All(rect => rect.Valid && !region.Overlaps(rect));

    // Coordinates are viewport DIPs, not monitor pixels. Only measured blank regions
    // may become native input surfaces; a narrow viewport must never imply blank space.
    public static HeaderlessChromeLayout Find(double width, double height, IReadOnlyList<ChromeRect> occupied)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < Edge * 2 ||
            height < ButtonHeight + Edge * 2 || occupied.Count > 2048 || occupied.Any(r => !r.Valid))
            return default;
        ChromeRect? controls = null;
        for (var x = Math.Floor(width - Edge - ButtonWidth * 3); x >= Edge; x--)
        {
            var rect = new ChromeRect(x, Edge, ButtonWidth * 3, ButtonHeight);
            if (!occupied.Any(r => rect.Overlaps(r))) { controls = rect; break; }
        }
        // Prefer a useful continuous drag target, while keeping native resize edges free.
        ChromeRect? drag = null;
        var start = Edge;
        var end = Math.Floor(width - Edge);
        for (var x = Edge; x <= end; x++)
        {
            var unit = new ChromeRect(x, Edge, 1, ButtonHeight);
            var blocked = x == end || occupied.Any(r => unit.Overlaps(r)) ||
                controls is { } c && unit.Overlaps(c);
            if (!blocked) continue;
            var length = x - start;
            if (length >= 48 && (drag is null || length > drag.Value.Width))
                drag = new ChromeRect(start, Edge, length, ButtonHeight);
            start = x + 1;
        }
        return new(controls, drag);
    }

    // WM_GETMINMAXINFO uses physical monitor coordinates (including negative origins).
    public static (int X, int Y, int Width, int Height) WorkArea(int monitorLeft, int monitorTop,
        int workLeft, int workTop, int workRight, int workBottom)
    {
        if (workRight <= workLeft || workBottom <= workTop) throw new ArgumentException("Invalid monitor work area.");
        return (checked(workLeft - monitorLeft), checked(workTop - monitorTop),
            checked(workRight - workLeft), checked(workBottom - workTop));
    }
}
