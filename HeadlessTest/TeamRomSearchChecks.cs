using System.Security.Cryptography;
using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;
using Exchange = WinFormsApp1.GBACore.CartridgeExchange;

internal static partial class CartridgeChecks
{
    internal const string ReopenUsage = "HeadlessTest --team-roms <archive.gbacarts> <ROM folder> [--top-only] | --test-team-reopen <Double.Maze.gba v1.2.0> [BIOS]";

    private sealed class ScanCallback(Action<Exchange.RomScanProgress> onProgress) : IProgress<Exchange.RomScanProgress>
    {
        public void Report(Exchange.RomScanProgress value) => onProgress(value);
    }

    private static string Subfolder(string parent, string name) => Directory.CreateDirectory(Path.Combine(parent, name)).FullName;

    private static string Place(string path, byte[] bytes)
    {
        File.WriteAllBytes(path, bytes);
        return Path.GetFullPath(path);
    }

    private static void LookupRules(string scratch, string ledger, string maze, string? bios)
    {
        string lib = Subfolder(scratch, "library"), sub = Subfolder(lib, "translated titles");
        string file = Bank(scratch, "collection");
        EmptyBank(file, [maze, ledger, maze, ledger], bios);
        var view = Exchange.OpenArchive(file);
        byte[] unchanged = File.ReadAllBytes(file), a = File.ReadAllBytes(maze), b = File.ReadAllBytes(ledger);
        byte[] sameSize = (byte[])a.Clone();
        sameSize[^1] ^= 1;
        Place(Path.Combine(lib, "Double.Maze.gba"), sameSize); // correct name and length, wrong contents
        Place(Path.Combine(lib, "zipped.zip"), a);
        Place(Path.Combine(lib, "solo.sav"), a);
        Place(Path.Combine(lib, "empty.gba"), []);
        string hidden = Place(Path.Combine(lib, "private.gba"), a);
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        string selected = Place(Path.Combine(lib, "A-renamed.GBA"), b);
        Place(Path.Combine(lib, "B-another-copy.gba"), b);
        Place(Path.Combine(sub, "00-nested-copy.gba"), b);
        string nested = Place(Path.Combine(sub, "unrelated-name.gba"), a);
        using (var oversized = new FileStream(Path.Combine(lib, "too-big.gba"), FileMode.CreateNew, FileAccess.Write))
            oversized.SetLength(32L * 1024 * 1024 + 1);
        using var blocked = new FileStream(Path.Combine(lib, "locked.gba"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        blocked.Write(a);
        var shallow = view.FindTeamRoms(lib, false);
        Require(!shallow.Complete && shallow.Summary.Needed == 2 && shallow.Summary.Found == 1 && shallow.Summary.Skipped >= 4 &&
                shallow.PathForSeat(1) == null && shallow.PathForSeat(3) == null && shallow.PathForSeat(2) == selected &&
                shallow.PathForSeat(4) == selected, "Shallow lookup admitted a hidden, wrong, unreadable or nested ROM");
        Refused<InvalidOperationException>(() => shallow.PathsForLaunch(), "starting partial team");
        var all = view.FindTeamRoms(lib);
        string[] expected = [nested, selected, nested, selected];
        Require(all.Complete && all.Summary.Found == 2 && all.Summary.Needed == 2 && all.Summary.Folders == 2 &&
                all.PathsForLaunch().SequenceEqual(expected), "Incorrect seat order or duplicate ROM preference");
        string[] userArray = all.PathsForLaunch();
        userArray[1] = nested;
        Require(all.PathForSeat(2) == selected && view.FindTeamRoms(lib).PathsForLaunch().SequenceEqual(expected), "Result is mutable or scan is nondeterministic");
        Refused<ArgumentOutOfRangeException>(() => all.PathForSeat(0), "seat zero");
        Refused<ArgumentException>(() => view.FindTeamRoms(Path.GetPathRoot(lib)!), "entire drive");
        Refused<ArgumentException>(() => view.FindTeamRoms(@"\\vb-gba-test.invalid\roms"), "network share");
        using var cancel = new CancellationTokenSource();
        var callback = new ScanCallback(p => { if (p.Hashed > 0) cancel.Cancel(); });
        Refused<OperationCanceledException>(() => view.FindTeamRoms(lib, true, cancel.Token, callback), "partial result from cancelled scan");
        Refused<OperationCanceledException>(() => all.PathsForLaunch(cancel.Token), "cancelled launch verification");
        CopyEqual(file, unchanged, "A search changed cartridge progress");
        Console.WriteLine("Team ROM lookup: renamed ROMs, duplicate copies, same-name decoy, missing seats, bounded files, folder scope and cancellation PASS");
    }

    private static void ChangedInputs(string scratch, string rom, string? bios)
    {
        string lib = Subfolder(scratch, "edits"), found = Path.Combine(lib, "renamed.gba");
        byte[] original = File.ReadAllBytes(rom);
        Place(found, original);
        var initial = LedgerPair(Bank(scratch, "before"), rom, bios, second: false);
        var newer = LedgerPair(Bank(scratch, "after"), rom, bios, second: true);
        string bank = Bank(scratch, "preview");
        File.Copy(initial.ArchivePath, bank);
        var view = Exchange.OpenArchive(bank);
        var plan = view.FindTeamRoms(lib);
        Require(plan.Complete, "Fixture is not resolved");
        byte[] changed = (byte[])original.Clone();
        changed[^1] ^= 0x20;
        Place(found, changed);
        Refused<InvalidDataException>(() => plan.PathsForLaunch(), "substituted ROM before launch");
        Require(!view.FindTeamRoms(lib).Complete, "Same filename treated as identity");
        File.Delete(found);
        Refused<FileNotFoundException>(() => plan.PathsForLaunch(), "deleted ROM before launch");
        Place(found, original);
        string[] selected = plan.PathsForLaunch();
        // Verify the final fence even when the ROM changes AFTER the preview check.
        Place(found, changed);
        var altered = selected.Select(p => Boot(p, bios)).ToArray();
        using (var session = TeamCable(altered))
        {
            Refused<InvalidDataException>(() => session.OpenVerifiedCartridgeArchive(view), "booted bytes do not match the archive");
            Require(!session.HasCartridgeArchive && altered.All(c => c.TotalCycles == 0 && c.Read8(Backup) == 255), "Late ROM mismatch modified live seats");
        }
        Place(found, original);
        File.Copy(newer.ArchivePath, bank, true);
        Refused<IOException>(() => plan.PathsForLaunch(), "stale progress at play time");
        Refused<IOException>(() => view.FindTeamRoms(lib), "stale archive before scan");
        var latest = Exchange.OpenArchive(bank);
        var live = Seats(rom, bios, 2);
        using (var running = TeamCable(live))
        {
            running.OpenVerifiedCartridgeArchive(latest);
            Refused<IOException>(() => latest.FindTeamRoms(lib), "a team already in use");
        }
        CopyEqual(bank, File.ReadAllBytes(newer.ArchivePath), "Rejected launch touched source archive");
        File.Delete(bank);
        Refused<FileNotFoundException>(() => plan.PathsForLaunch(), "deleted team recreated at launch");
        Require(!File.Exists(bank), "A missing progress file was recreated");
        Console.WriteLine("Team reopen guards: changed/missing ROM, changed/missing archive, active lease and late cartridge substitution refused without booting");
    }

    private static void RealReopen(string directory, string ledger, string maze, string? bios)
    {
        var mazePath = Bank(directory, "puzzle");
        var pair = Seats(maze, bios, 2);
        using (var wire = TeamCable(pair))
        {
            wire.OpenCartridgeArchive(mazePath);
            PlayFirstMazeLevel((n, p, q) => Frames(wire, pair, n, p, q));
            Require(pair[0].Read8(Backup + 8) == 1 && pair[1].Read8(Backup + 8) != 1, "Guest progress fixture missing");
        }
        var puzzle = Exchange.OpenArchive(mazePath);
        var counter = LedgerPair(Bank(directory, "counters"), ledger, bios, second: false);
        string library = Subfolder(directory, "moved ROMs");
        string newLedger = Place(Path.Combine(Subfolder(library, "A"), "other-title.gba"), File.ReadAllBytes(ledger));
        string newMaze = Place(Path.Combine(Subfolder(library, "B"), "my puzzle.GBA"), File.ReadAllBytes(maze));
        Place(Path.Combine(library, "Double.Maze.gba"), File.ReadAllBytes(ledger)); // same name as P2's game; contents are suitable only for Ledger seats
        for (int count = 2; count <= 4; count++)
        {
            var picks = new[] { counter.SelectForTeam(2), puzzle.SelectForTeam(1), counter.SelectForTeam(1), puzzle.SelectForTeam(2) };
            var view = Exchange.ComposeTeam(Bank(directory, $"saved-{count}"), picks.Take(count).ToArray());
            byte[] before = File.ReadAllBytes(view.ArchivePath);
            var plan = view.FindTeamRoms(library);
            var paths = plan.PathsForLaunch();
            CopyEqual(view.ArchivePath, before, "Discovery or preview modified the archive");
            Require(paths.Length == count && paths[1] == newMaze && paths[0] != newMaze && paths[0] != newLedger, "Not using the correct contents in seat order");
            var cores = paths.Select(p => Boot(p, bios)).ToArray();
            using (var game = TeamCable(cores))
            {
                game.OpenVerifiedCartridgeArchive(view);
                Require(cores.All(c => c.TotalCycles == 0), "Archive started as a checkpoint, not a cold boot");
                for (int i = 0; i < count; i++)
                {
                    if ((i & 1) == 0) Require(cores[i].Read8(Backup + 2) == (i == 0 ? 4 : 1), "Wrong Ledger seat data");
                    else Require(cores[i].SRAM.SequenceEqual(pair[i == 1 ? 0 : 1].SRAM), "Wrong complete Double Maze SRAM");
                }
                Frames(game, cores, 74);
                int[] keys = Enumerable.Range(0, count).Select(i => i % 2 == 0 ? 0 : 1).ToArray();
                Frames(game, cores, 3, keys);
                Frames(game, cores, 50);
                for (int i = 0; i < count; i += 2)
                    Require(cores[i].Peek16(LinkLedgerRom.Record) == (i == 0 ? 4 : 1), "The game did not read the relocated seat at boot");
                Require(cores[1].Read8(Backup + 8) == 1, "Cleared level lost from P2");
                if (count == 4)
                {
                    Require(cores[3].Read8(Backup + 8) != 1, "Progress leaked into P4");
                    for (int i = 0; i < 2; i++)
                    {
                        var solo = Boot(maze, bios);
                        string raw = Path.Combine(directory, $"control-{i}.sav");
                        File.WriteAllBytes(raw, pair[i].SRAM);
                        solo.LoadBattery(raw);
                        HardwareChecks.Advance(solo, 74);
                        HardwareChecks.Advance(solo, 3, 1);
                        HardwareChecks.Advance(solo, 50);
                        solo.RenderFrame();
                        cores[1 + 2 * i].RenderFrame();
                        Require(solo.FramePixels.SequenceEqual(cores[1 + 2 * i].FramePixels), "Reopened Double Maze screen differs from individual save control");
                    }
                }
            }
            Console.WriteLine($"  {count} seats: two distinct ROM images resolved; guest boot records and independent saves matched");
        }
        Console.WriteLine("Team reopen cold boots: 2/2, 3/3 and 4/4 seats from relocated cartridges; both Double Maze screens matched solo controls");
    }

    internal static int RunTeamRomSearch(string[] args)
    {
        try
        {
            if ((args is ["--team-roms", _, _] or ["--team-roms", _, _, "--top-only"]))
            {
                var plan = Exchange.OpenArchive(args[1]).FindTeamRoms(args[2], recursive: args.Length == 3);
                for (int i = 1; i <= plan.Archive.SeatCount; i++)
                    Console.WriteLine($"P{i} | {plan.PathForSeat(i) ?? "MISSING"} | {plan.Archive.Describe(i).RomSha256}");
                Console.WriteLine($"Distinct ROMs: {plan.Summary.Found}/{plan.Summary.Needed}. Files hashed: {plan.Summary.Hashed}. Skipped: {plan.Summary.Skipped}.");
                return plan.Complete ? 0 : 1;
            }
            if (args.Length is < 2 or > 3 || args[0] != "--test-team-reopen" || !File.Exists(args[1]))
            {
                Console.Error.WriteLine(ReopenUsage);
                return 2;
            }
            using (var file = File.OpenRead(args[1]))
                Require(Convert.ToHexString(SHA256.HashData(file)) == MazeSha, "Use Double Maze v1.2.0 from its author");
            string scratch = Path.Combine("TestResults", $"team-lookup-{Guid.NewGuid():N}");
            Directory.CreateDirectory(scratch);
            try
            {
                string ledger = Place(Path.Combine(scratch, "ledger.gba"), LinkLedgerRom.Build());
                string? bios = args.Length == 3 ? args[2] : null;
                LookupRules(scratch, ledger, args[1], bios);
                ChangedInputs(scratch, ledger, bios);
                RealReopen(scratch, ledger, args[1], bios);
                return 0;
            }
            finally { Directory.Delete(scratch, true); }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
