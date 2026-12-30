using System.Buffers.Binary;
using System.Globalization;
using WinFormsApp1;
using Host = WinFormsApp1.GBACore.JoyBusHost;

internal static partial class MultiplayerChecks
{
    internal const string JoyUsage = "HeadlessTest --joybus <LinkCube_demo.gba> [16 KiB BIOS]";
    private const string JoyRomHash = "E2717B49F3B886B6E5B3EF2D346E8ECD5D535C4378750C00FEB05CC82057E815";
    private const uint JoyCnt = Io + 0x140, JoyRecv = Io + 0x150, JoyTx = Io + 0x154, JoyStat = Io + 0x158;
    private const ushort SioIrq = 0x80;

    private static byte[] JoyWrite(uint value)
    {
        byte[] request = [0x15, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(1), value);
        return request;
    }

    private static void Reply(Host host, byte[] request, params byte[] expected)
    {
        var actual = host.Exchange(request);
        Require(actual.SequenceEqual(expected), $"{Convert.ToHexString(request)}: expected {Convert.ToHexString(expected)}, got {Convert.ToHexString(actual)}");
    }

    private static uint JoyRead(Host host)
    {
        byte[] reply = host.Exchange([0x14]);
        Require(reply.Length == 5, "Invalid JoyBus data reply length");
        return BinaryPrimitives.ReadUInt32LittleEndian(reply);
    }

    private static void RejectJoy<T>(Action run, string why) where T : Exception
    {
        try { run(); }
        catch (T) { return; }
        throw new InvalidDataException(why);
    }

    private static void JoyRegisters()
    {
        var c = Fixture();
        using var host = Host.Connect(c);
        long clock = c.TotalCycles;
        Reply(host, [0]); // RCNT not selected
        Require(!host.Ready && c.Peek16(JoyCnt) == 0 && (c.Peek16(Flags) & SioIrq) == 0, "Host selected the guest's mode");
        c.Write16(Rcnt, 0xC000);
        Require(host.Ready, "JoyBus selection");
        c.Write32(JoyStat, uint.MaxValue);
        Require(c.Read32(JoyStat) == 0x30 && c.Read8(JoyStat + 1) == 0, "GP status / unused lanes");
        c.Write16(JoyCnt, 0xFFFF);
        Require(c.Read32(JoyCnt) == 0x40 && c.Read16(JoyCnt + 2) == 0, "JOYCNT writable mask");
        Reply(host, [0], 0, 4, 0x30);
        Require(c.Peek16(JoyCnt) == 0x40 && !SerialIf(c), "Status poll caused an interrupt");

        c.Write8(JoyTx, 0x67);
        c.Write8(JoyTx + 1, 0x45);
        c.Write16(JoyTx + 2, 0x0123);
        Require(c.Read32(JoyTx) == 0x01234567 && c.Peek16(JoyStat) == 0x38 && !SerialIf(c), "TX byte lanes or spurious local interrupt");
        Reply(host, [0], 0, 4, 0x38);
        Reply(host, [0x14], 0x67, 0x45, 0x23, 0x01, 0x38);
        Require(c.Peek16(JoyStat) == 0x30 && c.Peek16(JoyCnt) == 0x44 && SerialIf(c), "Host read did not consume TX");
        Reply(host, [0x14], 0x67, 0x45, 0x23, 0x01, 0x30); // latch retained, ready already cleared
        c.Write8(JoyCnt + 1, 0xFF);
        c.Write16(JoyStat, 0xFF0A);
        Require(c.Peek16(JoyCnt) == 0x44 && c.Peek16(JoyStat) == 0, "Read-only status/upper lane");
        c.Write16(Flags, SioIrq);
        Require(c.Peek16(JoyCnt) == 0x44 && !SerialIf(c), "IF W1C acknowledged the wrong register");
        c.Write8(JoyCnt, 0x44);
        Require(c.Peek16(JoyCnt) == 0x40, "JOYCNT W1C");

        c.Write32(JoyTx, 0x89ABCDEF);
        Reply(host, JoyWrite(0x10325476), 0x0A);
        Require(c.Peek16(JoyRecv) == 0x5476 && c.Peek16(JoyRecv + 2) == 0x1032 &&
                c.Peek16(JoyStat) == 0x0A && c.Peek16(JoyCnt) == 0x42, "Peek consumed RX or lost TX-ready");
        for (int i = 0; i < 4; i++)
        {
            Reply(host, JoyWrite(0x10325476), 0x0A);
            Require(c.Read8(JoyRecv + (uint)i) == (byte)(0x10325476u >> (8 * i)), "RX byte order");
            Require(c.Peek16(JoyStat) == 8 && c.Peek16(JoyCnt) == 0x42, "Read of an RX lane changed a completion flag");
        }
        Reply(host, JoyWrite(0x456789AB), 0x0A);
        Require(c.Read16(JoyRecv + 2) == 0x4567 && c.Peek16(JoyStat) == 8, "High halfword did not consume unread flag");
        Reply(host, JoyWrite(0xFFFFFFFF), 0x0A);
        Reply(host, JoyWrite(0xA5010000), 0x0A);
        Require(c.Read32(JoyRecv) == 0xA5010000 && c.Peek16(JoyStat) == 8, "Mailbox should retain latest word, not queue or concatenate");
        Reply(host, [0x14], 0xEF, 0xCD, 0xAB, 0x89, 8);
        Reply(host, [0xFF], 0, 4, 0);
        Require(c.Peek16(JoyCnt) == 0x47 && SerialIf(c) && c.Peek16(JoyTx) == 0xCDEF, "Reset is a bus event, not a core reset");
        c.Write16(JoyCnt, 0x42);
        Require(c.Peek16(JoyCnt) == 0x45 && SerialIf(c), "Selective W1C erased unrelated events or IF");
        c.Write8(JoyCnt, 5);
        c.Write16(Flags, SioIrq);
        Reply(host, [0xFF], 0, 4, 0);
        Require(c.Peek16(JoyCnt) == 1 && !SerialIf(c), "Reset with local IRQ disabled");
        c.Write16(JoyCnt, 0x40);
        Require(c.Peek16(JoyCnt) == 0x41 && !SerialIf(c), "Enabling IRQ replayed an old command");
        c.Write16(JoyCnt, 0x41);
        c.Write32(JoyRecv, 0x1234ABCD);
        Require(c.Read32(JoyRecv) == 0x1234ABCD && c.Peek16(JoyStat) == 0 && c.Peek16(JoyCnt) == 0x40, "Local RX write fabricated a host event");
        Require(c.TotalCycles == clock, "Host transaction executed the guest CPU");
        Console.WriteLine("JoyBus registers: 4/4 commands, wire byte order, mailbox lanes, W1C and independent IF PASS");
    }

    private static void JoyBoundaries(string dir)
    {
        var c = Fixture();
        using var host = Host.Connect(c);
        c.Write16(Rcnt, 0xC000);
        c.Write16(JoyCnt, 0x40);
        c.Write32(JoyTx, 0xF10AB595);
        Reply(host, JoyWrite(0xDEAD1200), 0x0A);
        c.Write16(Flags, SioIrq);
        string before = Path.Combine(dir, "unchanged-a.state"), after = Path.Combine(dir, "unchanged-b.state");
        c.SaveState(before);
        Reply(host, [0x94]);
        foreach (byte[] invalid in new byte[][] { [], [0, 1], [0x14, 0], [0xFF, 0], [0x15], [0x15, 1, 2, 3], [0x15, 1, 2, 3, 4, 5] })
            RejectJoy<ArgumentException>(() => host.Exchange(invalid), "Invalid packet accepted");
        RejectJoy<InvalidOperationException>(() => Host.Connect(c), "Duplicate JoyBus master");
        RejectJoy<InvalidOperationException>(() => GBACore.GpioLink.Loopback(c), "Second GPIO plug");
        var spare = Fixture();
        foreach (var connect in new Func<GBACore, GBACore, GBACore.MultiplayerCable>[] {
            GBACore.MultiplayerCable.Connect, GBACore.MultiplayerCable.ConnectNormal, GBACore.MultiplayerCable.ConnectUart })
        {
            RejectJoy<InvalidOperationException>(() => connect(spare, c), "Second pair cable");
        }
        RejectJoy<InvalidOperationException>(c.ResetCore, "Unexpected reset of live JoyBus device");
        RejectJoy<InvalidOperationException>(c.ClearBIOS, "Unexpected firmware change");
        c.SaveState(after);
        MatchFile(before, after, "rejected or unknown host packets");
        c.Write16(Rcnt, 0x8000);
        Reply(host, JoyWrite(9));
        Require(!host.Ready && !SerialIf(c) && c.Peek16(JoyRecv + 2) == 0xDEAD, "Command reached GPIO device");
        c.Write16(Rcnt, 0xC000);
        c.Write16(JoyCnt, 0x47);
        c.Write16(Io + 0x200, SioIrq);
        c.Write16(Io + 0x208, 0);
        c.CPSR = 0x1F;
        c.set_R(15, 0x03000100);
        c.Write32(0x03000100, 0xEAFFFFFE); // safe instruction on wake
        c.IsHalted = true;
        Reply(host, [0], 0, 4, 0x0A);
        c.StepCycle();
        Require(c.IsHalted && !SerialIf(c), "Poll woke HALT");
        Reply(host, [0xFF], 0, 4, 0x0A);
        c.StepCycle();
        Require(!c.IsHalted && SerialIf(c), "Enabled JoyBus event did not release HALT with IME clear");
        c.Write16(Flags, SioIrq);
        c.Write16(JoyCnt, 0x47);
        c.Write8(Io + 0x301, 0x80); // fixture still has BIOS-domain HALTCNT access
        long frozen = c.TotalCycles;
        Require(c.IsStopped && !host.Ready, "Fixture did not reach STOP");
        Reply(host, [0xFF]);
        Reply(host, JoyWrite(0));
        c.StepCycle(true);
        Require(c.IsStopped && c.TotalCycles == frozen && !SerialIf(c) && c.Peek16(JoyCnt) == 0x40, "Stopped endpoint manufactured a reply/IRQ");
        host.Dispose();
        host.Dispose();
        RejectJoy<ObjectDisposedException>(() => host.Exchange([0]), "Detached host still active");
        using var gpio = GBACore.GpioLink.Loopback(c);
        RejectJoy<InvalidOperationException>(() => Host.Connect(c), "JoyBus stole GPIO endpoint");
        gpio.Dispose();
        using var multi = GBACore.MultiplayerCable.Connect(c, spare);
        RejectJoy<InvalidOperationException>(() => Host.Connect(spare), "JoyBus stole paired endpoint");
        Console.WriteLine("JoyBus guards: invalid packets unchanged, exclusive plug, mode gate, HALT and STOP PASS");
    }

    private static GBACore JoyRom(string rom, string? bios)
    {
        string full = Path.GetFullPath(rom);
        return Verified(Path.GetDirectoryName(full)!, Path.GetFileName(full), JoyRomHash, bios);
    }

    private static uint[] ReceivedValues(GBACore c, int font)
    {
        var rows = Rows(c, font);
        int start = Array.IndexOf(rows, "Received:");
        if (start < 0) throw new InvalidDataException("Missing received word list: " + Visible(rows));
        string values = string.Concat(rows.Skip(start + 1)).Replace(" ", "");
        return values.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => uint.Parse(x, CultureInfo.InvariantCulture)).ToArray();
    }

    private static void GbaPress(GBACore c, int key)
    {
        HardwareChecks.Advance(c, 3, key);
        HardwareChecks.Advance(c, 3);
    }

    private static void LinkCubeGuest(string rom, string? bios)
    {
        var c = JoyRom(rom, bios);
        using var host = Host.Connect(c);
        HardwareChecks.Advance(c, 20);
        int font = TextBase(c, 'L');
        Require(host.Ready && c.Peek16(JoyCnt) == 0x40 && Rows(c, font).Contains("LinkCube_demo (v8.0.5)"), "Original ROM did not enable JoyBus IRQ");
        Reply(host, [0], 0, 4, 0);
        uint[] values = [0x12345678, 0x89ABCDEF, 0, uint.MaxValue];
        for (int i = 0; i < values.Length; i++)
        {
            Reply(host, JoyWrite(values[i]), 2);
            Require((c.Peek16(JoyCnt) & 2) != 0 && SerialIf(c), "Guest receive completion missing");
            HardwareChecks.Advance(c, 4);
            Require(ReceivedValues(c, font).SequenceEqual(values.Take(i + 1)) &&
                    c.Peek16(JoyCnt) == 0x40 && c.Peek16(JoyStat) == 0, "Guest screen or ISR ack after WRITE: " + Visible(Rows(c, font)));
        }
        GbaPress(c, 1);
        GbaPress(c, 512);
        var pending = Rows(c, font);
        Require(pending.Contains("Last sent: 1025") && pending.Contains("(pending = 2)"), "Guest buttons did not fill its queue");
        Reply(host, [0x14], 0, 0, 0, 0, 0); // ISR prepares the first word only after this initial read
        HardwareChecks.Advance(c, 4);
        Require(Rows(c, font).Contains("(pending = 1)"), "Initial read did not invoke guest send ISR");
        Reply(host, [0], 0, 4, 8);
        Require(JoyRead(host) == 1, "First guest word out of order");
        HardwareChecks.Advance(c, 4);
        Require(JoyRead(host) == 1025, "Second guest word out of order");
        HardwareChecks.Advance(c, 4);
        Require(Rows(c, font).Contains("(pending = 0)"), "Guest queue did not drain");
        GbaPress(c, 1);
        Reply(host, [0xFF], 0, 4, 8);
        HardwareChecks.Advance(c, 3);
        var reset = Rows(c, font);
        Require(reset[0].Contains("!RESET!") && reset.Contains("Last sent: 0") && reset.Contains("(pending = 0)"), "Guest did not handle bus reset");
        HardwareChecks.Advance(c, 64);
        Require(!Rows(c, font)[0].Contains("!RESET!") && ReceivedValues(c, font).SequenceEqual(values), "Bus reset restarted the ROM");
        GbaPress(c, 2);
        Require(ReceivedValues(c, font).Length == 0, "Guest clear button");
        host.Exchange(JoyWrite(42));
        HardwareChecks.Advance(c, 4);
        Require(ReceivedValues(c, font).SequenceEqual(new uint[] { 42 }), "No data after reset");
        Console.WriteLine("LinkCube guest: 4/4 written words displayed; priming read, 1, 1025, reset and clear PASS");
    }

    private static void JoyCheckpoints(string rom, string? bios, string dir)
    {
        var c = JoyRom(rom, bios);
        using var host = Host.Connect(c);
        HardwareChecks.Advance(c, 18);
        int font = TextBase(c, 'L');
        GbaPress(c, 512);
        string slot = Path.Combine(dir, "command.state"), after = Path.Combine(dir, "after.state"), replay = Path.Combine(dir, "replay.state");
        void Fork(string name, Action<GBACore, Host> next)
        {
            c.SaveState(slot);
            next(c, host);
            c.SaveState(after);
            var other = JoyRom(rom, bios);
            using var fresh = Host.Connect(other);
            other.LoadState(slot);
            other.SaveState(replay);
            MatchFile(slot, replay, name + " initial");
            next(other, fresh);
            other.SaveState(replay);
            MatchFile(after, replay, name + " continued");
        }
        Reply(host, JoyWrite(0xFFFFFFFF), 2);
        Fork("host WRITE before guest ISR", (g, h) =>
        {
            Require(SerialIf(g) && g.Peek16(JoyStat) == 2 && g.Peek16(JoyCnt) == 0x42, "Pending RX state");
            HardwareChecks.Advance(g, 4);
            Require(ReceivedValues(g, font).SequenceEqual(new uint[] { uint.MaxValue }), "Missing/doubled restored word");
            Require(JoyRead(h) == 0, "Initial read was not empty");
            HardwareChecks.Advance(g, 4);
        });
        Fork("guest TX word staged", (g, h) =>
        {
            Reply(h, [0x14], 0, 4, 0, 0, 8); // guest's L-generated 1024
            Require(g.Peek16(JoyCnt) == 0x44 && g.Peek16(JoyStat) == 0 && SerialIf(g), "Pending TX state");
        });
        Fork("READ done before guest ISR", (g, h) =>
        {
            HardwareChecks.Advance(g, 5);
            Require(g.Peek16(JoyCnt) == 0x40 && JoyRead(h) == 0 && Rows(g, font).Contains("(pending = 0)"), "Restored host read fired twice");
            HardwareChecks.Advance(g, 3);
        });
        Console.WriteLine("JoyBus solo-slot replay: 3/3 mailbox/IRQ boundaries, fresh core and final files byte-identical");
    }

    internal static int RunJoyBus(string[] args)
    {
        if (args.Length is < 2 or > 3 || !File.Exists(args[1]))
        {
            Console.Error.WriteLine(JoyUsage);
            return 2;
        }
        string dir = Path.Combine("TestResults", $"joybus-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string? bios = args.Length == 3 ? args[2] : null;
            JoyRegisters();
            JoyBoundaries(dir);
            LinkCubeGuest(args[1], bios);
            JoyCheckpoints(args[1], bios, dir);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally { Directory.Delete(dir, true); }
    }
}
