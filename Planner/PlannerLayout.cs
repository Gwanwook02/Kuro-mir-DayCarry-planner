namespace Planner;

internal readonly record struct Pane(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public Pane Scale(double width, double height) => new(X * width, Y * height, Width * width, Height * height);
}

internal sealed record SavedLayout(Pane Window, Pane Calendar, Pane Priority, Pane Wishes)
{
    public const int MaxTransparency = 65;
    public int BackgroundTransparency { get; init; } = 25;
    public static readonly SavedLayout Default = Split(default, .72, .56);

    public static SavedLayout Split(Pane window, double calendarWidth, double priorityHeight) => new(window,
        new(0, 0, calendarWidth, 1), new(calendarWidth, 0, 1 - calendarWidth, priorityHeight),
        new(calendarWidth, priorityHeight, 1 - calendarWidth, 1 - priorityHeight));

    public static SavedLayout ForDisplay(SavedLayout? saved)
    {
        if (saved is null) return Default;
        if (saved.BackgroundTransparency is < 0 or > MaxTransparency)
            saved = saved with { BackgroundTransparency = Math.Clamp(saved.BackgroundTransparency, 0, MaxTransparency) };
        // A window moved on the old default layout should also get the new flush dividers.
        if (saved.Calendar == new Pane(0, 0, .70, 1) && saved.Priority == new Pane(.711, 0, .289, .625)
            && saved.Wishes == new Pane(.711, .645, .289, .355))
            return Default with { Window = saved.Window, BackgroundTransparency = saved.BackgroundTransparency };
        return saved;
    }

    public SavedLayout SetProportion(bool horizontal, double proportion)
    {
        var start = horizontal ? Calendar.X : Priority.Y;
        var end = horizontal ? Calendar.Right : Priority.Bottom;
        var target = start + proportion;
        if (end <= start || target <= start || target > 1 || (target == 1 && end < 1)) return this;

        // Remap both sides of the moving edge. Custom offsets and gaps keep their relative positions.
        double Map(double coordinate)
        {
            if (coordinate <= start) return coordinate;
            if (coordinate <= end || end >= 1) return start + (coordinate - start) / (end - start) * (target - start);
            return target + (coordinate - end) / (1 - end) * (1 - target);
        }

        Pane Resize(Pane pane)
        {
            if (horizontal)
            {
                var x = Map(pane.X);
                return pane with { X = x, Width = Map(pane.Right) - x };
            }
            var y = Map(pane.Y);
            return pane with { Y = y, Height = Map(pane.Bottom) - y };
        }

        return this with { Calendar = Resize(Calendar), Priority = Resize(Priority), Wishes = Resize(Wishes) };
    }

    public Pane[] Panes => [Calendar, Priority, Wishes];
}

internal static class PlannerLayout
{
    public static Pane Adjust(Pane pane, Pane[] others, double areaWidth, double areaHeight,
        double deltaX, double deltaY, bool resize, double minWidth, double minHeight)
    {
        // Resolve one axis at a time so a large pointer movement also stops at the first edge.
        pane = AlongX(pane, others, areaWidth, deltaX, resize, minWidth);
        return Transpose(AlongX(Transpose(pane), others.Select(Transpose), areaHeight, deltaY, resize, minHeight));
    }

    private static Pane Transpose(Pane pane) => new(pane.Y, pane.X, pane.Height, pane.Width);

    private static Pane AlongX(Pane pane, IEnumerable<Pane> others, double limit, double delta, bool resize, double minimum)
    {
        var left = 0d;
        var right = limit;
        const double tolerance = 0.0001;
        foreach (var other in others.Where(other => pane.Y < other.Bottom - tolerance && pane.Bottom > other.Y + tolerance))
        {
            if (other.Right <= pane.X + tolerance) left = Math.Max(left, other.Right);
            if (other.X >= pane.Right - tolerance) right = Math.Min(right, other.X);
        }

        if (resize)
        {
            var maxWidth = Math.Max(0, right - pane.X);
            return pane with { Width = Math.Clamp(pane.Width + delta, Math.Min(minimum, maxWidth), maxWidth) };
        }
        return pane with { X = Math.Clamp(pane.X + delta, left, Math.Max(left, right - pane.Width)) };
    }
}
