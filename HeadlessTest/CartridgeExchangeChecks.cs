using System.Globalization;
using System.Security.Cryptography;
using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;
using Exchange = WinFormsApp1.GBACore.CartridgeExchange;

internal static partial class CartridgeChecks
{
    internal const string ExchangeUsage = "HeadlessTest --cartridge-list <bank> | --cartridge-import <bank> <seat> <ROM> <save.sav|clock.rtc> <new bank> | --cartridge-export <bank> <seat> <ROM> <new directory> | --test-cartridge-exchange <Double.Maze.gba v1.2.0> [BIOS]";

    private static int SeatNumber(string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int seat) || seat is < 1 or > 4)
            throw new ArgumentException("Choose a seat from 1 to 4");
        return seat;
    }

    internal static int RunCartridgeExchange(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["--cartridge-list", var bank]:
                {
                    var exchange = Exchange.OpenArchive(bank);
                    for (int i = 1; i <= exchange.SeatCount; i++)
                    {
                        var info = exchange.Describe(i);
                        Console.WriteLine($"P{info.Number} | {info.Media} | {info.DataBytes} bytes | RTC: {info.HasClock} | ROM SHA-256: {info.RomSha256}");
                    }
                    return 0;
                }
                case ["--cartridge-import", var bank, var seat, var rom, var single, var dest]:
                    Exchange.OpenArchive(bank).ImportSeat(SeatNumber(seat), rom, single, dest);
                    Console.WriteLine($"Created {Path.GetFullPath(dest)}; source files unchanged.");
                    return 0;
                case ["--cartridge-export", var bank, var seat, var rom, var folder]:
                    foreach (string file in Exchange.OpenArchive(bank).ExportSeat(SeatNumber(seat), rom, folder))
                        Console.WriteLine(Path.GetFullPath(file));
                    return 0;
                case ["--test-cartridge-exchange", ..] when args.Length is 2 or 3 && File.Exists(args[1]):
                    TestExchange(args[1], args.Length == 3 ? args[2] : null);
                    return 0;
                default:
                    Console.Error.WriteLine(ExchangeUsage);
                    return 2;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static string Bank(string dir, string name) => Path.Combine(dir, name + ".gbacarts");

    private static void EmptyBank(string path, string[] roms, string? bios, TimeProvider? clock = null)
    {
        var seats = roms.Select(r => Boot(r, bios, clock)).ToArray();
        using var cable = seats.Length == 2 ? Cable.Connect(seats[0], seats[1]) : Cable.ConnectGroup(seats);
        cable.OpenCartridgeArchive(path);
    }

    private static void CopyEqual(string path, byte[] expected, string label) =>
        Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(expected), label);

    private static void FourSeatExchange(string dir, string? bios)
    {
        string rom = Path.Combine(dir, "Link Ledger.gba");
        File.WriteAllBytes(rom, LinkLedgerRom.Build());
        string src = Bank(dir, "ledger-source"), dest = Bank(dir, "ledger-new");
        var originals = Seats(rom, bios, 4);
        using (var wire = Cable.ConnectGroup(originals))
        {
            wire.OpenCartridgeArchive(src);
            Frames(wire, originals, 12);
            Frames(wire, originals, 3, 1, 2, 3, 2);
            Frames(wire, originals, 3);
            Frames(wire, originals, 3, 0, 0, 0, 2);
            Frames(wire, originals, 6);
            LedgerValues(originals, [0, 0, 0, 0], [1, 4, 5, 8], false);
        }
        var single = Boot(rom, bios);
        HardwareChecks.Advance(single, 10);
        foreach (int keys in new[] { 2, 2, 1 })
        {
            HardwareChecks.Advance(single, 3, keys);
            HardwareChecks.Advance(single, 3);
        }
        Require(single.Peek16(LinkLedgerRom.Record + 4) == 9, "Solo guest did not save 9");
        string sav = Path.ChangeExtension(rom, ".sav");
        single.SaveBattery(sav);
        byte[] originalBank = File.ReadAllBytes(src), originalSav = File.ReadAllBytes(sav);
        var exchange = Exchange.OpenArchive(src);
        Require(exchange.SeatCount == 4 && Enumerable.Range(1, 4).All(i => exchange.Describe(i).DataBytes == 32768 &&
                exchange.Describe(i).RomSha256 == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(rom)))), "Archive inventory");
        exchange.ImportSeat(3, rom, sav, dest);
        var edited = Exchange.OpenArchive(dest);
        string[] export = edited.ExportSeat(3, rom, Path.Combine(dir, "ledger-solo"));
        Require(export.Length == 1 && Path.GetFileName(export[0]) == "Link Ledger.sav", "Incorrect exported save name");
        CopyEqual(export[0], originalSav, "Raw round trip changed a byte");
        var cold = Seats(rom, bios, 4);
        using (var wire = Cable.ConnectGroup(cold))
        {
            wire.OpenCartridgeArchive(dest);
            for (int i = 0; i < cold.Length; i++)
                Require(cold[i].SRAM.SequenceEqual(i == 2 ? originalSav : originals[i].SRAM), "A different seat changed");
            Frames(wire, cold, 15);
            LedgerValues(cold, [1, 4, 9, 8], [1, 4, 9, 8], true);
        }
        var reboot = Boot(rom, bios);
        reboot.LoadBattery(export[0]);
        HardwareChecks.Advance(reboot, 12);
        Require(reboot.Peek16(LinkLedgerRom.Record) == 9 && reboot.Peek16(LinkLedgerRom.Record + 12) == 1, "Separate solo cold boot");
        CopyEqual(src, originalBank, "Original link archive was modified");
        CopyEqual(sav, originalSav, "Original solo save was modified");
        Console.WriteLine("Save exchange seats: solo 9 into P3; 1/4/9/8 visible on all four cold guests; exported solo 9; originals identical");
    }

    private static void MediaExchange(string dir, string? bios)
    {
        int passed = 0;
        foreach (var (name, marker, length) in new[] {
            ("sram", "SRAM_V113", 32768), ("flash", "FLASH_V126", 65536), ("flash512", "FLASH512_V130", 65536),
            ("flash1m", "FLASH1M_V103", 131072), ("eeprom512", "EEPROM_V124", 512), ("eeprom8k", "EEPROM_V124", 8192) })
        {
            string rom = MakeMediaRom(dir, name, marker);
            string bank = Bank(dir, name), output = Bank(dir, name + "-copy");
            EmptyBank(bank, [rom, rom], bios);
            var exchange = Exchange.OpenArchive(bank);
            byte[] raw = Enumerable.Range(0, length).Select(i => (byte)(i * 37 + (i >> 8) + (i >> 16))).ToArray();
            string save = Path.ChangeExtension(rom, ".sav");
            File.WriteAllBytes(save, raw);
            if (marker.StartsWith("EEPROM"))
                Refused<InvalidOperationException>(() => exchange.ExportSeat(1, rom, Path.Combine(dir, "unprobed")), "export of unknown EEPROM geometry");
            exchange.ImportSeat(2, rom, save, output);
            var imported = Exchange.OpenArchive(output);
            string[] files = imported.ExportSeat(2, rom, Path.Combine(dir, name + "-solo"));
            Require(files.Length == 1 && imported.Describe(2).DataBytes == length, "Lost media geometry");
            CopyEqual(files[0], raw, "Canonical raw bytes changed");
            var cold = Boot(rom, bios);
            cold.LoadBattery(files[0]);
            if (marker.StartsWith("EEPROM"))
            {
                int width = length == 512 ? 6 : 14;
                Send(cold, [1, 1, ..Bits((1 << width) - 1, width), 0]);
                var expected = new int[4].Concat(raw[^8..].SelectMany(b => Bits(b, 8)));
                Require(cold.EepromCapacity == length && Receive(cold, 68).SequenceEqual(expected), "Exported EEPROM serial read");
                string other = Path.Combine(dir, name + "-other.sav");
                File.WriteAllBytes(other, new byte[length == 512 ? 8192 : 512]);
                Refused<InvalidDataException>(() => imported.ImportSeat(2, rom, other, Bank(dir, "wrong-geometry")), "change of a known EEPROM capacity");
            }
            else if (length == 131072)
            {
                Require(cold.Read8(Backup + 0xFFAB) == raw[0xFFAB], "Flash bank zero");
                FlashBank(cold, 1);
                Require(cold.Read8(Backup + 0xFFAB) == raw[0x1FFAB], "Flash bank one");
            }
            else Require(cold.Read8(Backup + (uint)(length - 3)) == raw[^3], "Cold SRAM/Flash bus read");
            passed++;
        }
        Require(passed == 6, "Incomplete raw format matrix");
        Console.WriteLine("Save exchange media: 6/6 canonical raw layouts round-trip byte-identically and cold-boot on the cartridge bus");
    }

    private static void ClockExchange(string dir, string? bios)
    {
        var clock = new ManualClock();
        string rom = MakeMediaRom(dir, "clocked", "SRAM_V113", true), rtcOnly = MakeMediaRom(dir, "only-clock", "", true);
        string original = Bank(dir, "clock-bank"), first = Bank(dir, "clock-first"), next = Bank(dir, "clock-next");
        var a = Boot(rom, bios, clock);
        var b = Boot(rtcOnly, bios, clock);
        using (var wire = Cable.Connect(a, b))
        {
            wire.OpenCartridgeArchive(original);
            a.Write8(Backup, 0xAB);
            a.Write16(Gpio + 4, 1);
            Set(a, 0x64, 0x24, 0x03, 0x02, 6, 0x11, 0, 0);
            b.Write16(Gpio + 4, 1);
            Set(b, 0x64, 0x24, 0x03, 0x01, 5, 0x10, 0, 0);
        }
        var single = Boot(rom, bios, clock);
        single.Write8(Backup, 0x71);
        single.Write16(Gpio + 4, 1);
        Set(single, 0x64, 0x24, 0x03, 0x03, 0, 0x08, 0, 0);
        string sav = Path.Combine(dir, "donor.sav"), rtc = Path.ChangeExtension(sav, ".rtc");
        single.SaveBattery(sav);
        var begin = Exchange.OpenArchive(original);
        var oldFiles = begin.ExportSeat(1, rom, Path.Combine(dir, "clock-before"));
        Require(oldFiles.Length == 2, "Missing raw/clock pair");
        begin.ImportSeat(1, rom, sav, first);
        var fresh = Exchange.OpenArchive(first);
        var both = fresh.ExportSeat(1, rom, Path.Combine(dir, "clock-both"));
        CopyEqual(both[0], File.ReadAllBytes(sav), "Imported raw/RTC pair mixed memory");
        CopyEqual(both[1], File.ReadAllBytes(rtc), "Imported raw/RTC pair mixed clock");
        string plain = Path.Combine(dir, "no-sidecar.sav");
        File.WriteAllBytes(plain, Enumerable.Repeat((byte)0x3A, 32768).ToArray());
        fresh.ImportSeat(1, rom, plain, next);
        var noSidecar = Exchange.OpenArchive(next);
        var kept = noSidecar.ExportSeat(1, rom, Path.Combine(dir, "missing-sidecar"));
        CopyEqual(kept[0], File.ReadAllBytes(plain), "Raw-only import failed");
        CopyEqual(kept[1], File.ReadAllBytes(rtc), "A missing sidecar erased the previous clock");
        string last = Bank(dir, "rtc-alone");
        noSidecar.ImportSeat(1, rom, oldFiles[1], last);
        var final = Exchange.OpenArchive(last);
        var separate = final.ExportSeat(1, rom, Path.Combine(dir, "rtc-alone-out"));
        CopyEqual(separate[0], File.ReadAllBytes(plain), "RTC-only import modified raw memory");
        clock.Now = clock.Now.AddSeconds(3);
        var exported = Boot(rom, bios, clock);
        exported.LoadBattery(separate[0]);
        exported.Write16(Gpio + 4, 1);
        Require(exported.Read8(Backup) == 0x3A && Get(exported, 0x65, 7) == "24030206110003", "RTC cold time or memory incorrect");
        var clockFiles = final.ExportSeat(2, rtcOnly, Path.Combine(dir, "no-raw"));
        Require(clockFiles.Length == 1 && Path.GetExtension(clockFiles[0]) == ".rtc" && !File.Exists(Path.ChangeExtension(clockFiles[0], ".sav")), "Made fake raw data for RTC-only cartridge");
        var clockSource = Boot(rtcOnly, bios, clock);
        clockSource.Write16(Gpio + 4, 1);
        Set(clockSource, 0x64, 0x24, 0x03, 0x04, 1, 0x12, 0x34, 0x56);
        string only = Path.Combine(dir, "rtc-donor.sav");
        clockSource.SaveBattery(only);
        string newRtc = Bank(dir, "rtc-chip-only");
        final.ImportSeat(2, rtcOnly, Path.ChangeExtension(only, ".rtc"), newRtc);
        var published = Exchange.OpenArchive(newRtc).ExportSeat(2, rtcOnly, Path.Combine(dir, "rtc-exported"));
        var clockTarget = Boot(rtcOnly, bios, clock);
        clockTarget.LoadBattery(Path.ChangeExtension(published.Single(), ".sav"));
        clockTarget.Write16(Gpio + 4, 1);
        string actualClock = Get(clockTarget, 0x65, 7);
        // The GBA RTC returns the PM bit even in 24-hour mode: noon is 92h.
        Require(actualClock == "24030401923456" && actualClock == Get(clockSource, 0x65, 7),
                $"RTC-only cartridge round trip: {actualClock}");
        Console.WriteLine("Save exchange RTC: paired files, missing sidecar, clock-only update and RTC-only cartridge cold boot PASS");
    }

    private static void ExchangeGuards(string dir, string? bios)
    {
        string rom = MakeMediaRom(dir, "guard-cart", "SRAM_V113", true), other = MakeMediaRom(dir, "guard-other", "FLASH_V126", true);
        string path = Bank(dir, "guard"), refused = Bank(dir, "refused"), source = Path.Combine(dir, "single.sav");
        EmptyBank(path, [rom, rom], bios);
        byte[] original = File.ReadAllBytes(path), raw = Enumerable.Repeat((byte)0xDE, 32768).ToArray();
        File.WriteAllBytes(source, raw);
        var exchange = Exchange.OpenArchive(path);
        string blocked = Path.Combine(dir, "occupied");
        Directory.CreateDirectory(blocked);
        string sentinel = Path.Combine(blocked, "keep.txt");
        File.WriteAllText(sentinel, "keep");
        Refused<IOException>(() => exchange.ExportSeat(1, rom, blocked), "existing destination directory");
        Refused<IOException>(() => exchange.ExportSeat(1, rom, source), "file instead of destination folder");
        Refused<IOException>(() => exchange.ImportSeat(2, rom, source, path), "input archive as output");
        string existing = Bank(dir, "occupied");
        File.WriteAllText(existing, "keep");
        Refused<IOException>(() => exchange.ImportSeat(2, rom, source, existing), "existing output archive");
        Refused<ArgumentOutOfRangeException>(() => exchange.Describe(0), "seat zero");
        Refused<ArgumentOutOfRangeException>(() => exchange.ImportSeat(3, rom, source, refused), "absent seat");
        Refused<InvalidDataException>(() => exchange.ImportSeat(2, other, source, refused), "wrong ROM");
        Refused<InvalidDataException>(() => exchange.ExportSeat(2, other, Path.Combine(dir, "wrong-rom")), "wrong ROM for export");
        Refused<ArgumentException>(() => exchange.ImportSeat(2, rom, existing, refused), "unsupported input extension");
        string padded = Path.Combine(dir, "padded.sav");
        File.WriteAllBytes(padded, new byte[65536]);
        Refused<InvalidDataException>(() => exchange.ImportSeat(2, rom, padded, refused), "padded SRAM with an unrepresentable tail");
        string rtc = Path.ChangeExtension(source, ".rtc");
        File.WriteAllBytes(rtc, [0xAF, 0x9B]);
        bool rejected = false;
        try { exchange.ImportSeat(2, rom, source, refused); }
        catch (Exception error) when (error is EndOfStreamException or InvalidDataException) { rejected = true; }
        Require(rejected && !File.Exists(refused), "Malformed RTC left a partial output");
        var foreign = Boot(other, bios, new ManualClock());
        foreign.Write16(Gpio + 4, 1);
        Set(foreign, 0x62, 0x00);
        string foreignSave = Path.Combine(dir, "different-clock.sav");
        foreign.SaveBattery(foreignSave);
        File.Copy(Path.ChangeExtension(foreignSave, ".rtc"), rtc, true);
        Refused<InvalidDataException>(() => exchange.ImportSeat(1, rom, source, refused), "foreign but well-formed RTC sidecar");
        File.Delete(rtc);
        var cores = Seats(rom, bios, 2);
        using (var owner = Cable.Connect(cores[0], cores[1]))
        {
            owner.OpenCartridgeArchive(path);
            Refused<IOException>(() => Exchange.OpenArchive(path), "reading a bank in use");
            Refused<IOException>(() => exchange.ImportSeat(2, rom, source, refused), "stale editor racing a game");
            Refused<IOException>(() => exchange.ExportSeat(2, rom, Path.Combine(dir, "locked-out")), "export from running game");
            cores[0].Write8(Backup, 0xA4);
        }
        Refused<IOException>(() => exchange.ImportSeat(2, rom, source, refused), "archive changed since preview");
        Refused<IOException>(() => exchange.ExportSeat(1, rom, Path.Combine(dir, "stale-out")), "outdated preview");
        byte[] damaged = original.ToArray();
        damaged[^45] ^= 1;
        string corrupt = Bank(dir, "corrupt");
        File.WriteAllBytes(corrupt, damaged);
        Refused<InvalidDataException>(() => Exchange.OpenArchive(corrupt), "corrupt archive");
        Require(!File.Exists(refused) && !Directory.Exists(Path.Combine(dir, "stale-out")) &&
                File.ReadAllText(existing) == "keep" && File.ReadAllText(sentinel) == "keep" &&
                !Directory.EnumerateDirectories(dir, ".vb-gba-export-*").Any(), "Collision, stale or failed transfer left partial output");
        CopyEqual(source, raw, "Rejected import modified its input");
        Console.WriteLine("Save exchange guards: ROM/geometry/RTC mismatch, stale or busy source, invalid seat, damaged bank and existing destinations refused without overwrite");
    }

    private static void MazeExchange(string rom, string? bios, string dir)
    {
        using (var f = File.OpenRead(rom))
            Require(Convert.ToHexString(SHA256.HashData(f)) == MazeSha, "Use the original Double Maze v1.2.0 ROM");
        var single = Boot(rom, bios);
        PlayFirstMazeLevel((n, keys, ignored) => HardwareChecks.Advance(single, n, keys));
        Require(single.Read8(Backup + 8) == 1 && single.Read8(Backup + 50) == 1, "Unmodified solo guest did not finish level one");
        string sav = Path.Combine(dir, "maze-solo.sav"), bank = Bank(dir, "maze"), copy = Bank(dir, "maze-P2");
        single.SaveBattery(sav);
        EmptyBank(bank, [rom, rom], bios);
        byte[] before = File.ReadAllBytes(bank), saved = File.ReadAllBytes(sav);
        Exchange.OpenArchive(bank).ImportSeat(2, rom, sav, copy);
        var group = Seats(rom, bios, 2);
        using (var cable = Cable.Connect(group[0], group[1]))
        {
            cable.OpenCartridgeArchive(copy);
            Frames(cable, group, 85);
            Require(group[0].Read8(Backup + 8) != 1 && group[1].Read8(Backup + 8) == 1, "Solo progress did not land exclusively on P2");
        }
        string[] outFiles = Exchange.OpenArchive(copy).ExportSeat(2, rom, Path.Combine(dir, "maze-to-solo"));
        Require(outFiles.Length == 1, "Unexpected Double Maze export");
        CopyEqual(outFiles[0], saved, "Double Maze SRAM changed during round trip");
        var restored = Boot(rom, bios);
        restored.LoadBattery(outFiles[0]);
        var normal = Boot(rom, bios);
        normal.LoadBattery(sav);
        foreach (var (frames, keys) in new[] { (74, 0), (3, 1), (50, 0) })
        {
            HardwareChecks.Advance(restored, frames, keys);
            HardwareChecks.Advance(normal, frames, keys);
        }
        restored.RenderFrame();
        normal.RenderFrame();
        Require(restored.FramePixels.SequenceEqual(normal.FramePixels) && restored.SRAM.SequenceEqual(normal.SRAM) &&
                restored.Read8(Backup + 8) == 1, "Exported cold game differs from standalone control");
        CopyEqual(bank, before, "Original Double Maze archive modified");
        CopyEqual(sav, saved, "Original solo game modified");
        Console.WriteLine("Double Maze exchange: actual solo level imported only into P2; exported solo cold screen and all 32768 save bytes matched");
    }

    private static void TestExchange(string rom, string? bios)
    {
        string dir = Path.Combine("TestResults", $"exchange-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            FourSeatExchange(dir, bios);
            MediaExchange(dir, bios);
            ClockExchange(dir, bios);
            ExchangeGuards(dir, bios);
            MazeExchange(rom, bios, dir);
        }
        finally { Directory.Delete(dir, true); }
    }
}
