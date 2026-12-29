using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using WinFormsApp1;

// Replays an input trace on a second, freshly booted core. Never read or write
// the player's battery file or slots, even when the ROM is in a writable folder.
internal static class SessionChecks
{
    internal const string Usage =
        "HeadlessTest --session <rom.gba> <frames> <checkpoint> [frame:keys[:length],...|-] [BIOS]";
    private const int ReplayLimit = 300;
    private const int Warmup = 60;
    private const double FrameMs = 1000.0 * 280896 / 16777216;
    private sealed record Frame(long Cycles, uint PC, byte[] Pixels, byte[] Audio);

    // Real games use the system clock. An input replay needs the same clock at the
    // same emulated cycle on BOTH cores, regardless of host speed or pauses.
    private sealed class ReplayClock(GBACore core) : TimeProvider
    {
        private const long Frequency = 16777216;
        private static readonly DateTimeOffset Epoch = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow()
        {
            long cycles = core.TotalCycles;
            long ticks = cycles / Frequency * TimeSpan.TicksPerSecond +
                cycles % Frequency * TimeSpan.TicksPerSecond / Frequency;
            return Epoch.AddTicks(ticks);
        }
    }

    // Only inputs and regression fingerprints are embedded, never game or save data.
    private sealed record Trace(string Title, string Source, string FileName, string RomSha256,
        int Frames, int Checkpoint, string[] Inputs, string FinalScreenSha256, string BatterySha256,
        int RestartFrame, string RestartInputs, string RestartScreenSha256);

    public static int Run(string[] args)
    {
        try
        {
            if (args is ["--sessions", var directory])
            {
                using var stream = typeof(SessionChecks).Assembly.GetManifestResourceStream("SessionTraces.json");
                var cases = JsonSerializer.Deserialize<Trace[]>(stream!)!;
                foreach (var trace in cases)
                {
                    string path = Path.Combine(directory, trace.FileName);
                    using var file = File.OpenRead(path);
                    if (file.Length is < 192 or > 33554432 || Convert.ToHexString(SHA256.HashData(file)) != trace.RomSha256)
                        throw new InvalidDataException($"Wrong build of {trace.Title}. See {trace.Source}");
                }
                int passed = 0;
                foreach (var trace in cases)
                {
                    Console.WriteLine(trace.Title);
                    if (RunOne(Path.Combine(directory, trace.FileName), trace.Frames, trace.Checkpoint,
                        string.Join(',', trace.Inputs), null, trace)) passed++;
                }
                Console.WriteLine($"Homebrew sessions: {passed}/{cases.Length} (HLE regression traces)");
                return passed == cases.Length ? 0 : 1;
            }
            if (args.Length is < 4 or > 6 || args[0] != "--session" || !int.TryParse(args[2], out int frames) ||
                !int.TryParse(args[3], out int checkpoint) || frames is < 2 or > 216000 ||
                checkpoint < 1 || checkpoint >= frames)
            {
                Console.Error.WriteLine(Usage);
                Console.Error.WriteLine("HeadlessTest --sessions <homebrew ROM directory>");
                return 2;
            }
            bool ok = RunOne(args[1], frames, checkpoint, args.Length >= 5 ? args[4] : "-",
                args.Length == 6 ? args[5] : null, null);
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    private static bool RunOne(string path, int frames, int checkpoint, string inputs, string? bios, Trace? trace)
    {
        if (new FileInfo(path).Length is < 192 or > 33554432)
            throw new InvalidDataException("Expected a GBA cartridge of 192 bytes to 32 MiB");
        int[] keys = ParseKeys(frames, inputs);
        GBACore Boot()
        {
            var core = new GBACore();
            core.APU = new GBACore.GBA_APU(core, playAudio: false);
            core.ClockSource = new ReplayClock(core);
            core.LoadTestROM(path, bios);
            return core;
        }
        string scratch = Path.Combine("TestResults", $"session-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            Console.WriteLine($"{Path.GetFileName(path)} / {(bios == null ? "HLE" : "local BIOS")} / {frames} frames");
            return Compare(Boot, scratch, keys, checkpoint, trace);
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    // Frames start at 1, masks are positive-logic KEYINPUT bits, overlapping
    // holds combine. Reject typos rather than accidentally testing an idle ROM.
    private static int[] ParseKeys(int frames, string trace)
    {
        int[] keys = new int[frames + 1];
        if (trace == "-") return keys;
        foreach (string entry in trace.Split(','))
        {
            var fields = entry.Split(':');
            int length = 3;
            if (fields.Length is < 2 or > 3 || !int.TryParse(fields[0], out int start) ||
                !int.TryParse(fields[1], out int mask) || mask is < 1 or > 1023 ||
                (fields.Length == 3 && !int.TryParse(fields[2], out length)) ||
                start < 1 || length < 1 || start > frames - length + 1)
                throw new ArgumentException($"Invalid input: {entry}");
            for (int i = start; i < start + length; i++) keys[i] |= mask;
        }
        return keys;
    }

    private static int Step(GBACore core, int buttons, byte[] buffer)
    {
        HardwareChecks.Advance(core, 1, buttons);
        core.RenderFrame();
        var provider = core.APU.WaveProvider;
        int count = provider.BufferedBytes;
        if (count > buffer.Length || count % 4 != 0 ||
            (count > 0 && provider.Read(buffer, 0, count) != count))
            throw new InvalidDataException("Unexpected PCM buffer length");
        return count;
    }

    private static bool Compare(Func<GBACore> boot, string scratch, int[] keys, int checkpoint, Trace? trace)
    {
        var core = boot();
        int frames = keys.Length - 1;
        int replay = Math.Min(frames - checkpoint, ReplayLimit);
        var expected = new Frame[replay];
        string slot = Path.Combine(scratch, "checkpoint.state");
        string end = Path.Combine(scratch, "reference.state");
        string restored = Path.Combine(scratch, "restored.state");
        var buffer = new byte[16384];
        int[] previous = new int[core.FramePixels.Length];
        int changes = 0;
        var costs = new List<double>();
        long samplePairs = 0;
        bool audible = false;
        for (int frame = 1; frame <= frames; frame++)
        {
            long start = Stopwatch.GetTimestamp();
            int count = Step(core, keys[frame], buffer);
            if (frame > Warmup) costs.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            // Neither file I/O nor comparisons contribute to frame times.
            if (frame > 1 && !core.FramePixels.AsSpan().SequenceEqual(previous)) changes++;
            core.FramePixels.CopyTo(previous, 0);
            if (frame == checkpoint) core.SaveState(slot);
            if (frame > checkpoint && frame <= checkpoint + replay)
            {
                samplePairs += count / 4;
                audible |= buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0) >= 0;
                expected[frame - checkpoint - 1] = new Frame(core.TotalCycles, core.PC,
                    SHA256.HashData(MemoryMarshal.AsBytes(core.FramePixels.AsSpan())),
                    SHA256.HashData(buffer.AsSpan(0, count)));
            }
            if (frame == checkpoint + replay) core.SaveState(end);
        }
        Console.WriteLine($"Changed frames: {changes}/{frames - 1}; total cycles: {core.TotalCycles}");
        if (costs.Count != 0)
        {
            costs.Sort();
            double p95 = costs[(int)Math.Ceiling(costs.Count * 0.95) - 1];
            int slow = costs.Count(ms => ms > FrameMs);
            Console.Write($"Uncapped core + render + PCM, after {Warmup} frames: ");
            Console.WriteLine(FormattableString.Invariant(
                $"{1000 / costs.Average():F1} fps, p95 {p95:F2} ms, over {FrameMs:F2} ms: {slow}/{costs.Count}"));
        }
        bool sessionOk = CheckBattery(core, boot, scratch, trace);
        if (trace != null)
        {
            bool endOk = ScreenHash(core) == trace.FinalScreenSha256;
            Console.WriteLine($"Final screen {(endOk ? "PASS" : "FAIL")}, nonzero PCM {(audible ? "PASS" : "FAIL")}");
            sessionOk &= endOk && audible;
        }
        var resume = boot();
        resume.LoadState(slot);
        int clocks = 0, pictures = 0, pcm = 0;
        for (int i = 0; i < replay; i++)
        {
            int count = Step(resume, keys[checkpoint + i + 1], buffer);
            var reference = expected[i];
            if (resume.TotalCycles == reference.Cycles && resume.PC == reference.PC) clocks++;
            var screen = MemoryMarshal.AsBytes(resume.FramePixels.AsSpan());
            if (reference.Pixels.AsSpan().SequenceEqual(SHA256.HashData(screen))) pictures++;
            if (reference.Audio.AsSpan().SequenceEqual(SHA256.HashData(buffer.AsSpan(0, count)))) pcm++;
        }
        resume.SaveState(restored);
        bool sameState = File.ReadAllBytes(end).AsSpan().SequenceEqual(File.ReadAllBytes(restored));
        Console.WriteLine($"Replay after frame {checkpoint}: clock/PC {clocks}/{replay}, video {pictures}/{replay}, " +
            $"PCM {pcm}/{replay} ({samplePairs} stereo samples), final state {(sameState ? "identical" : "DIFFERS")}");
        return sessionOk && sameState && clocks == replay && pictures == replay && pcm == replay;
    }

    private static string ScreenHash(GBACore core) =>
        Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(core.FramePixels.AsSpan())));

    private static bool CheckBattery(GBACore core, Func<GBACore> boot, string scratch, Trace? trace)
    {
        if (!core.BatteryModified)
        {
            Console.WriteLine("Battery: not exercised (no writes)");
            return trace == null;
        }
        string path = Path.Combine(scratch, "cartridge.sav");
        core.SaveBattery(path);
        var fresh = boot();
        fresh.LoadBattery(path);
        if (core.HasRtc && !File.Exists(path))
        {
            bool rtcOnly = File.Exists(Path.ChangeExtension(path, ".rtc"));
            Console.WriteLine($"RTC sidecar on a fresh boot: {(rtcOnly ? "loaded" : "missing")} (no raw backup)");
            return trace == null && rtcOnly;
        }
        ReadOnlySpan<byte> original = Backup(core);
        bool ok = !original.IsEmpty && original.SequenceEqual(File.ReadAllBytes(path)) &&
            original.SequenceEqual(Backup(fresh));
        Console.WriteLine($"Battery: {core.CartBackupType}, {original.Length} bytes, round-trip {(ok ? "PASS" : "FAIL")}");
        if (!ok || trace == null) return ok;

        // Require that the game actually accepts the save after a cold boot.
        bool saved = Convert.ToHexString(SHA256.HashData(original)) == trace.BatterySha256;
        int[] restart = ParseKeys(trace.RestartFrame, trace.RestartInputs);
        var buffer = new byte[16384];
        for (int frame = 1; frame <= trace.RestartFrame; frame++) Step(fresh, restart[frame], buffer);
        bool loaded = ScreenHash(fresh) == trace.RestartScreenSha256;
        Console.WriteLine($"Save fingerprint {(saved ? "PASS" : "FAIL")}, restart screen {(loaded ? "PASS" : "FAIL")}");
        return saved && loaded;
    }

    private static ReadOnlySpan<byte> Backup(GBACore core) => core.CartBackupType switch
    {
        GBACore.BackupMediaType.SRAM => core.SRAM,
        GBACore.BackupMediaType.EEPROM => core.EEPROMData.AsSpan(0, core.EepromCapacity),
        GBACore.BackupMediaType.FLASH or GBACore.BackupMediaType.FLASH512 => core.FlashData.AsSpan(0, 65536),
        GBACore.BackupMediaType.FLASH1M => core.FlashData,
        _ => default
    };
}
