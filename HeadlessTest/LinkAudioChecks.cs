using System.Buffers.Binary;
using NAudio.Wave;
using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;
using Source = WinFormsApp1.LocalLinkAudio.Source;

internal static class LinkAudioChecks
{
    internal const string Usage = "HeadlessTest --link-audio [16 KiB BIOS] | --write-link-duet <new ROM> | --write-link-duet-wav <new WAV>";
    private const int Rate = 44100, Frame = 280896, Cpu = 16777216;
    private const uint Io = 0x04000000;

    private static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    private static GBACore Tone(ushort route, ushort period, ushort bias = 0x0200)
    {
        var c = new GBACore();
        c.APU = new GBACore.GBA_APU(c, playAudio: false);
        c.ResetCore();
        c.IsRunning = true;
        c.IsHalted = true;
        c.Write16(Io + 0x84, 0x80);
        c.Write16(Io + 0x88, bias);
        c.Write16(Io + 0x82, 2);
        c.Write16(Io + 0x80, route);
        c.Write16(Io + 0x68, 0x8080);
        c.Write16(Io + 0x6C, (ushort)(0x8000 | period));
        return c;
    }

    private static byte[] Read(IWaveProvider source, int length)
    {
        var bytes = new byte[length];
        Require(source.Read(bytes, 0, length) == length, "Unexpected PCM count");
        return bytes;
    }

    private static short Sample(byte[] bytes, int index) => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(index * 2));
    private static bool Quiet(byte[] data) => data.All(x => x == 0);
    private static int ExpectedFrames(int clocks) => (int)((long)Math.Max(0, clocks - 512) * Rate / Cpu);

    private static void Routing()
    {
        // The reference is the ordinary, independently buffered stereo output of EACH
        // APU, before the new host mixer. Different PWM clocks, channel gains and pitches.
        foreach (var mode in new[] { Source.Both, Source.Parent, Source.Child, Source.Muted })
        {
            var a = Tone(0x2271, 0x600);
            var b = Tone(0x2227, 0x72C, 0xC200);
            using var wire = Cable.Connect(a, b);
            using var audio = wire.OpenAudioMonitor();
            var output = audio.BeginOutput(mode, 0.75f);
            Require(output.WaveFormat.SampleRate == Rate && output.WaveFormat.Channels == 2 &&
                    output.WaveFormat.BitsPerSample == 16, "Wrong output format");
            for (int i = 0; i < 8; i++) wire.Advance(Frame);
            int frames = ExpectedFrames(8 * Frame);
            Require(audio.QueuedBytes == (mode == Source.Muted ? 0 : frames * 4), "Wrong number of common-clock stereo frames");
            byte[] actual = Read(output, frames * 4);
            byte[] left = Read(a.APU.WaveProvider, a.APU.WaveProvider.BufferedBytes);
            byte[] right = Read(b.APU.WaveProvider, b.APU.WaveProvider.BufferedBytes);
            int samples = Math.Min(actual.Length, Math.Min(left.Length, right.Length)) / 2;
            Require(samples >= 11000 && !Quiet(left) && !Quiet(right) && !left.SequenceEqual(right), "Missing or identical reference signals");
            for (int i = 0; i < samples; i++)
            {
                int p = Sample(left, i), q = Sample(right, i);
                int level = mode switch { Source.Parent => p, Source.Child => q, Source.Both => (p + q) / 2, _ => 0 };
                int expected = (int)MathF.Round(level * 0.75f);
                Require(Sample(actual, i) == expected, $"{mode} sample {i}: expected {expected}, got {Sample(actual, i)}");
            }
            Console.WriteLine($"  {mode}: {samples / 2} reference stereo frames identical");
        }
        Console.WriteLine("Link audio routing: 4/4 modes, individual stereo PCM and volume matched");
    }

    private static void Presentation(string scratch)
    {
        var a = Tone(0x2077, 0x600);
        var b = Tone(0x0277, 0x700);
        using var wire = Cable.Connect(a, b);
        using var audio = wire.OpenAudioMonitor();
        var both = audio.BeginOutput(Source.Both);
        Require(Quiet(Read(both, 100)), "Unprimed reader did not return silence");
        wire.Advance(Frame);
        var parent = audio.BeginOutput(Source.Parent);
        wire.Advance(Frame);
        int buffered = audio.QueuedBytes;
        Require(Quiet(Read(both, 123)) && audio.QueuedBytes == buffered, "Old callback consumed the new route");
        byte[] chunk = Read(parent, buffered);
        Require(!Quiet(chunk) && Enumerable.Range(0, chunk.Length / 4).All(i => Sample(chunk, 2 * i + 1) == 0), "Solo parent leaked child");
        wire.Advance(Frame);
        audio.StopOutput(); // The UI also resets/disposes waveOut on pause or a modal dialog.
        Require(audio.QueuedBytes == 0 && Quiet(Read(parent, 512)), "Pause replayed old audio");
        var child = audio.BeginOutput(Source.Child);
        Require(Quiet(Read(child, 1)), "Expected an underrun");
        wire.Advance(Frame);
        buffered = audio.QueuedBytes;
        Require(Quiet(Read(child, 3)) && audio.QueuedBytes == buffered, "Partial silence frame rotated stereo alignment");
        chunk = Read(child, buffered);
        Require(!Quiet(chunk) && Enumerable.Range(0, chunk.Length / 4).All(i => Sample(chunk, 2 * i) == 0), "Solo child leaked parent");
        for (int i = 0; i < 28; i++) wire.Advance(Frame);
        Require(audio.QueuedBytes == LocalLinkAudio.BufferFrames * 4 && audio.DroppedFrames > 0, "Unbounded or stalled output");
        string slot = Path.Combine(scratch, "audio.gbalink");
        wire.SavePairState(slot);
        var baseline = audio.BeginOutput(Source.Both);
        for (int i = 0; i < 6; i++) wire.Advance(Frame);
        byte[] expected = Read(baseline, audio.QueuedBytes);
        wire.Advance(Frame);
        Require(!Quiet(expected) && audio.QueuedBytes > 0, "Replay control had no sound");
        wire.LoadPairState(slot);
        Require(Quiet(Read(baseline, 1024)) && audio.QueuedBytes == 0, "Restore retained samples from the discarded future");
        var replay = audio.BeginOutput(Source.Both);
        int[] steps = [1, 511, 3927, 976, 89723, 131071];
        int total = 6 * Frame;
        for (int i = 0; total > 0; i++)
        {
            int step = Math.Min(total, steps[i % steps.Length]);
            wire.Advance(step);
            total -= step;
        }
        Require(Read(replay, audio.QueuedBytes).SequenceEqual(expected), "Restore or Advance chunk size changed PCM");
        audio.Dispose();
        Require(Quiet(Read(replay, 29)), "Disposed callback leaked audio");
        using var reopened = wire.OpenAudioMonitor();
        var fresh = reopened.BeginOutput(Source.Both);
        wire.Advance(Frame);
        Require(!Quiet(Read(fresh, reopened.QueuedBytes)), "Reconnect failed");
        Console.WriteLine("Link audio queues: underrun, bounded overrun, route change, pause and reconnect PASS");
        Console.WriteLine("Link audio rewind: discarded future silent; irregular-step PCM byte-identical");
    }

    private static void SleepingPeer()
    {
        var a = Tone(0x2077, 0x600);
        var b = Tone(0x0277, 0x700);
        using var wire = Cable.Connect(a, b);
        using var audio = wire.OpenAudioMonitor();
        var output = audio.BeginOutput(Source.Both);
        for (int i = 0; i < 3; i++) wire.Advance(Frame);
        Read(output, audio.QueuedBytes);
        // An actual instruction to resume: without a cartridge or a wake handler,
        // running zero-filled BIOS memory is not a meaningful audio fixture.
        const uint waitLoop = 0x03000100;
        b.CPSR = 0x1F;
        b.set_R(15, waitLoop);
        b.Write32(waitLoop, 0xEAFFFFFE); // ARM B .
        b.Write16(Io + 0x200, 0x1000);
        b.Write16(Io + 0x132, 0x4001);
        b.Write8(Io + 0x301, 0x80);
        long frozen = b.TotalCycles;
        wire.Advance(Frame); // Drain the presentation delay before checking complete empty frames.
        Read(output, audio.QueuedBytes);
        for (int i = 0; i < 4; i++) wire.Advance(Frame);
        byte[] asleep = Read(output, audio.QueuedBytes);
        Require(b.IsStopped && b.TotalCycles == frozen && !Quiet(asleep) &&
            Enumerable.Range(0, asleep.Length / 4).All(i => Sample(asleep, 2 * i + 1) == 0), "STOP blocked P1 or bled stale P2 sound");
        b.KeyState = 0x3FE;
        wire.Advance(48);
        wire.Advance(Frame);
        byte[] awake = Read(output, audio.QueuedBytes);
        Require(!b.IsStopped && Enumerable.Range(0, awake.Length / 4).Any(i => Math.Abs((int)Sample(awake, 2 * i + 1)) > 100),
                "Waking P2 did not rejoin at the current audio time");
        a.Write16(Io + 0x84, 0);
        wire.Advance(Frame);
        Read(output, audio.QueuedBytes);
        wire.Advance(Frame);
        byte[] off = Read(output, audio.QueuedBytes);
        Require(!Quiet(off) && Enumerable.Range(0, off.Length / 4).All(i => Sample(off, 2 * i) == 0), "Powering off one APU stalled its peer");
        Console.WriteLine("Link audio clocks: STOP, external wake and disabled APU leave the other voice running");
    }

    private static double Pitch(byte[] data, int side)
    {
        int first = 0, last = 0, crossings = 0;
        for (int i = 1; i < data.Length / 4; i++)
        {
            if (Sample(data, 2 * (i - 1) + side) > 0 || Sample(data, 2 * i + side) <= 0) continue;
            if (crossings++ == 0) first = i;
            last = i;
        }
        return crossings > 1 ? (double)Rate * (crossings - 1) / (last - first) : 0;
    }

    private static byte[] Collect(Cable wire, LocalLinkAudio audio, IWaveProvider output, int frames)
    {
        using var capture = new MemoryStream();
        for (int i = 0; i < frames; i++)
        {
            wire.Advance(Frame);
            capture.Write(Read(output, audio.QueuedBytes));
        }
        return capture.ToArray();
    }

    private static byte[] Duet(string path, string? bios, bool recording)
    {
        var a = WindowChecks.Boot(path, bios);
        var b = WindowChecks.Boot(path, bios);
        using var wire = Cable.Connect(a, b);
        using var audio = wire.OpenAudioMonitor();
        var output = audio.BeginOutput(Source.Both);
        Collect(wire, audio, output, 12);
        const uint record = LinkDuetRom.Record;
        Require(wire.Ready && wire.CompletedTransfers > 0 && a.Peek16(record) == 0 && b.Peek16(record) == 4 &&
                a.Read32(record + 4) == 0xB220A110 && b.Read32(record + 4) == 0xB220A110, "The two guests did not exchange their actual words");
        int frames = recording ? 60 : 16;
        byte[] standard = Collect(wire, audio, output, frames);
        double left = Pitch(standard, 0), right = Pitch(standard, 1);
        Require(Math.Abs(left - 256) < 1 && Math.Abs(right - 512) < 1, $"Base pitches {left:F2}/{right:F2} Hz");
        a.KeyState = 0x3FE; // P1 up an octave; P2 rests via its own GBA B button.
        b.KeyState = 0x3FD;
        byte[] change = Collect(wire, audio, output, 4);
        byte[] high = Collect(wire, audio, output, frames);
        double octave = Pitch(high, 0);
        Require(a.Peek16(record + 8) == 1 && b.Peek16(record + 8) == 2 && Math.Abs(octave - 512) < 1 &&
                Enumerable.Range(0, high.Length / 4).All(i => Math.Abs((int)Sample(high, 2 * i + 1)) <= 1), "Independent A/B did not change the sound");
        a.KeyState = 0x3FD;
        b.KeyState = 0x3FE;
        byte[] swap = Collect(wire, audio, output, 4);
        byte[] reply = Collect(wire, audio, output, frames);
        double last = Pitch(reply, 1);
        Require(Math.Abs(last - 1024) < 2 && Enumerable.Range(0, reply.Length / 4).All(i => Math.Abs((int)Sample(reply, 2 * i)) <= 1),
                "Child octave or parent rest incorrect");
        Console.WriteLine($"Link Duet measured Hz: base {left:F2} L / {right:F2} R; P1 octave {octave:F2} L; P2 octave {last:F2} R");
        Console.WriteLine("Link Duet guest: two cable roles, reciprocal words, both octaves and rests PASS");
        return recording ? [.. standard, .. change, .. high, .. swap, .. reply] : [];
    }

    // Use four distinct, asymmetric stereo sources. The reference is the ordinary
    // PCM stream of each APU, not another call to the presentation mixer.
    internal static void GroupRouting(string scratch)
    {
        Source[] solos = [Source.Parent, Source.Child, Source.Third, Source.Fourth];
        ushort[] routes = [0x2271, 0x2227, 0x2077, 0x0277];
        ushort[] pitches = [0x0600, 0x072C, 0x069A, 0x0780];
        int passes = 0;
        foreach (int count in new[] { 3, 4 })
        {
            var cores = Enumerable.Range(0, count).Select(i => Tone(routes[i], pitches[i], (ushort)(0x0200 | i << 14))).ToArray();
            using var wire = Cable.ConnectGroup(cores);
            using var monitor = wire.OpenAudioMonitor();
            string slot = Path.Combine(scratch, $"audio-{count}.gbagroup");
            wire.SaveGroupState(slot);
            IWaveProvider? old = null;
            foreach (var route in new[] { Source.Both }.Concat(solos.Take(count)).Append(Source.Muted))
            {
                wire.LoadGroupState(slot);
                var reader = monitor.BeginOutput(route, 0.75f);
                for (int f = 0; f < 8; f++) wire.Advance(Frame);
                int frames = ExpectedFrames(8 * Frame);
                int queued = monitor.QueuedBytes;
                Require(queued == (route == Source.Muted ? 0 : frames * 4), "Group monitor count");
                if (old != null) Require(Quiet(Read(old, 97)) && monitor.QueuedBytes == queued, "Old reader consumed group audio after rewind");
                byte[] output = Read(reader, frames * 4);
                byte[][] reference = cores.Select(c => Read(c.APU.WaveProvider, c.APU.WaveProvider.BufferedBytes)).ToArray();
                int samples = Math.Min(output.Length, reference.Min(r => r.Length)) / 2;
                Require(samples >= 11000 && reference.All(r => !Quiet(r)), "Missing GBA sound reference");
                for (int i = 0; i < samples; i++)
                {
                    int expected = 0;
                    if (route == Source.Both)
                    {
                        foreach (var channel in reference) expected += Sample(channel, i);
                        expected /= count;
                    }
                    else if (route != Source.Muted) expected = Sample(reference[Array.IndexOf(solos, route)], i);
                    Require(Sample(output, i) == (int)MathF.Round(expected * 0.75f),
                            $"Group stereo mismatch on {route}, {count} endpoints, sample {i}");
                }
                passes++;
                old = reader;
            }
        }
        Require(passes == 11, "Incomplete group stereo matrix");
        Console.WriteLine("Group stereo: 11/11 routes, independent PCM references and silent stale readers");
    }

    internal static int Run(string[] args)
    {
        string? scratch = null;
        try
        {
            byte[] rom = LinkDuetRom.Build();
            if (args is ["--write-link-duet", var romName])
            {
                using var destination = new FileStream(romName, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                destination.Write(rom);
                return 0;
            }
            bool wav = args is ["--write-link-duet-wav", _];
            if (!wav && (args.Length is < 1 or > 2 || args[0] != "--link-audio"))
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }
            scratch = Path.Combine("TestResults", $"link-audio-{Guid.NewGuid():N}");
            Directory.CreateDirectory(scratch);
            string path = Path.Combine(scratch, "duet.gba");
            File.WriteAllBytes(path, rom);
            if (wav)
            {
                byte[] pcm = Duet(path, null, true);
                using var file = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var writer = new WaveFileWriter(file, new WaveFormat(Rate, 16, 2));
                writer.Write(pcm, 0, pcm.Length);
                return 0;
            }
            Routing();
            Presentation(scratch);
            SleepingPeer();
            Duet(path, args.Length == 2 ? args[1] : null, false);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            if (scratch != null) Directory.Delete(scratch, true);
        }
    }
}
