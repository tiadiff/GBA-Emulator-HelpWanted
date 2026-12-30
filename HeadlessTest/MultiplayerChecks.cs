using System.Security.Cryptography;
using System.Text;
using WinFormsApp1;

internal static partial class MultiplayerChecks
{
    internal const string Usage = "HeadlessTest --multiplayer <directory> [16 KiB BIOS]";
    private const uint Io = 0x04000000;
    private const uint Data = Io + 0x120, Cnt = Io + 0x128, Send = Io + 0x12A;
    private const uint Rcnt = Io + 0x134, Flags = Io + 0x202;
    private const int FrameClocks = 280896;
    private const string BasicHash = "5BF4D103898AC37105787973AAEA4E2B5A62973875BCD0EDBA4658785CD5525B";
    private const string RawHash = "34DE89ADB5A5C3BAE1BD49E8D9EB99E00A88E4AF59D8427C39EB3D425F9DB574";

    private static GBACore Verified(string dir, string name, string digest, string? bios)
    {
        string path = Path.Combine(dir, name);
        using var file = File.OpenRead(path);
        if (file.Length is < 192 or > 33554432 || Convert.ToHexString(SHA256.HashData(file)) != digest)
            throw new InvalidDataException($"Unexpected ROM revision: {name}");
        return WindowChecks.Boot(path, bios);
    }

    private static uint Map(GBACore c) => 0x06000000u + (uint)((c.Peek16(Io + 8) >> 8) & 31) * 2048;
    private static int TextBase(GBACore c, char first) => (c.Peek16(Map(c)) & 1023) - first;

    private static string[] Rows(GBACore c, int baseTile)
    {
        uint map = Map(c);
        var rows = new string[20];
        for (uint y = 0; y < 20; y++)
        {
            var line = new StringBuilder(30);
            for (uint x = 0; x < 30; x++)
            {
                int ch = (c.Peek16(map + y * 64 + x * 2) & 1023) - baseTile;
                line.Append(ch is >= 32 and < 127 ? (char)ch : ' ');
            }
            rows[y] = line.ToString().TrimEnd();
        }
        return rows;
    }

    private static string Visible(string[] rows) => string.Join(' ', rows.Where(x => x.Length != 0));

    private static void Frames(GBACore.MultiplayerCable cable, GBACore a, GBACore b, int n, int left = 0, int right = 0)
    {
        a.KeyState = (ushort)(0x3FF ^ left);
        b.KeyState = (ushort)(0x3FF ^ right);
        for (int frame = 0; frame < n; frame++) cable.Advance(FrameClocks);
    }

    private static bool Basic(string dir, string? bios)
    {
        var a = Verified(dir, "LinkCable_basic.gba", BasicHash, bios);
        var b = Verified(dir, "LinkCable_basic.gba", BasicHash, bios);
        using var wire = GBACore.MultiplayerCable.Connect(a, b);
        Frames(wire, a, b, 35);
        int tileA = TextBase(a, 'L'), tileB = TextBase(b, 'L');
        int passed = 0;
        void Check(string name, int left, int right)
        {
            Frames(wire, a, b, 8, left, right);
            var first = Rows(a, tileA);
            var second = Rows(b, tileB);
            bool ok = first[0].StartsWith("LinkCable_basic (v8.0.5)") && second[0] == first[0] &&
                first.Contains("Players: 2") && second.Contains("Players: 2") &&
                first.Contains("_pID: 0") && second.Contains("_pID: 1") &&
                first.Contains($"_keys: {left}") && second.Contains($"_keys: {right}") &&
                first.Contains($"(0, {right})") && second.Contains($"({left}, 0)");
            if (ok) passed++;
            Console.WriteLine($"{name}: {(ok ? "PASS" : "FAIL")}; parent={Visible(first)}; child={Visible(second)}");
        }
        Check("Idle", 0, 0);
        Check("Different buttons", 1, 2);
        Check("Chords", 0x241, 0x198);
        Check("Released", 0, 0);
        Console.WriteLine($"Multiplayer basic: {passed}/4 paired guest screens");
        return passed == 4;
    }

    private static bool Raw(string dir, string? bios, bool async)
    {
        var a = Verified(dir, "LinkRawCable_demo.gba", RawHash, bios);
        var b = Verified(dir, "LinkRawCable_demo.gba", RawHash, bios);
        using var wire = GBACore.MultiplayerCable.Connect(a, b);
        Frames(wire, a, b, 20);
        int tileA = TextBase(a, 'S'), tileB = TextBase(b, 'S');
        bool prompt = Rows(a, tileA).Contains("START: Start MultiPlay mode") &&
                      Rows(b, tileB).Contains("START: Start MultiPlay mode");
        int start = async ? 9 : 8;
        Frames(wire, a, b, 3, start, start);
        Frames(wire, a, b, 4);
        bool roles = Rows(a, tileA).Contains("[master]") && Rows(b, tileB).Contains("[slave]") && wire.Ready;
        long before = wire.CompletedTransfers;
        Frames(wire, a, b, 2, 0, 2);
        Frames(wire, a, b, 8);
        bool held = wire.CompletedTransfers == before && (a.Peek16(Cnt) & 0x80) == 0 &&
                    (b.Peek16(Cnt) & 0x80) != 0 && b.Peek16(Send) == 1;
        Frames(wire, a, b, 2, 1, 0);
        Frames(wire, a, b, 71);
        var first = Rows(a, tileA);
        var second = Rows(b, tileB);
        const string reply = "<< [1,1,65535,65535]";
        bool complete = wire.CompletedTransfers == before + 1 &&
            new[] { a, b }.All(c => (c.Peek16(Cnt) & 0xC0) == 0 &&
                c.Read32(Data) == 0x00010001 && c.Read32(Data + 4) == uint.MaxValue);
        bool screens = first.Contains(reply) && first.Contains("_pID: 0") &&
                       second.Contains(reply) && second.Contains("_pID: 1");
        bool ok = prompt && roles && held && complete && screens;
        Console.WriteLine($"Raw {(async ? "async" : "polling")}: {(ok ? "PASS" : "FAIL")}; prompt={prompt}, roles={roles}, child waited={held}, completed={complete}");
        Console.WriteLine($"  parent={Visible(first)}; child={Visible(second)}");
        return ok;
    }

    // Keep IE clear so HALT advances to exactly the requested bus clock. IRQ
    // flagging is observable without entering any application interrupt handler.
    private static void Bus(string scratch)
    {
        var a = new GBACore { IsHalted = true, IsRunning = true };
        var b = new GBACore { IsHalted = true, IsRunning = true };
        a.APU = new GBACore.GBA_APU(a, playAudio: false);
        a.Write16(Cnt, 0x2000);
        Require((a.Peek16(Cnt) & 12) == 4, "Unconnected serial role");
        using var wire = GBACore.MultiplayerCable.Connect(a, b);
        Require(!wire.Ready && (a.Read16(Cnt) & 12) == 0, "Peer not in multiplayer");
        b.Write16(Cnt, 0x0080); // Stale START from another serial mode is not a new low-byte strobe.
        b.Write8(Cnt + 1, 0x20);
        Require((b.Peek16(Cnt) & 0x80) == 0, "High-byte mode select must not arm the child");
        Require(wire.Ready && (a.Peek16(Cnt) & 12) == 8 && (b.Peek16(Cnt) & 12) == 12, "Ready and cable roles");
        int[] clocks = [63427, 16241, 10998, 5755];
        for (int rate = 0; rate < clocks.Length; rate++)
        {
            ushort left = (ushort)(rate == 0 ? 0 : 0xA710 + rate);
            ushort right = (ushort)(rate == 0 ? 0xFFFF : 0x8C20 + rate);
            a.Write16(Send, left);
            b.Write8(Send, (byte)right);
            b.Write8(Send + 1, (byte)(right >> 8));
            a.Write16(Cnt, (ushort)(0x6000 | rate));
            b.Write16(Cnt, (ushort)(0x6080 | rate));
            b.Write8(Cnt, (byte)rate);
            wire.Advance(65000);
            Require(wire.CompletedTransfers == rate && (b.Peek16(Cnt) & 0x80) != 0, "Child start did not wait");
            a.Write8(Cnt, (byte)(0x80 | rate));
            a.Write16(Send, 0x4321); // The words for this transfer have already been latched.
            b.Write16(Send, 0x5678);
            a.Write8(Data + 6, 0);
            b.Write32(Data, 0);
            var silent = (rate & 1) == 0 ? b : a;
            silent.Write8(Cnt + 1, 0x20);
            a.Write8(Cnt, (byte)(0x80 | rate)); // A second start cannot extend an active exchange.
            wire.Advance(clocks[rate] - 1);
            foreach (var c in new[] { a, b })
                Require((c.Peek16(Cnt) & 0x80) != 0 && c.Read32(Data) == uint.MaxValue &&
                    c.Read32(Data + 4) == uint.MaxValue && (c.Peek16(Flags) & 128) == 0, "Early data/IRQ or writable receive register");
            wire.Advance(1);
            foreach (var c in new[] { a, b })
            {
                Require(c.Read32(Data) == ((uint)right << 16 | left) && c.Read32(Data + 4) == uint.MaxValue, "Received words");
                Require((c.Read16(Cnt) & 0xF0) == (c == a ? 0 : 16), "Completion status and ID");
                Require(((c.Peek16(Flags) & 128) != 0) == (c != silent), "Per-endpoint IRQ at completion");
                c.Write16(Flags, 0x80);
            }
            Require(wire.CompletedTransfers == rate + 1, "Completion count");
        }
        Console.WriteLine("Multiplayer timing: 4/4 rates, latched words, read-only receive and independent IRQs");

        b.Write16(Rcnt, 0x8000);
        a.Write16(Send, 0x1357);
        a.Write16(Cnt, 0x2083);
        wire.Advance(3139);
        Require(!wire.Ready && (a.Peek16(Cnt) & 128) != 0, "Single participant deadline");
        wire.Advance(1);
        Require(a.Read32(Data) == 0xFFFF1357 && wire.CompletedTransfers == 5, "Empty child slot");
        b.Write16(Rcnt, 0);
        a.Write16(Cnt, 0x6083);
        wire.Advance(100);
        b.Write16(Rcnt, 0x8000); // Disconnect during a word: no completed transfer and no stale IRQ.
        wire.Advance(6000);
        Require((a.Peek16(Cnt) & 0xC0) == 0x40 && (a.Peek16(Flags) & 128) == 0 && wire.CompletedTransfers == 5, "Cancelled transfer");
        b.Write16(Rcnt, 0);
        a.Write16(Cnt, 0x6083);
        wire.Advance(5755);
        Require(wire.CompletedTransfers == 6 && (a.Peek16(Cnt) & 0xC0) == 0, "Reconnect after cancellation");
        string slot = Path.Combine(scratch, "solo.state");
        Require(Denied(() => a.SaveState(slot)) && Denied(() => b.LoadState(slot)) && !File.Exists(slot), "No partial pair saves");
        Require(Denied(a.ResetCore) && Denied(b.SkipBIOS) && Denied(a.ClearBIOS) &&
                Denied(() => GBACore.GpioLink.Loopback(b)), "No reset, firmware swap or second cable on live pair");
        b.Write8(Io + 0x301, 0x80); // BIOS-domain HALTCNT on these synthetic CPUs.
        long frozen = b.TotalCycles;
        a.Write16(Cnt, 0x2083);
        wire.Advance(FrameClocks);
        Require(b.IsStopped && b.TotalCycles == frozen && !wire.Ready && wire.CompletedTransfers == 7 &&
                a.Read16(Data + 2) == 0xFFFF, "STOP peer's clock advanced or it sent a word");
        wire.Dispose();
        wire.Dispose();
        Require(!wire.Ready && (a.Peek16(Cnt) & 12) == 4, "Detached status");
        Console.WriteLine("Multiplayer lifecycle: unready peer, cancellation, reconnect and pair guards PASS");
    }

    private static void Require(bool ok, string failure)
    {
        if (!ok) throw new InvalidDataException(failure);
    }

    private static bool Denied(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return true; }
        return false;
    }

    internal static int Run(string[] args)
    {
        if (args.Length is < 2 or > 3 || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        string scratch = Path.Combine("TestResults", $"multi-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            string? bios = args.Length == 3 ? args[2] : null;
            Bus(scratch);
            bool ok = Basic(args[1], bios);
            int raw = 0;
            if (Raw(args[1], bios, false)) raw++;
            if (Raw(args[1], bios, true)) raw++;
            Console.WriteLine($"Multiplayer raw: {raw}/2 child-first guest transfers");
            return ok && raw == 2 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }
}
