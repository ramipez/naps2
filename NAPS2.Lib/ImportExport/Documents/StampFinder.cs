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
    private const int MAX_GAP = 2;
    // Stamps can have very light ink, but with a lower contrast there can also be noise that connects them to other things
    private static readonly int[] MinContrasts = [40, 25];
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
        foreach (var contrast in MinContrasts)
        {
            foreach (var area in FindStamps(_paperColor - contrast).Where(x => !found.Any(x.IsSimilarTo)).ToList())
            {
                found.Add(area);
                yield return area;
            }
        }
    }

    private List<Area> FindStamps(int darkThreshold) => FindGroups(darkThreshold).Select(GetArea)
        .Where(x => x.Width is >= MIN_WIDTH and <= MAX_WIDTH && x.Height is >= MIN_HEIGHT and <= MAX_HEIGHT)
        .OrderByDescending(x => x.Width * x.Height).Take(MAX_STAMPS).ToList();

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
    private IEnumerable<List<(double X, double Y)>> FindGroups(int darkThreshold)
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
                    for (int y2 = Math.Max(0, y - MAX_GAP); y2 <= Math.Min(rows - 1, y + MAX_GAP); y2++)
                    {
                        for (int x2 = Math.Max(0, x - MAX_GAP); x2 <= Math.Min(columns - 1, x + MAX_GAP); x2++)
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
            if (darkPixels[x, y] < minDarkPixels) return false;
            darkPixels[x, y] = 0;
            pending.Push((x, y));
            return true;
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
