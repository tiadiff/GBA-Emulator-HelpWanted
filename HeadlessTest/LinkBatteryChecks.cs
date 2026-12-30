using System.Buffers.Binary;
using System.Security.Cryptography;
using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;

internal static partial class CartridgeChecks
{
    internal const string LinkBatteryUsage = "HeadlessTest --link-batteries <Double.Maze.gba v1.2.0> [16 KiB BIOS] | --write-link-ledger <new ROM>";
    private const int LinkFrame = 280896;
    private const string MazeSha = "40D43935BDE5732C92FAF3055D97688012D9D3F8E86D4881491F72E5D76919CE";

    private static void Frames(Cable wire, GBACore[] seats, int count, params int[] held)
    {
        for (int i = 0; i < seats.Length; i++) seats[i].KeyState = (ushort)(0x3FF ^ (held.Length == 0 ? 0 : held[i]));
        for (int f = 0; f < count; f++) wire.Advance(LinkFrame);
    }

    private static GBACore[] Seats(string rom, string? bios, int count) =>
        Enumerable.Range(0, count).Select(_ => Boot(rom, bios)).ToArray();

    private static void LedgerValues(GBACore[] seats, int[] boot, int[] current, bool requireRecord)
    {
        const uint r = LinkLedgerRom.Record;
        for (int i = 0; i < seats.Length; i++)
        {
            var c = seats[i];
            Require(c.Peek16(r) == boot[i] && c.Peek16(r + 4) == current[i] &&
                    c.Peek16(r + 12) == (requireRecord ? 1 : 0), $"P{i + 1}: guest boot/current/record {c.Peek16(r)}/{c.Peek16(r+4)}/{c.Peek16(r+12)}");
            Require(((c.Peek16(0x04000128) >> 4) & 3) == i, "Wrong guest cable role");
            for (int peer = 0; peer < seats.Length; peer++)
            {
                uint tile = 0x0600F800u + 2u * (uint)(12 * 32 + 14 + 3 * peer);
                char shown = (char)(c.Peek16(tile) & 1023);
                Require(shown == "0123456789ABCDEF"[current[peer]], $"P{i + 1}: remote counter for P{peer + 1} = {shown}");
            }
        }
    }

    private static void Ledger(string rom, string? bios, string dir, int count)
    {
        string path = Path.Combine(dir, $"ledger-{count}.gbacarts");
        var cores = Seats(rom, bios, count);
        int[] zero = new int[count];
        int[] firstKeys = new[] { 1, 2, 3, 2 }.Take(count).ToArray();
        int[] progress = new[] { 1, 4, 5, 8 }.Take(count).ToArray();
        using (var wire = count == 2 ? Cable.Connect(cores[0], cores[1]) : Cable.ConnectGroup(cores))
        {
            wire.OpenCartridgeArchive(path);
            Frames(wire, cores, 12);
            LedgerValues(cores, zero, zero, false);
            Require(wire.FlushCartridgeArchive() == 0, "A clean cold boot wrote a save");
            Frames(wire, cores, 3, firstKeys);
            Frames(wire, cores, 3);
            if (count == 4) Frames(wire, cores, 3, 0, 0, 0, 2);
            Frames(wire, cores, 6);
            LedgerValues(cores, zero, progress, false);
            Require(wire.FlushCartridgeArchive() == (1 << count) - 1 && wire.FlushCartridgeArchive() == 0,
                    "Incorrect changed-seat mask or redundant flush");
        }
        string renamed = Path.Combine(dir, $"renamed-{count}.gba");
        File.Copy(rom, renamed);
        var cold = Seats(renamed, bios, count);
        using (var wire = count == 2 ? Cable.Connect(cold[0], cold[1]) : Cable.ConnectGroup(cold))
        {
            wire.OpenCartridgeArchive(path);
            Require(cold.All(c => c.TotalCycles == 0), "Loading a battery executed CPU cycles");
            Frames(wire, cold, 12);
            LedgerValues(cold, progress, progress, true);
        }
        var temporary = Seats(rom, bios, count);
        using (var volatileWire = count == 2 ? Cable.Connect(temporary[0], temporary[1]) : Cable.ConnectGroup(temporary))
        {
            Frames(volatileWire, temporary, 12);
            LedgerValues(temporary, zero, zero, false);
            Require(!volatileWire.HasCartridgeArchive && volatileWire.FlushCartridgeArchive() == 0, "Battery opt-in leaked to another session");
        }
        Console.WriteLine($"Link Ledger: {count}/{count} independent guest counters survived cold boot; temporary session blank");
    }

    private static void PlayFirstMazeLevel(Action<int, int, int> step)
    {
        step(74, 0, 0);
        step(3, 1, 1);
        step(58, 0, 0);
        step(3, 1, 0);
        step(38, 0, 0);
        step(3, 512, 0);
        step(17, 0, 0);
        foreach (int key in new[] { 16, 16, 16, 128, 16, 128, 32, 32 })
        {
            step(3, key, 0);
            step(19, 0, 0);
        }
        step(100, 0, 0);
    }

    private static void RealGame(string rom, string? bios, string dir)
    {
        using (var file = File.OpenRead(rom))
            Require(Convert.ToHexString(SHA256.HashData(file)) == MazeSha, "Use the author's unmodified Double Maze v1.2.0");
        string path = Path.Combine(dir, "double-maze.gbacarts");
        var seats = Seats(rom, bios, 2);
        byte[] first, second;
        using (var wire = Cable.Connect(seats[0], seats[1]))
        {
            wire.OpenCartridgeArchive(path);
            PlayFirstMazeLevel((frames, p1, p2) => Frames(wire, seats, frames, p1, p2));
            const uint sram = 0x0E000000;
            Require(seats[0].Read8(sram + 8) == 1 && seats[0].Read8(sram + 50) == 1 && seats[1].Read8(sram + 8) != 1,
                    $"Double Maze: expected P1 level and contrast, P2 untouched ({seats[0].Read8(sram+8)}, {seats[0].Read8(sram+50)}, {seats[1].Read8(sram+8)})");
            first = seats[0].SRAM.ToArray();
            second = seats[1].SRAM.ToArray();
            Require(!first.SequenceEqual(second), "Game progress not distinguishable");
        }
        var reboot = Seats(rom, bios, 2);
        var control = Seats(rom, bios, 2);
        for (int i = 0; i < 2; i++)
        {
            string exported = Path.Combine(dir, $"reference-p{i}.sav");
            File.WriteAllBytes(exported, i == 0 ? first : second);
            control[i].LoadBattery(exported); // ordinary single-cartridge reference with the game's actual bytes
        }
        using var resumed = Cable.Connect(reboot[0], reboot[1]);
        resumed.OpenCartridgeArchive(path);
        Require(reboot[0].SRAM.SequenceEqual(first) && reboot[1].SRAM.SequenceEqual(second), "Cold backup contents differ");
        using var reference = Cable.Connect(control[0], control[1]);
        foreach (var (n, key) in new[] { (74, 0), (3, 1), (49, 0), (3, 1), (50, 0) })
        {
            Frames(resumed, reboot, n, key, key);
            Frames(reference, control, n, key, key);
        }
        for (int i = 0; i < 2; i++)
        {
            reboot[i].RenderFrame();
            control[i].RenderFrame();
            Require(reboot[i].FramePixels.SequenceEqual(control[i].FramePixels) && reboot[i].SRAM.SequenceEqual(control[i].SRAM), "Cold game screen or SRAM differs from raw-save reference");
        }
        Require(!reboot[0].FramePixels.SequenceEqual(reboot[1].FramePixels), "Guest did not visibly distinguish the two progress records");
        Console.WriteLine("Double Maze v1.2.0: P1 cleared a level; P2 did not; two cold game screens and complete SRAM matched raw-save controls");
    }

    private const uint Backup = 0x0E000000;

    private static string MakeMediaRom(string dir, string name, string signature, bool rtc = false)
    {
        var image = new byte[512];
        BinaryPrimitives.WriteUInt32LittleEndian(image, 0xEAFFFFFE); // ARM B .
        System.Text.Encoding.ASCII.GetBytes(signature).CopyTo(image, 0x100);
        if (rtc) "SIIRTC_V001"u8.CopyTo(image.AsSpan(0x140));
        string path = Path.Combine(dir, name + ".gba");
        File.WriteAllBytes(path, image);
        return path;
    }

    private static void FlashCommand(GBACore core, byte command)
    {
        core.Write8(Backup + 0x5555, 0xAA);
        core.Write8(Backup + 0x2AAA, 0x55);
        core.Write8(Backup + 0x5555, command);
    }

    private static void FlashBank(GBACore core, byte bank)
    {
        FlashCommand(core, 0xB0);
        core.Write8(Backup, bank);
    }

    private static void ProgramFlash(GBACore core, uint offset, byte value)
    {
        FlashCommand(core, 0xA0);
        core.Write8(Backup + offset, value);
    }

    private static void DmaOnLink(Cable wire, GBACore core, bool read, int count)
    {
        core.Write32(0x040000D4, read ? Port : Buffer);
        core.Write32(0x040000D8, read ? Buffer : Port);
        core.Write32(0x040000DC, (read ? 0x81000000u : 0x80400000u) | (uint)count);
        for (int i = 0; (core.Peek16(0x040000DE) & 0x8000) != 0; i++)
        {
            Require(i < 64, "Linked EEPROM DMA3 did not finish");
            wire.Advance(128);
        }
    }

    private static void EepromFrame(Cable wire, GBACore c, int[] bits)
    {
        for (int i = 0; i < bits.Length; i++) c.Write16(Buffer + (uint)i * 2, (ushort)bits[i]);
        DmaOnLink(wire, c, false, bits.Length);
    }

    private static void Media(string dir, string? bios)
    {
        string[] roms = [MakeMediaRom(dir, "sram", "SRAM_V113"), MakeMediaRom(dir, "f64", "FLASH512_V130"),
                         MakeMediaRom(dir, "f128", "FLASH1M_V103"), MakeMediaRom(dir, "rtc-only", "", true)];
        var clock = new ManualClock();
        GBACore[] Fresh() => roms.Select(path => Boot(path, bios, clock)).ToArray();
        const uint addr = 0x7FFF;
        string archive = Path.Combine(dir, "mixed.gbacarts");
        var src = Fresh();
        using (var wire = Cable.ConnectGroup(src))
        {
            wire.OpenCartridgeArchive(archive);
            src[0].Write8(Backup + addr, 0x70);
            ProgramFlash(src[1], 0xFFFE, 0x8A);
            ProgramFlash(src[2], 0xFFFF, 0xE7);
            FlashBank(src[2], 1);
            ProgramFlash(src[2], 0xFFFF, 0x1D);
            src[3].Write16(Gpio + 4, 1);
            Set(src[3], 0x64, 0x24, 0x02, 0x28, 3, 0x23, 0x59, 0x58);
            Require(wire.FlushCartridgeArchive() == 15, "Missing changed media or standalone RTC");
        }
        clock.Now = clock.Now.AddSeconds(3);
        var cold = Fresh();
        using (var wire = Cable.ConnectGroup(cold))
        {
            wire.OpenCartridgeArchive(archive);
            Require(cold[0].Read8(Backup + addr) == 0x70 && cold[1].Read8(Backup + 0xFFFE) == 0x8A &&
                    cold[2].Read8(Backup + 0xFFFF) == 0xE7, "SRAM/Flash or reset bank incorrect");
            FlashBank(cold[2], 1);
            Require(cold[2].Read8(Backup + 0xFFFF) == 0x1D, "Lost second Flash bank");
            cold[3].Write16(Gpio + 4, 1);
            Require(Get(cold[3], 0x65, 7) == "24022904000001" && wire.FlushCartridgeArchive() == 0, "RTC-only calendar or dirty read");
        }
        string eeprom = MakeMediaRom(dir, "serial", "EEPROM_V124");
        string ep = Path.Combine(dir, "geometries.gbacarts");
        byte[][] page = [[0x89, 0xC2, 0x45, 0xFF, 0x20, 0x83, 0x06, 0x61], [0xDE, 0xAD, 0xBE, 0xEF, 0, 0x44, 0x22, 0x10]];
        int[] widths = [6, 14];
        for (int run = 0; run < 3; run++)
        {
            var seats = Seats(eeprom, bios, 2);
            using var wire = Cable.Connect(seats[0], seats[1]);
            wire.OpenCartridgeArchive(ep);
            if (run == 0)
            {
                Require(seats.All(c => c.EepromCapacity == 0) && wire.FlushCartridgeArchive() == 0, "Unprobed EEPROM was forced to a size");
                continue;
            }
            for (int i = 0; i < 2; i++)
            {
                var c = seats[i];
                int width = widths[i], size = width == 6 ? 512 : 8192;
                var address = Bits((1 << width) - 1, width);
                int[] payload = page[i].SelectMany(b => Bits(b, 8)).ToArray();
                if (run == 1)
                {
                    Require(c.EepromCapacity == 0, "Blank EEPROM profile invented a capacity at cold boot");
                    EepromFrame(wire, c, [1, 0, .. address, .. payload, 0]);
                    Require(c.EepromCapacity == size && c.BatteryModified, "EEPROM write not committed");
                }
                else
                {
                    Require(c.EepromCapacity == size, "Lost the detected EEPROM geometry");
                    EepromFrame(wire, c, [1, 1, .. address, 0]);
                    DmaOnLink(wire, c, true, 68);
                    var read = Enumerable.Range(0, 68).Select(j => (int)c.Peek16(Buffer + (uint)j * 2));
                    Require(read.SequenceEqual(new int[4].Concat(payload)), $"EEPROM {size} serial read after cold boot");
                }
            }
        }
        Console.WriteLine("Linked media: SRAM, both Flash sizes and banks, EEPROM 512/8192 plus unknown geometry, RTC-only cold clock PASS");
    }

    private static void RewindBatteries(string dir, string? bios, int count)
    {
        var clock = new ManualClock();
        string rom = MakeMediaRom(dir, $"clocked-{count}", "SRAM_V113", true);
        string bank = Path.Combine(dir, $"rewind-{count}.gbacarts");
        string slot = Path.Combine(dir, count == 2 ? "previous.gbalink" : "previous.gbagroup");
        GBACore[] BootAll() => Enumerable.Range(0, count).Select(_ => Boot(rom, bios, clock)).ToArray();
        var machines = BootAll();
        using (var wire = count == 2 ? Cable.ConnectNormal(machines[0], machines[1]) : Cable.ConnectGroup(machines))
        {
            wire.OpenCartridgeArchive(bank);
            for (int i = 0; i < count; i++)
            {
                machines[i].Write8(Backup, (byte)(0x10 + i));
                machines[i].Write16(Gpio + 4, 1);
                Set(machines[i], 0x64, 0x24, 0x03, 0x01, 5, 0x10, 0x00, 0x00);
            }
            wire.FlushCartridgeArchive();
            if (count == 2) wire.SavePairState(slot); else wire.SaveGroupState(slot);
            for (int i = 0; i < count; i++)
            {
                machines[i].Write8(Backup, (byte)(0x41 + i));
                Set(machines[i], 0x64, 0x24, 0x03, 0x02, 6, 0x11, 0x00, 0x00);
            }
            // No explicit save here: a successful rewind must flush the pending timeline FIRST.
            if (count == 2) wire.LoadPairState(slot); else wire.LoadGroupState(slot);
            Require(machines[0].Read8(Backup) == 0x10 && wire.FlushCartridgeArchive() == 0, "Rewind wrote the past to disk");
            Require(Get(machines[1], 0x65, 7) == "24030105100000", "Checkpoint did not restore its own RTC");
            Set(machines[0], 0x64, 0x24, 0x03, 0x03, 0, 0x08, 0x00, 0x00); // rewrite ONLY P1 RTC
            machines[1].Write8(Backup, 0xB2); // rewrite ONLY P2 SRAM
            Require(wire.FlushCartridgeArchive() == 3, "Selective dirty mask");
        }
        clock.Now = clock.Now.AddSeconds(2);
        var cold = BootAll();
        using var next = count == 2 ? Cable.ConnectUart(cold[0], cold[1]) : Cable.ConnectGroup(cold);
        next.OpenCartridgeArchive(bank);
        for (int i = 0; i < count; i++)
        {
            cold[i].Write16(Gpio + 4, 1);
            Require(cold[i].Read8(Backup) == (i == 1 ? 0xB2 : 0x41 + i), $"Rewind lost unaffected battery P{i + 1}");
            Require(Get(cold[i], 0x65, 7) == (i == 0 ? "24030300080002" : "24030206110002"), $"Rewind overwrote incidental RTC P{i + 1}");
        }
        Console.WriteLine($"Battery vs checkpoint ({count} seats): pending writes preserved; only newly written seat/components changed after rewind");
    }

    private static void Refused<T>(Action action, string why) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidDataException("Accepted " + why);
    }

    private static void Guards(string rom, string? bios, string dir)
    {
        string bank = Path.Combine(dir, "protected.gbacarts"), checkpoint = Path.Combine(dir, "safe.gbagroup");
        string sentinel = Path.ChangeExtension(rom, ".sav"), rtcFile = Path.ChangeExtension(rom, ".rtc");
        byte[] solo = [1, 2, 9], sidecar = [6, 0, 5, 4];
        File.WriteAllBytes(sentinel, solo);
        File.WriteAllBytes(rtcFile, sidecar);
        var first = Seats(rom, bios, 4);
        byte[] blank, latest;
        using (var owner = Cable.ConnectGroup(first))
        {
            owner.OpenCartridgeArchive(bank);
            blank = File.ReadAllBytes(bank);
            owner.SaveGroupState(checkpoint);
            var others = Seats(rom, bios, 4);
            using (var rival = Cable.ConnectGroup(others))
            {
                Refused<IOException>(() => rival.OpenCartridgeArchive(bank), "second writer");
                Require(!rival.HasCartridgeArchive && others.All(c => c.Read8(Backup) == 0xFF), "Failed lock acquisition changed an endpoint");
            }
            Refused<InvalidOperationException>(() => first[0].SaveBattery(sentinel), "solo write from profiled core");
            Refused<InvalidOperationException>(() => first[0].LoadBattery(sentinel), "solo read from profiled core");
            for (int i = 0; i < 4; i++) first[i].Write8(Backup, (byte)(0x50 + i));
            void DeniedReplace(Action action)
            {
                try { action(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && (e.HResult & 0xFFFF) is 5 or 32 or 33) { return; }
                throw new InvalidDataException("Locked archive was replaced");
            }
            using (var locked = new FileStream(bank, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                DeniedReplace(() => owner.FlushCartridgeArchive());
                DeniedReplace(() => owner.LoadGroupState(checkpoint));
                DeniedReplace(owner.Dispose);
                Require(owner.HasCartridgeArchive && first.All(c => c.BatteryModified) && first[3].Read8(Backup) == 0x53 &&
                        File.ReadAllBytes(bank).SequenceEqual(blank), "Failed write/close/rewind lost data or mutated the disk");
                Require(!Directory.EnumerateFiles(dir, "*.tmp").Any(), "Incomplete temporary archive left behind");
            }
            Require(owner.FlushCartridgeArchive() == 15, "Retry failed after releasing lock");
            latest = File.ReadAllBytes(bank);
            Require(!latest.SequenceEqual(blank) && first.All(c => !c.BatteryModified), "Atomic replacement did not clear committed changes");
            File.WriteAllBytes(bank, blank); // noncooperating external edit between writable sessions' flushes
            first[2].Write8(Backup, 9);
            Refused<IOException>(() => owner.FlushCartridgeArchive(), "external file replacement");
            Require(File.ReadAllBytes(bank).SequenceEqual(blank) && first[2].BatteryModified, "External file overwritten");
            owner.CloseCartridgeArchive(discardPending: true);
        }
        File.WriteAllBytes(bank, latest); // restore the successful test archive
        byte[] otherRom = File.ReadAllBytes(rom);
        otherRom[0xA0] ^= 1;
        string variant = Path.Combine(dir, "other.gba");
        File.WriteAllBytes(variant, otherRom);
        var wrong = Seats(rom, bios, 3).Append(Boot(variant, bios)).ToArray();
        using (var mismatch = Cable.ConnectGroup(wrong))
        {
            Refused<InvalidDataException>(() => mismatch.OpenCartridgeArchive(bank), "wrong last cartridge");
            Require(wrong.All(c => c.Read8(Backup) == 0xFF) && !mismatch.HasCartridgeArchive, "Wrong P4 partially installed P1-P3");
        }
        var valid = Seats(rom, bios, 4);
        using (var clean = Cable.ConnectGroup(valid))
        {
            string broken = Path.Combine(dir, "broken.gbacarts");
            File.WriteAllBytes(broken, latest[..(latest.Length / 2)]);
            Refused<InvalidDataException>(() => clean.OpenCartridgeArchive(broken), "truncated archive");
            byte[] damaged = latest.ToArray();
            damaged[^48] ^= 1;
            File.WriteAllBytes(broken, damaged);
            Refused<InvalidDataException>(() => clean.OpenCartridgeArchive(broken), "damaged archive");
            Refused<ArgumentException>(() => clean.OpenCartridgeArchive(sentinel), "opening a solo file as a bank");
            Require(!clean.HasCartridgeArchive && valid.All(c => !c.BatteryModified && c.Read8(Backup) == 0xFF), "Failed validation contaminated the group");
            clean.OpenCartridgeArchive(bank);
            for (int i = 0; i < 4; i++) Require(valid[i].Read8(Backup) == 0x50 + i, "Valid retry after rejected last seat");
            clean.CloseCartridgeArchive();
            clean.Advance(64);
            Refused<InvalidOperationException>(() => clean.OpenCartridgeArchive(bank), "mid-game battery injection");
        }
        var two = Seats(rom, bios, 2);
        using (var pair = Cable.Connect(two[0], two[1]))
        {
            Refused<InvalidDataException>(() => pair.OpenCartridgeArchive(bank), "wrong seat count");
            Require(two.All(c => c.Read8(Backup) == 0xFF), "Count mismatch changed the live game");
            Refused<InvalidDataException>(() => pair.LoadPairState(bank), "using batteries as a pair checkpoint");
        }
        Refused<InvalidDataException>(() => two[0].LoadState(bank), "using batteries as a solo checkpoint");
        Require(File.ReadAllBytes(sentinel).SequenceEqual(solo) && File.ReadAllBytes(rtcFile).SequenceEqual(sidecar), "Normal battery files were touched");
        Console.WriteLine("Linked battery guards: wrong P4/count, damage, no mid-game import, competing writer, locked retry, external change and solo isolation PASS");
    }

    internal static int RunLinkBatteries(string[] args)
    {
        string? scratch = null;
        try
        {
            byte[] bytes = LinkLedgerRom.Build();
            if (args is ["--write-link-ledger", var path])
            {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(bytes);
                return 0;
            }
            if (args.Length is < 2 or > 3 || args[0] != "--link-batteries" || !File.Exists(args[1]))
            {
                Console.Error.WriteLine(LinkBatteryUsage);
                return 2;
            }
            string? bios = args.Length == 3 ? args[2] : null;
            scratch = Path.Combine("TestResults", $"link-batteries-{Guid.NewGuid():N}");
            Directory.CreateDirectory(scratch);
            string rom = Path.Combine(scratch, "ledger.gba");
            File.WriteAllBytes(rom, bytes);
            Ledger(rom, bios, scratch, 2);
            Ledger(rom, bios, scratch, 3);
            Ledger(rom, bios, scratch, 4);
            Media(scratch, bios);
            RewindBatteries(scratch, bios, 2);
            RewindBatteries(scratch, bios, 4);
            Guards(rom, bios, scratch);
            RealGame(args[1], bios, scratch);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        finally
        {
            if (scratch != null) Directory.Delete(scratch, true);
        }
    }
}
