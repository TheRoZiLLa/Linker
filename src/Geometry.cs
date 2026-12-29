namespace MouseBridge;

/// <summary>The side of this machine's desktop where the other machine sits.</summary>
internal enum Side { Left, Right, Top, Bottom }

internal static class Geometry
{
    public static Side Opposite(this Side side) => (Side)((int)side ^ 1);

    public static bool Beyond(Side side, Point p, Rectangle monitor) => side switch
    {
        Side.Left => p.X < monitor.Left,
        Side.Right => p.X >= monitor.Right,
        Side.Top => p.Y < monitor.Top,
        _ => p.Y >= monitor.Bottom,
    };

    /// <summary>Position along the edge, 0..65535, so machines with different resolutions line up.</summary>
    public static int Ratio(Side side, Point p, Rectangle desktop)
    {
        double ratio = side is Side.Left or Side.Right
            ? (double)(p.Y - desktop.Top) / desktop.Height
            : (double)(p.X - desktop.Left) / desktop.Width;
        return (int)(Math.Clamp(ratio, 0, 1) * 65535);
    }

    public static Point EdgePoint(Side side, int ratio, Rectangle desktop)
    {
        int x = desktop.Left + (int)((long)ratio * (desktop.Width - 1) / 65535);
        int y = desktop.Top + (int)((long)ratio * (desktop.Height - 1) / 65535);
        return side switch
        {
            Side.Left => new(desktop.Left, y),
            Side.Right => new(desktop.Right - 1, y),
            Side.Top => new(x, desktop.Top),
            _ => new(x, desktop.Bottom - 1),
        };
    }

    public static Point Clamp(Point p, Rectangle r) =>
        new(Math.Clamp(p.X, r.Left, r.Right - 1), Math.Clamp(p.Y, r.Top, r.Bottom - 1));
}
