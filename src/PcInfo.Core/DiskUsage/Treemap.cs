namespace PcInfo.Core.DiskUsage;

/// <summary>Прямоугольник карты: x, y, ширина, высота.</summary>
public readonly record struct TRect(double X, double Y, double W, double H)
{
    public double Area => W * H;
    public bool Contains(double px, double py) => px >= X && py >= Y && px < X + W && py < Y + H;
}

/// <summary>Плитка карты: узел дерева и его прямоугольник, глубина вложенности.</summary>
public readonly record struct Tile(DirNode Node, TRect Rect, int Depth);

/// <summary>
/// Карта-плитки (treemap) как WinDirStat (этап 11): «квадратичная» раскладка Bruls-Huizing-van Wijk - плитки близки к
/// квадратам; площадь плитки пропорциональна размеру (закон), плитки не перекрываются и не выходят за родителя.
/// Вложенность - до <c>maxDepth</c>; совсем мелкие (меньше <c>minArea</c> пикселей) не делятся дальше.
/// </summary>
public static class Treemap
{
    /// <summary>Разложить веса по прямоугольнику: прямоугольники в том же порядке, что веса (нулевые - пустые).</summary>
    public static TRect[] Squarify(IReadOnlyList<double> weights, TRect r)
    {
        var res = new TRect[weights.Count];
        var total = weights.Where(w => w > 0 && double.IsFinite(w)).Sum();
        if (total <= 0 || r.W <= 0 || r.H <= 0) return res;
        var order = Enumerable.Range(0, weights.Count).Where(i => weights[i] > 0 && double.IsFinite(weights[i]))
            .OrderByDescending(i => weights[i]).ToList();
        var scale = r.Area / total;
        var area = order.Select(i => weights[i] * scale).ToList();
        var rect = r;
        var start = 0;
        while (start < order.Count)
        {
            var side = Math.Min(rect.W, rect.H);
            var end = start + 1;
            var best = Worst(area, start, end, side);
            while (end < order.Count)
            {
                var next = Worst(area, start, end + 1, side);
                if (next > best) break;
                best = next;
                end++;
            }
            var rowArea = 0.0;
            for (var k = start; k < end; k++) rowArea += area[k];
            if (rect.W >= rect.H)
            {
                var w = rowArea / rect.H;
                var y = rect.Y;
                for (var k = start; k < end; k++)
                {
                    var h = area[k] / w;
                    res[order[k]] = new TRect(rect.X, y, w, h);
                    y += h;
                }
                rect = new TRect(rect.X + w, rect.Y, Math.Max(0, rect.W - w), rect.H);
            }
            else
            {
                var h = rowArea / rect.W;
                var x = rect.X;
                for (var k = start; k < end; k++)
                {
                    var w = area[k] / h;
                    res[order[k]] = new TRect(x, rect.Y, w, h);
                    x += w;
                }
                rect = new TRect(rect.X, rect.Y + h, rect.W, Math.Max(0, rect.H - h));
            }
            start = end;
        }
        return res;
    }

    private static double Worst(List<double> area, int from, int to, double side)
    {
        double s = 0, max = 0, min = double.MaxValue;
        for (var i = from; i < to; i++) { s += area[i]; max = Math.Max(max, area[i]); min = Math.Min(min, area[i]); }
        if (s <= 0 || side <= 0) return double.MaxValue;
        var s2 = s * s;
        var w2 = side * side;
        return Math.Max(w2 * max / s2, s2 / (w2 * min));
    }

    /// <summary>Плитки дерева: файлы (листья) и папки (с рамкой), вглубь до <paramref name="maxDepth"/>.</summary>
    public static List<Tile> Layout(DirNode root, TRect r, int maxDepth = 12, double minArea = 4)
    {
        var tiles = new List<Tile>();
        void Go(DirNode n, TRect rect, int depth)
        {
            tiles.Add(new Tile(n, rect, depth));
            if (!n.IsDir || depth >= maxDepth || rect.Area < minArea || n.Children.Count == 0) return;
            var rects = Squarify(n.Children.Select(c => (double)c.Size).ToList(), rect);
            for (var i = 0; i < rects.Length; i++)
                if (rects[i].Area >= 0.25) Go(n.Children[i], rects[i], depth + 1); // мельче четверти пикселя не рисуется
        }
        Go(root, r, 0);
        return tiles;
    }

    /// <summary>Самая глубокая плитка под точкой (наведение и щелчок по карте).</summary>
    public static Tile? Hit(IReadOnlyList<Tile> tiles, double x, double y)
    {
        Tile? best = null;
        foreach (var t in tiles)
            if (t.Rect.Contains(x, y) && (best is null || t.Depth > best.Value.Depth)) best = t;
        return best;
    }
}
