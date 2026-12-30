using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;

internal static partial class MultiplayerChecks
{
    internal const string GroupUsage = "HeadlessTest --multiplayer-group <ROM directory> [16 KiB BIOS]";

    private static GBACore[] GroupBoot(string dir, string? bios, int count, bool raw = false) =>
        Enumerable.Range(0, count).Select(_ => raw
            ? Verified(dir, "LinkRawCable_demo.gba", RawHash, bios)
            : Verified(dir, "LinkCable_basic.gba", BasicHash, bios)).ToArray();

    private static void GroupFrames(Cable wire, GBACore[] machines, int frames, params int[] keys)
    {
        for (int i = 0; i < machines.Length; i++)
            machines[i].KeyState = (ushort)(0x3FF ^ (keys.Length == 0 ? 0 : keys[i]));
        for (int i = 0; i < frames; i++) wire.Advance(FrameClocks);
    }

    private static void GroupBasic(string dir, string? bios, int count)
    {
        var machines = GroupBoot(dir, bios, count);
        using var wire = Cable.ConnectGroup(machines);
        GroupFrames(wire, machines, 40);
        int[] fonts = machines.Select(c => TextBase(c, 'L')).ToArray();
        int checks = 0;
        int[][] inputs = [new int[4], [1, 2, 4, 8], [577, 408, 66, 17], [0, 0, 0, 0]];
        foreach (var keys in inputs)
        {
            long before = wire.CompletedTransfers;
            GroupFrames(wire, machines, 12, keys);
            Require(wire.Ready && wire.CompletedTransfers > before, "No ongoing group transfers");
            for (int id = 0; id < count; id++)
            {
                string[] lines = Rows(machines[id], fonts[id]);
                // The guest deliberately does not place its own keys in its remote inbox.
                string list = "(" + string.Join(", ", keys.Take(count).Select((k, i) => i == id ? 0 : k)) + ")";
                Require(lines[0] == "LinkCable_basic (v8.0.5)" && lines.Contains($"Players: {count}") &&
                        lines.Contains($"_pID: {id}") && lines.Contains($"_keys: {keys[id]}") && lines.Contains(list),
                        $"P{id + 1} expected {list}; guest={Visible(lines)}");
                checks++;
            }
        }
        Console.WriteLine($"Group Basic ({count} players): {checks}/{4 * count} guest screens, player IDs and peer inputs");
    }

    private static void GroupRaw(string dir, string? bios, int count, bool async)
    {
        var cores = GroupBoot(dir, bios, count, raw: true);
        using var wire = Cable.ConnectGroup(cores);
        GroupFrames(wire, cores, 20);
        int[] fonts = cores.Select(c => TextBase(c, 'S')).ToArray();
        int[] start = Enumerable.Repeat(async ? 9 : 8, count).ToArray();
        GroupFrames(wire, cores, 3, start);
        GroupFrames(wire, cores, 4);
        long before = wire.CompletedTransfers;
        for (int id = count - 1; id >= 1; id--)
        {
            int[] keys = new int[count];
            keys[id] = 2;
            GroupFrames(wire, cores, 2, keys);
            GroupFrames(wire, cores, 2);
            Require(wire.CompletedTransfers == before && !Busy(cores[0]) && Busy(cores[id]), "A child supplied the multiplayer clock");
        }
        var trigger = new int[count];
        trigger[0] = 1;
        GroupFrames(wire, cores, 2, trigger);
        GroupFrames(wire, cores, 71);
        string reply = count == 3 ? "<< [1,1,1,65535]" : "<< [1,1,1,1]";
        Require(wire.CompletedTransfers == before + 1, "Expected exactly one group packet");
        for (int id = 0; id < count; id++)
        {
            string[] lines = Rows(cores[id], fonts[id]);
            Require(lines.Contains(reply) && lines.Contains($"_pID: {id}") && !Busy(cores[id]),
                    $"Raw {count} {(async ? "IRQ" : "polling")} P{id + 1}: {Visible(lines)}");
            for (int lane = 0; lane < 4; lane++)
                Require(cores[id].Peek16(Data + (uint)(2 * lane)) == (lane < count ? 1 : 0xFFFF), "Raw data register mismatch");
        }
        Console.WriteLine($"Group Raw ({count} players, {(async ? "IRQ" : "polling")}): {count}/{count} guest replies; children waited for P1");
    }

    private static GBACore[] GroupFixtures(int n) => Enumerable.Range(0, n).Select(_ => Fixture()).ToArray();

    private static void GroupException<T>(Action attempt) where T : Exception
    {
        try { attempt(); }
        catch (T) { return; }
        throw new InvalidDataException($"Expected {typeof(T).Name}");
    }

    private static void GroupPackets()
    {
        int[,] durations = {
            { 31976, 63427, 94884, 125829 }, { 8378, 16241, 24104, 31457 },
            { 5750, 10998, 16241, 20972 }, { 3140, 5755, 8376, 10486 }
        };
        var machines = GroupFixtures(4);
        var original = (GBACore[])machines.Clone();
        using var wire = Cable.ConnectGroup(original);
        Array.Reverse(original); // Membership belongs to the cable, not the caller's array.
        int successes = 0;
        for (int count = 1; count <= 4; count++)
        for (int rate = 0; rate < 4; rate++)
        {
            ushort[] words = [0, 0xFFFF, (ushort)(0x9A80 + rate), (ushort)(0x7310 + count)];
            for (int id = 0; id < 4; id++)
            {
                var c = machines[id];
                c.Write16(Rcnt, 0x8000);
                c.Write16(Cnt, (ushort)(0x6000 | rate));
                c.Write16(Flags, 0x80);
                if (id != count) c.Write16(Rcnt, 0); // Seats beyond the first gap stay in MULTI.
                c.Write16(Send, words[id]);
                if (id > 0 && id != count) c.Write8(Cnt, (byte)(128 | rate));
            }
            Require(wire.Ready == (count == 4), "All-ready must describe the entire physical chain");
            long before = wire.CompletedTransfers;
            wire.Advance(2000);
            Require(wire.CompletedTransfers == before && !Busy(machines[0]), "A child supplied the clock");
            machines[0].Write8(Cnt, (byte)(128 | rate));
            for (int id = 0; id < 4; id++)
            {
                var c = machines[id];
                c.Write16(Send, (ushort)~words[id]); // Must affect the next transfer, not this one.
                c.Write8(Cnt + 1, (byte)(((id + rate) & 1) == 0 ? 0x60 : 0x20));
            }
            machines[0].Write8(Cnt, (byte)(128 | rate));
            wire.Advance(durations[rate, count - 1] - 1);
            for (int id = 0; id < count; id++)
            {
                var c = machines[id];
                Require(Busy(c) && !SerialIf(c) && c.Read32(Data) == uint.MaxValue && c.Read32(Data + 4) == uint.MaxValue,
                        $"Early data or IRQ at seat {id}, prefix {count}, rate {rate}");
            }
            wire.Advance(1);
            Require(wire.CompletedTransfers == before + 1, "Incorrect number of group transfers");
            for (int id = 0; id < 4; id++)
            {
                var c = machines[id];
                if (id < count)
                {
                    Require((c.Peek16(Cnt) & 0xF0) == id << 4 && SerialIf(c) == (((id + rate) & 1) == 0), "Seat ID or per-seat IRQ");
                    for (int lane = 0; lane < 4; lane++)
                        Require(c.Peek16(Data + 2u * (uint)lane) == (lane < count ? words[lane] : 0xFFFF), "Latched word or vacant slot");
                }
                else if (id > count)
                    Require(Busy(c) && !SerialIf(c) && c.Peek16(Data) == 0xFFFF, "Tail past a gap received a packet");
            }
            successes++;
        }
        foreach (var c in machines) c.Write16(Flags, 128);
        machines[0].Write16(Cnt, 0x6083);
        wire.Advance(300);
        machines[2].Write16(Rcnt, 0x8000);
        long completed = wire.CompletedTransfers;
        wire.Advance(12000);
        Require(wire.CompletedTransfers == completed && machines.All(c => !SerialIf(c)) &&
                (machines[0].Peek16(Cnt) & 0xC0) == 0x40, "Participant cancelled but completion or stale IRQ escaped");
        machines[0].Write16(Cnt, 0x6083); // P1/P2 only; P4 must not abort this prefix.
        machines[3].Write16(Rcnt, 0x8000);
        machines[2].Write16(Rcnt, 0);
        machines[3].Write16(Rcnt, 0);
        wire.Advance(5755);
        Require(wire.CompletedTransfers == completed + 1 && machines[0].Peek16(Data + 4) == 0xFFFF,
                "A change behind the gap altered an in-flight packet");
        machines[0].Write16(Cnt, 0x6083);
        wire.Advance(10486);
        Require(wire.CompletedTransfers == completed + 2 && (machines[3].Peek16(Cnt) & 0x30) == 0x30, "Full chain did not rejoin");
        Require(successes == 16, "Incomplete clock matrix");
        Console.WriteLine("Group packet timing: 16/16 rate/participant combinations; no skipped seats, independent IRQs and clean restart");
    }

    private static void GroupForks(string dir)
    {
        var machines = GroupFixtures(4);
        using var cable = Cable.ConnectGroup(machines);
        ushort[] words = [0x4201, 0x1234, 0x8000, 0xFFFF];
        for (int id = 0; id < 4; id++)
        {
            machines[id].Write16(Send, words[id]);
            machines[id].Write16(Cnt, (ushort)(id == 0 ? 0x6003 : 0x6083));
            machines[id].FramePixels[15 + id] = unchecked((int)(0xFF105A10u + (uint)id));
        }
        string initial = Path.Combine(dir, "original.gbagroup"), after = Path.Combine(dir, "after.gbagroup");
        string replay = Path.Combine(dir, "replay.gbagroup");
        int phases = 0;
        void Fork(string name, Action<GBACore[], Cable> next)
        {
            cable.SaveGroupState(initial);
            next(machines, cable);
            cable.SaveGroupState(after);
            var fresh = GroupFixtures(4);
            using var other = Cable.ConnectGroup(fresh);
            other.LoadGroupState(initial);
            other.SaveGroupState(replay);
            MatchFile(initial, replay, name + " immediately after loading");
            next(fresh, other);
            other.SaveGroupState(replay);
            MatchFile(after, replay, name + " after continuation");
            phases++;
        }
        Fork("children armed", (c, w) =>
        {
            w.Advance(50000);
            Require(w.CompletedTransfers == 0 && !Busy(c[0]) && c.Skip(1).All(Busy), "Lost child-only wait");
            c[0].Write16(Cnt, 0x6083);
            for (int i = 0; i < 4; i++) c[i].Write16(Send, (ushort)(0x5000 + i));
            w.Advance(10484);
        });
        Fork("in flight, SEND rewritten", (c, w) =>
        {
            const uint branch = 0x02000100;
            c[2].CPSR = 0x1F;
            c[2].set_R(15, branch);
            c[2].Write32(branch, 0xEAFFFFFE); // One ARM branch crosses the finish while the three halted CPUs have not.
            c[2].IsHalted = false;
            w.Advance(1);
            Require(c[2].TotalCycles > c[0].TotalCycles && w.CompletedTransfers == 0 && c.All(Busy), "Did not split the endpoint deadlines");
        });
        Fork("P3 already past its deadline", (c, w) =>
        {
            Require(c.All(machine => !SerialIf(machine)), "Participant completed without all peers");
            w.Advance(1);
            Require(w.CompletedTransfers == 1 && c.All(SerialIf), "Last endpoint did not release all four");
            foreach (var endpoint in c)
            for (int lane = 0; lane < 4; lane++)
                Require(endpoint.Peek16(Data + (uint)lane * 2) == words[lane], "Rewind resampled the overwritten SEND");
        });
        Fork("completed with IRQ pending", (c, w) =>
        {
            foreach (var endpoint in c) endpoint.Write16(Flags, 128);
            w.Advance(10486);
            Require(w.CompletedTransfers == 1 && c.All(endpoint => !SerialIf(endpoint)), "Duplicate completion");
        });
        machines[1].Write8(Io + 0x301, 0x80); // P2 in BIOS-domain STOP; P3/P4 are still attached beyond it.
        long frozen = machines[1].TotalCycles;
        cable.Advance(40000);
        machines[0].Write16(Cnt, 0x6083);
        cable.Advance(300);
        Fork("P2 stopped, P1 transmitting alone", (c, w) =>
        {
            Require(c[1].IsStopped && c[1].TotalCycles == frozen && !w.Ready, "Lost frozen group peer");
            w.Advance(2839);
            Require(w.CompletedTransfers == 1 && Busy(c[0]), "Early one-player completion");
            w.Advance(1);
            Require(w.CompletedTransfers == 2 && c[0].Peek16(Data) == 0x5000 && c[0].Peek16(Data + 2) == 0xFFFF &&
                    !SerialIf(c[2]) && !SerialIf(c[3]) && c[1].TotalCycles == frozen, "STOP peer or its tail sent data");
        });
        Require(phases == 5, "Incomplete replay coverage");
        Console.WriteLine("Group checkpoints: 5/5 phases byte-identical, including split deadlines and a stopped middle seat");
    }

    private static void GroupGuards(string dir, string inputs, string? bios)
    {
        string good = Path.Combine(dir, "game.gbagroup"), before = Path.Combine(dir, "before.gbagroup");
        string after = Path.Combine(dir, "actual.gbagroup"), wrong = Path.Combine(dir, "invalid.gbagroup");
        var machines = GroupBoot(inputs, bios, 4);
        using var wire = Cable.ConnectGroup(machines);
        GroupFrames(wire, machines, 35);
        wire.SaveGroupState(good);
        GroupFrames(wire, machines, 6, 32, 1, 256, 8);
        wire.SaveGroupState(before);
        GroupException<InvalidOperationException>(() => wire.SavePairState(Path.Combine(dir, "partial.gbalink")));
        GroupException<InvalidOperationException>(() => machines[3].SaveState(Path.Combine(dir, "partial.st1")));
        GroupException<InvalidOperationException>(() => machines[3].ResetCore());
        GroupException<InvalidOperationException>(() => GBACore.JoyBusHost.Connect(machines[3]));
        GroupException<ArgumentException>(() => wire.SaveGroupState(Path.Combine(dir, "game.sav")));
        var bytes = File.ReadAllBytes(good);
        File.WriteAllBytes(wrong, bytes[..(bytes.Length / 2)]);
        Require(Rejected(() => wire.LoadGroupState(wrong)), "Truncated group accepted");
        bytes[^48] ^= 1;
        File.WriteAllBytes(wrong, bytes);
        Require(Rejected(() => wire.LoadGroupState(wrong)), "Damaged last seat accepted");
        wire.SaveGroupState(after);
        MatchFile(before, after, "failed loads leave all four machines unchanged");
        var free = Fixture();
        GroupException<ArgumentException>(() => Cable.ConnectGroup(free, free, free));
        GroupException<InvalidOperationException>(() => Cable.ConnectGroup(free, Fixture(), machines[3]));
        using (var gpio = GBACore.GpioLink.Loopback(free)) { } // Earlier failed attach did not take over the first seat.
        var others = GroupBoot(inputs, bios, 3);
        using (var three = Cable.ConnectGroup(others))
        {
            Require(Rejected(() => three.LoadGroupState(good)), "Different player count accepted");
        }
        var mixed = others.Append(Verified(inputs, "LinkRawCable_demo.gba", RawHash, bios)).ToArray();
        using (var four = Cable.ConnectGroup(mixed))
        {
            GroupFrames(four, mixed, 3);
            four.SaveGroupState(before);
            Require(Rejected(() => four.LoadGroupState(good)), "Wrong P4 ROM accepted");
            four.SaveGroupState(after);
            MatchFile(before, after, "wrong P4 does not rewind P1-P3");
        }
        using (var pair = Cable.Connect(others[0], others[1]))
        {
            string two = Path.Combine(dir, "pair.gbalink");
            pair.SavePairState(two);
            Require(BitConverter.ToInt32(File.ReadAllBytes(two), 8) == 1 && Rejected(() => wire.LoadGroupState(two)) &&
                    Rejected(() => pair.LoadPairState(good)), "Two-player format not isolated");
        }
        Console.WriteLine("Group state guards: damaged data, wrong count, wrong P4 ROM, duplicate ports and partial saves rejected");
    }

    private static void GroupReplayGame(string dir, string inputs, string? bios)
    {
        var a = GroupBoot(inputs, bios, 4);
        using var original = Cable.ConnectGroup(a);
        GroupFrames(original, a, 35);
        GroupFrames(original, a, 8, 1, 2, 4, 8);
        foreach (var c in a) c.RenderFrame();
        original.Advance(307);
        string at = Path.Combine(dir, "live.gbagroup"), expected = Path.Combine(dir, "ref.gbagroup"), actual = Path.Combine(dir, "new.gbagroup");
        original.SaveGroupState(at);
        var b = GroupBoot(inputs, bios, 4);
        using var restored = Cable.ConnectGroup(b);
        restored.LoadGroupState(at);
        foreach (var c in a) c.APU.WaveProvider.ClearBuffer();
        for (int frame = 0; frame < 18; frame++)
        {
            for (int i = 0; i < 4; i++)
                a[i].KeyState = b[i].KeyState = (ushort)(0x3FF ^ (frame < 9 ? (1 << (i + 2)) : (1 << i)));
            int left = original.Advance(FrameClocks, true), right = restored.Advance(FrameClocks, true);
            Require(left == 15 && right == 15 && original.CompletedTransfers == restored.CompletedTransfers, "Missing group VBlank or packet");
            for (int i = 0; i < 4; i++)
                Require(Observe(a[i]) == Observe(b[i]) && a[i].Peek16(Data + 4) == b[i].Peek16(Data + 4) &&
                        a[i].Peek16(Data + 6) == b[i].Peek16(Data + 6), $"Guest replay differs on frame {frame}, seat {i}");
        }
        original.SaveGroupState(expected);
        restored.SaveGroupState(actual);
        MatchFile(expected, actual, "four live LinkCable guests after replay");
        Console.WriteLine("Group guest replay: 18/18 four-screen frames, clocks, registers, PCM and final group file identical");
    }

    private static void GroupInputs()
    {
        var source = new SampleReader();
        var input = new LocalPlayerInput(source, 4);
        var seats = Enum.GetValues<LocalPlayerInput.Seat>();
        Require(seats.Length == 4, "Missing input seats");
        for (int i = 0; i < 4; i++) source.Ports[i] = Pad();
        input.EnableInput(true);
        input.Poll(0);
        ushort[] buttons = [0x1000, 0x2000, 0x10, 0x100];
        for (int i = 0; i < 4; i++) source.Ports[i] = Pad(buttons[i]);
        input.Poll(16);
        int[] Read() => seats.Select(seat => input.Pins(seat) ^ 1023).ToArray();
        Require(Read().SequenceEqual(new[] { 1, 2, 8, 512 }), "Four independent pad maps");
        input.KeyChange(seats[2], 64, true);
        input.Assign(seats[0], 3);
        Require(Read().SequenceEqual(new[] { 0, 2, 72, 0 }) && input.SlotFor(seats[3]) == 0, "Pad swap crossed an uninvolved seat");
        input.Poll(32);
        Require(Read().SequenceEqual(new[] { 0, 2, 72, 0 }), "Held buttons leaked after swap");
        input.Assign(seats[2], -1);
        source.Ports[1] = default;
        input.Poll(48);
        Require(Read().SequenceEqual(new[] { 0, 0, 64, 0 }), "Disconnect or keyboard-only seat changed unrelated pins");
        input.RotatePads();
        Require(seats.Select(input.SlotFor).SequenceEqual(new[] { 1, -1, 0, 3 }) && Read()[2] == 64,
                "Rotation lost a keyboard hold or duplicated a pad");
        input.EnableInput(false);
        Require(Read().All(x => x == 0), "Group focus hold");
        Console.WriteLine("Group input: four independent slots, held swap, keyboard-only and unplug PASS (synthetic samples)");
    }

    internal static int RunGroupLink(string[] args)
    {
        if (args.Length is < 2 or > 3 || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine(GroupUsage);
            return 2;
        }
        string scratch = Path.Combine("TestResults", $"group-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            string? bios = args.Length == 3 ? args[2] : null;
            GroupPackets();
            GroupForks(scratch);
            GroupInputs();
            LinkAudioChecks.GroupRouting(scratch);
            foreach (int count in new[] { 3, 4 })
            {
                GroupBasic(args[1], bios, count);
                GroupRaw(args[1], bios, count, false);
                GroupRaw(args[1], bios, count, true);
            }
            GroupReplayGame(scratch, args[1], bios);
            GroupGuards(scratch, args[1], bios);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally { Directory.Delete(scratch, true); }
    }
}
