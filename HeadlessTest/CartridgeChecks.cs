using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WinFormsApp1;

// No test reads a player's battery file. The external ROMs are supplied by the user.
internal static partial class CartridgeChecks
{
    private const string RtcImage = "0B0D6CB0567CB951933A3A40576CBAAF08185E105D7DDDA52CCE519A1824DF94";
    private const string SaveImage = "D579CECAE5B7CE85A54B44DFE467256B963E87852A873E13F531F5A2A852D5F2";
    private static readonly string[] RtcChecks =
    {
        "CS High Start Cmd", "CS Low Abort Cmd", "SIO Old Data Used", "SIO Not SCK Edge",
        "Low CS = High SCK", "Unused Low In Pin", "Low CS In Pins", "CS In Pin", "SCK In Pin",
        "SIO Read F. Edge", "SIO High Writing", "Status Write Set", "Status Read Loop",
        "Status Write Loop", "Status Part Write", "Stat Read Corrupt", "Invalid Cmd Magic"
    };

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    private static GBACore Boot(string path, string? bios = null, TimeProvider? clock = null)
    {
        var core = new GBACore { ClockSource = clock ?? TimeProvider.System };
        core.APU = new GBACore.GBA_APU(core, playAudio: false);
        core.LoadTestROM(path, bios);
        return core;
    }

    internal static int RunRoms(string[] args)
    {
        if (args.Length is < 2 or > 3 || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine("Usage: HeadlessTest --cartridge-roms <directory> [16 KiB BIOS]");
            return 2;
        }
        string scratch = Path.Combine("TestResults", $"cartridge-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            GBACore Verified(string name, string hash)
            {
                string path = Path.Combine(args[1], name);
                using var file = File.OpenRead(path);
                Require(file.Length is >= 192 and <= 33554432 && Convert.ToHexString(SHA256.HashData(file)) == hash,
                    $"Unexpected ROM revision: {name}");
                return Boot(path, args.Length == 3 ? args[2] : null);
            }
            var rtc = Verified("RtcTestROM.gba", RtcImage);
            HardwareChecks.Advance(rtc, 90);
            string text = HardwareChecks.ConsoleText(rtc);
            var rows = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            int passed = RtcChecks.Count(name => rows.Contains(name + " Test: Passed"));
            Console.WriteLine(text.TrimEnd());
            Require(rtc.HasRtc && passed == RtcChecks.Length && !text.Contains("Failed"), "RTC diagnostics failed");
            Console.WriteLine($"RTC presence + {passed}/{RtcChecks.Length} explicit state-machine tests: PASS");
            foreach (int size in new[] { 512, 8192 })
            {
                var core = Verified("detect-save-type.gba", SaveImage);
                // The detector has no SDK signature. Supply a blank cartridge of the specified type;
                // the guest must independently detect the geometry by issuing real DMA transfers.
                core.CartBackupType = GBACore.BackupMediaType.EEPROM;
                string sav = Path.Combine(scratch, size + ".sav");
                byte[] expected = Enumerable.Repeat((byte)255, size).ToArray();
                File.WriteAllBytes(sav, expected);
                core.LoadBattery(sav);
                HardwareChecks.Advance(core, 75);
                core.RenderFrame();
                // Visually checked reference frames: “Save Type: EEPROM / Size: 512B” or “Size: 8KB”.
                string golden = size == 512 ? "FE7840E355C7C2559260A9D293A3551012024C5AD5850647A8F78444B1552FC3"
                    : "14395A149053ED6E31826B1FAC03BFD0DF7F981E863BC8E7F5C6DC3F1F5D52E1";
                Require(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(core.FramePixels.AsSpan()))) == golden,
                    $"Unexpected EEPROM {size} screen");
                Require(core.BatteryModified, "ROM did not program the chip");
                core.SaveBattery(sav);
                Convert.FromHexString("0004000300020001").CopyTo(expected, 0);
                Require(File.ReadAllBytes(sav).SequenceEqual(expected), $"EEPROM {size} raw image differs");
                Console.WriteLine($"EEPROM {size} bytes: ROM screen, length and contents PASS");
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private const uint Port = 0x0DFFFF00;
    private const uint Buffer = 0x02002000;

    private static void Dma(GBACore core, uint source, uint dest, int count, ushort flags)
    {
        core.Write32(0x040000D4, source);
        core.Write32(0x040000D8, dest);
        core.Write32(0x040000DC, ((uint)flags << 16) | (uint)count);
        for (int steps = 0; (core.Peek16(0x040000DE) & 0x8000) != 0; steps++)
        {
            Require(steps < 1000, "DMA3 stalled");
            core.StepCycle();
        }
    }

    private static int[] Bits(int value, int length) => Enumerable.Range(0, length)
        .Select(i => (value >> (length - 1 - i)) & 1).ToArray();

    private static void Send(GBACore core, IEnumerable<int> frame, uint dest = Port)
    {
        int i = 0;
        foreach (int bit in frame) core.Write16(Buffer + 2u * (uint)i++, (ushort)(0xA560 | bit));
        Dma(core, Buffer, dest, i, 0x8040);
    }

    private static int[] Receive(GBACore core, int count)
    {
        Dma(core, Port, Buffer, count, 0x8100);
        return Enumerable.Range(0, count).Select(i => (int)core.Peek16(Buffer + 2u * (uint)i)).ToArray();
    }

    private static void WaitClocks(GBACore core, long cycles)
    {
        long until = core.TotalCycles + cycles;
        while (core.TotalCycles < until) core.StepCycle();
    }

    private static void CheckEeprom(string rom, string scratch, int width)
    {
        int size = width == 6 ? 512 : 8192;
        int page = (1 << width) - 1; // Includes the four unused high bits of a 14-bit address.
        var core = Boot(rom);
        Require(core.CartBackupType == GBACore.BackupMediaType.EEPROM && core.EepromCapacity == 0, "EEPROM detection");
        var data = new byte[] { 0x81, 0x03, 0xE8, 0xAA, 0x5C, 0x00, 0xF2, 0x79 };
        var payload = data.SelectMany(b => Bits(b, 8)).ToArray();
        int[] read = [1, 1, ..Bits(page, width), 0];
        int[] write = [1, 0, ..Bits(page, width), ..payload, 0];
        string sav = Path.Combine(scratch, $"fresh-{size}.sav");
        string slot = Path.Combine(scratch, "eeprom.state");
        Send(core, [1, 0]); // Truncated, wrong opcode for this length, bad stop.
        Send(core, [1, 0, ..Bits(page, width), 0]);
        Send(core, [..write[..^1], 1]);
        Require(core.EepromCapacity == 0 && !core.BatteryModified, "Malformed frames altered the EEPROM");
        Send(core, read);
        Require(core.EepromCapacity == size && Receive(core, 68).SequenceEqual(new int[4].Concat(Enumerable.Repeat(1, 64))),
            "Wrong erased page or dummy prefix");
        Send(core, write);
        Require(core.Peek16(Port) == 0 && core.BatteryModified, "Missing EEPROM busy signal");
        Send(core, [1, 0, ..Bits(0, width), ..new int[64], 0]); // Ignored during programming.
        WaitClocks(core, 90000);
        Require(core.Read16(Port) == 0, "Program delay too short");
        core.SaveState(slot);
        WaitClocks(core, 19000);
        Require(core.Read16(Port) == 1, "Program delay too long");
        core.LoadState(slot);
        Require(core.Read16(Port) == 0, "Restored chip not busy");
        WaitClocks(core, 19000);
        Send(core, read);
        int[] expected = [0, 0, 0, 0, ..payload];
        Require(Receive(core, 13).SequenceEqual(expected[..13]), "First part of EEPROM read");
        core.SaveState(slot);
        for (int i = 0; i < 5; i++) Require(core.Peek16(Port) == expected[13], "Debugger advanced serial output");
        Require(Receive(core, 55).SequenceEqual(expected[13..]) && core.Read16(Port) == 1, "Second part of EEPROM read");
        var resumed = Boot(rom);
        resumed.LoadState(slot);
        Require(Receive(resumed, 55).SequenceEqual(expected[13..]), "EEPROM output changed across slot");
        resumed.SaveBattery(sav);
        byte[] disk = File.ReadAllBytes(sav);
        Require(disk.Length == size && disk[..^8].All(b => b == 255) && disk[^8..].SequenceEqual(data), "Raw page layout");
        var cold = Boot(rom);
        cold.LoadBattery(sav);
        Send(cold, read);
        Require(Receive(cold, 68).SequenceEqual(expected), "Cold EEPROM serial read");
        Console.WriteLine($"EEPROM {size}: malformed commands, busy, last page, slot and cold boot PASS");
    }

    private static void CheckEepromMap(string rom, string scratch)
    {
        string large = Path.Combine(scratch, "large.gba");
        File.Copy(rom, large);
        using (var file = new FileStream(large, FileMode.Open, FileAccess.Write))
        {
            file.Position = 0x1000000;
            file.Write(new byte[] { 0x39, 0x5A });
        }
        int[] read = [1, 1, ..new int[6], 0];
        var core = Boot(large);
        Send(core, read, 0x0D000000);
        Require(core.Peek16(0x0D000000) == 0x5A39 && core.EepromCapacity == 0, "Large cartridge data hidden by EEPROM");
        Send(core, read);
        Require(core.EepromCapacity == 512 && core.Read16(Port) == 0, "Large cartridge serial window not mapped");
        var small = Boot(rom);
        string sav = Path.Combine(scratch, "padded.sav");
        byte[] padded = new byte[8192];
        padded[^1] = 0xA7;
        File.WriteAllBytes(sav, padded);
        small.LoadBattery(sav);
        Send(small, read, 0x0D000000);
        Require(small.EepromCapacity == 512, "Small cartridge alias or legacy geometry");
        Send(small, [1, 0, ..new int[6], ..Enumerable.Repeat(1, 64), 0]);
        small.SaveBattery(sav);
        Array.Fill(padded, (byte)255, 0, 8);
        Require(File.ReadAllBytes(sav).SequenceEqual(padded), "Legacy 8 KiB container lost data");
        Console.WriteLine("EEPROM: both cartridge address windows and padded legacy image PASS");
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now = new(2024, 2, 28, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private const uint Gpio = 0x080000C4;
    private static void Begin(GBACore core, int command)
    {
        core.Write16(Gpio + 2, 7);
        core.Write16(Gpio, 1);
        core.Write16(Gpio, 5);
        foreach (int bit in Bits(command, 8)) Pulse(core, bit);
    }

    private static void Pulse(GBACore core, int bit)
    {
        core.Write16(Gpio, (ushort)(4 | (bit << 1)));
        core.Write16(Gpio, (ushort)(5 | (bit << 1)));
    }

    private static void Set(GBACore core, int command, params byte[] values)
    {
        Begin(core, command);
        foreach (int value in values)
            for (int i = 0; i < 8; i++) Pulse(core, (value >> i) & 1);
        core.Write16(Gpio, 1);
    }

    private static int[] ClockBits(GBACore core, int count)
    {
        core.Write16(Gpio + 2, 5);
        int[] bits = new int[count];
        for (int i = 0; i < count; i++)
        {
            Pulse(core, 0);
            bits[i] = (core.Read16(Gpio) >> 1) & 1;
        }
        return bits;
    }

    private static string Get(GBACore core, int command, int count)
    {
        Begin(core, command);
        var bits = ClockBits(core, count * 8);
        core.Write16(Gpio, 1);
        return Convert.ToHexString(bits.Chunk(8).Select(group =>
            (byte)group.Select((bit, i) => bit << i).Sum()).ToArray());
    }

    private static void CheckClock(string rom, string scratch)
    {
        var clock = new ManualClock();
        var core = Boot(rom, clock: clock);
        Require(core.HasRtc && core.Peek16(Gpio) == 0xCAFE, "RTC detection or write-only ROM view");
        core.Write32(Gpio + 4, 1);
        Require(core.Read16(0x0A0000C8) == 1 && Get(core, 0x63, 1) == "40", "GPIO mirror or status");
        Require(Get(core, 0x65, 7) == "24022803100000", "Initial RTC calendar");
        Set(core, 0x64, 0x24, 0x02, 0x28, 5, 0x23, 0x59, 0x58);
        clock.Now = clock.Now.AddSeconds(3);
        Require(Get(core, 0x65, 7) == "24022906000001", "Leap-day or custom weekday rollover");
        clock.Now = clock.Now.AddDays(1);
        Require(Get(core, 0x65, 7) == "24030100000001", "End of leap month");
        Set(core, 0x62, 0x00);
        Set(core, 0x66, 0x80, 0x15, 0x28);
        Require(Get(core, 0x67, 3) == "801528", "12-hour noon");
        Set(core, 0x62, 0x40);
        Require(Get(core, 0x67, 3) == "921528", "24-hour PM flag");
        Set(core, 0x64, 0x24, 0x02, 0x30, 0, 0, 0, 0);
        Require(Get(core, 0x65, 7) == "24030100921528", "Impossible date must not replace valid calendar");
        string sav = Path.Combine(scratch, "clock.sav");
        core.SaveBattery(sav);
        Require(!File.Exists(sav) && File.Exists(Path.ChangeExtension(sav, ".rtc")) && !core.BatteryModified,
            "Clock-only write invented a raw battery image");
        clock.Now = clock.Now.AddHours(1);
        var cold = Boot(rom, clock: clock);
        cold.LoadBattery(sav);
        cold.Write16(Gpio + 4, 1);
        Require(Get(cold, 0x65, 7) == "24030100931528", "Clock stopped while powered off");

        string slot = Path.Combine(scratch, "clock.state");
        Begin(cold, 0x65);
        ClockBits(cold, 11);
        cold.SaveState(slot);
        var rest = ClockBits(cold, 45);
        clock.Now = clock.Now.AddHours(5);
        var restored = Boot(rom, clock: clock);
        restored.LoadState(slot);
        Require(ClockBits(restored, 45).SequenceEqual(rest), "Mid-command RTC shift register not restored");
        restored.Write16(Gpio, 1);
        Require(Get(restored, 0x65, 7) == "24030100931528" && !restored.BatteryModified,
            "Slot did not restore the snapshot time without writing the battery");
        Set(restored, 0x60);
        Require(Get(restored, 0x63, 1) == "00" && Get(restored, 0x65, 7) == "00010100000000", "RTC reset");
        restored.Write16(Gpio + 4, 0);
        Require(restored.Peek16(Gpio) == 0xCAFE, "GPIO did not release ROM");

        var other = File.ReadAllBytes(rom);
        other[0x150] ^= 1;
        string otherPath = Path.Combine(scratch, "other.gba");
        File.WriteAllBytes(otherPath, other);
        var otherCore = Boot(otherPath, clock: clock);
        bool rejected = false;
        try { otherCore.LoadBattery(sav); }
        catch (InvalidDataException) { rejected = true; }
        Require(rejected, "Clock sidecar for a different ROM accepted");
        Array.Clear(other, 0x100, 32);
        File.WriteAllBytes(otherPath, other);
        var plain = Boot(otherPath, clock: clock);
        plain.Write16(Gpio + 4, 1);
        Require(!plain.HasRtc && plain.Peek16(Gpio) == 0xCAFE, "GPIO installed on a plain ROM");
        Console.WriteLine("RTC: calendar, noon/PM, leap day, cold clock, partial slot, reset and ROM binding PASS");
    }

    internal static void CheckBus()
    {
        string scratch = Path.Combine("TestResults", $"cart-bus-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            string rom = Path.Combine(scratch, "cartridge.gba");
            byte[] code = new byte[512];
            new byte[] { 0xFE, 0xFF, 0xFF, 0xEA }.CopyTo(code, 0); // ARM B .
            code[0xC4] = 0xFE;
            code[0xC5] = 0xCA;
            "SIIRTC_V001"u8.CopyTo(code.AsSpan(0x100));
            "EEPROM_V124"u8.CopyTo(code.AsSpan(0x110));
            File.WriteAllBytes(rom, code);
            CheckClock(rom, scratch);
            CheckEeprom(rom, scratch, 6);
            CheckEeprom(rom, scratch, 14);
            CheckEepromMap(rom, scratch);
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }
}
