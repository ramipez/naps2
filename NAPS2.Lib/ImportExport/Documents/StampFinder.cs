using NAPS2.Images.Bitwise;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// Finds the areas of a page that could be a stamp, which normally aren't aligned with the rest of the text and so can't be
/// read by OCR together with it.
/// </summary>
internal class StampFinder
{
    private const double PAGE_WIDTH_INCHES = 8.27;
    private const int CELLS_PER_INCH = 25;
    // Stamps can have very light ink, but with a lower contrast there can also be noise that connects them to other things
    private static readonly int[] MinContrasts = [40, 25];
    // The parts of a stamp can be separated, but with a smaller gap it isn't joined to the text next to it
    private static readonly int[] MaxGaps = [2, 1];
    // Longer lines are part of the page (e.g. the frame of a table), and are ignored so stamps on them can be found
    private const double MIN_RULE_LENGTH = 4.5;
    private const double MAX_RULE_SLOPE = 0.035;
    private const int MAX_RULE_CELLS = 3;
    private const double MIN_WIDTH = 1, MAX_WIDTH = 4, MIN_HEIGHT = 0.6, MAX_HEIGHT = 2.8;
    private const double MARGIN = 0.07;
    private const int MAX_STAMPS = 6;

    private readonly byte[] _gray;
    private readonly int _width;
    private readonly int _height;
    private readonly double _pixelsPerInch;
    private readonly int _paperColor;
    private readonly ImageContext _imageContext;

    public StampFinder(IMemoryImage image)
    {
        var pixelInfo = new PixelInfo(image.Width, image.Height, SubPixelType.Gray);
        _gray = new byte[pixelInfo.Length];
        new CopyBitwiseImageOp().Perform(image, _gray, pixelInfo);
        _width = image.Width;
        _height = image.Height;
        // The resolution of the image isn't always known, but we expect the usual paper sizes
        _pixelsPerInch = Math.Min(_width, _height) / PAGE_WIDTH_INCHES;
        _imageContext = image.ImageContext;
        // The paper isn't always white
        var histogram = new int[256];
        foreach (var value in _gray) histogram[value]++;
        _paperColor = Array.IndexOf(histogram, histogram.Max());
    }

    /// <summary>
    /// Gets the areas that have the size of a stamp, starting with the ones that are easier to see.
    /// </summary>
    public IEnumerable<Area> FindStamps()
    {
        var found = new List<Area>();
        foreach (var (maxGap, contrast) in MaxGaps.SelectMany(gap => MinContrasts.Select(contrast => (gap, contrast))))
        {
            foreach (var area in FindStamps(_paperColor - contrast, maxGap).Where(x => !found.Any(x.IsSimilarTo)).ToList())
            {
                found.Add(area);
                yield return area;
            }
        }
    }

    private List<Area> FindStamps(int darkThreshold, int maxGap) => FindGroups(darkThreshold, maxGap).Select(GetArea)
        .Where(x => x.Width is >= MIN_WIDTH and <= MAX_WIDTH && x.Height is >= MIN_HEIGHT and <= MAX_HEIGHT)
        .OrderByDescending(x => x.Width * x.Height).Take(MAX_STAMPS).ToList();

    public Area WholePage => new(0, _width / _pixelsPerInch / 2, _height / _pixelsPerInch / 2,
        _width / _pixelsPerInch, _height / _pixelsPerInch);

    /// <summary>
    /// Gets an image that only has the stamp, straightened and with the given resolution.
    /// </summary>
    public IMemoryImage GetImage(Area area, int dpi)
    {
        int width = (int) ((area.Width + MARGIN * 2) * dpi);
        int height = (int) ((area.Height + MARGIN * 2) * dpi);
        double cos = Math.Cos(area.Angle), sin = Math.Sin(area.Angle);
        var pixels = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double u = area.CenterU + (x + 0.5 - width / 2.0) / dpi;
                double v = area.CenterV + (y + 0.5 - height / 2.0) / dpi;
                pixels[y * width + x] = GetPixel((u * cos - v * sin) * _pixelsPerInch, (u * sin + v * cos) * _pixelsPerInch);
            }
        }
        var image = _imageContext.Create(width, height, ImagePixelFormat.Gray8);
        image.SetResolution(dpi, dpi);
        new CopyBitwiseImageOp().Perform(pixels, new PixelInfo(width, height, SubPixelType.Gray), image);
        return image;
    }

    private byte GetPixel(double x, double y)
    {
        x -= 0.5;
        y -= 0.5;
        int x0 = (int) Math.Floor(x), y0 = (int) Math.Floor(y);
        if (x0 < 0 || y0 < 0 || x0 >= _width - 1 || y0 >= _height - 1) return 255;
        double fx = x - x0, fy = y - y0;
        int i = y0 * _width + x0;
        return (byte) ((_gray[i] * (1 - fx) + _gray[i + 1] * fx) * (1 - fy) +
                       (_gray[i + _width] * (1 - fx) + _gray[i + _width + 1] * fx) * fy);
    }

    /// <summary>
    /// Groups the dark parts of the page that are close together. The positions are in inches.
    /// </summary>
    private IEnumerable<List<(double X, double Y)>> FindGroups(int darkThreshold, int maxGap)
    {
        double cellSize = Math.Max(1, _pixelsPerInch / CELLS_PER_INCH);
        int columns = (int) (_width / cellSize), rows = (int) (_height / cellSize);
        var darkPixels = new int[columns, rows];
        for (int y = 0; y < _height; y++)
        {
            int row = Math.Min((int) (y / cellSize), rows - 1);
            for (int x = 0; x < _width; x++)
            {
                if (_gray[y * _width + x] < darkThreshold) darkPixels[Math.Min((int) (x / cellSize), columns - 1), row]++;
            }
        }
        // This ignores the noise from the scanner
        double minDarkPixels = Math.Max(1, cellSize * cellSize / 20);
        var isDark = new bool[columns, rows];
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
            {
                isDark[x, y] = darkPixels[x, y] >= minDarkPixels;
            }
        }
        RemoveRules(isDark, (int) (MIN_RULE_LENGTH * _pixelsPerInch / cellSize));
        var pending = new Stack<(int X, int Y)>();
        for (int startY = 0; startY < rows; startY++)
        {
            for (int startX = 0; startX < columns; startX++)
            {
                if (!Visit(startX, startY)) continue;
                var group = new List<(double X, double Y)>();
                while (pending.Count > 0)
                {
                    var (x, y) = pending.Pop();
                    group.Add(((x + 0.5) * cellSize / _pixelsPerInch, (y + 0.5) * cellSize / _pixelsPerInch));
                    for (int y2 = Math.Max(0, y - maxGap); y2 <= Math.Min(rows - 1, y + maxGap); y2++)
                    {
                        for (int x2 = Math.Max(0, x - maxGap); x2 <= Math.Min(columns - 1, x + maxGap); x2++)
                        {
                            Visit(x2, y2);
                        }
                    }
                }
                yield return group;
            }
        }

        bool Visit(int x, int y)
        {
            if (!isDark[x, y]) return false;
            isDark[x, y] = false;
            pending.Push((x, y));
            return true;
        }
    }

    /// <summary>
    /// Removes long horizontal lines, which can be slightly tilted. The parts where something crosses them are kept.
    /// </summary>
    private static void RemoveRules(bool[,] isDark, int minLength)
    {
        int columns = isDark.GetLength(0), rows = isDark.GetLength(1);
        int maxShift = (int) (columns * MAX_RULE_SLOPE);
        var toRemove = new List<(int X, int Y)>();
        for (int shift = -maxShift; shift <= maxShift; shift++)
        {
            for (int startY = -maxShift; startY < rows + maxShift; startY++)
            {
                int length = 0;
                for (int x = 0; x <= columns; x++)
                {
                    if (x < columns && (IsDark(x, GetY(x)) || IsDark(x, GetY(x) + 1)))
                    {
                        length++;
                        continue;
                    }
                    if (length >= minLength)
                    {
                        for (int x2 = x - length; x2 < x; x2++) AddThinPart(x2, GetY(x2));
                    }
                    length = 0;
                }

                int GetY(int x) => startY + (int) Math.Floor(shift * x / (double) columns);
            }
        }
        foreach (var (x, y) in toRemove) isDark[x, y] = false;

        bool IsDark(int x, int y) => y >= 0 && y < rows && isDark[x, y];

        void AddThinPart(int x, int y)
        {
            int top = IsDark(x, y) ? y : y + 1, bottom = top;
            while (IsDark(x, top - 1)) top--;
            while (IsDark(x, bottom + 1)) bottom++;
            if (bottom - top >= MAX_RULE_CELLS) return;
            for (int y2 = top; y2 <= bottom; y2++) toRemove.Add((x, y2));
        }
    }

    /// <summary>
    /// Gets the smallest rectangle that has all the points, which can be rotated.
    /// </summary>
    private static Area GetArea(List<(double X, double Y)> points)
    {
        Area? best = null;
        for (int degrees = -45; degrees < 45; degrees++)
        {
            double angle = degrees * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
            double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;
            foreach (var (x, y) in points)
            {
                double u = x * cos + y * sin, v = y * cos - x * sin;
                minU = Math.Min(minU, u);
                maxU = Math.Max(maxU, u);
                minV = Math.Min(minV, v);
                maxV = Math.Max(maxV, v);
            }
            var area = new Area(angle, (minU + maxU) / 2, (minV + maxV) / 2, maxU - minU, maxV - minV);
            if (best == null || area.Width * area.Height < best.Width * best.Height) best = area;
        }
        return best!;
    }

    /// <summary>
    /// A rectangle in inches. The center is in the coordinate system rotated by the angle.
    /// </summary>
    public record Area(double Angle, double CenterU, double CenterV, double Width, double Height)
    {
        /// <summary>
        /// Gets the same area rotated by 90 degrees.
        /// </summary>
        public Area Turn() => new(Angle + Math.PI / 2, CenterV, -CenterU, Height, Width);

        public bool IsSimilarTo(Area other) =>
            Math.Abs(Width - other.Width) < 0.1 && Math.Abs(Height - other.Height) < 0.1 &&
            Math.Abs(CenterU - other.CenterU) < 0.1 && Math.Abs(CenterV - other.CenterV) < 0.1;
    }
}
