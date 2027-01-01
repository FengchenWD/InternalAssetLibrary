namespace InternalAssetLibrary.Client.Controls;

// The virtual scroll extent and the visual templates must agree on row pitch.
public static class BrowserMetrics
{
    public const double RowHeight = 52;
    public const double SmallRowHeight = 48;
    public const double TileHeight = 158;
    public const double SmallTileHeight = 132;
    public const double TileGap = 8;

    public static int Columns(double width, double preferred) =>
        Math.Max(1, Math.Min((int)(width / 136), (int)(width / Math.Clamp(preferred, 136, 300) + .4)));
}
