using OpenCvSharp;

namespace MyReplayLibrary.Draft;

/// <summary>
/// The "&lt;HERO&gt; BANNED" banner the draft screen shows about a second after a ban locks. It
/// is the only sign of the lock at that moment: the ban slot keeps pulsing until the turn passes,
/// several seconds later. Hovering shows the hero's art without the banner, and pick banners show
/// a player's name instead of "BANNED".
/// </summary>
internal static class BanBanner {
    /// <summary>
    /// Above this the banner has appeared; it counts as gone again below <see cref="OffScore"/>.
    /// A real banner scores about 0.8 from its second frame. A pick banner's player name can come
    /// close to "BANNED" (XERANDES reached 0.51 and was taken for a ban), so this stays well above that.
    /// </summary>
    public const double OnScore = 0.65;

    public const double OffScore = 0.35;

    /// <summary>
    /// How much the "BANNED" word (template: a mask of its letters) matches somewhere in the
    /// banner area, and where its top-left corner is.
    /// </summary>
    public static (double Score, Point At) Find(Mat frame, Mat template) {
        var area = DraftLayout.BannerText;
        using var region = new Mat(frame, area);
        using var mask = TextMask(region);
        using var result = new Mat();
        Cv2.MatchTemplate(mask, template, result, TemplateMatchModes.CCoeffNormed);
        result.MinMaxLoc(out _, out double score, out _, out var at);
        return (score, new Point(at.X + area.X, at.Y + area.Y));
    }

    /// <summary>
    /// The hero's name above "BANNED" as black letters on white, its italic slant undone, or
    /// null when nothing letter-like is there.
    /// </summary>
    public static Mat? NameCrop(Mat frame, Point bannedAt, Size bannedSize) {
        var area = new Rect(bannedAt.X - 200, bannedAt.Y - 75, bannedSize.Width + 600, 73)
            .Intersect(new Rect(0, 0, frame.Width, frame.Height));
        using var region = new Mat(frame, area);
        using var mask = TextMask(region);

        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);
        using var keep = new Mat(mask.Size(), MatType.CV_8UC1, Scalar.Black);
        for (var i = 1; i < n; i++) {
            var h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            var pixels = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            if (h < 20 || pixels <= 40) {
                continue;
            }

            using var component = labels.InRange(i, i);
            keep.SetTo(Scalar.White, component);
        }

        var box = Cv2.BoundingRect(keep);
        if (box.Width == 0 || box.Height == 0) {
            return null;
        }

        using var letters = new Mat(keep, box);
        using var shear = new Mat(2, 3, MatType.CV_64FC1);
        shear.Set(0, 0, 1.0);
        shear.Set(0, 1, 0.2);
        shear.Set(0, 2, 0.0);
        shear.Set(1, 0, 0.0);
        shear.Set(1, 1, 1.0);
        shear.Set(1, 2, 0.0);
        using var upright = new Mat();
        Cv2.WarpAffine(letters, upright, shear, new Size(box.Width + (int)(0.2 * box.Height) + 2, box.Height));
        using var inverted = new Mat();
        Cv2.BitwiseNot(upright, inverted);
        var output = new Mat();
        Cv2.CopyMakeBorder(inverted, output, 12, 12, 12, 12, BorderTypes.Constant, Scalar.White);
        return output;
    }

    /// <summary>The banner's light pink-white letters: bright and only lightly saturated.</summary>
    private static Mat TextMask(Mat bgr) {
        using var hsv = bgr.CvtColor(ColorConversionCodes.BGR2HSV);
        var mask = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 0, 201), new Scalar(180, 109, 255), mask);
        return mask;
    }
}
