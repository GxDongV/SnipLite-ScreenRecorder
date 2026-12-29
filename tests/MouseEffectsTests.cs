using SnipLite.ScreenRecorder;

static class MouseEffectsTests
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--gif"))
        {
            GifRecordingTests.Run(args);
            return;
        }
        var directory = Directory.CreateTempSubdirectory("RecorderEffects-").FullName;
        var path = Path.Combine(directory, "recorder-settings.json");
        try
        {
            File.WriteAllText(path, "{}");
            var settings = new RecorderSettings(directory, null!);
            var options = settings.Current;
            Check(options.MouseClickStyle == ClickStyle.Rays && options.TrailMilliseconds == 320, "old settings");
            Check(options.ClickRgb == null && options.ClickColor(ClickStyle.Classic).G == 218 &&
                options.ClickColor(ClickStyle.Rays).B == 255, "legacy colors");
            settings.Save(options with { ClickRgb = 0x00F030, MouseClickStyle = ClickStyle.Focus, MouseTrailStyle = TrailStyle.Dots, TrailRgb = 0xED0022, TrailMilliseconds = 800 });
            var saved = new RecorderSettings(directory, null!).Current;
            Check(saved.ClickRgb == 0x00F030 && saved.MouseClickStyle == ClickStyle.Focus && saved.MouseTrailStyle == TrailStyle.Dots && saved.TrailRgb == 0xED0022 && saved.TrailMilliseconds == 800, "roundtrip");
            File.WriteAllText(path, """{"MouseClickStyle":91,"MouseTrailStyle":128,"ClickRgb":16777216,"TrailRgb":-1,"TrailMilliseconds":0}""");
            Check(new RecorderSettings(directory, null!).Current == options, "invalid settings");
            using var effects = new InputEffects(new Size(108, 108));
            using var image = new Bitmap(108, 108);
            using var screen = new Bitmap(108, 108);
            using var g = Graphics.FromImage(image);
            using var p = Graphics.FromImage(screen);
            foreach (var style in Enum.GetValues<ClickStyle>())
            {
                if (style == ClickStyle.CustomGif) continue;
                effects.Configure(saved with { MouseClickStyle = style });
                effects.RecordClick(new Point(54,54), 0);
                foreach (int t in new[] { 0, 140, 270, 440 })
                {
                    var bounds = effects.Bounds(t);
                    g.Clear(Color.Transparent);
                    p.Clear(Color.Transparent);
                    effects.Paint(g, t);
                    effects.Paint(p, t, true);
                    int visible = 0, green = 0;
                    for (int y = 0; y < 108; y++)
                    for (int x = 0; x < 108; x++)
                    {
                        var pixel = image.GetPixel(x,y);
                        Check(pixel == screen.GetPixel(x,y), "preview mismatch");
                        if (pixel.A == 0) continue;
                        Check(bounds.Contains(x,y), "cropped");
                        if (pixel.G > 180 && pixel.R < 70 && pixel.B < 110) green++;
                        visible++;
                    }
                    Check(visible > 0, "missing effect");
                    if (t == 140) Check(green > 0, $"click color {style}");
                }
                Check(!effects.HasVisuals(ClickAnimation.Lifetime), "end");
            }
            using var tile = new Bitmap(252, 90);
            using var canvas = Graphics.FromImage(tile);
            foreach (var dark in new[] { false, true, false })
            foreach (var style in Enum.GetValues<ClickStyle>())
            {
                if (style == ClickStyle.CustomGif) continue;
                EffectThumbnails.Click((int)style, canvas, new Rectangle(0, 0, 252, 90), -1,
                    options.ClickColor(style), dark);
                var background = tile.GetPixel(0, 0);
                if (!SystemInformation.HighContrast)
                    Check((background.GetBrightness() < .5f) == dark, "theme background");
                for (var y = 0; y < tile.Height; y++)
                {
                    Check(tile.GetPixel(63, y) == background && tile.GetPixel(189, y) == background,
                        "no duplicate thumbnails");
                }
                Check(tile.GetPixel(130, 54) != background, "centered cursor");
            }
            foreach (int duration in RecorderOptions.TrailLengths)
            {
                effects.Configure(saved with { MouseTrailStyle = TrailStyle.Ribbon, TrailMilliseconds = duration });
                effects.RecordPoint(new Point(15,50), 0);
                effects.RecordPoint(new Point(85,50), 16);
                g.Clear(Color.Transparent);
                effects.Paint(g, 16);
                Check(image.GetPixel(35,50).R > 220 && image.GetPixel(35,50).G == 0, "trail color");
                Check(effects.HasVisuals(duration-1) && !effects.HasVisuals(duration), "trail duration");
                effects.Clear(RecordingFeatures.Trail);
            }
            var fingerprints = new HashSet<int>();
            foreach (var style in Enum.GetValues<TrailStyle>())
            {
                effects.Configure(saved with { MouseTrailStyle = style, TrailMilliseconds = 320 });
                for (int j = 0; j < 12; j++)
                    effects.RecordPoint(new Point(8 + j * 8, 54 + (int)(14 * Math.Sin(j * .4))), j * 16);
                var rect = effects.Bounds(192);
                g.Clear(Color.Transparent);
                p.Clear(Color.Transparent);
                effects.Paint(g, 192);
                effects.Paint(p, 192, true);
                var hash = new HashCode();
                var visible = 0;
                for (int y = 0; y < 108; y++)
                for (int x = 0; x < 108; x++)
                {
                    var color = image.GetPixel(x, y);
                    Check(color == screen.GetPixel(x, y), "trail parity");
                    if (color.A == 0) continue;
                    Check(rect.Contains(x, y), "trail bounds");
                    if (color.R > 200 && color.G < 20) visible++;
                    hash.Add(color.ToArgb());
                }
                Check(visible > 0 && fingerprints.Add(hash.ToHashCode()), "distinct trails");
                Check(!effects.HasVisuals(500), "trail fade");
                effects.Clear(RecordingFeatures.Trail);
            }
            var gif = Convert.FromBase64String("R0lGODlhCAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQJBgABACwAAAAACAAEAAAIDQADABhIsKDBgwgJBgQAIfkECBEAAAAsAAAAAAgABACBAAD/AAAAAAAAAAAACAwAAQgcSLCgwYMEAwIAOw==");
            settings.Save(saved with { MouseClickStyle = ClickStyle.CustomGif, ImportedGif = gif,
                ClickGifName = "sample.gif", ClickSize = 64 });
            var restored = new RecorderSettings(directory, null!).Current;
            Check(effects.Configure(restored), "GIF reload");
            Check(effects.GifInfo == (new Size(64,32),2,230), "aspect and timing");
            effects.RecordClick(new Point(54,54), 0);
            foreach (var elapsed in new[] { 0, 59, 60, 229 })
            {
                g.Clear(Color.Transparent);
                effects.Paint(g,elapsed);
                var pixel = image.GetPixel(54,54);
                Check(elapsed < 60 ? pixel.R > 230 : pixel.B > 230, "frame");
                Check(image.GetPixel(54,35).A == 0, "GIF bounds");
            }
            Check(!effects.HasVisuals(230), "GIF end");
            Check(!effects.Configure(restored with { ImportedGif = [0, 1] }), "invalid file");
            using var preview = new MousePreview(true) { Size = new Size(560,160) };
            Check(preview.Configure(restored), "GIF preview");
            Check(preview.GifInfo == (new Size(64,32),2,230), "preview scale");
            using var demo = new Bitmap(560,160);
            preview.DrawToBitmap(demo, preview.ClientRectangle);
            Console.WriteLine("PASS: six trails, six click styles + custom GIF, bounds, parity, expiration, trail RGB and durations, settings, preview");
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.Combine(directory, "click-effect.gif"));
            Directory.Delete(directory);
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
