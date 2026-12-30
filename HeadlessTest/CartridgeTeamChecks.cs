using System.Security.Cryptography;
using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;
using Exchange = WinFormsApp1.GBACore.CartridgeExchange;
using Pick = WinFormsApp1.GBACore.CartridgeExchange.TeamSeat;

internal static partial class CartridgeChecks
{
    internal const string TeamUsage = "HeadlessTest --cartridge-team <new.gbacarts> <source.gbacarts> <seat> <source.gbacarts> <seat> [up to four source/seat pairs] | --test-cartridge-team <Double.Maze.gba v1.2.0> [BIOS]";

    internal static int RunTeam(string[] args)
    {
        try
        {
            if (args[0] == "--cartridge-team" && args.Length is 6 or 8 or 10)
            {
                var opened = new Dictionary<string, Exchange>(StringComparer.OrdinalIgnoreCase);
                var roster = new List<Pick>();
                for (int index = 2; index < args.Length; index += 2)
                {
                    string path = Path.GetFullPath(args[index]);
                    if (!opened.TryGetValue(path, out var source)) opened[path] = source = Exchange.OpenArchive(path);
                    roster.Add(source.SelectForTeam(SeatNumber(args[index + 1])));
                }
                var created = Exchange.ComposeTeam(args[1], roster.ToArray());
                for (int i = 0; i < roster.Count; i++)
                    Console.WriteLine($"P{i + 1} <- {roster[i].Source.ArchivePath}, P{roster[i].Info.Number}");
                Console.WriteLine($"Created {created.ArchivePath}; source archives unchanged.");
                return 0;
            }
            if (args[0] == "--test-cartridge-team" && args.Length is 2 or 3 && File.Exists(args[1]))
            {
                CheckTeams(args[1], args.Length == 3 ? args[2] : null);
                return 0;
            }
            Console.Error.WriteLine(TeamUsage);
            return 2;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static Cable TeamCable(GBACore[] cores) => cores.Length == 2
        ? Cable.Connect(cores[0], cores[1]) : Cable.ConnectGroup(cores);

    private static Exchange LedgerPair(string path, string rom, string? bios, bool second)
    {
        var cores = Seats(rom, bios, 2);
        using (var wire = TeamCable(cores))
        {
            wire.OpenCartridgeArchive(path);
            Frames(wire, cores, 12);
            Frames(wire, cores, 3, second ? 3 : 1, 2);
            Frames(wire, cores, 3);
            if (second) Frames(wire, cores, 3, 0, 2);
            Frames(wire, cores, 6);
            LedgerValues(cores, [0, 0], second ? [5, 8] : [1, 4], false);
        }
        return Exchange.OpenArchive(path);
    }

    private static void ColdLedger(string rom, string? bios, Exchange bank, int[] values, int editSeat = -1)
    {
        var cores = Seats(rom, bios, values.Length);
        using var wire = TeamCable(cores);
        wire.OpenCartridgeArchive(bank.ArchivePath);
        Require(cores.All(c => c.TotalCycles == 0), "Composing or opening a roster executed guest code");
        Frames(wire, cores, 14);
        LedgerValues(cores, values, values, true);
        if (editSeat >= 0)
        {
            var keys = new int[values.Length];
            keys[editSeat] = 1;
            Frames(wire, cores, 3, keys);
            Frames(wire, cores, 6);
            var changed = (int[])values.Clone();
            changed[editSeat] = (changed[editSeat] + 1) & 15;
            LedgerValues(cores, values, changed, true);
            Require(wire.FlushCartridgeArchive() == (1 << editSeat), "Unexpected changed seat after playing the new team");
        }
    }

    private static void CheckCopies(string dir, string prefix, Exchange result, string[] roms, params Pick[] chosen)
    {
        Require(result.SeatCount == chosen.Length, "Wrong destination seat count");
        for (int i = 0; i < chosen.Length; i++)
        {
            var old = chosen[i].Info;
            var copied = result.Describe(i + 1);
            Require(copied.Number == i + 1 && copied.RomSha256 == old.RomSha256 && copied.HasClock == old.HasClock &&
                    copied.Media == old.Media && copied.DataBytes == old.DataBytes, "Wrong identity, geometry or output seat number");
            result.VerifyRom(i + 1, roms[i]);
            if (old.DataBytes == 0 && !old.HasClock) continue;
            string[] origin = chosen[i].Source.ExportSeat(old.Number, roms[i], Path.Combine(dir, $"{prefix}-{i}-old"));
            string[] output = result.ExportSeat(i + 1, roms[i], Path.Combine(dir, $"{prefix}-{i}-new"));
            Require(origin.Select(Path.GetExtension).SequenceEqual(output.Select(Path.GetExtension)), "Missing raw or clock component");
            for (int j = 0; j < origin.Length; j++) CopyEqual(output[j], File.ReadAllBytes(origin[j]), "Selected cartridge bytes changed");
        }
    }

    private static void MixedTeam(string dir, string? bios)
    {
        string sram = MakeMediaRom(dir, "clocked", "SRAM_V113", rtc: true);
        string flash = MakeMediaRom(dir, "flash", "FLASH1M_V103");
        string clockCart = MakeMediaRom(dir, "rtc-alone", "", rtc: true);
        string eeprom = MakeMediaRom(dir, "unprobed", "EEPROM_V124");
        string a = Bank(dir, "media-a"), b = Bank(dir, "media-b");
        var clock = new ManualClock();
        {
            var source = new[] { Boot(sram, bios, clock), Boot(flash, bios, clock) };
            using var pair = TeamCable(source);
            pair.OpenCartridgeArchive(a);
            source[0].Write8(Backup + 7, 0xA3);
            source[0].Write16(Gpio + 4, 1);
            Set(source[0], 0x64, 0x24, 0x02, 0x28, 3, 0x23, 0x59, 0x58);
            ProgramFlash(source[1], 0xFFFF, 0x25);
            FlashBank(source[1], 1);
            ProgramFlash(source[1], 0xFFFF, 0xF2);
        }
        {
            var source = new[] { Boot(clockCart, bios, clock), Boot(eeprom, bios, clock) };
            using var pair = TeamCable(source);
            pair.OpenCartridgeArchive(b);
            source[0].Write16(Gpio + 4, 1);
            Set(source[0], 0x64, 0x24, 0x03, 0x04, 1, 0x12, 0x34, 0x56);
        }
        var first = Exchange.OpenArchive(a);
        var second = Exchange.OpenArchive(b);
        var choices = new[] { second.SelectForTeam(2), first.SelectForTeam(2), second.SelectForTeam(1), first.SelectForTeam(1) };
        string[] images = [eeprom, flash, clockCart, sram];
        var group = Exchange.ComposeTeam(Bank(dir, "mixed-four"), choices);
        CheckCopies(dir, "mixed", group, images, choices);
        clock.Now = clock.Now.AddSeconds(3);
        var cores = images.Select(path => Boot(path, bios, clock)).ToArray();
        using (var wire = TeamCable(cores))
        {
            wire.OpenCartridgeArchive(group.ArchivePath);
            Require(cores[0].EepromCapacity == 0 && cores[1].Read8(Backup + 0xFFFF) == 0x25, "Lost unknown EEPROM or Flash bank 0");
            FlashBank(cores[1], 1);
            Require(cores[1].Read8(Backup + 0xFFFF) == 0xF2 && cores[3].Read8(Backup + 7) == 0xA3, "Lost Flash bank 1 or SRAM");
            cores[2].Write16(Gpio + 4, 1);
            cores[3].Write16(Gpio + 4, 1);
            Require(Get(cores[2], 0x65, 7) == "24030401923459" && Get(cores[3], 0x65, 7) == "24022904000001",
                    "RTC-only or combined RTC did not travel with its seat");
            EepromFrame(wire, cores[0], [1, 0, .. Bits(2, 6), .. Enumerable.Repeat(0xA7, 8).SelectMany(x => Bits(x, 8)), 0]);
            Require(cores[0].EepromCapacity == 512, "Adopted an EEPROM geometry before the guest chose it");
        }
        var updated = Exchange.OpenArchive(group.ArchivePath);
        var reduced = Exchange.ComposeTeam(Bank(dir, "eeprom-to-pair"), updated.SelectForTeam(3), updated.SelectForTeam(1));
        var cold = new[] { Boot(clockCart, bios, clock), Boot(eeprom, bios, clock) };
        using (var pair = TeamCable(cold))
        {
            pair.OpenCartridgeArchive(reduced.ArchivePath);
            Require(cold[1].EepromCapacity == 512, "Known EEPROM geometry did not follow the new seat");
            EepromFrame(pair, cold[1], [1, 1, .. Bits(2, 6), 0]);
            DmaOnLink(pair, cold[1], true, 68);
            Require(Enumerable.Range(0, 68).Select(i => (int)cold[1].Peek16(Buffer + (uint)(2 * i)))
                .SequenceEqual(new int[4].Concat(Enumerable.Repeat(0xA7, 8).SelectMany(x => Bits(x, 8)))), "Moved EEPROM serial read failed");
        }
        Console.WriteLine("Team media: complete SRAM/RTC and clock-only records, both Flash banks and unknown/known EEPROM cold access PASS");
    }

    private static void TeamGuards(string dir, string rom, string? bios, Exchange alpha, Exchange beta)
    {
        string target = Bank(dir, "not-created");
        var a = alpha.SelectForTeam(1);
        var b = beta.SelectForTeam(1);
        Refused<ArgumentException>(() => Exchange.ComposeTeam(target, a), "one-player team");
        Refused<ArgumentException>(() => Exchange.ComposeTeam(target, a, b, a, b, a), "five-player team");
        Refused<ArgumentNullException>(() => Exchange.ComposeTeam(target, a, null!), "missing player");
        Refused<ArgumentException>(() => Exchange.ComposeTeam(target, a, Exchange.OpenArchive(alpha.ArchivePath).SelectForTeam(1)), "same source seat twice");
        Refused<ArgumentOutOfRangeException>(() => alpha.SelectForTeam(0), "seat zero");
        Refused<ArgumentOutOfRangeException>(() => beta.SelectForTeam(3), "missing seat");
        Refused<IOException>(() => Exchange.ComposeTeam(alpha.ArchivePath, a, b), "source as destination");
        string sentinel = Bank(dir, "unrelated");
        File.WriteAllText(sentinel, "existing unrelated data");
        Refused<IOException>(() => Exchange.ComposeTeam(sentinel, a, b), "existing destination");
        Require(File.ReadAllText(sentinel) == "existing unrelated data", "Existing file was overwritten");
        string corrupt = Bank(dir, "broken");
        byte[] bad = File.ReadAllBytes(beta.ArchivePath);
        bad[^40] ^= 1;
        File.WriteAllBytes(corrupt, bad);
        Refused<InvalidDataException>(() => Exchange.OpenArchive(corrupt), "damaged source");
        Require(!File.Exists(target), "Invalid roster published a file");
        {
            var running = Seats(rom, bios, 2);
            using var wire = TeamCable(running);
            wire.OpenCartridgeArchive(beta.ArchivePath);
            Refused<IOException>(() => Exchange.ComposeTeam(target, a, b), "active source");
            Require(!File.Exists(target), "Partial output despite active source");
            using var released = new FileStream(alpha.ArchivePath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        // Two previews of one pathname can be different generations. Checking just
        // the first snapshot per path would silently accept the stale second seat.
        string path = Bank(dir, "changed");
        File.Copy(alpha.ArchivePath, path);
        var old = Exchange.OpenArchive(path);
        File.Copy(beta.ArchivePath, path, true);
        var current = Exchange.OpenArchive(path);
        var fresh = Seats(rom, bios, 2);
        using (var startup = TeamCable(fresh))
        {
            Refused<IOException>(() => startup.OpenVerifiedCartridgeArchive(old), "launch with changed progress");
            File.Move(path, path + ".moved");
            try
            {
                Refused<FileNotFoundException>(() => startup.OpenVerifiedCartridgeArchive(current), "silently replacing a missing roster");
                Require(!File.Exists(path) && !startup.HasCartridgeArchive && fresh.All(c => c.TotalCycles == 0 && c.Read8(Backup) == 255),
                        "Rejected launch touched a cartridge or created an empty bank");
            }
            finally { File.Move(path + ".moved", path); }
            startup.OpenVerifiedCartridgeArchive(current);
            Frames(startup, fresh, 12);
            LedgerValues(fresh, [5, 8], [5, 8], true);
        }
        Refused<IOException>(() => Exchange.ComposeTeam(target, current.SelectForTeam(1), old.SelectForTeam(2)), "stale second preview");
        Require(!File.Exists(target), "Stale preview created an output");
        using (var locked = new FileStream(target + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Refused<IOException>(() => Exchange.ComposeTeam(target, a, b), "busy destination");
        Require(!File.Exists(target), "Destination lease failure created an archive");
        using var start = new ManualResetEventSlim(false);
        Task<int> Attempt(int order) => Task.Run(() =>
        {
            start.Wait();
            try
            {
                Exchange.ComposeTeam(target, order == 0 ? new[] { a, b } : new[] { b, a });
                return order;
            }
            catch (IOException) { return -1; }
        });
        var attempts = new[] { Attempt(0), Attempt(1) };
        start.Set();
        Task.WaitAll(attempts);
        var winners = attempts.Select(task => task.Result).Where(result => result >= 0).ToArray();
        Require(winners.Length == 1, "Two writers did not produce exactly one winner");
        var final = Exchange.OpenArchive(target);
        CheckCopies(dir, "winner", final, [rom, rom], winners[0] == 0 ? new[] { a, b } : new[] { b, a });
        Require(!Directory.EnumerateFiles(dir, "*.tmp").Any(), "Failed composition left a partial archive");
        Console.WriteLine("Team guards: duplicate, count, stale/busy inputs, damaged archive and occupied output rejected; concurrent creators produced one complete team");
    }

    private static void MazeTeam(string dir, string rom, string ledger, string? bios, Exchange other)
    {
        using (var f = File.OpenRead(rom))
            Require(Convert.ToHexString(SHA256.HashData(f)) == MazeSha, "Use original Double Maze v1.2.0");
        string source = Bank(dir, "double-maze");
        var originals = Seats(rom, bios, 2);
        using (var wire = TeamCable(originals))
        {
            wire.OpenCartridgeArchive(source);
            PlayFirstMazeLevel((n, p, q) => Frames(wire, originals, n, p, q));
            Require(originals[0].Read8(Backup + 8) == 1 && originals[1].Read8(Backup + 8) != 1, "Missing distinct guest progress");
        }
        byte[] unchanged = File.ReadAllBytes(source);
        var maze = Exchange.OpenArchive(source);
        string group = Bank(dir, "maze-group");
        Exchange.ComposeTeam(group, other.SelectForTeam(1), maze.SelectForTeam(2), other.SelectForTeam(2), maze.SelectForTeam(1));
        var fresh = new[] { Boot(ledger, bios), Boot(rom, bios), Boot(ledger, bios), Boot(rom, bios) };
        var refs = Seats(rom, bios, 2);
        for (int i = 0; i < 2; i++)
        {
            string save = Path.Combine(dir, $"maze-ref-{i}.sav");
            File.WriteAllBytes(save, originals[i].SRAM);
            refs[i].LoadBattery(save);
        }
        using var wire4 = TeamCable(fresh);
        wire4.OpenCartridgeArchive(group);
        foreach (var (n, key) in new[] { (74, 0), (3, 1), (55, 0), (3, 1), (55, 0) })
        {
            Frames(wire4, fresh, n, 0, key, 0, key);
            foreach (var reference in refs) HardwareChecks.Advance(reference, n, key);
        }
        for (int i = 0; i < 2; i++)
        {
            var moved = fresh[i == 0 ? 3 : 1];
            moved.RenderFrame();
            refs[i].RenderFrame();
            Require(moved.SRAM.SequenceEqual(refs[i].SRAM) && moved.FramePixels.SequenceEqual(refs[i].FramePixels), "Moved Double Maze progress differs from its own raw-save control");
        }
        Require(fresh[3].Read8(Backup + 8) == 1 && fresh[1].Read8(Backup + 8) != 1 &&
                !fresh[1].FramePixels.SequenceEqual(fresh[3].FramePixels), "Cleared level did not follow P1 to P4");
        CopyEqual(source, unchanged, "Source Double Maze archive changed");
        Console.WriteLine("Double Maze team: cleared level followed P1 to P4, untouched player to P2; both cold screens and full SRAM matched solo controls");
    }

    private static void CheckTeams(string maze, string? bios)
    {
        string dir = Path.Combine("TestResults", $"team-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string rom = Path.Combine(dir, "Ledger.gba");
            File.WriteAllBytes(rom, LinkLedgerRom.Build());
            var a = LedgerPair(Bank(dir, "Alpha"), rom, bios, false);
            var b = LedgerPair(Bank(dir, "Beta"), rom, bios, true);
            byte[] a0 = File.ReadAllBytes(a.ArchivePath), b0 = File.ReadAllBytes(b.ArchivePath);
            var picks = new[] { b.SelectForTeam(2), a.SelectForTeam(1), b.SelectForTeam(1), a.SelectForTeam(2) };
            var four = Exchange.ComposeTeam(Bank(dir, "four"), picks);
            CheckCopies(dir, "four", four, Enumerable.Repeat(rom, 4).ToArray(), picks);
            ColdLedger(rom, bios, four, [8, 1, 5, 4], editSeat: 2);
            var played = Exchange.OpenArchive(four.ArchivePath);
            var three = Exchange.ComposeTeam(Bank(dir, "three"), played.SelectForTeam(3), played.SelectForTeam(4), played.SelectForTeam(1));
            ColdLedger(rom, bios, three, [6, 4, 8]);
            var pair = Exchange.ComposeTeam(Bank(dir, "two"), three.SelectForTeam(2), three.SelectForTeam(1));
            ColdLedger(rom, bios, pair, [4, 6]);
            ColdLedger(rom, bios, a, [1, 4]);
            ColdLedger(rom, bios, b, [5, 8]);
            Console.WriteLine("Team Ledger: two pairs to 4, then 3 and 2; cold counters 8/1/5/4, 6/4/8 and 4/6 with correct cable IDs");
            MixedTeam(dir, bios);
            TeamGuards(dir, rom, bios, a, b);
            MazeTeam(dir, maze, rom, bios, a);
            CopyEqual(a.ArchivePath, a0, "Alpha source changed");
            CopyEqual(b.ArchivePath, b0, "Beta source changed");
            Console.WriteLine("Team sources: both original archives remained byte-identical after composition and playing the new roster");
        }
        finally { Directory.Delete(dir, true); }
    }
}
