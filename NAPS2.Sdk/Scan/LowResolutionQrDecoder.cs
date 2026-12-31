using ZXing;
using ZXing.Common;
using ZXing.QrCode.Internal;

namespace NAPS2.Scan;

/// <summary>
/// Decodes QR codes that ZXing can locate but not read, which is usually because the modules are only ~2 pixels wide.
///
/// ZXing samples a black and white image based on the centers of the three finder patterns, but at that size an error of
/// half a pixel is enough to read the wrong modules. Instead we adjust the position of the grid until the modules that are
/// the same in every QR code (finder, timing and alignment patterns) match the grayscale image as well as possible.
/// </summary>
internal class LowResolutionQrDecoder
{
    private const int MIN_DIMENSION = 21;
    private const int MAX_DIMENSION = 177;
    private const int MAX_CANDIDATES = 3;

    private readonly byte[] _gray;
    private readonly int _width;
    private readonly int _height;

    private LowResolutionQrDecoder(byte[] gray, int width, int height)
    {
        _gray = gray;
        _width = width;
        _height = height;
    }

    /// <summary>
    /// Gets the QR code in the image, with the same points as ZXing: bottom left, top left and top right.
    /// </summary>
    public static Result? Decode(LuminanceSource source)
    {
        var hints = new Dictionary<DecodeHintType, object> { [DecodeHintType.TRY_HARDER] = true };
        var bits = new HybridBinarizer(source).BlackMatrix;
        if (bits == null) return null;
        var locator = new Locator(bits);
        locator.detect(hints);
        if (locator.Patterns == null) return null;
        var text = new LowResolutionQrDecoder(source.Matrix, source.Width, source.Height).Decode(locator.Patterns, hints);
        if (text == null) return null;
        ResultPoint[] points = [locator.Patterns.BottomLeft, locator.Patterns.TopLeft, locator.Patterns.TopRight];
        return new Result(text, null, points, BarcodeFormat.QR_CODE);
    }

    private string? Decode(FinderPatternInfo patterns, IDictionary<DecodeHintType, object> hints)
    {
        var moduleSize = (patterns.TopLeft.EstimatedModuleSize + patterns.TopRight.EstimatedModuleSize +
                          patterns.BottomLeft.EstimatedModuleSize) / 3;
        var size = ResultPoint.distance(patterns.TopLeft, patterns.TopRight);
        // The module size is overestimated when it's small, so we need to consider a wide range
        var candidates = new List<(double Score, int Dimension, double[] Corners, List<(int X, int Y, bool Dark)> Known)>();
        for (int dimension = MIN_DIMENSION; dimension <= MAX_DIMENSION; dimension += 4)
        {
            var ratio = size / (dimension - 7) / moduleSize;
            if (ratio is < 0.6f or > 1.4f) continue;
            var known = GetKnownModules(dimension);
            var corners = Refine(GetInitialCorners(patterns), dimension, known, size / (dimension - 7), out var score);
            candidates.Add((score, dimension, corners, known));
        }
        foreach (var candidate in candidates.OrderByDescending(x => x.Score).Take(MAX_CANDIDATES))
        {
            var result = new Decoder().decode(Sample(candidate.Corners, candidate.Dimension), hints);
            if (!string.IsNullOrEmpty(result?.Text)) return result!.Text;
        }
        return null;
    }

    // The corners are the centers of the finder patterns and the equivalent point at the bottom right
    private static double[] GetInitialCorners(FinderPatternInfo p) =>
    [
        p.TopLeft.X, p.TopLeft.Y, p.TopRight.X, p.TopRight.Y,
        p.TopRight.X - p.TopLeft.X + p.BottomLeft.X, p.TopRight.Y - p.TopLeft.Y + p.BottomLeft.Y,
        p.BottomLeft.X, p.BottomLeft.Y
    ];

    private double[] Refine(double[] corners, int dimension, List<(int X, int Y, bool Dark)> known, double moduleSize,
        out double score)
    {
        score = GetScore(corners, dimension, known);
        for (double step = moduleSize; step > moduleSize / 20; step /= 2)
        {
            bool improved = true;
            for (int round = 0; improved && round < 10; round++)
            {
                improved = false;
                for (int i = 0; i < corners.Length; i++)
                {
                    foreach (var delta in new[] { step, -step })
                    {
                        var changed = (double[]) corners.Clone();
                        changed[i] += delta;
                        var newScore = GetScore(changed, dimension, known);
                        if (newScore > score)
                        {
                            (corners, score, improved) = (changed, newScore, true);
                        }
                    }
                }
            }
        }
        return corners;
    }

    /// <summary>
    /// Gets the difference in brightness between the known light and dark modules.
    /// </summary>
    private double GetScore(double[] corners, int dimension, List<(int X, int Y, bool Dark)> known)
    {
        var points = new float[known.Count * 2];
        for (int i = 0; i < known.Count; i++)
        {
            points[i * 2] = known[i].X + 0.5f;
            points[i * 2 + 1] = known[i].Y + 0.5f;
        }
        GetTransform(corners, dimension).transformPoints(points);
        double light = 0, dark = 0;
        int lightCount = 0, darkCount = 0;
        for (int i = 0; i < known.Count; i++)
        {
            var value = GetPixel(points[i * 2], points[i * 2 + 1]);
            if (known[i].Dark)
            {
                dark += value;
                darkCount++;
            }
            else
            {
                light += value;
                lightCount++;
            }
        }
        return light / lightCount - dark / darkCount;
    }

    private BitMatrix Sample(double[] corners, int dimension)
    {
        const int radius = 3;

        var points = new float[dimension * dimension * 2];
        for (int y = 0; y < dimension; y++)
        {
            for (int x = 0; x < dimension; x++)
            {
                points[(y * dimension + x) * 2] = x + 0.5f;
                points[(y * dimension + x) * 2 + 1] = y + 0.5f;
            }
        }
        GetTransform(corners, dimension).transformPoints(points);
        var values = new double[dimension, dimension];
        for (int i = 0; i < dimension * dimension; i++)
        {
            values[i % dimension, i / dimension] = GetPixel(points[i * 2], points[i * 2 + 1]);
        }
        var bits = new BitMatrix(dimension);
        for (int y = 0; y < dimension; y++)
        {
            for (int x = 0; x < dimension; x++)
            {
                // Compare with the middle of the range around the module, in case the brightness isn't uniform
                double min = 255, max = 0;
                for (int y2 = Math.Max(0, y - radius); y2 <= Math.Min(dimension - 1, y + radius); y2++)
                {
                    for (int x2 = Math.Max(0, x - radius); x2 <= Math.Min(dimension - 1, x + radius); x2++)
                    {
                        min = Math.Min(min, values[x2, y2]);
                        max = Math.Max(max, values[x2, y2]);
                    }
                }
                bits[x, y] = values[x, y] < (min + max) / 2;
            }
        }
        return bits;
    }

    private static PerspectiveTransform GetTransform(double[] c, int dimension)
    {
        const float start = 3.5f;
        float end = dimension - 3.5f;
        return PerspectiveTransform.quadrilateralToQuadrilateral(
            start, start, end, start, end, end, start, end,
            (float) c[0], (float) c[1], (float) c[2], (float) c[3],
            (float) c[4], (float) c[5], (float) c[6], (float) c[7]);
    }

    /// <summary>
    /// Gets the brightness at the given coordinates, interpolating between pixels.
    /// </summary>
    private double GetPixel(double x, double y)
    {
        // The center of a pixel is at 0.5
        x = Math.Min(Math.Max(x - 0.5, 0), _width - 1.001);
        y = Math.Min(Math.Max(y - 0.5, 0), _height - 1.001);
        int x0 = (int) x, y0 = (int) y;
        double fx = x - x0, fy = y - y0;
        int i = y0 * _width + x0;
        return (_gray[i] * (1 - fx) + _gray[i + 1] * fx) * (1 - fy) +
               (_gray[i + _width] * (1 - fx) + _gray[i + _width + 1] * fx) * fy;
    }

    private static List<(int X, int Y, bool Dark)> GetKnownModules(int dimension)
    {
        var known = new Dictionary<(int, int), bool>();
        // Timing patterns
        for (int i = 8; i < dimension - 8; i++)
        {
            known[(i, 6)] = known[(6, i)] = i % 2 == 0;
        }
        // Alignment patterns
        var centers = ZXing.QrCode.Internal.Version.getProvisionalVersionForDimension(dimension).AlignmentPatternCenters;
        foreach (var cx in centers)
        {
            foreach (var cy in centers)
            {
                bool isFinder = cx == 6 && cy == 6 || cx == 6 && cy == dimension - 7 || cx == dimension - 7 && cy == 6;
                if (!isFinder) AddSquares(cx, cy, 2, distance => distance != 1);
            }
        }
        // Finder patterns
        foreach (var (cx, cy) in new[] { (3, 3), (dimension - 4, 3), (3, dimension - 4) })
        {
            AddSquares(cx, cy, 3, distance => distance != 2);
        }
        return known.Select(x => (x.Key.Item1, x.Key.Item2, x.Value)).ToList();

        void AddSquares(int cx, int cy, int radius, Func<int, bool> isDark)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    known[(cx + dx, cy + dy)] = isDark(Math.Max(Math.Abs(dx), Math.Abs(dy)));
                }
            }
        }
    }

    /// <summary>
    /// Uses the ZXing detector only to find the finder patterns.
    /// </summary>
    private class Locator(BitMatrix image) : Detector(image)
    {
        public FinderPatternInfo? Patterns { get; private set; }

        protected override DetectorResult? processFinderPatternInfo(FinderPatternInfo info)
        {
            Patterns = info;
            return null;
        }
    }
}
