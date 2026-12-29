using KGySoft.Drawing.Imaging;

namespace SnipLite.ScreenRecorder;

// Analyze source colors, never palette indices. Keep the full-scene palette
// across small temporary overlays so clearing a cursor restores the background.
internal sealed class GifColors(PictureQuality quality)
{
    private const int SampleLimit = 65536;
    private readonly int[] _sample = new int[SampleLimit];
    private readonly HashSet<int> _distinct = new();
    private readonly int _budget = quality switch { PictureQuality.Standard => 159, PictureQuality.High => 223, _ => 255 };
    private readonly int _tolerance = quality switch { PictureQuality.Standard => 12, PictureQuality.High => 8, _ => 5 };
    private ColorTable? _scene;
    private ColorTable? _local;
    private ColorTable? _active;
    private bool _quantizedScene;
    private bool _extended;

    // Match Wu's 5 bits per channel. Resolve at most 32768 colors per
    // palette, even for a long recording of a moving gradient.
    private sealed class ColorTable
    {
        private readonly byte[] _lookup = new byte[1 << 15];
        private readonly HashSet<int> _collisions = new();
        internal Palette Palette { get; }

        internal ColorTable(Palette palette, ColorTable? basis = null)
        {
            Palette = palette;
            basis?._lookup.CopyTo(_lookup, 0);
            for (int i = 1; i < palette.Count; i++)
            {
                var c = palette.GetColor(i);
                var bin = Bin(c.R << 16 | c.G << 8 | c.B);
                if (_lookup[bin] != 0 && _lookup[bin] != i) _collisions.Add(bin);
                _lookup[bin] = (byte)i;
            }
        }

        private static int Bin(int rgb) =>
            ((rgb >> 9) & 0x7C00) | ((rgb >> 6) & 0x3E0) | ((rgb >> 3) & 31);

        internal bool HasBin(int rgb) => _lookup[Bin(rgb)] != 0;

        internal byte Estimate(int rgb) => HasBin(rgb) ? Index(rgb) : (byte)Palette.GetNearestColorIndex(Color(rgb));

        internal byte Index(int rgb)
        {
            int bin = Bin(rgb);
            if (_collisions.Count != 0 && _collisions.Contains(bin))
                return (byte)Palette.GetNearestColorIndex(Color(rgb));
            ref var index = ref _lookup[bin];
            if (index == 0) index = (byte)Palette.GetNearestColorIndex(Color(rgb));
            return index;
        }
    }

    internal Palette Select(ReadOnlySpan<int> rgb, ReadOnlySpan<int> previous, int width, Rectangle area, bool first)
    {
        // Sample only changed pixels. A bounded sample keeps Wu's input and
        // error checks independent of capture resolution.
        int step = 1;
        int count = 0, changed = 0;
        uint seed = 42;
        int Pick(int mask)
        {
            seed = unchecked(seed * 1664525 + 1013904223);
            return (int)(seed >> 16) & mask;
        }
        int next = 0;
        _distinct.Clear();
        int last = -1;
        for (int y = area.Top; y < area.Bottom; y++)
        {
            var at = y * width + area.Left;
            for (int x = 0; x < area.Width; x++, at++)
            {
                if (!first && ((rgb[at] ^ previous[at]) & 0xFFFFFF) == 0) continue;
                // Track small UI palettes exactly, including isolated pixels
                // that might otherwise fall between samples on a large canvas.
                if (_distinct.Count <= _budget && last != (rgb[at] & 0xFFFFFF))
                    _distinct.Add(last = rgb[at] & 0xFFFFFF);
                if (changed++ != next) continue;
                if (count == SampleLimit)
                {
                    // Thin only once enough *changes* have been seen. Two
                    // distant changed pixels can span the entire canvas.
                    count /= 2;
                    for (int i = 0; i < count; i++) _sample[i] = _sample[i * 2 + Pick(1)];
                    step *= 2;
                }
                _sample[count++] = rgb[at] & 0xFFFFFF;
                // Vary the offset per block so thin, regularly spaced text
                // strokes cannot systematically fall between samples.
                next = count * step + (step == 1 ? 0 : Pick(step - 1));
            }
        }
        bool sceneChange = first || changed >= rgb.Length / 4;
        if (!sceneChange && _quantizedScene && _scene != null && TryOverlay(_scene, count) is { } overlay)
            return (_active = overlay).Palette;
        if (_scene != null && Fits(_scene, count)) return (_active = _scene).Palette;
        if (_local != null && Fits(_local, count)) return (_active = _local).Palette;

        var palette = new ColorTable(_distinct.Count <= _budget
            ? new Palette(_distinct.Select(Color).Prepend(default(Color32)))
            : Quantize(count));
        _extended = false;
        if (sceneChange)
        {
            _quantizedScene = _distinct.Count > _budget;
            _scene = palette;
            _local = null;
        }
        else _local = palette;
        return (_active = palette).Palette;
    }

    // Keep the scene's existing mappings when a small overlay moves over a
    // gradient. Re-quantizing the revealed background would leave a faint trail.
    private ColorTable? TryOverlay(ColorTable scene, int count)
    {
        if (count > 8192) return null;
        var entries = scene.Palette.Count;
        HashSet<int>? missing = null;
        for (var i = 0; i < count; i++)
        {
            int color = _sample[i];
            if (scene.HasBin(color)) continue;
            (missing ??= new()).Add(color);
            if (entries + missing.Count > 256) return null;
        }
        if (missing == null) return scene;
        if (_extended && _local != null && missing.All(c => _local.Palette.GetColor(_local.Estimate(c)) == Color(c)))
            return _local;
        var extended = new Palette(scene.Palette.GetEntries().Concat(missing.Select(Color)));
        _extended = true;
        return _local = new ColorTable(extended, scene);
    }

    private Palette Quantize(int count)
    {
        using var sample = BitmapDataFactory.CreateBitmapData(_sample, new Size(count, 1),
            count * 4, KnownPixelFormat.Format32bppRgb);
        IQuantizer wu = OptimizedPaletteQuantizer.Wu(Math.Min(_budget, 247)).ConfigureBitLevel(5);
        using var session = wu.Initialize(sample);
        return new Palette(session.Palette!.GetEntries().Prepend(default(Color32)));
    }

    private bool Fits(ColorTable table, int count)
    {
        if (_distinct.Count <= _budget)
        {
            foreach (var color in _distinct)
                if (table.Palette.GetColor(table.Estimate(color)) != Color(color)) return false;
            return true;
        }
        long error = 0;
        int step = Math.Max(1, count / 2048);
        int checkedColors = 0;
        for (int i = 0; i < count; i += step)
        {
            var c = Color(_sample[i]);
            var mapped = table.Palette.GetColor(table.Estimate(_sample[i]));
            var dr = c.R - mapped.R;
            var dg = c.G - mapped.G;
            var db = c.B - mapped.B;
            var distance = dr * dr + dg * dg + db * db;
            // A rare new UI accent must not disappear into a low average error.
            if (count <= 2048 && distance > 3 * 36 * 36) return false;
            error += distance;
            checkedColors++;
        }
        return error <= 3L * _tolerance * _tolerance * checkedColors;
    }

    private static Color32 Color(int rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    internal byte Index(int rgb) => _active!.Index(rgb);
}
