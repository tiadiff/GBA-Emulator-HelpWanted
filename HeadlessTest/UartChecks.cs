using System.Text;
using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;

internal static partial class MultiplayerChecks
{
    internal const string UartUsage = "HeadlessTest --uart <LinkUART_demo.gba> [16 KiB BIOS] | --write-uart-postcard <new ROM>";
    private const string UartHash = "8EA65B450C8A1B0598395EA634413EAB56856984CF8743F61A7563CEBA7ED50A";

    private const int CpuHz = 16777216;
    private const ushort UartTx = 0x0400, UartRx = 0x0800, UartIen = 0x4000, Fifo = 0x0100;
    private static readonly int[] Baud = [9600, 38400, 57600, 115200];
    private static int AtHalfBit(int n, int baud) => (int)(((long)n * CpuHz + 2 * baud - 1) / (2 * baud));
    private static ushort Format(int rate, int bits = 8, int parity = 0, int flags = 0) =>
        (ushort)(0x3000 | rate | (bits == 8 ? 0x80 : 0) | (parity == 0 ? 0 : 0x200) | (parity == 2 ? 8 : 0) | flags);

    // Construct the wire image independently from the emulator's shifter.
    private static int[] Bits(int value, int width, int parity)
    {
        var data = Enumerable.Range(0, width).Select(bit => (value >> bit) & 1).ToList();
        var line = new List<int> { 0 }; // start space
        line.AddRange(data);
        if (parity != 0) line.Add((data.Sum() + (parity == 2 ? 1 : 0)) % 2);
        line.Add(1); // stop mark
        return line.ToArray();
    }

    private static void UartFormats()
    {
        var a = Fixture();
        var b = Fixture();
        using var wire = Cable.ConnectUart(a, b);
        int cases = 0;
        foreach (int width in new[] { 7, 8 })
        foreach (int parity in new[] { 0, 1, 2 })
        for (int rate = 0; rate < Baud.Length; rate++)
        {
            ushort ctrl = Format(rate, width, parity, UartTx | UartRx);
            a.Write16(Cnt, ctrl);
            b.Write16(Cnt, (ushort)(ctrl | UartIen));
            a.Write16(Flags, 128);
            b.Write16(Flags, 128);
            Require(wire.Ready && (a.Peek16(Cnt) & 0x70) == 0x20 && (a.Peek16(Rcnt) & 15) == 12, "Idle UART status or crossed CTS");
            byte outA = (byte)(0xD3 ^ rate), outB = (byte)(0x6A ^ (parity << 1));
            int mask = (1 << width) - 1;
            int[] sentA = Bits(outA, width, parity), sentB = Bits(outB, width, parity);
            long startCount = wire.CompletedTransfers;
            a.Write16(Send, (ushort)(0xFB00 | outA));
            b.Write8(Send + 1, 0x80); // unconnected lane must not start a character
            b.Write8(Send, outB);
            Require((a.Peek16(Rcnt) & 12) == 0 && (b.Peek16(Rcnt) & 12) == 0 &&
                    (a.Peek16(Cnt) & 0x30) == 0x30 && !SerialIf(b), "Start bit, direct TX-full or early IRQ");
            int elapsed = 0, baud = Baud[rate];
            for (int bit = 0; bit < sentA.Length; bit++)
            {
                int sampleAt = AtHalfBit(2 * bit + 1, baud);
                wire.Advance(sampleAt - elapsed - 1);
                Require(!SerialIf(b) && (b.Peek16(Cnt) & 0x20) != 0, "Received the stop bit too early");
                wire.Advance(1);
                elapsed = sampleAt;
                int pins = sentA[bit] * 8 + sentB[bit] * 4;
                Require((a.Peek16(Rcnt) & 12) == pins &&
                        (b.Peek16(Rcnt) & 12) == sentB[bit] * 8 + sentA[bit] * 4,
                        $"UART pins {width} bit, parity {parity}, baud {baud}, bit {bit}");
                if (bit == sentA.Length - 1)
                {
                    Require(SerialIf(b) && !SerialIf(a) && (b.Peek16(Cnt) & 0x70) == 0x10, "RX interrupt or independent enable");
                    Require(a.Peek16(Send) == (outB & mask) && b.Peek16(Send) == (outA & mask) &&
                            b.Read8(Send + 1) == 0 && b.Peek16(Send) == (outA & mask), "Debugger or upper lane consumed RX");
                    Require(a.Read16(Send) == (outB & mask) && b.Read8(Send) == (outA & mask) &&
                            (b.Peek16(Cnt) & 0x20) != 0, "Actual guest read did not consume exactly one character");
                    b.Write16(Flags, 128);
                }
            }
            int endAt = AtHalfBit(2 * sentA.Length, baud);
            wire.Advance(endAt - elapsed - 1);
            Require(wire.CompletedTransfers == startCount && !SerialIf(b) && (b.Peek16(Cnt) & 16) != 0, "Early TX completion");
            wire.Advance(1);
            Require(wire.CompletedTransfers == startCount + 2 && SerialIf(b) && !SerialIf(a) && (b.Peek16(Cnt) & 0x70) == 0x20,
                    "TX deadline, serial IRQ, or status incorrect");
            cases++;
        }
        Require(cases == 24, "Incomplete format matrix");
        Console.WriteLine("UART framing: 24/24 full-duplex formats, LSB-first pins, RX and TX deadlines");
    }

    private static void UartQueues()
    {
        var a = Fixture();
        var b = Fixture();
        using var wire = Cable.ConnectUart(a, b);
        ushort tx = Format(3, flags: UartTx | Fifo | UartIen | 4);
        ushort rx = Format(3, flags: UartRx | Fifo | UartIen);
        b.Write16(Cnt, Format(3)); // CTS high: not receiving
        a.Write16(Cnt, tx);
        byte[] burst = [0x41, 0x72, 0x00, 0xFF, 0x5E];
        foreach (byte value in burst.Take(4)) a.Write8(Send, value);
        a.Write8(Send, 0xCC); // FIFO already full
        wire.Advance(30000);
        Require((a.Peek16(Cnt) & 0x10) != 0 && wire.CompletedTransfers == 0 && !SerialIf(a) && (a.Peek16(Rcnt) & 1) != 0, "CTS failed to block");
        b.Write16(Cnt, rx);
        Require((a.Peek16(Cnt) & 0x10) == 0 && (a.Peek16(Rcnt) & 1) == 0, "First byte not transferred to shifter");
        a.Write8(Send, burst[4]); // one in flight + four queued
        int firstThree = AtHalfBit(60, Baud[3]);
        wire.Advance(firstThree);
        Require(wire.CompletedTransfers == 3 && !SerialIf(b) && !SerialIf(a) && b.Peek16(Send) == burst[0], "Incorrect FIFO threshold / order");
        wire.Advance(AtHalfBit(80, Baud[3]) - firstThree);
        Require(wire.CompletedTransfers == 4 && SerialIf(b) && !SerialIf(a) && (a.Peek16(Rcnt) & 1) != 0, "Full RX FIFO did not deassert CTS");
        b.Write16(Flags, 128);
        wire.Advance(30000);
        Require(wire.CompletedTransfers == 4 && !SerialIf(b) && b.Read8(Send + 1) == 0, "Stalled UART generated a byte or an unsolicited interrupt");
        uint access = b.Read32(Cnt); // status first, then pop the one low data byte
        Require((access >> 16) == burst[0] && (access & 0x20) == 0 && SerialIf(a) && !SerialIf(b), "Word read or send FIFO-empty IRQ");
        a.Write16(Flags, 128);
        wire.Advance(AtHalfBit(20, Baud[3]));
        Require(wire.CompletedTransfers == 5 && !SerialIf(a) && SerialIf(b), "FIFO vs non-FIFO interrupt policy");
        foreach (byte value in burst.Skip(1))
            Require(b.Peek16(Send) == value && b.Read8(Send) == value, "FIFO order");
        Require((b.Peek16(Cnt) & 0x20) != 0, "RX empty flag not set");
        a.Write16(Cnt, (ushort)(tx & ~4)); // blind sender: no flow control
        foreach (byte value in burst) a.Write8(Send, value);
        wire.Advance(AtHalfBit(100, Baud[3]));
        Require((b.Peek16(Cnt) & 64) != 0 && (b.Peek16(Cnt) & 64) != 0, "Overrun missing or peek acknowledged it");
        b.Read8(Cnt + 1);
        Require((b.Read8(Cnt) & 64) != 0 && (b.Peek16(Cnt) & 64) == 0 && SerialIf(b), "Read-to-clear error or W1C IF independence");
        foreach (byte value in burst.Take(4)) Require(b.Read8(Send) == value, "Overrun replaced an older unread byte");
        Require((b.Peek16(Cnt) & 0x20) != 0, "Overrun retained a fifth byte");
        // A FIFO-disabled transition clears both pending queues; disabled TX and an
        // idle link are not an interrupt source just for passing time.
        b.Write16(Cnt, Format(3, flags: UartRx | Fifo | UartIen));
        a.Write8(Send, 0x31);
        a.Write8(Send, 0x32);
        wire.Advance(AtHalfBit(40, Baud[3]));
        b.Write8(Cnt + 1, 0x78);
        b.Write16(Flags, 128);
        wire.Advance(20000);
        Require((b.Peek16(Cnt) & 0x20) != 0 && !SerialIf(b), "FIFO disable failed to reset or idle IRQ storm");
        Console.WriteLine("UART flow: four-byte FIFOs plus shifter, CTS backpressure, threshold IRQs and overrun PASS");
    }

    private static void UartErrors()
    {
        var a = Fixture();
        var b = Fixture();
        using var wire = Cable.ConnectUart(a, b);
        void FailedFrame(ushort sender, ushort receiver, byte value, string name)
        {
            a.Write16(Rcnt, 0x8000);
            b.Write16(Rcnt, 0x8000);
            a.Write16(Rcnt, 0);
            b.Write16(Rcnt, 0);
            a.Write16(Cnt, sender);
            b.Write16(Cnt, receiver);
            b.Write16(Flags, 128);
            a.Write8(Send, value);
            wire.Advance(22000);
            Require(SerialIf(b) && (b.Peek16(Cnt) & 0x60) == 0x60 && (b.Read16(Cnt) & 64) != 0 && (b.Peek16(Cnt) & 64) == 0,
                    $"{name}: invalid frame accepted or error not latched");
        }
        FailedFrame(Format(0, parity: 1, flags: UartTx), Format(0, parity: 2, flags: UartRx | UartIen), 0xC3, "Parity");
        FailedFrame(Format(0, flags: UartTx), Format(0, bits: 7, flags: UartRx | UartIen), 0x32, "Stop-bit framing");
        FailedFrame(Format(0, flags: UartTx), Format(3, flags: UartRx | UartIen), 0, "Independent receiver baud");
        b.Write16(Flags, 128);
        b.Write16(Cnt, Format(0, flags: UartRx | UartIen));
        a.Write8(Send, 0xFF);
        wire.Advance(1000);
        a.Write16(Rcnt, 0x8000); // abort a character before it reaches the receiver
        wire.Advance(20000);
        Require(!SerialIf(b) && (b.Peek16(Cnt) & 0x60) == 0x20, "Mode change fabricated a received byte or error");
        a.Write16(Rcnt, 0);
        a.Write16(Cnt, Format(0, flags: UartTx));
        a.Write8(Send, 0x42);
        wire.Advance(18000);
        Require(b.Peek16(Send) == 0x42, "Clean restart after error");
        a.Write8(Send, 0x53);
        wire.Advance(18000);
        Require((b.Peek16(Cnt) & 64) != 0 && b.Read8(Send) == 0x42, "Single-register overrun lost the old byte");
        b.Read16(Cnt);
        b.Write16(Flags, 128);
        b.CPSR = 0x1F;
        b.set_R(15, 0x03000100);
        b.Write32(0x03000100, 0xEAFFFFFE);
        b.Write16(Io + 0x200, 0x1000);
        b.Write16(Io + 0x132, 0x4001);
        b.Write8(Io + 0x301, 0x80);
        long frozen = b.TotalCycles;
        a.Write8(Send, 0x54);
        wire.Advance(20000);
        Require(b.IsStopped && b.TotalCycles == frozen && !SerialIf(b) && (b.Peek16(Cnt) & 0x20) != 0, "UART woke a stopped peer");
        a.Write16(Cnt, Format(0, flags: UartTx | 4));
        a.Write8(Send, 0x65);
        long transmissions = wire.CompletedTransfers;
        wire.Advance(20000);
        Require(wire.CompletedTransfers == transmissions, "CTS transmitted into a sleeping peer");
        b.KeyState = 0x3FE;
        wire.Advance(20000);
        Require(!b.IsStopped && wire.CompletedTransfers == transmissions + 1 && b.Read8(Send) == 0x65, "CTS wait did not resume on keypad wake");
        Console.WriteLine("UART receive: parity, framing, rate mismatch, error readback, cancellation and STOP PASS");
    }

    private static void UartSnapshots(string dir)
    {
        var a = Fixture();
        var b = Fixture();
        using var wire = Cable.ConnectUart(a, b);
        string saved = Path.Combine(dir, "phase.gbalink"), expected = Path.Combine(dir, "continued.gbalink"), replay = Path.Combine(dir, "replay.gbalink");
        int phases = 0;
        void Fork(string name, Action<GBACore, GBACore, Cable> next)
        {
            wire.SavePairState(saved);
            Require(BitConverter.ToInt32(File.ReadAllBytes(saved), 8) == 3, "Wrong UART pair version");
            next(a, b, wire);
            wire.SavePairState(expected);
            var p = Fixture();
            var q = Fixture();
            using var other = Cable.ConnectUart(p, q);
            other.LoadPairState(saved);
            other.SavePairState(replay);
            MatchFile(saved, replay, name + " immediately after restore");
            next(p, q, other);
            other.SavePairState(replay);
            MatchFile(expected, replay, name + " continued");
            phases++;
        }
        const int flags = UartTx | UartRx | Fifo | UartIen | 4;
        ushort settings = Format(2, bits: 7, parity: 1, flags: flags);
        a.Write16(Cnt, settings);
        b.Write16(Cnt, Format(2));
        a.Write8(Send, 0xEA);
        a.Write8(Send, 0x82);
        a.Write8(Send, 0x35);
        Fork("CTS-blocked, queued bytes", (p, q, w) =>
        {
            w.Advance(3456);
            Require(w.CompletedTransfers == 0 && (p.Peek16(Rcnt) & 1) != 0, "Restored CTS wait leaked a byte");
            q.Write16(Cnt, settings);
            q.Write8(Send, 0x21);
            q.Write8(Send, 0xCB);
            w.Advance(1000); // both 57600-baud characters in flight, with fractional sampling clocks
        });
        Fork("two partial characters", (p, q, w) =>
        {
            w.Advance(AtHalfBit(19, Baud[2]) - 1000);
            Require(p.Peek16(Send) == 0x21 && q.Peek16(Send) == 0x6A && w.CompletedTransfers == 0,
                    "Stop-bit centre or partial RX byte restored incorrectly");
        });
        Fork("received, before stop ends", (p, q, w) =>
        {
            Require(p.Read8(Send) == 0x21 && q.Read8(Send) == 0x6A, "Already received byte disappeared");
            w.Advance(20000);
            Require(w.CompletedTransfers == 5 && SerialIf(p) && SerialIf(q), "Restored FIFO-empty interrupt");
            Require(p.Peek16(Send) == 0x4B && q.Peek16(Send) == 2, "Queued transfers changed order");
        });
        Fork("unread FIFO and pending IRQ", (p, q, w) =>
        {
            Require(p.Read8(Send) == 0x4B && q.Read8(Send) == 2 && q.Read8(Send) == 0x35, "Unread FIFO not retained");
            p.Write16(Flags, 128);
            q.Write16(Flags, 128);
            w.Advance(8000);
            Require(!SerialIf(p) && !SerialIf(q) && w.CompletedTransfers == 5, "Idle restore duplicated IRQ/data");
        });
        foreach (bool normal in new[] { false, true })
        {
            var p = Fixture();
            var q = Fixture();
            using var old = normal ? Cable.ConnectNormal(p, q) : Cable.Connect(p, q);
            string oldFile = Path.Combine(dir, "older.gbalink");
            old.SavePairState(oldFile);
            Require(BitConverter.ToInt32(File.ReadAllBytes(oldFile), 8) == (normal ? 2 : 1), "Older pair format changed");
            Require(Rejected(() => old.LoadPairState(saved)), "Different cable accepted UART checkpoint");
            old.SavePairState(replay);
            MatchFile(oldFile, replay, "wrong transport leaves original pair unchanged");
            wire.SavePairState(expected);
            Require(Rejected(() => wire.LoadPairState(oldFile)), "UART accepted different transport");
            wire.SavePairState(replay);
            MatchFile(expected, replay, "wrong transport leaves UART pair unchanged");
        }
        Require(phases == 4, "Incomplete UART checkpoint matrix");
        Console.WriteLine("UART checkpoints: 4/4 phases byte-identical; v1/v2 cable mismatch rejected without mutation");
    }

    private static bool UartGuest(string original, string clientPath, string? bios, bool reversed)
    {
        string full = Path.GetFullPath(original);
        var server = Verified(Path.GetDirectoryName(full)!, Path.GetFileName(full), UartHash, bios);
        var client = WindowChecks.Boot(clientPath, bios);
        var a = reversed ? server : client;
        var b = reversed ? client : server;
        using var wire = Cable.ConnectUart(a, b);
        void Step(int count, int clientKeys = 0, int serverKeys = 0) =>
            Frames(wire, a, b, count, reversed ? serverKeys : clientKeys, reversed ? clientKeys : serverKeys);
        Step(20);
        int font = TextBase(server, 'L');
        bool prompt = Rows(server, font).Contains("START: Start listening...");
        Step(2, 0, 8);
        Step(5);
        const uint rec = UartPostcardRom.Record;
        bool ok = prompt && Rows(server, font).Contains("Waiting...");
        foreach (var (key, line, done) in new[] { (1, "HELLO UART", 1), (2, "GBA MAIL", 2) })
        {
            Step(2, key);
            Step(13);
            var screen = Rows(server, font);
            var reply = Enumerable.Range(0, 7).Select(i => client.Read8(rec + 16u + (uint)i)).ToArray();
            bool exchanged = screen.Contains(line) && client.Peek16(rec) == key && client.Peek16(rec + 4) == 7 &&
                             client.Peek16(rec + 8) == 1 && client.Peek16(rec + 12) == done &&
                             reply.SequenceEqual(Encoding.ASCII.GetBytes(">> gba\n"));
            ok &= exchanged;
            if (!exchanged)
            {
                Console.WriteLine($"    bytes sent={wire.CompletedTransfers}, client SIO={client.Peek16(Cnt):X4}, peer SIO={server.Peek16(Cnt):X4}, " +
                                  $"client count={client.Peek16(rec + 4)}, peer IF={server.Peek16(Flags):X4}, peer IE={server.Peek16(Io+0x200):X4}");
            }
            Console.WriteLine($"  {line}, sender P{(reversed ? 2 : 1)}: {(exchanged ? "PASS" : "FAIL")}; guest RX={Convert.ToHexString(reply)}; screen={Visible(screen)}");
        }
        return ok;
    }

    internal static int RunUart(string[] args)
    {
        string? scratch = null;
        try
        {
            var cart = UartPostcardRom.Build();
            if (args is ["--write-uart-postcard", var dest])
            {
                using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(cart);
                return 0;
            }
            if (args.Length is < 2 or > 3 || args[0] != "--uart" || !File.Exists(args[1]))
            {
                Console.Error.WriteLine(UartUsage);
                return 2;
            }
            scratch = Path.Combine("TestResults", $"uart-check-{Guid.NewGuid():N}");
            Directory.CreateDirectory(scratch);
            string clientPath = Path.Combine(scratch, "postcard.gba");
            File.WriteAllBytes(clientPath, cart);
            string? bios = args.Length == 3 ? args[2] : null;
            UartFormats();
            UartQueues();
            UartErrors();
            UartSnapshots(scratch);
            int passes = 0;
            if (UartGuest(args[1], clientPath, bios, false)) passes++;
            if (UartGuest(args[1], clientPath, bios, true)) passes++;
            Console.WriteLine($"UART Postcard: {passes}/2 seat orders, both guest lines and exact replies");
            return passes == 2 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        finally
        {
            if (scratch != null) Directory.Delete(scratch, true);
        }
    }
}
