using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;

internal static partial class MultiplayerChecks
{
    internal const string NormalUsage = "HeadlessTest --normal-serial <LinkSPI_demo.gba> [16 KiB BIOS]";
    private const string SpiHash = "928697269D5783B3F6572F12EF57888ADB66A94C02DC08BFCB3246B49C4A881F";

    private static GBACore SpiRom(string path, string? bios)
    {
        string full = Path.GetFullPath(path);
        return Verified(Path.GetDirectoryName(full)!, Path.GetFileName(full), SpiHash, bios);
    }

    private static bool SpiPolling(string path, string? bios, bool small, bool fast, bool reverse)
    {
        var a = SpiRom(path, bios);
        var b = SpiRom(path, bios);
        using var wire = Cable.ConnectNormal(a, b);
        var master = reverse ? b : a;
        var slave = reverse ? a : b;
        void Step(int frames, int clockKeys = 0, int peerKeys = 0) =>
            Frames(wire, a, b, frames, reverse ? peerKeys : clockKeys, reverse ? clockKeys : peerKeys);
        Step(16);
        int mFont = TextBase(master, 'L'), sFont = TextBase(slave, 'L');
        bool title = Rows(master, mFont).Contains("LinkSPI_demo (v8.0.5)") && Rows(slave, sFont).Contains("LinkSPI_demo (v8.0.5)");
        int width = small ? 64 : 0;
        Step(2, 0, 4 | width); // Select = external clock.
        Step(4);
        bool waits = (slave.Peek16(Cnt) & 0x80) != 0 && wire.CompletedTransfers == 0;
        Step(2, (fast ? 16 : 8) | width | 2); // B = the published demo's SI wait/ready handshake.
        Step(6);
        const int fromClock = 577, fromPeer = 408;
        Step(12, fromClock, fromPeer);
        var left = Rows(master, mFont);
        var right = Rows(slave, sFont);
        int mask = small ? 0xFF : 0xFFFF;
        bool exchanged = left.Contains("[master]") && right.Contains("[slave]") &&
            left.Contains($"> {fromClock}") && left.Contains($"< {fromPeer & mask}") &&
            right.Contains($"> {fromPeer}") && right.Contains($"< {fromClock & mask}");
        bool ok = title && waits && exchanged && wire.CompletedTransfers > 4;
        Console.WriteLine($"  {(small ? 8 : 32)} bit, {(fast ? "fast" : "slow")}, clock P{(reverse ? 2 : 1)}: {(ok ? "PASS" : "FAIL")}; waits={waits}, completed={wire.CompletedTransfers}");
        Console.WriteLine($"    master={Visible(left)}; slave={Visible(right)}");
        return ok;
    }

    private static uint ShiftValue(GBACore core, int bits) => bits == 8
        ? core.Peek16(Send)
        : (uint)core.Peek16(Data) | ((uint)core.Peek16(Data + 2) << 16);

    private static void SetShiftValue(GBACore core, int bits, uint data)
    {
        if (bits == 8) core.Write16(Send, (ushort)(0xC000 | (data & 0xFF)));
        else core.Write32(Data, data);
    }

    private static bool Busy(GBACore core) => (core.Peek16(Cnt) & 128) != 0;
    private static bool SerialIf(GBACore core) => (core.Peek16(Flags) & 128) != 0;

    private static void ClockEdges()
    {
        int edges = 0;
        foreach (int bits in new[] { 8, 32 })
        foreach (int half in new[] { 4, 32 })
        {
            var a = Fixture();
            var b = Fixture();
            using var wire = Cable.ConnectNormal(a, b);
            bool reverse = (bits == 8) == (half == 4);
            var master = reverse ? b : a;
            var peer = reverse ? a : b;
            int width = bits == 8 ? 0 : 0x1000;
            int root = width | 1 | (half == 4 ? 2 : 0);
            int external = width | (half == 4 ? 0 : 2); // external speed selection must be irrelevant
            master.Write16(Cnt, (ushort)(root | 0x807C)); // RO and reserved writes, idle SO high
            peer.Write16(Cnt, (ushort)(external | 8));
            Require(master.Peek16(Cnt) == (root | 12) && (peer.Peek16(Cnt) & 4) != 0, "Read-only SI/unused control bits");
            peer.Write8(Cnt, (byte)(external & 3));
            Require((master.Peek16(Cnt) & 4) == 0 && (peer.Peek16(Rcnt) & 1) == 1, "SO/SI idle handshake");
            uint mask = bits == 8 ? 0xFFu : uint.MaxValue;
            uint first = bits == 8 ? 0xA6u : 0xA17C3E82u;
            uint second = bits == 8 ? 0x53u : 0x5E039DC1u;
            uint fromMaster = first, fromPeer = second;
            SetShiftValue(master, bits, first);
            SetShiftValue(peer, bits, second);
            if (bits == 8)
            {
                master.Write8(Send + 1, 0xAD);
                Require(master.Peek16(Send) == first && master.Read8(Send + 1) == 0, "SIODATA8 inactive upper byte");
            }
            peer.Write16(Cnt, (ushort)(external | 0x4088));
            wire.Advance(7000);
            Require(Busy(peer) && !Busy(master) && !SerialIf(peer) && wire.CompletedTransfers == 0 &&
                    (master.Peek16(Cnt) & 4) == 0, "External endpoint did not retain ready-low while waiting");
            master.Write16(Cnt, (ushort)(root | 0x4088));
            var silent = half == 4 ? master : peer;
            for (int bit = 0; bit < bits; bit++)
            {
                wire.Advance(half - 1);
                Require((master.Peek16(Rcnt) & 1) == 1 && ShiftValue(master, bits) == first && Busy(peer), "Early falling edge");
                wire.Advance(1);
                edges++;
                int msbA = (int)(first >> (bits - 1)), msbB = (int)(second >> (bits - 1));
                int pinsA = msbA * 8 + msbB * 4, pinsB = msbB * 8 + msbA * 4;
                Require((master.Peek16(Rcnt) & 13) == pinsA && (peer.Peek16(Rcnt) & 13) == pinsB &&
                        ((master.Peek16(Cnt) >> 2) & 1) == msbB && ((peer.Peek16(Cnt) >> 2) & 1) == msbA,
                        $"Falling edge did not launch the two MSBs: {bits}-bit, bit {bit}");
                if (bit == 1) silent.Write8(Cnt + 1, (byte)(width >> 8));
                wire.Advance(half - 1);
                Require((peer.Peek16(Rcnt) & 1) == 0 && ShiftValue(peer, bits) == second && !SerialIf(peer) && !SerialIf(master),
                        "Early sampling or IRQ");
                wire.Advance(1);
                edges++;
                first = ((first << 1) | (uint)msbB) & mask;
                second = ((second << 1) | (uint)msbA) & mask;
                bool last = bit == bits - 1;
                Require((master.Peek16(Rcnt) & 1) == 1 && ShiftValue(master, bits) == first && ShiftValue(peer, bits) == second &&
                        Busy(master) == !last && Busy(peer) == !last && wire.CompletedTransfers == (last ? 1 : 0),
                        $"Rising edge or completion at wrong bit {bit}");
            }
            Require(first == fromPeer && second == fromMaster && SerialIf(master) == (silent != master) &&
                    SerialIf(peer) == (silent != peer) && (master.Peek16(Cnt) & 12) == 12, "Final word, SO or independent interrupt");
            master.Write16(Flags, 128);
            peer.Write16(Flags, 128);
            wire.Advance(2048);
            Require(wire.CompletedTransfers == 1 && !SerialIf(master) && !SerialIf(peer), "Duplicate completion");
        }
        Require(edges == 160, "Incomplete edge sequence");
        Console.WriteLine("Normal serial shifts: 160/160 clock edges, live data, pins and independent IRQs");
    }

    private static void BoundaryCases()
    {
        var a = Fixture();
        var b = Fixture();
        using var wire = Cable.ConnectNormal(a, b);
        a.Write16(Cnt, 9);
        b.Write16(Cnt, 0x1008);
        b.Write32(Data, 0x89ABCDEF);
        b.Write16(Cnt, 0x5088);
        byte[] put = [0x10, 0x32, 0x54, 0x76];
        byte[] take = [0x89, 0xAB, 0xCD, 0xEF];
        for (int i = 0; i < 4; i++)
        {
            a.Write8(Send, put[i]);
            a.Write8(Cnt, 0x89);
            wire.Advance(512);
            Require(a.Read8(Send) == take[i] && Busy(b) == (i != 3) && SerialIf(b) == (i == 3), "Mixed-size shift word");
        }
        Require(ShiftValue(b, 32) == 0x10325476 && wire.CompletedTransfers == 4, "Four byte clocks must complete one long external word");
        b.Write16(Flags, 128);
        a.Write16(Cnt, 0x1009);
        a.Write32(Data, 0x03408A01);
        b.Write32(Data, 0xFB872CC5);
        b.Write16(Cnt, 0x5088);
        a.Write16(Cnt, 0x5089);
        wire.Advance(5 * 64 + 32);
        uint partial = ShiftValue(b, 32);
        a.Write16(Rcnt, 0x8000); // leave normal mode with SC low
        wire.Advance(6000);
        Require(Busy(b) && ShiftValue(b, 32) == partial && !SerialIf(a) && !SerialIf(b) &&
                (b.Peek16(Rcnt) & 1) != 0 && wire.CompletedTransfers == 4, "Abort clock invented a word or an interrupt");
        b.Write8(Cnt, 8); // external program cancels its outstanding transfer
        Require(!Busy(b) && !SerialIf(b), "External cancel");
        a.Write16(Rcnt, 0);
        a.Write16(Cnt, 9);
        b.Write16(Cnt, 8); // unarmed external SO high
        a.Write8(Cnt, 0x89);
        wire.Advance(512);
        Require(ShiftValue(a, 8) == 255 && !Busy(b) && !SerialIf(b), "Unarmed peer should present its idle SO");
        b.Write8(Cnt, 0);
        a.Write8(Cnt, 0x89);
        wire.Advance(512);
        Require(ShiftValue(a, 8) == 0, "Unarmed peer low SO");
        b.Write8(Io + 0x301, 0x80); // BIOS-domain HALTCNT in this halted fixture
        long frozen = b.TotalCycles;
        a.Write8(Cnt, 0x89);
        wire.Advance(512);
        Require(b.IsStopped && b.TotalCycles == frozen && ShiftValue(a, 8) == 255 && !SerialIf(b), "STOP peer clocked or drove SI");
        Console.WriteLine("Normal serial boundaries: mixed widths, cancellation, idle pins and STOP PASS");
    }

    private static void WireSlots(string scratch)
    {
        var a = Fixture();
        var b = Fixture();
        using var wire = Cable.ConnectNormal(a, b);
        string saved = Path.Combine(scratch, "in-flight.gbalink");
        string expected = Path.Combine(scratch, "continued.gbalink");
        string actual = Path.Combine(scratch, "replayed.gbalink");
        int checks = 0;
        void Fork(string name, Action<GBACore, GBACore, Cable> next)
        {
            wire.SavePairState(saved);
            Require(BitConverter.ToInt32(File.ReadAllBytes(saved), 8) == 2, "Normal pair version");
            next(a, b, wire);
            wire.SavePairState(expected);
            var p = Fixture();
            var q = Fixture();
            using var restored = Cable.ConnectNormal(p, q);
            restored.LoadPairState(saved);
            restored.SavePairState(actual);
            MatchFile(saved, actual, name + " immediately after loading");
            next(p, q, restored);
            restored.SavePairState(actual);
            MatchFile(expected, actual, name + " after continuation");
            checks++;
        }
        // P2 supplies the internal clock, so replay cannot assume P1 is the driver.
        a.Write16(Cnt, 0x1000);
        b.Write16(Cnt, 0x100B);
        a.Write32(Data, 0xE84520A7);
        b.Write32(Data, 0x0521FA0E);
        a.Write16(Cnt, 0x5088);
        Fork("externally armed", (p, q, w) =>
        {
            w.Advance(3000);
            Require(Busy(p) && !Busy(q) && w.CompletedTransfers == 0, "Armed checkpoint produced clocks");
            q.Write16(Cnt, 0x508B);
            w.Advance(44); // five sampled bits; sixth captured on SO but not sampled yet
        });
        Fork("low clock / launched bits", (p, q, w) =>
        {
            Require((p.Peek16(Rcnt) & 1) == 0 && ShiftValue(p, 32) == ((0xE84520A7u << 5) | (0x0521FA0Eu >> 27)), "Wrong low-phase data");
            w.Advance(4 + 16 * 8 + 2);
        });
        Fork("high clock / partial word", (p, q, w) =>
        {
            Require((q.Peek16(Rcnt) & 1) != 0 && Busy(p) && Busy(q), "Wrong high phase");
            w.Advance(77); // 255 of 256 clocks
            Require(!SerialIf(p) && !SerialIf(q) && w.CompletedTransfers == 0, "Restored clock advanced early");
            w.Advance(1);
            Require(ShiftValue(p, 32) == 0x0521FA0E && ShiftValue(q, 32) == 0xE84520A7 &&
                    SerialIf(p) && SerialIf(q) && w.CompletedTransfers == 1, "Restored final bit or IRQ missing");
        });
        Fork("finished / pending IRQ", (p, q, w) =>
        {
            p.Write16(Flags, 128);
            q.Write16(Flags, 128);
            w.Advance(4000);
            Require(!SerialIf(p) && !SerialIf(q) && w.CompletedTransfers == 1, "Idle rewind generated duplicate IRQ");
        });
        var x = Fixture();
        var y = Fixture();
        using var multi = Cable.Connect(x, y);
        string previous = Path.Combine(scratch, "original-multi.gbalink");
        multi.SavePairState(previous);
        Require(BitConverter.ToInt32(File.ReadAllBytes(previous), 8) == 1 && Rejected(() => multi.LoadPairState(saved)), "Old cable accepted normal checkpoint");
        multi.SavePairState(actual);
        MatchFile(previous, actual, "rejected normal checkpoint on multiplayer cable");
        wire.SavePairState(expected);
        Require(Rejected(() => wire.LoadPairState(previous)), "Normal cable accepted v1 checkpoint");
        wire.SavePairState(actual);
        MatchFile(expected, actual, "rejected multiplayer checkpoint on normal cable");
        Require(checks == 4, "Incomplete checkpoint coverage");
        Console.WriteLine("Normal serial checkpoints: 4/4 phases replay byte-identically; wrong cable rejected both ways");
    }

    private static bool SpiAsync(string path, string? bios, bool small, bool externalFirst, string scratch)
    {
        var a = SpiRom(path, bios);
        var b = SpiRom(path, bios);
        using var wire = Cable.ConnectNormal(a, b);
        void Step(int n, int keysA = 0, int keysB = 0) => Frames(wire, a, b, n, keysA, keysB);
        Step(18);
        int fontA = TextBase(a, 'L'), fontB = TextBase(b, 'L');
        int width = small ? 64 : 0;
        Step(1, 0, 4 | 1 | width); // A + Select: external, interrupt-driven
        Step(4);
        Step(1, 8 | 1 | 2 | width); // A + B + Start: master, async, wait for ready-low SI
        Step(4);
        Step(2, externalFirst ? 0 : 1, externalFirst ? 2 : 0);
        Step(5);
        bool held = wire.CompletedTransfers == 0 && !Busy(a) && Busy(b) == externalFirst &&
                    ((a.Peek16(Cnt) & 4) == 0) == externalFirst;
        string slot = Path.Combine(scratch, "waiting.gbalink");
        wire.SavePairState(slot);
        bool Complete()
        {
            Step(2, externalFirst ? 1 : 0, externalFirst ? 0 : 2);
            Step(70);
            var left = Rows(a, fontA);
            var right = Rows(b, fontB);
            bool ok = wire.CompletedTransfers == 1 && !Busy(a) && !Busy(b) &&
                     left.Contains("[master]") && right.Contains("[slave]") && left.Contains("<< 1") && right.Contains("<< 1");
            if (!ok) Console.WriteLine($"  parent={Visible(left)}; child={Visible(right)}; transfers={wire.CompletedTransfers}");
            return ok;
        }
        bool completed = Complete();
        string first = Path.Combine(scratch, "irq-a.gbalink"), second = Path.Combine(scratch, "irq-b.gbalink");
        wire.SavePairState(first);
        wire.LoadPairState(slot);
        bool repeated = Complete();
        wire.SavePairState(second);
        MatchFile(first, second, "LinkSPI async guest replay");
        Console.WriteLine($"  async {(small ? 8 : 32)} bit, {(externalFirst ? "external first" : "internal waits for SI")}: wait={held}, reply={completed}, replay={repeated}");
        return held && completed && repeated;
    }

    internal static int RunNormal(string[] args)
    {
        if (args.Length is < 2 or > 3 || !File.Exists(args[1]))
        {
            Console.Error.WriteLine(NormalUsage);
            return 2;
        }
        string scratch = Path.Combine("TestResults", $"normal-serial-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            string? bios = args.Length == 3 ? args[2] : null;
            ClockEdges();
            BoundaryCases();
            WireSlots(scratch);
            int passed = 0;
            foreach (bool small in new[] { true, false })
            foreach (bool fast in new[] { false, true })
            {
                if (SpiPolling(args[1], bios, small, fast, reverse: small == fast)) passed++;
            }
            Console.WriteLine($"LinkSPI polling: {passed}/4 paired guest exchanges");
            int irq = 0;
            if (SpiAsync(args[1], bios, true, true, scratch)) irq++;
            if (SpiAsync(args[1], bios, false, false, scratch)) irq++;
            Console.WriteLine($"LinkSPI async: {irq}/2 guest IRQ replies and checkpoint replays");
            return passed == 4 && irq == 2 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        finally { Directory.Delete(scratch, true); }
    }
}
