using static RadioPlayer.Core.Recording.Mp3Tables;

namespace RadioPlayer.Core.Recording;

/// <summary>
/// Writes MP3 (MPEG-1 Layer III, constant bitrate, 32 to 320 kbps, mono or stereo, 32, 44.1 or 48 kHz). macOS can play MP3 but has no
/// MP3 encoder, so the player has its own.
///
/// How it works, for every 576 samples ("granule") of a channel: the filter bank and the MDCT turn the sound into 576 frequency lines
/// (three short blocks when a sudden sound begins, so that its noise is not heard before it); a simple model of hearing says how much
/// noise each band hides; every band gets the coarsest steps that keep its noise under that; and all bands together are made a little
/// coarser or finer until the granule fits its share of the bitrate. Bits a quiet moment does not need are kept for the next loud one
/// (the bit reservoir). Two channels are written as middle and side when that takes fewer bits.
/// </summary>
public sealed class Mp3Encoder
{
    private const int Lines = 576;
    /// <summary>Samples of silence a decoder puts before the sound (the filter bank and the MDCT look ahead).</summary>
    public const int Delay = 1105;

    private readonly int _channels, _rateIndex, _bitrateIndex, _kbps, _rate;
    private readonly int _sideBytes;
    private readonly int[] _long, _short;
    private readonly int _cutLong, _cutShort;
    private readonly double[] _athLong = new double[22], _athShort = new double[13];
    private readonly double[,] _spreadLong, _spreadShort;
    private readonly double[] _barkLong, _barkShort;

    // the sound as it comes in
    private readonly double[][] _pcm;                       // per channel: 480 samples from before, then the granule being filled
    private int _filled;
    private long _samples, _granules;

    // granules on their way: the filter bank is one granule ahead of the MDCT
    private double[][] _sub0, _sub1, _sub2;                 // per channel: 32 bands x 18 samples; sub2 is the newest
    private double[] _burst1 = new double[3], _burst2 = new double[3];
    private readonly bool[] _attack1 = new bool[3], _attack2 = new bool[3];
    private readonly double[] _loud = new double[6];
    private bool _wantShort;
    private int _lastType;
    private int _haveSub;

    private readonly Granule[,] _frame;                     // [granule, channel]
    private int _inFrame;
    private readonly double[][] _before;                    // per channel: the last granule's thresholds (against pre-echo)

    // the bit reservoir and the frames that still have room
    private int _reservoir;                                 // bits
    private double _usual;                                  // bits a granule usually asks for
    private int _padRest;
    private readonly List<byte> _out = new();
    private readonly List<(int At, int Count)> _room = new();
    private readonly BitWriter _bits = new();

    public Mp3Encoder(int sampleRate, int channels, int kbps)
    {
        _rateIndex = Array.IndexOf(Rates, sampleRate);
        _bitrateIndex = Array.IndexOf(Bitrates, kbps);
        if (_rateIndex < 0) throw new NotSupportedException($"MP3 can't be written at {sampleRate} Hz");
        if (_bitrateIndex < 1) throw new NotSupportedException($"MP3 can't be written at {kbps} kbps");
        if (channels is not (1 or 2)) throw new NotSupportedException($"MP3 can't be written with {channels} channels");
        _rate = sampleRate; _channels = channels; _kbps = kbps;
        _sideBytes = channels == 1 ? 17 : 32;
        _long = Long[_rateIndex];
        _short = Short[_rateIndex];

        // the highest tone that is kept: below about 160 kbps in stereo the bits are better spent on what everyone hears
        int each = kbps * 2 / channels;
        double cut = each switch { <= 64 => 11000, <= 80 => 12500, <= 96 => 14000, <= 112 => 15000, <= 128 => 16000, <= 160 => 17500, <= 192 => 19000, _ => 20000 };
        _cutLong = Math.Min(Lines, (int)Math.Ceiling(cut / (sampleRate / 2.0) * Lines));
        _cutShort = Math.Min(192, (_cutLong + 2) / 3);

        double Hz(double line, int of) => line * sampleRate / 2.0 / of;
        _barkLong = Barks(_long, Lines); _barkShort = Barks(_short, 192);
        _spreadLong = Spread(_barkLong); _spreadShort = Spread(_barkShort);
        for (int b = 0; b < 22; b++) _athLong[b] = Quiet(Hz(_long[b], Lines), Hz(_long[b + 1], Lines));
        for (int b = 0; b < 13; b++) _athShort[b] = Quiet(Hz(_short[b], 192), Hz(_short[b + 1], 192)) / 3;

        _pcm = New(480 + Lines);
        _sub0 = New(Lines); _sub1 = New(Lines); _sub2 = New(Lines);
        _before = New(22);
        foreach (var b in _before) Array.Fill(b, double.MaxValue);
        _frame = new Granule[2, channels];
        for (int g = 0; g < 2; g++) for (int c = 0; c < channels; c++) _frame[g, c] = new Granule();

        double[][] New(int n) => Enumerable.Range(0, channels).Select(_ => new double[n]).ToArray();
        double[] Barks(int[] bands, int of) => Enumerable.Range(0, bands.Length - 1).Select(b => Bark(Hz((bands[b] + bands[b + 1]) / 2.0, of))).ToArray();
    }

    /// <summary>16-bit samples (left, right, left, right… for stereo). Finished frames can be taken with <see cref="Take"/>.</summary>
    public void Write(ReadOnlySpan<byte> pcm16)
    {
        int frames = pcm16.Length / (2 * _channels);
        for (int i = 0, at = 0; i < frames; i++)
        {
            for (int c = 0; c < _channels; c++, at += 2)
                _pcm[c][480 + _filled] = (short)(pcm16[at] | pcm16[at + 1] << 8) / 32768.0;
            _samples++;
            if (++_filled == Lines) NextGranule();
        }
    }

    /// <summary>The end: what is still inside comes out, with a little silence after it (less than two frames).</summary>
    public void Finish()
    {
        long need = (_samples + Delay + Lines - 1) / Lines;
        need += need & 1;
        while (_granules < need || _inFrame != 0)
        {
            foreach (var p in _pcm) Array.Clear(p, 480 + _filled, Lines - _filled);
            NextGranule();
        }
        _room.Clear();                  // (the room that is left stays silent)
    }

    /// <summary>The bytes that are ready for the file.</summary>
    public byte[] Take()
    {
        int ready = _room.Count > 0 ? _room[0].At : _out.Count;            // (up to the first byte that is still free)
        if (ready <= 0) return Array.Empty<byte>();
        var part = _out.GetRange(0, ready).ToArray();
        _out.RemoveRange(0, ready);
        for (int i = 0; i < _room.Count; i++) _room[i] = (_room[i].At - ready, _room[i].Count);
        return part;
    }

    // ------------------------------------------------------------------ sound to frequency lines

    private static readonly double[] Analysis = Window();
    private static readonly double[,] Cos32 = MakeCos32();
    private static readonly double[][,] CosLong = MakeLong();
    private static readonly double[,] CosShort = MakeShort();
    private static readonly double[] Cs, Ca;

    static Mp3Encoder()
    {
        double[] c = { -0.6, -0.535, -0.33, -0.185, -0.095, -0.041, -0.0142, -0.0037 };
        Cs = c.Select(x => 1 / Math.Sqrt(1 + x * x)).ToArray();
        Ca = c.Select(x => x / Math.Sqrt(1 + x * x)).ToArray();
        for (int i = 0; i < Pow43.Length; i++) Pow43[i] = Math.Pow(i, 4 / 3.0);
        for (int g = 0; g < Step.Length; g++)
        {
            Step[g] = Math.Pow(2, (g - StepZero) / 4.0);
            Unstep34[g] = Math.Pow(2, -(g - StepZero) * 3 / 16.0);
        }
    }

    private static double[,] MakeCos32()
    {
        var m = new double[32, 32];
        for (int i = 0; i < 32; i++) for (int k = 0; k < 32; k++) m[i, k] = Math.Cos((2 * i + 1) * k * Math.PI / 64);
        return m;
    }

    /// <summary>The window times the cosine of the MDCT for block types 0 (long), 1 (before short ones) and 3 (after short ones).</summary>
    private static double[][,] MakeLong()
    {
        var all = new double[4][,];
        foreach (int type in new[] { 0, 1, 3 })
        {
            var m = all[type] = new double[18, 36];
            for (int t = 0; t < 36; t++)
            {
                double w = Math.Sin(Math.PI / 36 * (t + 0.5));
                if (type == 1 && t >= 18) w = t < 24 ? 1 : t < 30 ? Math.Sin(Math.PI / 12 * (t - 18 + 0.5)) : 0;
                if (type == 3 && t < 18) w = t < 6 ? 0 : t < 12 ? Math.Sin(Math.PI / 12 * (t - 6 + 0.5)) : 1;
                for (int k = 0; k < 18; k++) m[k, t] = w * Math.Cos(Math.PI / 72 * (2 * t + 1 + 18) * (2 * k + 1)) / 9;
            }
        }
        return all;
    }

    private static double[,] MakeShort()
    {
        var m = new double[6, 12];
        for (int k = 0; k < 6; k++)
            for (int t = 0; t < 12; t++)
                m[k, t] = Math.Sin(Math.PI / 12 * (t + 0.5)) * Math.Cos(Math.PI / 24 * (2 * t + 1 + 6) * (2 * k + 1)) / 3;
        return m;
    }

    /// <summary>576 new samples are here: through the filter bank, then the granule before them (whose block type is known now) is finished.</summary>
    private void NextGranule()
    {
        (_sub0, _sub1, _sub2) = (_sub1, _sub2, _sub0);
        (_burst1, _burst2) = (_burst2, _burst1);
        Array.Copy(_attack2, _attack1, 3);
        Array.Clear(_burst2);
        for (int c = 0; c < _channels; c++)
        {
            FilterBank(_pcm[c], _sub2[c]);
            Array.Copy(_pcm[c], Lines, _pcm[c], 0, 480);
        }
        _filled = 0;
        FindAttacks();
        if (++_haveSub < 2) return;

        // the block of this granule covers sub0 and sub1; short blocks are for an attack in its middle
        bool nextShort = _attack1[2] || _attack2[0] || _attack2[1];
        bool isShort = _wantShort || (nextShort && _lastType == 2);
        int type = isShort ? 2 : nextShort ? 1 : _lastType == 2 ? 3 : 0;
        _wantShort = nextShort;
        _lastType = type;
        for (int c = 0; c < _channels; c++) Transform(_sub0[c], _sub1[c], type, _frame[_inFrame, c]);
        _granules++;
        if (++_inFrame == 2) { _inFrame = 0; WriteFrame(); }
    }

    private void FilterBank(double[] pcm, double[] sub)
    {
        Span<double> y = stackalloc double[64], v = stackalloc double[32];
        for (int slot = 0; slot < 18; slot++)
        {
            int newest = 480 + 32 * slot + 31;
            for (int i = 0; i < 64; i++)
            {
                double sum = 0;
                for (int j = i; j < 512; j += 64) sum += Analysis[j] * pcm[newest - j];
                y[i] = sum;
            }
            v[0] = y[16];
            for (int k = 1; k <= 16; k++) v[k] = y[16 + k] + y[16 - k];
            for (int k = 17; k < 32; k++) v[k] = y[16 + k] - y[80 - k];
            for (int band = 0; band < 32; band++)
            {
                double sum = 0;
                for (int k = 0; k < 32; k++) sum += Cos32[band, k] * v[k];
                sub[band * 18 + slot] = (band & slot & 1) == 1 ? -sum : sum;
            }
        }
    }

    /// <summary>A sudden, much louder sound in the upper tones (a drum, a clap, a consonant) in one of the three parts of the newest granule.</summary>
    private void FindAttacks()
    {
        for (int part = 0; part < 3; part++)
        {
            double now = 0;
            for (int c = 0; c < _channels; c++)
                for (int band = 3; band < 26; band++)
                    for (int t = part * 6; t < part * 6 + 6; t++) { double s = _sub2[c][band * 18 + t]; now += s * s; }
            double before = Math.Max((_loud[0] + _loud[1] + _loud[2] + _loud[3] + _loud[4] + _loud[5]) / 6, _loud[5]);
            _attack2[part] = now > 1e-6 * _channels && now > 9 * before;
            Array.Copy(_loud, 1, _loud, 0, 5);
            _loud[5] = now;
        }
    }

    private void Transform(double[] a, double[] b, int type, Granule g)
    {
        g.Type = type;
        var x = g.X;
        if (type == 2)
        {
            var bands = _short;
            for (int band = 0; band < 32; band++)
                for (int w = 0; w < 3; w++)
                    for (int k = 0; k < 6; k++)
                    {
                        double sum = 0;
                        for (int t = 0; t < 12; t++)
                        {
                            int at = 6 + 6 * w + t;
                            sum += CosShort[k, t] * (at < 18 ? a[band * 18 + at] : b[band * 18 + at - 18]);
                        }
                        int f = band * 6 + k, s = 0;
                        while (f >= bands[s + 1]) s++;
                        x[3 * bands[s] + w * (bands[s + 1] - bands[s]) + f - bands[s]] = f < _cutShort ? sum : 0;
                    }
            return;
        }
        var m = CosLong[type];
        for (int band = 0; band < 32; band++)
            for (int k = 0; k < 18; k++)
            {
                double sum = 0;
                for (int t = 0; t < 18; t++) sum += m[k, t] * a[band * 18 + t] + m[k, t + 18] * b[band * 18 + t];
                x[band * 18 + k] = sum;
            }
        for (int edge = 18; edge < Lines; edge += 18)
            for (int i = 0; i < 8; i++)
            {
                double under = x[edge - 1 - i], over = x[edge + i];
                x[edge - 1 - i] = under * Cs[i] + over * Ca[i];
                x[edge + i] = over * Cs[i] - under * Ca[i];
            }
        Array.Clear(x, _cutLong, Lines - _cutLong);
    }

    // ------------------------------------------------------------------ how much noise is hidden

    private static double Bark(double hz) => 13 * Math.Atan(0.00076 * hz) + 3.5 * Math.Atan(hz / 7500 * (hz / 7500));

    /// <summary>How far a sound in one band hides noise in the others: steeply downwards, more gently upwards.</summary>
    private static double[,] Spread(double[] bark)
    {
        var s = new double[bark.Length, bark.Length];
        for (int to = 0; to < bark.Length; to++)
            for (int from = 0; from < bark.Length; from++)
            {
                double d = bark[to] - bark[from];
                s[to, from] = Math.Pow(10, -(d >= 0 ? 15 * d : -27 * d) / 10);
            }
        return s;
    }

    /// <summary>The quietest sound anyone hears between two tones, as the energy of its lines (a full-scale tone counts as 96 dB).</summary>
    private static double Quiet(double from, double to)
    {
        double least = double.MaxValue;
        for (int i = 0; i <= 8; i++)
        {
            double khz = Math.Max(0.03, (from + (to - from) * i / 8) / 1000);
            double db = 3.64 * Math.Pow(khz, -0.8) - 6.5 * Math.Exp(-0.6 * (khz - 3.3) * (khz - 3.3)) + 0.001 * Math.Pow(khz, 4);
            least = Math.Min(least, db);
        }
        return Math.Pow(10, (Math.Min(least, 80) - 96) / 10);
    }

    /// <summary>How far under a sound its noise has to be (dB): in the low bands, where the ear tells tones apart best, much farther than above 1 kHz.</summary>
    private static double Under(double bark) => 7 + 18 * Math.Clamp((9 - bark) / 8, 0, 1);

    /// <summary>The noise each band may have. Long blocks: 22 bands; short ones: 13 bands of 3 windows.</summary>
    private void Hide(Granule g, double[] before)
    {
        if (g.Type == 2)
        {
            Span<double> en = stackalloc double[13];
            for (int w = 0; w < 3; w++)
            {
                for (int s = 0; s < 13; s++)
                {
                    int width = _short[s + 1] - _short[s], at = 3 * _short[s] + w * width;
                    double sum = 0;
                    for (int i = 0; i < width; i++) sum += g.X[at + i] * g.X[at + i];
                    g.Energy[s * 3 + w] = sum;
                    en[s] = sum * Math.Pow(10, -(Under(_barkShort[s]) + 3) / 10);
                }
                for (int s = 0; s < 13; s++)
                {
                    double sum = 0;
                    for (int from = 0; from < 13; from++) sum += _spreadShort[s, from] * en[from];
                    g.Allowed[s * 3 + w] = Math.Max(sum, _athShort[s]);
                }
            }
            Array.Fill(before, double.MaxValue);
            return;
        }

        // the lines of the MDCT jump with the phase of a tone; with their neighbours they show how strong it is
        var p = g.Power;
        for (int i = 0; i < Lines; i++)
        {
            double d = (i + 1 < Lines ? g.X[i + 1] : 0) - (i > 0 ? g.X[i - 1] : 0);
            p[i] = g.X[i] * g.X[i] + d * d + 1e-20;
        }
        Span<double> masks = stackalloc double[22];
        for (int b = 0; b < 22; b++)
        {
            int from = _long[b], to = _long[b + 1];
            double energy = 0;
            for (int i = from; i < to; i++) energy += g.X[i] * g.X[i];
            g.Energy[b] = energy;

            // a tone hides less noise than noise does: the more the lines of the band differ, the more it is a tone
            int lo = from, hi = to;
            while (hi - lo < 12) { if (lo > 0) lo--; if (hi < Lines) hi++; }
            double log = 0, sum = 0;
            for (int i = lo; i < hi; i++) { log += Math.Log(p[i]); sum += p[i]; }
            double flat = 10 / Math.Log(10) * (log / (hi - lo) - Math.Log(sum / (hi - lo)));
            double tone = Math.Clamp((-flat - 3) / 12, 0, 1);
            double under = Under(_barkLong[b]) + 10 * tone;
            masks[b] = energy * Math.Pow(10, -under / 10);
        }
        for (int b = 0; b < 22; b++)
        {
            double sum = 0;
            for (int from = 0; from < 22; from++) sum += _spreadLong[b, from] * masks[from];
            // steady from one granule to the next: noise that jumps costs more bits than it hides
            if (before[b] < double.MaxValue) sum *= Math.Clamp(Math.Sqrt(before[b] / Math.Max(sum, 1e-30)), 0.5, 2);
            double allowed = before[b] < double.MaxValue / 8 ? Math.Min(sum, before[b] * 4) : sum;      // (a sound that swells must not be heard before it comes)
            before[b] = sum;
            g.Allowed[b] = Math.Max(allowed, _athLong[b]);
        }
    }

    // ------------------------------------------------------------------ a frame

    private readonly Granule[,] _middle = { { new(), new() }, { new(), new() } };

    private void WriteFrame()
    {
        // left and right, or middle and side?
        for (int g = 0; g < 2; g++)
            for (int c = 0; c < _channels; c++)
            {
                Hide(_frame[g, c], _before[c]);
                _frame[g, c].Prepare(_long, _short);
            }
        bool middle = false;
        if (_channels == 2)
        {
            double asLr = 0, asMs = 0;
            for (int g = 0; g < 2; g++)
            {
                Granule l = _frame[g, 0], r = _frame[g, 1], m = _middle[g, 0], s = _middle[g, 1];
                for (int i = 0; i < Lines; i++)
                {
                    m.X[i] = (l.X[i] + r.X[i]) * Half;
                    s.X[i] = (l.X[i] - r.X[i]) * Half;
                }
                foreach (var x in new[] { m, s })
                {
                    x.Type = l.Type;
                    for (int b = 0; b < l.Bands.Length; b++) x.Allowed[b] = Math.Min(l.Allowed[b], r.Allowed[b]);
                    x.Prepare(_long, _short);
                }
                asLr += l.Worth() + r.Worth();
                asMs += m.Worth() + s.Worth();
            }
            middle = asMs * 0.9 < asLr;
        }
        var frame = middle ? _middle : _frame;

        // its size: some frames get one byte more, so that the bitrate comes out exactly
        int whole = 144000 * _kbps / _rate;
        _padRest += 144000 * _kbps % _rate;
        int pad = 0;
        if (_padRest >= _rate) { _padRest -= _rate; pad = 1; }
        int size = whole + pad, room = size - 4 - _sideBytes;
        int most = Math.Clamp(11520 - size * 8, 0, 511 * 8) & ~7;                 // what decoders can keep back
        int begin = _reservoir / 8;

        int share = room * 8 / 2;
        for (int g = 0; g < 2; g++)
        {
            var a = frame[g, 0];
            var b = _channels == 2 ? frame[g, 1] : null;
            int used = Fit(a, b, Wish(a, b, share, most), Math.Min(share + _reservoir, 4095 * _channels));
            _reservoir += share - used;
        }

        // the data of the frame
        _bits.Clear();
        for (int g = 0; g < 2; g++) for (int c = 0; c < _channels; c++) Data(frame[g, c]);
        _bits.Align();
        _reservoir = begin * 8 + room * 8 - _bits.Count * 8;
        int stuff = 0;
        while (_reservoir > most) { stuff++; _reservoir -= 8; }

        // its head
        _out.Add(0xFF); _out.Add(0xFB);
        _out.Add((byte)(_bitrateIndex << 4 | _rateIndex << 2 | pad << 1));
        _out.Add((byte)(_channels == 1 ? 0xC0 : middle ? 0x60 : 0x40));
        var data = _bits.ToArray();
        _bits.Clear();
        Side(frame, begin);
        _out.AddRange(_bits.ToArray());
        int from = _out.Count;
        for (int i = 0; i < room; i++) _out.Add(0);
        if (room > 0) _room.Add((from, room));

        // the data goes into the room the frames before left, then into this one
        int done = 0, all = data.Length + stuff;
        while (done < all)
        {
            var (pos, count) = _room[0];
            int n = Math.Min(count, all - done);
            for (int i = 0; i < n; i++, done++) if (done < data.Length) _out[pos + i] = data[done];
            if (n == count) _room.RemoveAt(0);
            else _room[0] = (pos + n, count - n);
        }
    }

    private static readonly double Half = Math.Sqrt(0.5);

    /// <summary>How many bits this granule should get: what it asks for, seen against what is usual and what the reservoir has.</summary>
    private int Wish(Granule a, Granule? b, int share, int most)
    {
        double asks = Math.Max(1, a.Count(0) + (b?.Count(0) ?? 0));
        _usual = _usual == 0 ? asks : _usual * 0.98 + asks * 0.02;
        double want;
        if (_usual > share)
        {
            // more is always wanted than there is: the loud moments get more, the quiet ones less
            want = Math.Min(asks, share * Math.Pow(Math.Clamp(asks / _usual, 0.2, 4), 0.7));
            want += (_reservoir - 0.7 * most) * 0.1;
        }
        else want = asks > share ? asks : Math.Max(asks, share - 0.5 * (most - _reservoir));
        double least = share + _reservoir - most;                                 // (what would not fit into the reservoir is used now)
        return (int)Math.Max(Math.Min(want, share + 0.9 * _reservoir), Math.Max(0, least));
    }

    /// <summary>Makes both channels coarser or finer by the same amount until they fit into the bits. Returns the bits used.</summary>
    private static int Fit(Granule a, Granule? b, int want, int limit)
    {
        want = Math.Min(want, limit);
        int fine = Math.Max(a.Finest, b?.Finest ?? a.Finest), coarse = 160;
        while (fine < coarse)
        {
            int mid = (fine + coarse) >> 1;
            int bits = a.Count(mid), other = b?.Count(mid) ?? 0;
            if (bits + other <= want && bits <= 4095 && other <= 4095) coarse = mid; else fine = mid + 1;
        }
        return a.Count(coarse) + (b?.Count(coarse) ?? 0);
    }

    private void Side(Granule[,] frame, int begin)
    {
        _bits.Add((uint)begin, 9);
        _bits.Add(0, _channels == 1 ? 5 : 3);
        for (int c = 0; c < _channels; c++) _bits.Add(0, 4);
        for (int g = 0; g < 2; g++)
            for (int c = 0; c < _channels; c++)
            {
                var x = frame[g, c];
                _bits.Add((uint)(x.ScaleBits + x.CodeBits), 12);
                _bits.Add((uint)x.BigValues, 9);
                _bits.Add((uint)(x.Gain + 210), 8);
                _bits.Add((uint)x.Compress, 4);
                if (x.Type == 0)
                {
                    _bits.Add(0, 1);
                    for (int r = 0; r < 3; r++) _bits.Add((uint)x.Table[r], 5);
                    _bits.Add((uint)x.Region0, 4);
                    _bits.Add((uint)x.Region1, 3);
                }
                else
                {
                    _bits.Add(1, 1);
                    _bits.Add((uint)x.Type, 2);
                    _bits.Add(0, 1);
                    for (int r = 0; r < 2; r++) _bits.Add((uint)x.Table[r], 5);
                    for (int w = 0; w < 3; w++) _bits.Add((uint)x.WindowGain[w], 3);
                }
                _bits.Add(x.Preflag ? 1u : 0, 1);
                _bits.Add((uint)x.Scale, 1);
                _bits.Add((uint)x.SmallTable, 1);
            }
    }

    private void Data(Granule x)
    {
        int len1 = Slen1[x.Compress], len2 = Slen2[x.Compress];
        int half = x.Type == 2 ? 18 : 11, last = x.Type == 2 ? 36 : 21;
        for (int b = 0; b < last; b++) _bits.Add((uint)x.Factor[b], b < half ? len1 : len2);

        var q = x.Q; var v = x.X;
        for (int i = 0; i < x.BigValues * 2; i += 2)
        {
            int table = x.Table[i < x.Edge1 ? 0 : i < x.Edge2 ? 1 : 2];
            if (table == 0) continue;
            var codes = Huffman[table >= 24 ? 24 : table >= 16 ? 16 : table]!;
            int lin = LinBits[table], p = q[i], r = q[i + 1], at = Math.Min(p, 15) << 4 | Math.Min(r, 15);
            _bits.Add(codes.Code[at], codes.Length[at]);
            if (table >= 16 && p >= 15) _bits.Add((uint)(p - 15), lin);
            if (p > 0) _bits.Add(v[i] < 0 ? 1u : 0, 1);
            if (table >= 16 && r >= 15) _bits.Add((uint)(r - 15), lin);
            if (r > 0) _bits.Add(v[i + 1] < 0 ? 1u : 0, 1);
        }
        var small = Huffman[32 + x.SmallTable]!;
        for (int i = x.BigValues * 2; i < x.SmallEnd; i += 4)
        {
            int at = q[i] << 3 | q[i + 1] << 2 | q[i + 2] << 1 | q[i + 3];
            _bits.Add(small.Code[at], small.Length[at]);
            for (int k = 0; k < 4; k++) if (q[i + k] > 0) _bits.Add(v[i + k] < 0 ? 1u : 0, 1);
        }
    }

    // ------------------------------------------------------------------ one granule of one channel

    private const int StepZero = 400;
    /// <summary>2^(g/4): the size of the steps; and 2^(-3g/16), as the lines are divided in the power of 3/4.</summary>
    private static readonly double[] Step = new double[620], Unstep34 = new double[620];
    private static readonly double[] Pow43 = new double[8207];
    /// <summary>A line smaller than this part of a step is left out: a lonely 1 costs more than it gives.</summary>
    private const double Least = 0.66;
    private static int Whole(double steps) => steps < Least ? 0 : Math.Max(1, (int)(steps + 0.4054));
    private static readonly int[] PairTables = { 1, 2, 3, 5, 6, 7, 8, 9, 10, 11, 12, 13, 15, 16, 24 };

    private sealed class Granule
    {
        public int Type;
        public readonly double[] X = new double[Lines], Power = new double[Lines];
        public readonly double[] Energy = new double[39], Allowed = new double[39];
        public readonly int[] Q = new int[Lines];

        /// <summary>Its bands in the order of the file: where each begins, how many lines it has, its window and the most its factor can be.</summary>
        public (int At, int Width, int Window, int Most)[] Bands = Array.Empty<(int, int, int, int)>();
        /// <summary>The coarsest step that keeps the noise of a band hidden, and the step from which on nothing of it is left.</summary>
        private readonly int[] _target = new int[39], _gone = new int[39];
        public int Finest;

        // what Count found last
        public int Gain, Scale, Compress, BigValues, SmallEnd, SmallTable, Region0, Region1, Edge1, Edge2, ScaleBits, CodeBits;
        public bool Preflag;
        public readonly int[] Table = new int[3], WindowGain = new int[3], Factor = new int[39];
        private int _countedAt = int.MinValue, _counted;

        private readonly double[] _x34 = new double[Lines];
        private int[] _long = Array.Empty<int>();
        private static readonly Dictionary<int[], (int, int, int, int)[]> KnownBands = new();

        /// <summary>The step each band needs, from the lines and the noise it may have.</summary>
        public void Prepare(int[] longs, int[] shorts)
        {
            _long = longs;
            _countedAt = int.MinValue;
            Bands = BandsOf(Type == 2 ? shorts : longs, Type == 2);
            Finest = -200;
            for (int i = 0; i < Lines; i++) { double a = Math.Abs(X[i]); _x34[i] = Math.Sqrt(a * Math.Sqrt(a)); }
            for (int b = 0; b < Bands.Length; b++)
            {
                var (at, width, _, _) = Bands[b];
                double energy = 0, roots = 0, top = 0;
                for (int i = at; i < at + width; i++)
                {
                    double a = Math.Abs(X[i]);
                    energy += a * a; roots += Math.Sqrt(a); top = Math.Max(top, _x34[i]);
                }
                Energy[b] = energy;
                if (top < 1e-9) { _gone[b] = -300; _target[b] = 300; continue; }                    // (silence)
                _gone[b] = (int)Math.Ceiling(16 / 3.0 * Math.Log2(top / Least));
                int least = (int)Math.Ceiling(16 / 3.0 * Math.Log2(top / 8200));                      // (no number may be over 8206)
                double about = 8 / 3.0 * Math.Log2(Allowed[b] * 6.75 / roots);
                int t = (int)Math.Clamp(Math.Floor(about), -300, 200);
                if (energy <= Allowed[b]) t = Math.Max(t, _gone[b]);
                else
                {
                    t = Math.Clamp(t, least, Math.Max(least, _gone[b] - 1));
                    if (Noise(at, width, t) <= Allowed[b]) { while (t + 1 < _gone[b] && Noise(at, width, t + 1) <= Allowed[b]) t++; }
                    else while (t > least && Noise(at, width, t) > Allowed[b]) t--;
                }
                _target[b] = t;
                Finest = Math.Max(Finest, least - t + 2);
            }
        }

        private static (int, int, int, int)[] BandsOf(int[] edges, bool three)
        {
            lock (KnownBands)
            {
                if (KnownBands.TryGetValue(edges, out var known)) return known;
                var list = new List<(int, int, int, int)>();
                for (int s = 0; s + 1 < edges.Length; s++)
                {
                    int width = edges[s + 1] - edges[s];
                    if (!three) list.Add((edges[s], width, 0, s < 11 ? 15 : s < 21 ? 7 : 0));
                    else for (int w = 0; w < 3; w++) list.Add((3 * edges[s] + w * width, width, w, s < 6 ? 15 : s < 12 ? 7 : 0));
                }
                return KnownBands[edges] = list.ToArray();
            }
        }

        private double Noise(int at, int width, int step)
        {
            double un = Unstep34[step + StepZero], size = Step[step + StepZero], sum = 0;
            for (int i = at; i < at + width; i++)
            {
                double d = Math.Abs(X[i]) - Pow43[Math.Min(8206, Whole(_x34[i] * un))] * size;
                sum += d * d;
            }
            return sum;
        }

        /// <summary>About how many bits it is worth (to choose between left/right and middle/side).</summary>
        public double Worth()
        {
            double sum = 0;
            for (int b = 0; b < Bands.Length; b++)
                if (Energy[b] > Allowed[b]) sum += Bands[b].Width * Math.Log2(1 + Math.Sqrt(Energy[b] / Allowed[b]));
            return sum;
        }

        /// <summary>
        /// Its bits when every band is coarser (or finer) than it needs by <paramref name="by"/> steps of 1.5 dB. The choice (gain,
        /// factors, tables) stays in the fields and in <see cref="Q"/>.
        /// </summary>
        public int Count(int by)
        {
            if (by == _countedAt) return _counted;
            _countedAt = by;
            int least = int.MaxValue;
            for (int scale = 0; scale < 2; scale++)
            {
                if (!Factors(by, scale, scale == 0)) continue;
                int bits = Quantise(by);
                least = bits;
                break;
            }
            return _counted = least;
        }

        /// <summary>The gain and the factors that give every band its step. False when steps of this size can't reach all of them.</summary>
        private bool Factors(int by, int scale, bool strict)
        {
            Scale = scale;
            Preflag = false;
            Array.Clear(WindowGain);
            Array.Clear(Factor);
            int unit = scale == 0 ? 2 : 4;
            Span<int> top = stackalloc int[3];
            top.Fill(int.MinValue);
            for (int b = 0; b < Bands.Length; b++)
                if (Alive(b, by)) top[Bands[b].Window] = Math.Max(top[Bands[b].Window], _target[b] + by);
            // the bands at the very top have no factor of their own
            for (int b = 0; b < Bands.Length; b++)
                if (Bands[b].Most == 0 && Alive(b, by)) top[Bands[b].Window] = Math.Min(top[Bands[b].Window], _target[b] + by + 6);

            // one band that could be very coarse would make all others need large factors: it stays near the middle of them
            double sum = 0, lines = 0;
            for (int b = 0; b < Bands.Length; b++)
                if (Bands[b].Most > 0 && Alive(b, by)) { sum += (_target[b] + by) * (double)Bands[b].Width; lines += Bands[b].Width; }
            if (lines > 0)
                for (int w = 0; w < 3; w++) if (top[w] != int.MinValue) top[w] = Math.Min(top[w], (int)(sum / lines) - 3);

            int gain = Math.Max(top[0], Math.Max(top[1], top[2]));
            if (gain == int.MinValue) { Gain = 0; Compress = 0; ScaleBits = 0; return true; }        // (nothing is left)
            gain = Math.Clamp(gain, -210, 45);
            if (Type == 2)
                for (int w = 0; w < 3; w++) WindowGain[w] = top[w] == int.MinValue ? 0 : Math.Clamp((gain - top[w]) / 8, 0, 7);

            // the factors: how much finer than the gain
            int worst = 0, most1 = 0, most2 = 0;
            bool pre = Type != 2;
            for (int b = 0; b < Bands.Length; b++)
            {
                var (_, _, window, most) = Bands[b];
                if (most == 0 || !Alive(b, by)) continue;
                int need = gain - 8 * WindowGain[window] - _target[b] - by;
                int f = need <= 0 ? 0 : (need + unit / 2) / unit;
                Factor[b] = f;
                if (Type != 2 && f < Pretab[b]) pre = false;
            }
            if (pre)
            {
                bool any = false;
                for (int b = 11; b < 21; b++) any |= Factor[b] > 0;
                if (any)
                {
                    Preflag = true;
                    for (int b = 11; b < 21; b++) Factor[b] = Math.Max(0, Factor[b] - Pretab[b]);
                }
            }
            for (int b = 0; b < Bands.Length; b++) worst = Math.Max(worst, Factor[b] - Bands[b].Most);
            if (worst > 0)
            {
                if (strict) return false;
                // too far apart even so: all come down together, and the loudest gets finer than it needs
                gain = Math.Max(-210, gain - worst * unit);
                for (int b = 0; b < Bands.Length; b++) Factor[b] = Math.Clamp(Factor[b] - worst, 0, Bands[b].Most);
            }
            Gain = gain;
            int half = Type == 2 ? 18 : 11, last = Type == 2 ? 36 : 21;
            for (int b = 0; b < half; b++) most1 = Math.Max(most1, Factor[b]);
            for (int b = half; b < last; b++) most2 = Math.Max(most2, Factor[b]);
            ScaleBits = int.MaxValue;
            for (int k = 0; k < 16; k++)
            {
                if (most1 >> Slen1[k] != 0 || most2 >> Slen2[k] != 0) continue;
                int bits = half * Slen1[k] + (last - half) * Slen2[k];
                if (bits < ScaleBits) { ScaleBits = bits; Compress = k; }
            }
            return true;
        }

        private bool Alive(int b, int by) => _target[b] + by < _gone[b];

        private int StepOf(int b) => Gain - 8 * WindowGain[Bands[b].Window] - (Scale == 0 ? 2 : 4) * (Factor[b] + (Preflag ? Pretab[b] : 0));

        private int Quantise(int by)
        {
            var q = Q;
            for (int b = 0; b < Bands.Length; b++)
            {
                var (at, width, _, _) = Bands[b];
                if (!Alive(b, by)) { Array.Clear(q, at, width); continue; }
                double un = Unstep34[Math.Clamp(StepOf(b), -StepZero, 200) + StepZero];
                for (int i = at; i < at + width; i++)
                {
                    q[i] = Whole(_x34[i] * un);
                    if (q[i] > 8206) return 1 << 20;                                    // (finer than the format can say)
                }
            }

            // from the top: nothing, then ones in groups of four, then pairs
            int end = Lines;
            while (end > 0 && q[end - 1] == 0 && q[end - 2] == 0) end -= 2;
            int small = end;
            while (small >= 4 && (q[small - 1] | q[small - 2] | q[small - 3] | q[small - 4]) <= 1) small -= 4;
            SmallEnd = end;
            BigValues = small / 2;
            int a = 0, bb = 0;
            Codes ta = Huffman[32]!, tb = Huffman[33]!;
            for (int i = small; i < end; i += 4)
            {
                int at = q[i] << 3 | q[i + 1] << 2 | q[i + 2] << 1 | q[i + 3], signs = q[i] + q[i + 1] + q[i + 2] + q[i + 3];
                a += ta.Length[at] + signs;
                bb += tb.Length[at] + signs;
            }
            SmallTable = bb < a ? 1 : 0;
            CodeBits = Math.Min(a, bb) + Pairs(small);
            return ScaleBits + CodeBits;
        }

        private readonly int[,] _sums = new int[24, 17];
        private readonly int[] _tops = new int[24];

        /// <summary>The bits of the pairs: they are cut into three regions, each with the table that suits it best.</summary>
        private int Pairs(int count)
        {
            Table[0] = Table[1] = Table[2] = 0;
            Region0 = Region1 = 0;
            Edge1 = Edge2 = count;
            if (count == 0) return 0;

            // the bits of every table in every band, added up from the bottom (16: how many numbers are 15 or more)
            int parts;
            if (Type == 0)
            {
                parts = 0;
                while (_long[parts] < count) parts++;
                for (int s = 0; s < parts; s++) Add(s, _long[s], Math.Min(count, _long[s + 1]));
                int best = int.MaxValue;
                Span<int> tail = stackalloc int[24];
                Span<int> tailTable = stackalloc int[24];
                tail[parts] = 0; tailTable[parts] = 0;
                for (int s = parts - 1; s >= 1; s--) tail[s] = Region(s, parts, out tailTable[s]);
                for (int first = 1; first <= Math.Min(16, parts); first++)
                {
                    int one = Region(0, first, out int t0);
                    if (one >= best) break;
                    for (int second = 1; second <= 8; second++)
                    {
                        int next = Math.Min(parts, first + second);
                        int t1 = 0, two = next > first ? Region(first, next, out t1) : 0;
                        int all = one + two + tail[next];
                        if (all < best && first + second <= 22)
                        {
                            best = all;
                            Region0 = first - 1; Region1 = second - 1;
                            Table[0] = t0; Table[1] = t1; Table[2] = next < parts ? tailTable[next] : 0;
                            Edge1 = Math.Min(count, _long[first]);
                            Edge2 = Math.Min(count, _long[first + second]);
                        }
                        if (next == parts) break;
                    }
                }
                return best;
            }
            Add(0, 0, Math.Min(count, 36));
            parts = 1;
            if (count > 36) { Add(1, 36, count); parts = 2; }
            Edge1 = Math.Min(count, 36);
            Edge2 = count;
            int sum = Region(0, 1, out Table[0]);
            if (parts == 2) sum += Region(1, 2, out Table[1]);
            return sum;
        }

        private void Add(int part, int from, int to)
        {
            for (int t = 0; t < 17; t++) _sums[part + 1, t] = _sums[part, t] = part == 0 ? 0 : _sums[part, t];
            int top = 0, signs = 0;
            for (int i = from; i < to; i += 2)
            {
                int x = Q[i], y = Q[i + 1];
                top = Math.Max(top, Math.Max(x, y));
                if (x > 0) signs++;
                if (y > 0) signs++;
            }
            _tops[part] = top;
            for (int t = 0; t < PairTables.Length; t++)
            {
                var codes = Huffman[PairTables[t]]!;
                if (PairTables[t] < 16 && codes.Size <= top) { _sums[part + 1, t] += 1 << 20; continue; }
                var lengths = codes.Length;
                int bits = signs;
                for (int i = from; i < to; i += 2) bits += lengths[Math.Min(Q[i], 15) << 4 | Math.Min(Q[i + 1], 15)];
                _sums[part + 1, t] += bits;
            }
            if (top >= 15)
            {
                int large = 0;
                for (int i = from; i < to; i++) if (Q[i] >= 15) large++;
                _sums[part + 1, 16] += large;
            }
        }

        private int Region(int from, int to, out int table)
        {
            int top = 0;
            for (int s = from; s < to; s++) top = Math.Max(top, _tops[s]);
            table = 0;
            if (top == 0) return 0;
            int best = int.MaxValue;
            for (int t = 0; t < 13; t++)
            {
                int bits = _sums[to, t] - _sums[from, t];
                if (bits < best) { best = bits; table = PairTables[t]; }
            }
            if (top < 15 && best < 1 << 20) return best;
            int large = _sums[to, 16] - _sums[from, 16];
            for (int family = 0; family < 2; family++)
            {
                int id = 16 + 8 * family, last = id + 7;
                while (id < last && (1 << LinBits[id]) + 14 < top) id++;
                int bits = _sums[to, 13 + family] - _sums[from, 13 + family] + large * LinBits[id];
                if (bits < best) { best = bits; table = id; }
            }
            return best;
        }
    }

    // ------------------------------------------------------------------ bits

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = new();
        private ulong _hold;
        private int _held;

        public int Count => _bytes.Count;

        public void Add(uint value, int bits)
        {
            if (bits == 0) return;
            _hold = _hold << bits | value & (uint)((1UL << bits) - 1);
            _held += bits;
            while (_held >= 8) { _held -= 8; _bytes.Add((byte)(_hold >> _held)); }
        }

        public void Align() { if (_held > 0) Add(0, 8 - _held); }
        public void Clear() { _bytes.Clear(); _held = 0; _hold = 0; }
        public byte[] ToArray() => _bytes.ToArray();
    }
}
