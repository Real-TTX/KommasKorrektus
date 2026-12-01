using Avalonia;
using Avalonia.Controls;

namespace KommasKorrektus.Desktop.Controls;

/// <summary>
/// Tiles (cards) in rows of equal width with a gap between them: as many columns as fit at <see cref="MinTileWidth"/>, the tiles of a row
/// as high as the highest. Hidden tiles take no place.
/// </summary>
public sealed class TilePanel : Panel
{
    public static readonly StyledProperty<double> MinTileWidthProperty = AvaloniaProperty.Register<TilePanel, double>(nameof(MinTileWidth), 180);

    public static readonly StyledProperty<double> SpacingProperty = AvaloniaProperty.Register<TilePanel, double>(nameof(Spacing), 12);

    static TilePanel()
    {
        AffectsMeasure<TilePanel>(MinTileWidthProperty, SpacingProperty);
    }

    public double MinTileWidth
    {
        get => GetValue(MinTileWidthProperty);
        set => SetValue(MinTileWidthProperty, value);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>The columns of the last layout (tests).</summary>
    public int Columns { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var tiles = Visible();
        var width = double.IsInfinity(availableSize.Width) ? tiles.Count * (MinTileWidth + Spacing) : availableSize.Width;
        var (columns, tileWidth) = Columnize(width, tiles.Count);
        foreach (var tile in tiles)
        {
            tile.Measure(new Size(tileWidth, double.PositiveInfinity));
        }

        var height = RowHeights(tiles, columns).Sum() + Math.Max(0, RowCount(tiles.Count, columns) - 1) * Spacing;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var tiles = Visible();
        var (columns, tileWidth) = Columnize(finalSize.Width, tiles.Count);
        Columns = columns;
        var heights = RowHeights(tiles, columns);
        var y = 0.0;
        for (var index = 0; index < tiles.Count; index++)
        {
            var row = index / columns;
            var column = index % columns;
            if (column == 0 && row > 0)
            {
                y += heights[row - 1] + Spacing;
            }

            tiles[index].Arrange(new Rect(column * (tileWidth + Spacing), y, tileWidth, heights[row]));
        }

        return finalSize;
    }

    private List<Control> Visible() => Children.Where(child => child.IsVisible).ToList();

    /// <summary>As many columns as fit – but no more than the rows need, so the last row is as full as it can be (7 tiles: 4 + 3, not 5 + 2).</summary>
    private (int Columns, double TileWidth) Columnize(double width, int count)
    {
        var columns = Math.Clamp((int)Math.Floor((width + Spacing) / (MinTileWidth + Spacing)), 1, Math.Max(1, count));
        var rows = RowCount(count, columns);
        while (columns > 1 && RowCount(count, columns - 1) == rows)
        {
            columns--;
        }

        return (columns, Math.Max(0, (width - (columns - 1) * Spacing) / columns));
    }

    private static int RowCount(int count, int columns) => (count + columns - 1) / columns;

    private static List<double> RowHeights(List<Control> tiles, int columns) =>
        tiles.Select((tile, index) => (tile, index)).GroupBy(item => item.index / columns).Select(row => row.Max(item => item.tile.DesiredSize.Height)).ToList();
}
