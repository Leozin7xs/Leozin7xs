namespace WPSupportTools.Core.Modules.Technician;

public readonly record struct TileRect(double X, double Y, double Width, double Height)
{
    public bool Contains(double x, double y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
}

/// <param name="Depth">0 = dentro da pasta aberta; 1 = dentro de uma pasta dela...</param>
/// <param name="HasContent">O bloco tem outros blocos desenhados dentro (o nome fica numa faixa em cima).</param>
public sealed record Tile(DiskEntry Entry, TileRect Rect, int Depth, bool HasContent);

/// <summary>
/// Mapa em blocos ("treemap" quadriculado de Bruls, Huizing e van Wijk): a área de cada bloco é proporcional ao
/// tamanho, e os blocos ficam o mais perto possível de quadrados para dar para comparar.
/// </summary>
public static class Treemap
{
    public const double HeaderHeight = 20;
    private const double Gap = 2;
    private const double MinSide = 3;
    private const double MinWidthForContent = 90;
    private const double MinHeightForContent = 64;

    /// <summary>Os blocos de fora vêm antes dos de dentro (a ordem de desenhar).</summary>
    public static IReadOnlyList<Tile> Layout(DiskEntry folder, double width, double height, int levels = 2)
    {
        var tiles = new List<Tile>();
        if (width >= MinSide && height >= MinSide)
            Place(folder, new TileRect(0, 0, width, height), 0, levels, tiles);
        return tiles;
    }

    private static void Place(DiskEntry folder, TileRect area, int depth, int levels, List<Tile> tiles)
    {
        foreach (var (entry, slot) in Squarify(folder.Children, area))
        {
            var rect = new TileRect(slot.X, slot.Y, slot.Width - Gap, slot.Height - Gap);
            if (rect.Width < MinSide || rect.Height < MinSide)
                continue;

            var hasContent = depth + 1 < levels && entry.CanEnter &&
                             rect.Width >= MinWidthForContent && rect.Height >= MinHeightForContent;
            tiles.Add(new Tile(entry, rect, depth, hasContent));
            if (hasContent)
            {
                Place(entry, new TileRect(rect.X + Gap, rect.Y + HeaderHeight, rect.Width - Gap, rect.Height - HeaderHeight),
                    depth + 1, levels, tiles);
            }
        }
    }

    /// <summary>Divide a área entre os itens (do maior para o menor), preenchendo tudo.</summary>
    internal static IEnumerable<(DiskEntry Entry, TileRect Rect)> Squarify(IReadOnlyList<DiskEntry> entries, TileRect area)
    {
        var items = entries.Where(e => e.Size > 0).ToList();
        var total = items.Sum(e => (double)e.Size);
        if (total <= 0 || area.Width <= 0 || area.Height <= 0)
            yield break;

        var scale = area.Width * area.Height / total;
        var (x, y, width, height) = (area.X, area.Y, area.Width, area.Height);

        for (var start = 0; start < items.Count;)
        {
            var side = Math.Min(width, height);
            if (side <= 0)
                yield break;

            // Aumenta a faixa enquanto os blocos ficarem mais quadrados.
            var sum = items[start].Size * scale;
            var max = sum;
            var count = 1;
            var worst = Worst(max, sum, sum, side);
            while (start + count < items.Count)
            {
                var next = items[start + count].Size * scale;
                var candidate = Worst(max, next, sum + next, side);
                if (candidate > worst)
                    break;
                worst = candidate;
                sum += next;
                count++;
            }

            var thickness = sum / side;
            var position = 0.0;
            for (var i = start; i < start + count; i++)
            {
                var length = items[i].Size * scale / thickness;
                yield return (items[i], width >= height
                    ? new TileRect(x, y + position, thickness, length)
                    : new TileRect(x + position, y, length, thickness));
                position += length;
            }

            if (width >= height)
            {
                x += thickness;
                width -= thickness;
            }
            else
            {
                y += thickness;
                height -= thickness;
            }
            start += count;
        }
    }

    /// <summary>Quão longe de um quadrado fica o pior bloco da faixa (1 = quadrado).</summary>
    private static double Worst(double largest, double smallest, double sum, double side) =>
        Math.Max(side * side * largest / (sum * sum), sum * sum / (side * side * smallest));
}
