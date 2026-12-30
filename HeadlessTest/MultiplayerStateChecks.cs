using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;

internal static partial class MultiplayerChecks
{
    internal const string StateUsage = "HeadlessTest --multiplayer-state <directory> [16 KiB BIOS]";

    private static GBACore Fixture()
    {
        var core = new GBACore();
        core.APU = new GBACore.GBA_APU(core, playAudio: false);
        core.ResetCore();
        core.IsRunning = true;
        core.IsHalted = true;
        core.Write16(Cnt, 0x2003);
        return core;
    }

    private static void MatchFile(string expected, string actual, string context)
    {
        var left = File.ReadAllBytes(expected);
        var right = File.ReadAllBytes(actual);
        Require(left.AsSpan().SequenceEqual(right), $"Different pair files ({context})");
    }

    // Save the running pair, continue it, then repeat the exact steps on a
    // different pair of cores. Compare the complete resulting files, not just PCs.
    private static void ForkFixture(string dir, string name, GBACore a, GBACore b, Cable wire,
                                    Action<GBACore, GBACore, Cable> continuation)
    {
        string checkpoint = Path.Combine(dir, "fork.gbalink");
        string baseline = Path.Combine(dir, "expected.gbalink");
        string replay = Path.Combine(dir, "actual.gbalink");
        wire.SavePairState(checkpoint);
        continuation(a, b, wire);
        wire.SavePairState(baseline);
        var x = Fixture();
        var y = Fixture();
        using var fresh = Cable.Connect(x, y);
        fresh.LoadPairState(checkpoint);
        fresh.SavePairState(replay);
        MatchFile(checkpoint, replay, name + " immediately after loading");
        continuation(x, y, fresh);
        fresh.SavePairState(replay);
        MatchFile(baseline, replay, name + " after replay");
        Console.WriteLine($"  {name}: both complete files identical");
    }

    private static void StatePhases(string dir)
    {
        var a = Fixture();
        var b = Fixture();
        using var wire = Cable.Connect(a, b);
        a.FramePixels[0] = unchecked((int)0xFFFF2060);
        b.FramePixels[^1] = unchecked((int)0xFF125C76);
        a.Write16(Send, 0x1357);
        b.Write16(Send, 0xBEEF);
        b.Write16(Cnt, 0x2083);
        ForkFixture(dir, "child armed; no clock", a, b, wire, (p, q, w) =>
        {
            w.Advance(FrameClocks);
            Require(w.CompletedTransfers == 0 && (q.Peek16(Cnt) & 128) != 0 && (p.Peek16(Cnt) & 128) == 0,
                    "Child started its own exchange");
            p.Write16(Cnt, 0x6083);
            // Change both latches while busy: the meeting already has its own copy.
            p.Write16(Send, 0xAA55);
            q.Write16(Send, 0x55AA);
            w.Advance(1234);
        });
        ForkFixture(dir, "in flight; rewrites behind the live words", a, b, wire, (p, q, w) =>
        {
            w.Advance(4520); // 5,754 of 5,755 clocks.
            Require(w.CompletedTransfers == 0 && (p.Peek16(Cnt) & 128) != 0 &&
                    (q.Peek16(Cnt) & 128) != 0 && (p.Peek16(Flags) & 128) == 0, "Early IRQ/data");
            w.Advance(1);
            foreach (var c in new[] { p, q })
                Require(c.Peek16(Data) == 0x1357 && c.Peek16(Data + 2) == 0xBEEF && c.Peek16(Data + 6) == 0xFFFF,
                        "Restore resampled SEND instead of using the in-flight words");
            Require(w.CompletedTransfers == 1 && (p.Peek16(Flags) & 128) != 0 && (q.Peek16(Flags) & 128) == 0,
                    "Missed or extra serial IRQ");
        });
        ForkFixture(dir, "completed; pending interrupt", a, b, wire, (p, q, w) =>
        {
            Require(w.CompletedTransfers == 1 && (p.Peek16(Flags) & 128) != 0, "Pending IF lost");
            p.Write16(Flags, 128);
            w.Advance(5755);
            Require(w.CompletedTransfers == 1 && (p.Peek16(Flags) & 128) == 0, "Completed word fired twice");
            p.Write16(Cnt, 0x2083);
            w.Advance(5755);
            Require(w.CompletedTransfers == 2 && q.Peek16(Data) == 0xAA55 && q.Peek16(Data + 2) == 0x55AA,
                    "Next SEND latches were lost");
        });

        b.Write16(Io + 0x200, 0x1000);
        b.Write16(Io + 0x132, 0x4001);
        b.Write8(Io + 0x301, 0x80);
        long frozen = b.TotalCycles;
        wire.Advance(FrameClocks);
        wire.Advance(FrameClocks);
        a.Write16(Cnt, 0x2083);
        wire.Advance(733);
        ForkFixture(dir, "parent only; child in STOP", a, b, wire, (p, q, w) =>
        {
            Require(q.IsStopped && q.TotalCycles == frozen && q.FramePixels[^1] == unchecked((int)0xFF125C76),
                    "Sleeping peer clock or retained LCD changed");
            w.Advance(2406);
            Require(w.CompletedTransfers == 2, "Early single-participant completion");
            w.Advance(1);
            Require(w.CompletedTransfers == 3 && q.IsStopped && q.TotalCycles == frozen && p.Peek16(Data + 2) == 0xFFFF,
                    "STOP peer participated");
            q.KeyState = 0x3FE;
            w.Advance(16);
            Require(!q.IsStopped && q.TotalCycles > frozen && w.Ready, "Restored peer did not wake on external input");
        });
        PartialDeadline(dir);
        Console.WriteLine("Pair state timing: 5/5 phases; both endpoint states, retained frames and cable identical");
    }

    private static void PartialDeadline(string dir)
    {
        var a = Fixture();
        var b = Fixture();
        // Executing a branch from 16-bit work RAM leaves P1 beyond the scheduler
        // request; the halted child still has exactly one clock to go.
        const uint branch = 0x02000100;
        a.CPSR = 0x1F;
        a.set_R(15, branch);
        a.Write32(branch, 0xEAFFFFFE);
        using var wire = Cable.Connect(a, b);
        a.Write16(Send, 0x3579);
        b.Write16(Send, 0x2468);
        a.Write16(Cnt, 0x6083);
        wire.Advance(5753);
        a.IsHalted = false;
        wire.Advance(1); // One branch crosses 5,755; P2 advances only to 5,754.
        Require(a.TotalCycles >= 5755 && b.TotalCycles == 5754 && wire.CompletedTransfers == 0,
                $"Fixture did not split the endpoints: {a.TotalCycles}, {b.TotalCycles}");
        ForkFixture(dir, "only parent has reached the deadline", a, b, wire, (p, q, w) =>
        {
            Require((p.Peek16(Cnt) & 128) != 0 && (p.Peek16(Flags) & 128) == 0, "First arrival finished early");
            w.Advance(1);
            Require(w.CompletedTransfers == 1 && (p.Peek16(Flags) & 128) != 0 && q.Peek16(Data) == 0x3579 &&
                    q.Peek16(Data + 2) == 0x2468, "Second arrival did not release both endpoints");
        });
    }

    private static string HashPixels(GBACore c) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(c.FramePixels.AsSpan())));

    private static string HashAudio(GBACore c)
    {
        var samples = c.APU.WaveProvider;
        var pcm = new byte[samples.BufferedBytes];
        if (pcm.Length > 0) Require(samples.Read(pcm, 0, pcm.Length) == pcm.Length, "Incomplete PCM block");
        return Convert.ToHexString(SHA256.HashData(pcm));
    }

    private sealed record Observation(uint Pc, long Clock, ushort Cnt, ushort Flags, ushort First, ushort Second, string Lcd, string Pcm);
    private static Observation Observe(GBACore c) => new(c.PC, c.TotalCycles, c.Peek16(Cnt), c.Peek16(Flags),
        c.Peek16(Data), c.Peek16(Data + 2), HashPixels(c), HashAudio(c));

    private static void GuestReplay(string dir, string original, string? bios, bool raw)
    {
        string rom = raw ? "LinkRawCable_demo.gba" : "LinkCable_basic.gba";
        string digest = raw ? RawHash : BasicHash;
        var a = Verified(original, rom, digest, bios);
        var b = Verified(original, rom, digest, bios);
        using var wire = Cable.Connect(a, b);
        Frames(wire, a, b, 35);
        int tileA = TextBase(a, raw ? 'S' : 'L'), tileB = TextBase(b, raw ? 'S' : 'L');
        if (raw)
        {
            Frames(wire, a, b, 3, 9, 9); // Async receive via the actual guest handler.
            Frames(wire, a, b, 4);
            Frames(wire, a, b, 2, 0, 2);
            Frames(wire, a, b, 8);
            Require((b.Peek16(Cnt) & 128) != 0 && wire.CompletedTransfers == 0, "Raw child did not arm before checkpoint");
        }
        else
        {
            Frames(wire, a, b, 8, 1, 2);
            Require(Rows(a, tileA).Contains("(0, 2)") && Rows(b, tileB).Contains("(1, 0)"), "Initial paired screens");
        }
        a.RenderFrame();
        b.RenderFrame();
        // Deliberately save during the next scanline, not only at a VBlank.
        wire.Advance(307);
        string slot = Path.Combine(dir, raw ? "real-raw.gbalink" : "real-basic.gbalink");
        wire.SavePairState(slot);
        var x = Verified(original, rom, digest, bios);
        var y = Verified(original, rom, digest, bios);
        using var fresh = Cable.Connect(x, y);
        fresh.LoadPairState(slot);
        Require(HashPixels(a) == HashPixels(x) && HashPixels(b) == HashPixels(y) && fresh.CompletedTransfers == wire.CompletedTransfers,
                "Initial LCD or transfer count missing");
        a.APU.WaveProvider.ClearBuffer();
        b.APU.WaveProvider.ClearBuffer();
        int frames = raw ? 73 : 24;
        for (int f = 0; f < frames; f++)
        {
            int p = raw ? (f < 2 ? 1 : 0) : (f < 8 ? 0 : f < 16 ? 0x241 : 2);
            int q = raw ? 0 : (f < 8 ? 0 : f < 16 ? 0x198 : 1);
            a.KeyState = x.KeyState = (ushort)(0x3FF ^ p);
            b.KeyState = y.KeyState = (ushort)(0x3FF ^ q);
            int leftFrames = wire.Advance(FrameClocks, true);
            int rightFrames = fresh.Advance(FrameClocks, true);
            Require(leftFrames == 3 && rightFrames == 3 && fresh.CompletedTransfers == wire.CompletedTransfers &&
                    Observe(a) == Observe(x) && Observe(b) == Observe(y), $"{rom} differs at replay frame {f + 1}");
        }
        var left = Rows(x, tileA);
        var right = Rows(y, tileB);
        bool reply = raw
            ? left.Contains("<< [1,1,65535,65535]") && right.Contains("<< [1,1,65535,65535]") && fresh.CompletedTransfers == 1
            : left.Contains("(0, 1)") && right.Contains("(2, 0)");
        Require(reply && left.Contains("_pID: 0") && right.Contains("_pID: 1"), "Restored guest responses or IDs");
        string expected = Path.Combine(dir, "after-original.gbalink");
        string actual = Path.Combine(dir, "after-replay.gbalink");
        wire.SavePairState(expected);
        fresh.SavePairState(actual);
        MatchFile(expected, actual, rom);
        Console.WriteLine($"  {rom}: {frames}/{frames} paired frames and both guest replies; final files identical");
    }

    private static bool Rejected(Action attempt)
    {
        try { attempt(); }
        catch (InvalidDataException) { return true; }
        catch (EndOfStreamException) { return true; }
        return false;
    }

    private static void StateGuards(string dir, string original, string? bios)
    {
        string good = Path.Combine(dir, "real-basic.gbalink");
        string before = Path.Combine(dir, "untouched.gbalink"), after = Path.Combine(dir, "after-load.gbalink");
        var a = Verified(original, "LinkCable_basic.gba", BasicHash, bios);
        var b = Verified(original, "LinkCable_basic.gba", BasicHash, bios);
        string single = Path.Combine(dir, "solo.st1");
        a.SaveState(single);
        Require(Rejected(() => a.LoadState(good)), "Single loader accepted a two-player file");
        using var wire = Cable.Connect(a, b);
        Frames(wire, a, b, 28, 2, 1);
        wire.SavePairState(before);
        var data = File.ReadAllBytes(good);
        void Guard(string name, string path)
        {
            Require(Rejected(() => wire.LoadPairState(path)), $"Accepted {name}");
            wire.SavePairState(after);
            MatchFile(before, after, name + " rejection");
        }
        string shortened = Path.Combine(dir, "short.gbalink");
        File.WriteAllBytes(shortened, data[..(data.Length / 2)]);
        Guard("truncated pair", shortened);
        string damaged = Path.Combine(dir, "damaged.gbalink");
        data[^80] ^= 1;
        File.WriteAllBytes(damaged, data);
        Guard("damaged second endpoint", damaged);
        Guard("normal solo slot", single);
        string battery = Path.Combine(dir, "unchanged.sav");
        File.WriteAllBytes(battery, [8, 3, 9]);
        bool deniedExtension = false;
        try { wire.SavePairState(battery); }
        catch (ArgumentException) { deniedExtension = true; }
        Require(deniedExtension && File.ReadAllBytes(battery).SequenceEqual(new byte[] { 8, 3, 9 }), "Existing solo file overwritten");
        string locked = Path.Combine(dir, "locked.gbalink");
        File.Copy(good, locked);
        bool failed = false;
        using (var handle = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { wire.SavePairState(locked); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException &&
                                          (error.HResult & 0xFFFF) is 5 or 32 or 33)
            {
                failed = true;
            }
        }
        Require(failed && !Directory.EnumerateFiles(dir, "*.tmp").Any(), "Locked replacement or cleanup");
        MatchFile(good, locked, "old file after a failed replacement");
        wire.SavePairState(locked);
        MatchFile(before, locked, "retry after releasing lock");

        void WrongSeat(string name, string which, string fingerprint, string? firmware)
        {
            // P1 is the correct cart/BIOS on purpose: a rejection on P2 must not rewind P1.
            var p = Verified(original, "LinkCable_basic.gba", BasicHash, bios);
            var q = Verified(original, which, fingerprint, firmware);
            using var mixed = Cable.Connect(p, q);
            p.Write32(0x02000100, 0xC001C0DE);
            mixed.SavePairState(before);
            Require(Rejected(() => mixed.LoadPairState(good)), $"Accepted {name}");
            mixed.SavePairState(after);
            MatchFile(before, after, name);
        }
        WrongSeat("wrong P2 cartridge", "LinkRawCable_demo.gba", RawHash, bios);
        string? otherFirmware = null;
        if (bios == null)
        {
            // An identity-only placeholder: no instruction is executed from it.
            otherFirmware = Path.Combine(dir, "identity-only.bin");
            File.WriteAllBytes(otherFirmware, new byte[16384]);
        }
        WrongSeat("different P2 firmware", "LinkCable_basic.gba", BasicHash, otherFirmware);
        Console.WriteLine("Pair state guards: damaged/truncated, solo formats, P2 ROM/BIOS and locked replacement PASS");
    }

    internal static int RunStates(string[] args)
    {
        if (args.Length is < 2 or > 3 || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine(StateUsage);
            return 2;
        }
        string scratch = Path.Combine("TestResults", $"pair-states-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            string? bios = args.Length == 3 ? args[2] : null;
            StatePhases(scratch);
            GuestReplay(scratch, args[1], bios, raw: false);
            GuestReplay(scratch, args[1], bios, raw: true);
            Console.WriteLine("Pair state guest replay: 97/97 paired frames; registers, clocks, LCD, PCM and final files identical");
            StateGuards(scratch, args[1], bios);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }
}
