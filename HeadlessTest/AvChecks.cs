using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WinFormsApp1;

// These are host-side measurements, not pass counters supplied by the ROMs.
// Each scripted sequence starts from the same unmodified cartridge entry point.
internal static class AvChecks
{
    private const int SampleRate = 44100;

    private sealed class RunLog
    {
        public readonly GBACore Core;
        private readonly List<short> pcm = new();
        private readonly List<int> ends = new() { 0 };
        private readonly byte[] buffer = new byte[8192];
        public RunLog(GBACore core) => Core = core;

        public void Until(int frame, Func<int,int>? keys = null)
        {
            for (int f = ends.Count; f <= frame; f++)
            {
                HardwareChecks.Advance(Core, 1, keys?.Invoke(f) ?? 0);
                var provider = Core.APU.WaveProvider;
                int bytes = provider.BufferedBytes;
                if (bytes != 0)
                {
                    if (bytes > buffer.Length || provider.Read(buffer, 0, bytes) != bytes)
                        throw new InvalidDataException("Invalid audio buffer length");
                    foreach (short sample in MemoryMarshal.Cast<byte,short>(buffer.AsSpan(0,bytes))) pcm.Add(sample);
                }
                ends.Add(pcm.Count);
            }
        }

        public int[] Frame()
        {
            Core.RenderFrame();
            return (int[])Core.FramePixels.Clone();
        }

        // Require a substantial fraction of the measured power at the expected
        // frequency, not just a nonempty sound buffer or a matching status label.
        public bool Tone(int first, int last, double left, double right)
        {
            var l = Measure(first, last, 0, left);
            var r = Measure(first, last, 1, right);
            bool Match((double rms, double fraction) x, double hz) =>
                hz == 0 ? x.rms <= 2 : x.rms >= 80 && x.fraction > 0.48;
            return Match(l, left) && Match(r, right);
        }

        public (double rms, double fraction) Measure(int first, int last, int channel, double hz = 0)
        {
            int n = (ends[last] - ends[first]) / 2;
            if (n < 1024) throw new InvalidDataException($"No PCM at frames {first}-{last}");
            double power = 0, real = 0, imag = 0;
            double step = 2 * Math.PI * hz / SampleRate;
            for (int i = 0; i < n; i++)
            {
                double v = pcm[ends[first] + 2 * i + channel];
                power += v * v;
                if (hz == 0) continue;
                real += v * Math.Cos(step * i);
                imag += v * Math.Sin(step * i);
            }
            return (Math.Sqrt(power / n), power == 0 ? 0 : 2 * (real * real + imag * imag) / (n * power));
        }
    }

    // Author screenshots in cajunpanda/gba-audio-test v1.1.0, sampled at
    // native resolution and normalized to one 5-bit byte per R,G,B component.
    private static string Picture(int[] pixels)
    {
        var rgb = new byte[pixels.Length * 3];
        for (int i = 0; i < pixels.Length; i++)
        {
            rgb[i * 3] = (byte)((pixels[i] >> 19) & 31);
            rgb[i * 3 + 1] = (byte)((pixels[i] >> 11) & 31);
            rgb[i * 3 + 2] = (byte)((pixels[i] >> 3) & 31);
        }
        return Convert.ToHexString(SHA256.HashData(rgb)).ToLowerInvariant();
    }

    public static int Run(Func<string,GBACore> boot)
    {
        int total = 0, passed = 0;
        void Test(string label, bool ok)
        {
            total++;
            if (ok) passed++;
            Console.WriteLine($"{label,-45} {(ok ? "PASS" : "FAIL")}");
        }
        // The cartridge rounds the PSG divider down to an integer.
        double Square(int hz) => 131072.0 / (131072 / hz);
        RunLog Audio(int test, int end)
        {
            var log = new RunLog(boot("gba-audio-test"));
            int count = Math.Min(test - 1, 11 - test);
            log.Until(end, f => f >= 62 && f < 62 + count * 9 && (f - 62) % 9 < 3
                ? (test <= 6 ? 256 : 512) : 0);
            return log;
        }
        RunLog Pin(int index)
        {
            var log = new RunLog(boot("240pee_mb"));
            log.Until(158, f => f is >= 27 and < 30 or >= 138 and < 141 ? 1 :
                f >= 51 && f < 51 + index * 7 && (f - 51) % 7 < 3 ? 128 : 0);
            return log;
        }

        double khz = Square(1000);
        Test("PSG reference / both", Audio(1, 200).Tone(120, 200, khz, khz));
        var stereo = Audio(2, 190);
        Test("Stereo screen / author reference", Picture(stereo.Frame()) == "0f7b0d868a68a4f1a58d321e7df653a09ff1bf3af61161e835dd2d9de4b2e9ad");
        stereo.Until(452);
        Test("Stereo dual tone", stereo.Tone(159, 250, Square(330), Square(1320)));
        Test("Left only / right silent", stereo.Tone(303, 344, Square(440), 0));
        Test("Right only / left silent", stereo.Tone(382, 441, 0, Square(880)));
        var sweep = Audio(3, 306);
        Test("PSG sweep / two steps", sweep.Tone(188, 196, Square(150), Square(150)) &&
            sweep.Tone(284, 293, Square(950), Square(950)));
        Test("PSG discrete step", Audio(4, 292).Tone(263, 289, Square(500), Square(500)));
        var ramp = Audio(5, 551);
        var levels = new[] { 209, 249, 321, 403, 490, 540 }.Select(f => ramp.Measure(f,f+9,0).rms).ToArray();
        Test("Volume ramp / decreasing to silence", levels[^1] <= 2 && levels[0] > 100 &&
            levels.Zip(levels.Skip(1)).All(p => p.First > p.Second));
        var noise = Audio(6, 330);
        Test("Noise / both channels active", noise.Measure(277,330,0).rms > 100 && noise.Measure(277,330,1).rms > 100);
        double wave = 65536.0 / (65536 / 300);
        Test("Wave RAM triangle", Audio(7, 332).Tone(252,332,wave,wave));
        var bias = Audio(8, 370);
        Test("PWM screen / author reference", Picture(bias.Frame()) == "3d695fc03d4765b20939df12256429ff09fdc9c5fd58faec60f810a8c6e1b9ff");
        bias.Until(610);
        Test("Reference tone across four PWM settings", new[] { 270, 370, 470, 570 }.All(f => bias.Tone(f,f+35,khz,khz)));
        var dma = Audio(9, 568);
        Test("DirectSound screen / author reference", Picture(dma.Frame()) == "553c3c3da3ab0ec6ad1ba5a905d6b907c36f46b792a9dff9098a2229af1bcfff");
        Test("DirectSound FIFO A / 440 Hz", dma.Tone(287,344,440,440));
        Test("Silence / both", Audio(10, 353).Tone(298,353,0,0));

        var rates = new RunLog(boot("rates"));
        rates.Until(200, f => f is >= 43 and < 46 ? 8 : f is >= 122 and < 125 ? 4 : 0);
        Test("Velipso / 256 Hz", rates.Tone(70,108,256,256));
        Test("Velipso / 4096 Hz", rates.Tone(158,200,4096,4096));

        var circles = Pin(6);
        var normal = circles.Frame();
        circles.Until(181, f => f is >= 167 and < 170 ? 1 : 0);
        var overlay = circles.Frame();
        int mismatches = 0;
        for (int i = 0; i < normal.Length; i++)
        {
            bool grid = i % 8 == 0 || (i / 240) % 8 == 0;
            int gray = (normal[i] >> 3) & 31;
            if (grid) gray = (12 * 31 + 4 * gray) >> 4;
            if (((overlay[i] & 0xF8F8F8) >> 3) != gray * 0x010101) mismatches++;
        }
        Test("160p linearity / all grid pixels", normal.Distinct().Count() == 4 && mismatches == 0);
        var grays = Pin(8).Frame();
        Test("160p opposed 32-level ramps", Enumerable.Range(0,32).All(s =>
            ((grays[240 * 40 + 11 + 7 * s] & 0xF8F8F8) >> 3) == s * 0x010101 &&
            ((grays[240 * 118 + 11 + 7 * s] & 0xF8F8F8) >> 3) == (31 - s) * 0x010101));
        var sharp = Pin(11).Frame();
        Test("160p sharpness / nonblank 3-tone pattern", sharp.Distinct().Count() == 3 &&
            sharp.Count(c => (c & 0xFFFFFF) == 0xFFFFFF) > 1000 && sharp[80 * 240 + 120] != sharp[80 * 240 + 5]);
        Console.WriteLine($"AV checks: {passed}/{total} (host measurements, separate from hardware ROM scores)");
        return passed == total ? 0 : 1;
    }
}
