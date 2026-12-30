using NAPS2.Images.Bitwise;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// Reads the day of the date in a stamp from the shape of its digits.
///
/// Date stamps have a lot of space between the digits of the day. OCR reads them as if they were single letters, so it
/// easily confuses them (e.g. 22 and 27) and it often makes the same mistake every time.
/// </summary>
internal class StampDayReader
{
    private const int GRID_WIDTH = 12;
    private const int GRID_HEIGHT = 18;
    private const double MIN_INK = 0.4;
    private const double MIN_SIMILARITY = 0.55;
    // The difference with the second most similar digit
    private const double MIN_DIFFERENCE = 0.06;
    // Any other digit is wider, unless it's very similar to one of the templates
    private const double MAX_ONE_WIDTH = 0.38;
    private const double CLEAR_SIMILARITY = 0.75;

    private static readonly Lazy<(int Digit, double[] Shape)[]> Templates = new(CreateTemplates);

    private readonly byte[] _gray;
    private readonly int _width;
    private readonly int _height;
    private readonly double _pixelsPerInch;
    private readonly int _paperColor;

    public StampDayReader(IMemoryImage image, double pixelsPerInch)
    {
        var pixelInfo = new PixelInfo(image.Width, image.Height, SubPixelType.Gray);
        _gray = new byte[pixelInfo.Length];
        new CopyBitwiseImageOp().Perform(image, _gray, pixelInfo);
        _width = image.Width;
        _height = image.Height;
        _pixelsPerInch = pixelsPerInch;
        _paperColor = GetPercentile(_gray, 0.5);
    }

    /// <summary>
    /// Gets the day that is at the left of the month, or null if any of its two digits isn't clear.
    /// </summary>
    public int? ReadDay((int x, int y, int w, int h) month)
    {
        var (monthLeft, monthTop) = (Math.Max(0, month.x), Math.Max(0, month.y));
        var (monthRight, monthBottom) = (Math.Min(_width, month.x + month.w), Math.Min(_height, month.y + month.h));
        if (monthRight <= monthLeft || monthBottom <= monthTop) return null;
        int inkColor = GetPercentile(GetPixels(monthLeft, monthTop, monthRight, monthBottom), 0.08);
        double contrast = Math.Max(8, _paperColor - inkColor);

        // The height of the month can include other things that are next to it
        double digitHeight = Math.Min(month.h, 0.2 * _pixelsPerInch);
        double centerY = month.y + month.h / 2.0;
        int left = Math.Max(0, (int) (month.x - 3.6 * digitHeight));
        int right = Math.Max(left, monthLeft - 1);
        int top = Math.Max(0, (int) (centerY - digitHeight));
        int bottom = Math.Min(_height, (int) (centerY + digitHeight));
        int width = right - left, height = bottom - top;
        if (width < 2 || height < 2) return null;
        var ink = GetPixels(left, top, right, bottom)
            .Select(x => Math.Max(0, Math.Min(1, (_paperColor - x) / contrast))).ToArray();

        var digits = Merge(FindShapes(ink, width, height).Where(x => x.Height <= 1.6 * digitHeight).ToList())
            .Where(x => x.Height > 0.5 * digitHeight &&
                        Math.Abs((x.Top + x.Bottom) / 2.0 + top - centerY) < 0.45 * digitHeight)
            .OrderBy(x => x.Left).ToList();
        if (digits.Count < 2) return null;
        var tens = ReadDigit(ink, width, digits[digits.Count - 2], digitHeight);
        var units = ReadDigit(ink, width, digits[digits.Count - 1], digitHeight);
        return tens * 10 + units is >= 1 and <= 31 and var day ? day : null;
    }

    private static int? ReadDigit(double[] ink, int width, Shape shape, double digitHeight)
    {
        double relativeWidth = shape.Width / (double) shape.Height;
        double relativeHeight = shape.Height / digitHeight;
        if (relativeWidth is < 0.12 or > 0.85 || relativeHeight is < 0.62 or > 1.35) return null;

        var normalized = Normalize(Resize(ink, width, shape));
        var similarities = Templates.Value.GroupBy(x => x.Digit)
            .Select(x => (Digit: x.Key, Similarity: x.Max(y => y.Shape.Zip(normalized, (a, b) => a * b).Sum())))
            .OrderByDescending(x => x.Similarity).ToList();
        var best = similarities[0];
        if (relativeWidth < MAX_ONE_WIDTH && best.Similarity < CLEAR_SIMILARITY) return 1;
        return best.Similarity >= MIN_SIMILARITY && best.Similarity - similarities[1].Similarity >= MIN_DIFFERENCE
            ? best.Digit
            : null;
    }

    private static (int Digit, double[] Shape)[] CreateTemplates() => DigitShapes
        .Select((x, i) => (i % 10, Normalize(x.Select(c => (c - '0') / 9.0).ToArray()))).ToArray();

    /// <summary>
    /// Finds the groups of connected pixels that have ink.
    /// </summary>
    private List<Shape> FindShapes(double[] ink, int width, int height)
    {
        var shapes = new List<Shape>();
        var visited = new bool[ink.Length];
        var pending = new Stack<int>();
        double minPixels = 6 * Math.Pow(_pixelsPerInch / 300, 2);
        for (int start = 0; start < ink.Length; start++)
        {
            if (visited[start] || ink[start] <= MIN_INK) continue;
            var shape = new Shape(int.MaxValue, int.MaxValue, 0, 0);
            int pixels = 0;
            visited[start] = true;
            pending.Push(start);
            while (pending.Count > 0)
            {
                int index = pending.Pop();
                int x = index % width, y = index / width;
                pixels++;
                shape = shape.Join(new Shape(x, y, x + 1, y + 1));
                for (int y2 = Math.Max(0, y - 1); y2 <= Math.Min(height - 1, y + 1); y2++)
                {
                    for (int x2 = Math.Max(0, x - 1); x2 <= Math.Min(width - 1, x + 1); x2++)
                    {
                        int next = y2 * width + x2;
                        if (visited[next] || ink[next] <= MIN_INK) continue;
                        visited[next] = true;
                        pending.Push(next);
                    }
                }
            }
            if (pixels >= minPixels) shapes.Add(shape);
        }
        return shapes;
    }

    /// <summary>
    /// Joins the parts of each digit, which can be broken if there isn't enough ink.
    /// </summary>
    private List<Shape> Merge(List<Shape> shapes)
    {
        double gapX = _pixelsPerInch / 300, gapY = 8 * _pixelsPerInch / 300;
        for (int i = 0; i < shapes.Count; i++)
        {
            int j = shapes.FindIndex(i + 1, x => x.IsNear(shapes[i], gapX, gapY));
            if (j == -1) continue;
            shapes[i] = shapes[i].Join(shapes[j]);
            shapes.RemoveAt(j);
            // The joined shape can be near the previous ones
            i = -1;
        }
        return shapes;
    }

    private byte[] GetPixels(int left, int top, int right, int bottom)
    {
        var pixels = new byte[(right - left) * (bottom - top)];
        for (int y = top; y < bottom; y++)
        {
            Array.Copy(_gray, y * _width + left, pixels, (y - top) * (right - left), right - left);
        }
        return pixels;
    }

    private static int GetPercentile(byte[] pixels, double percentile)
    {
        var histogram = new int[256];
        foreach (var value in pixels) histogram[value]++;
        int count = 0;
        for (int i = 0; i < 256; i++)
        {
            count += histogram[i];
            if (count > pixels.Length * percentile) return i;
        }
        return 255;
    }

    private static double[] Resize(double[] ink, int width, Shape shape)
    {
        var grid = new double[GRID_WIDTH * GRID_HEIGHT];
        double scaleX = shape.Width / (double) GRID_WIDTH, scaleY = shape.Height / (double) GRID_HEIGHT;
        for (int i = 0; i < grid.Length; i++)
        {
            double x1 = i % GRID_WIDTH * scaleX, x2 = x1 + scaleX;
            double y1 = i / GRID_WIDTH * scaleY, y2 = y1 + scaleY;
            for (int y = (int) y1; y < Math.Min(shape.Height, y2); y++)
            {
                double weightY = Math.Min(y2, y + 1) - Math.Max(y1, y);
                for (int x = (int) x1; x < Math.Min(shape.Width, x2); x++)
                {
                    double weightX = Math.Min(x2, x + 1) - Math.Max(x1, x);
                    grid[i] += ink[(shape.Top + y) * width + shape.Left + x] * weightX * weightY / (scaleX * scaleY);
                }
            }
        }
        return grid;
    }

    /// <summary>
    /// Blurs the shape, as the lines can be thinner or a bit displaced, and removes the differences in the amount of ink.
    /// </summary>
    private static double[] Normalize(double[] grid)
    {
        var blurred = Blur(Blur(grid, 1, 0), 0, 1);
        double mean = blurred.Average();
        double norm = Math.Sqrt(blurred.Sum(x => (x - mean) * (x - mean))) + 1e-9;
        return blurred.Select(x => (x - mean) / norm).ToArray();
    }

    private static double[] Blur(double[] grid, int dx, int dy)
    {
        double Get(int x, int y) => grid[Math.Max(0, Math.Min(GRID_HEIGHT - 1, y)) * GRID_WIDTH +
                                         Math.Max(0, Math.Min(GRID_WIDTH - 1, x))];
        return grid.Select((value, i) =>
        {
            int x = i % GRID_WIDTH, y = i / GRID_WIDTH;
            return 0.24 * Get(x - dx, y - dy) + 0.52 * value + 0.24 * Get(x + dx, y + dy);
        }).ToArray();
    }

    private record struct Shape(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;

        public Shape Join(Shape other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top),
            Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

        public bool IsNear(Shape other, double gapX, double gapY) =>
            Math.Min(Right, other.Right) - Math.Max(Left, other.Left) > -gapX &&
            Math.Min(Bottom, other.Bottom) - Math.Max(Top, other.Top) > -gapY;
    }

    // The amount of ink (0-9) in each cell of a 12x18 grid, for the digits from 0 to 9 of several free fonts
    private static readonly string[] DigitShapes =
    [
        // LiberationSans-Regular
        "001589974100018998899710079710017960299100002992596000000794794000000596893000000398992000000399992000000299" +
        "992000000299992000000399893000000398794000000596596000000794299100002991069720028950017998899700000489974000",
        "000169930000003899930000179959930000497119930000340019930000000019930000000019930000000019930000000019930000" +
        "000019930000000019930000000019930000000019930000000019930000000019930000000019930000899999999998999999999999",
        "001589986200039998899940299710017991698000001894574000000796000000000795000000001993000000006970000000059920" +
        "000000698200000017982000000289710000002996000000028950000000189500000000597000000000999888888888999999999998",
        "001589986200039998899940199610016991598000000894464000000795000000000795000000002992000012259940000089996200" +
        "000067899730000000015993000000000598000000000399783000000399797000000698399510015994059998899960002689986300",
        "000000079700000000499700000001899700000006959700000039629700000089129700000594029700002970029700007920029700" +
        "049500029700188100029700693000029700998888889988888888889988000000039700000000029700000000029700000000029700",
        "099999999980199888888880199100000000299000000000298000000000398000000000397035542000498899999710499843359970" +
        "354000002994000000000697000000000498000000000498231000000597896000001895499510027981069998899820003689975100",
        "000268986300004998789940039940005992089400000673398000000000596000000000794025654100893699999820998841137992" +
        "999200001896996000000499895000000299696000000299497000000499199300000796059830015992006998799940000379986200",
        "999999999998899999999998000000000695000000003980000000018920000000059600000000299100000000695000000002981000" +
        "000006950000000019920000000049700000000079500000000199200000000399100000000498000000000597000000000697000000",
        "002689985100039986689930199500005981498000000993597000000894498000000893189300003981039964469820003899998200" +
        "059853358950398100001893795000000597893000000498894000000498796000000796399400004992059986689940002689986200",
        "002689974000049998899710299610028960697000002992994000000795993000000597993000000598894000000699698000001999" +
        "299710038899039998897498002578640497000000000696000000000893476000004980299400049930059987899500003789862000",
        // LiberationSans-Bold
        "001589985100018999999710079997799960299930049991599700008994799500006996899400005997999400005998999400005999" +
        "999400005999999400005998899500006997799600007996599800008994299930049991069997799950017999999700001589974000",
        "000389980000016999980000499999980000999569980000972069980000300069980000000069980000000069980000000069980000" +
        "000069980000000069980000000069980000000069980000000069980000000069980000666689996666999999999999999999999999",
        "001589986200039999999940189998899992499930039995699700007996011100007996000000019995000000079991000000799940" +
        "000017999600000189995000002899940000018998300000079992000000499930000000899988888888999999999999999999999999",
        "001589986200028999999940189998899992499930039995589600007996000000007995000000029992000045799950000079997200" +
        "000079999830000022369993000000006998112100003999899500004999699930028998299998899994049999999960002589986300",
        "000000799800000003999800000008999800000049899800000189589800000598199800001994099800006970099800029930099800" +
        "079600099800399200099800897333399933999999999999999999999999333333499933000000099800000000099800000000099800",
        "099999999991199999999991199966666661299900000000299800000000399800000000399747997300499999999950499998899993" +
        "599830039997000000006999000000004999000000004999678400006998799820039995399998899981059999999820002689985100",
        "000368986200005999999940039998799991089960018994399910002310599600000000799501342000899469999820899899999981" +
        "899972259996899800006998799600004999699600003999499800005999199950018996059998799992006999999940000378986200",
        "999999999999999999999999888888888999000000005996000000029991000000089940000000599800000001999300000006997000" +
        "000029993000000069980000000199940000000499910000000799800000000999600000002999400000003999300000003999300000",
        "002689986200049999999940299984589991599910019994699700008995599700008995299920029992059986699940004899998300" +
        "049998899950399920039994899500006997999400004999999400005999799700008997499975579993059999999950003689986200",
        "002589975100039999999810299997799970599920049992899600007995999500005997899500005998799700007999599940159999" +
        "189999999999028999984999001465404998000000005996135400008994499820059991189997899950039999999600002689873000",
        // DejaVuSans
        "000479974000007998799700059820028960199300002991498000000895696000000597895000000498994000000399993000000399" +
        "993000000399994000000399895000000498696000000597498000000895199300002991059820028960007998799700000479974000",
        "245789950000999989950000542119950000000019950000000019950000000019950000000019950000000019950000000019950000" +
        "000019950000000019950000000019950000000019950000000019950000000019950000000019950000488889998888599999999999",
        "035789975100899987899930884100028992300000001996000000000698000000000698000000000897000000005993000000039960" +
        "000000299810000002898100000029971000000399710000003997100000039971000000399700000000999877777777999999999999",
        "146899975100499977899830352000027991000000001994000000000895000000001993000000016970000566799610000899998400" +
        "000111259970000000002994000000000697000000000598000000000598000000001895630000027991999877899820357899874100",
        "000000599500000001999500000006979500000039569500000088169500000594069500001970069500006920069500039600069500" +
        "089100069500595000069500992222269622999999999998666666689865000000069500000000069500000000069500000000069500",
        "299999999960299877777750299100000000299100000000299100000000299111100000299899985100298767899820120000038981" +
        "000000002995000000000797000000000599000000000598000000000797000000003994841000149981999878999710357899863000",
        "000047998630002899878980018961000250069600000000199100000000497000100000695269986200896997789930899820006991" +
        "899300000895899000000597798000000498598000000498399000000597089300000895049820016981006998799920000379985100",
        "999999999999888888888997000000003994000000006991000000019960000000049920000000089700000000299400000000699100" +
        "000001996000000004992000000008970000000029940000000069910000000199600000000499200000000897000000002994000000",
        "002689986200039997799940199610016992499000000895597000000795498000000894189400003991028975579820003899998300" +
        "059953358960499200001894795000000598994000000399894000000499797000000797399610005993059997799950002689986300",
        "001689973000039997899600299610028940698000003991894000000994993000000796993000000797994000000998697000003999" +
        "299500028999049987799698003789862597000001000795000000001992000000006960062000169810099878998200036899740000",
        // FreeSans
        "000479974000006999999700059941149950199400004991498000000894696000000696795000000597894000000498993000000399" +
        "993000000399894000000498794000000497696000000696498000000894199300003991059820028950007998899700000479974000",
        "000000002998000000018998000012589998567899999998899999999998111111149998000000039998000000039998000000039998" +
        "000000039998000000039998000000039998000000039998000000039998000000039998000000039998000000039998000000039998",
        "001479986200018999999940069952137992199400000797498000000399596000000299111000000399000000000896000000017981" +
        "000000499820000038996100001699720000018983000000079710000000398100000000696111111111799999999998999999999998",
        "002689985100039999999820189721138980399100002992596000000894353000000893000000004981000016789820000029999510" +
        "000014458981000000001895000000000498551000000398893000000498697000000895299621137991049999999930002689985100",
        "000000049500000000199500000000799500000005999500000029869500000089269500000595069500003970069500018920069500" +
        "069400069500397000069500894333379633899999999999677777789877000000069500000000069500000000069500000000069500",
        "029999999990039999999990049600000000059400000000079300000000089202210000099489998300299987799940399400017992" +
        "121000000895000000000597000000000398000000000398662000000596697000001893299721138970049999999710002689974000",
        "000268986100004999999820039951138980089500001993298100000342596000000000794013431000893599999500898986679960" +
        "999500004993897000000696894000000498794000000398596000000597299200001894069841138981017999999820000479985100",
        "999999999999999999999999111111111695000000002970000000008920000000059500000000298000000000793000000003970000" +
        "000007930000000029800000000069400000000199100000000497000000000794000000001992000000003980000000006970000000",
        "001589985100018999999810079831138970199200002991298000000892299100001992079710017970016998899610005999999500" +
        "079842248970498100001894794000000497893000000398794000000497598100001895189731137981028999999820001589985100",
        "001589974000028999999710189731148960698100002992894000000695992000000497993000000598895000000799599300006999" +
        "079975689799016999994398000134310497000000000695343000001993498100005980189721159930039999999400002689862000"
    ];
}
