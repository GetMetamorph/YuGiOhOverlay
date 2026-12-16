using OpenCvSharp;
using YuGiOhOverlay.Application;
using YuGiOhOverlay.Vision;

namespace YuGiOhOverlay.Vision.Tests;

public sealed class SiftRecognitionTests
{
    private static Mat Reference(int seed = 274)
    {
        var image = new Mat(300, 300, MatType.CV_8UC1, Scalar.All(25));
        var random = new Random(seed);
        for (int n = 0; n < 180; n++)
        {
            var point = new Point(random.Next(15, 285), random.Next(15, 285));
            Cv2.Circle(image, point, random.Next(2, 13), Scalar.All(random.Next(50, 255)), random.Next(1, 3));
        }
        Cv2.PutText(image, "SYNTHETIC A", new Point(35, 150), HersheyFonts.HersheySimplex, .7, Scalar.White, 2);
        return image;
    }
    private static byte[] Encode(Mat image) { Cv2.ImEncode(".png", image, out var bytes); return bytes; }
    private static RecognitionOptions Options => new() { Artwork = new(0, 0, 1, 1) };
    private static CapturedFrame Frame(Mat scene) => new(Encode(scene), DateTimeOffset.UtcNow, "synthetic-fixture");

    [Fact]
    public async Task SmallHalfCoveredArtworkNeedsUpscalingWithoutLoweringConfidence()
    {
        using var reference = Reference();
        using var small = new Mat();
        Cv2.Resize(reference, small, new Size(60, 60), interpolation: InterpolationFlags.Area);
        using var scene = new Mat(260, 650, MatType.CV_8UC1, Scalar.Black);
        using (var target = new Mat(scene, new Rect(120, 80, 60, 60))) small.CopyTo(target);
        Cv2.Rectangle(scene, new Rect(150, 80, 31, 61), Scalar.All(35), -1);
        var frame = Frame(scene);
        using var nativeSize = new SiftHandRecognizer([("synthetic-a", Encode(reference))], Options with { MaximumAnalysisScale = 1 });
        Assert.DoesNotContain(await nativeSize.RecognizeAsync(frame, default), d => d.Confidence >= Options.MinimumConfidence);

        using var enhanced = new SiftHandRecognizer([("synthetic-a", Encode(reference))], Options);
        var match = Assert.Single(await enhanced.RecognizeAsync(frame, default));
        Assert.Equal("synthetic-a", match.CardId);
        Assert.True(match.Confidence >= Options.MinimumConfidence);
        Assert.InRange(match.Zone.X, .17, .20);
        Assert.InRange(match.Zone.Y, .29, .33);
        Assert.InRange(match.Zone.Width, .08, .11);
    }

    [Fact]
    public async Task UpscalePixelBudgetPreservesNativeSizeWhenAlreadyFull()
    {
        using var reference = Reference();
        using var scene = new Mat(400, 800, MatType.CV_8UC1, Scalar.Black);
        using (var target = new Mat(scene, new Rect(20, 50, 300, 300))) reference.CopyTo(target);
        using var recognizer = new SiftHandRecognizer([("synthetic-a", Encode(reference))],
            Options with { UpscalePixelBudget = 320000 });
        var match = Assert.Single(await recognizer.RecognizeAsync(Frame(scene), default));
        Assert.InRange(match.Zone.X, .02, .03);
        Assert.InRange(match.Zone.Width, .37, .38);
        Assert.True(match.Confidence >= Options.MinimumConfidence);
    }

    [Fact]
    public async Task ScaledRotatedArtIsIdentifiedWithCorrectLocation()
    {
        using var reference = Reference();
        using var transform = Cv2.GetRotationMatrix2D(new Point2f(150, 150), 12, .85);
        transform.Set(0, 2, transform.At<double>(0, 2) + 220);
        transform.Set(1, 2, transform.At<double>(1, 2) + 40);
        using var scene = new Mat();
        Cv2.WarpAffine(reference, scene, transform, new Size(800, 420));
        using var recognizer = new SiftHandRecognizer([("synthetic-a", Encode(reference))], Options);
        var results = await recognizer.RecognizeAsync(Frame(scene), default);
        var match = Assert.Single(results);
        Assert.Equal("synthetic-a", match.CardId);
        Assert.True(match.Confidence >= Options.MinimumConfidence);
        Assert.InRange(match.Zone.X, .22, .36);
        Assert.InRange(match.Zone.Y, .03, .2);
    }
    [Theory]
    [InlineData(72)]
    [InlineData(84)]
    [InlineData(96)]
    [InlineData(110)]
    public async Task SmallTiltedAndPartlyCoveredArtSurvivesDefaultThresholds(int size)
    {
        using var reference = Reference();
        using var other = Reference(721);
        using var small = new Mat();
        Cv2.Resize(reference, small, new Size(size, size), interpolation: InterpolationFlags.Linear);
        using var rotation = Cv2.GetRotationMatrix2D(new Point2f(size / 2, size / 2), -9, 1);
        rotation.Set(0, 2, rotation.At<double>(0, 2) + 60);
        rotation.Set(1, 2, rotation.At<double>(1, 2) + 25);
        using var scene = new Mat();
        Cv2.WarpAffine(small, scene, rotation, new Size(700, 150));
        Cv2.Rectangle(scene, new Rect(60 + size * 4 / 5, 0, 40, 150), Scalar.All(90), -1);
        using var recognizer = new SiftHandRecognizer([("a", Encode(reference)), ("b", Encode(other))], Options);
        var result = Assert.Single(await recognizer.RecognizeAsync(Frame(scene), default));
        Assert.Equal("a", result.CardId);
        Assert.True(result.Confidence >= Options.MinimumConfidence, $"Score {result.Confidence}");
        Assert.InRange(result.Zone.Width * scene.Width, size * .95, size * 1.3);
        Assert.InRange(result.Zone.X * scene.Width, 40, 65);
    }

    [Fact]
    public async Task FiveSmallCardsIncludeSeparateCopiesAndIgnoreAbsentArt()
    {
        using var scene = new Mat(150, 660, MatType.CV_8UC1, Scalar.All(15));
        var templates = new List<(string, byte[])>();
        var expected = new[] { "a", "b", "c", "a", "d" };
        foreach (var id in new[] { "a", "b", "c", "d", "e" })
        {
            using var art = Reference(id[0] * 37);
            templates.Add((id, Encode(art)));
            using var small = new Mat();
            Cv2.Resize(art, small, new Size(100, 100), interpolation: InterpolationFlags.Area);
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != id) continue;
                using var slot = new Mat(scene, new Rect(5 + i * 130, 10, 130, 130));
                using var transform = Cv2.GetRotationMatrix2D(new Point2f(50, 50), 6 * (2 - i), 1);
                transform.Set(0, 2, transform.At<double>(0, 2) + 15);
                transform.Set(1, 2, transform.At<double>(1, 2) + 15);
                Cv2.WarpAffine(small, slot, transform, slot.Size());
            }
        }
        using var recognizer = new SiftHandRecognizer(templates, Options);
        var results = await recognizer.RecognizeAsync(Frame(scene), default);
        Assert.Equal(expected, results.OrderBy(d => d.Zone.X).Select(d => d.CardId));
        Assert.All(results, d => Assert.True(d.Confidence >= Options.MinimumConfidence));
    }

    [Fact]
    public async Task BlankImageIsUnknown()
    {
        using var reference = Reference(); using var scene = new Mat(400, 800, MatType.CV_8UC1, Scalar.Black);
        using var recognizer = new SiftHandRecognizer([("synthetic-a", Encode(reference))], Options);
        Assert.Empty(await recognizer.RecognizeAsync(Frame(scene), default));
    }
    [Fact]
    public async Task TwoSeparateCopiesRemainTwoDetections()
    {
        using var reference = Reference(); using var scene = new Mat(400, 800, MatType.CV_8UC1, Scalar.Black);
        using (var first = new Mat(scene, new Rect(20, 50, 300, 300))) reference.CopyTo(first);
        using (var second = new Mat(scene, new Rect(450, 50, 300, 300))) reference.CopyTo(second);
        using var recognizer = new SiftHandRecognizer([("synthetic-a", Encode(reference))], Options);
        var results = await recognizer.RecognizeAsync(Frame(scene), default);
        Assert.Equal(2, results.Count);
        Assert.All(results, d => Assert.True(d.Confidence >= Options.MinimumConfidence));
    }
    [Fact]
    public async Task FollowingScansOnlyTheExpectedIdentity()
    {
        using var reference = Reference(); using var scene = new Mat(400, 800, MatType.CV_8UC1, Scalar.Black);
        using (var target = new Mat(scene, new Rect(20, 50, 300, 300))) reference.CopyTo(target);
        using var recognizer = new SiftHandRecognizer([("expected", Encode(reference)), ("other-starter", Encode(reference))], Options);
        var results = await recognizer.RecognizeAsync(Frame(scene), new HashSet<string> { "expected" }, default);
        Assert.Equal("expected", Assert.Single(results).CardId);
    }

    [Fact]
    public async Task CancellationIsObserved()
    {
        using var reference = Reference();
        using var recognizer = new SiftHandRecognizer([("synthetic-a", Encode(reference))], Options);
        using var ct = new CancellationTokenSource(); ct.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recognizer.RecognizeAsync(Frame(reference), ct.Token));
    }
}
