using System.Security.Cryptography;
using WinFormsApp1;
using Cable = WinFormsApp1.GBACore.MultiplayerCable;
using Checkpoint = WinFormsApp1.GBACore.MultiplayerCable.LinkCheckpoint;
using CableKind = WinFormsApp1.GBACore.LocalCableKind;

internal static partial class CartridgeChecks
{
    internal const string CheckpointUsage = "HeadlessTest --checkpoint-roms <file.gbalink|file.gbagroup> [ROM folder [--top-only]] | --test-checkpoint-open [16 KiB BIOS]";
    private const uint SioData = 0x04000120, SioControl = 0x04000128, SioSend = 0x0400012A;

    internal static int RunCheckpointOpen(string[] args)
    {
        try
        {
            if (args is ["--checkpoint-roms", _] or ["--checkpoint-roms", _, _] or ["--checkpoint-roms", _, _, "--top-only"])
            {
                var file = Checkpoint.Open(args[1]);
                Console.WriteLine($"{file.SeatCount} GBA | {file.Kind} | {file.CompletedTransfers} completed | {(file.TransferInProgress ? "in flight" : "idle")}");
                Console.WriteLine($"Firmware: {file.BiosSha256 ?? "HLE"}");
                var matches = args.Length > 2 ? file.FindTeamRoms(args[2], recursive: args.Length == 3) : null;
                for (int i = 1; i <= file.SeatCount; i++)
                {
                    string result = matches == null ? "" : " | " + (matches.PathForSeat(i) ?? "MISSING");
                    Console.WriteLine($"P{i}{(file.IsStopped(i) ? " STOP" : "")} | {file.RomSha256(i)}{result}");
                }
                if (matches != null)
                    Console.WriteLine($"Distinct ROMs: {matches.Summary.Found}/{matches.Summary.Needed}. Files hashed: {matches.Summary.Hashed}. Skipped: {matches.Summary.Skipped}.");
                return matches == null || matches.Complete ? 0 : 1;
            }
            if (args is not (["--test-checkpoint-open"] or ["--test-checkpoint-open", _]))
            {
                Console.Error.WriteLine(CheckpointUsage);
                return 2;
            }
            string? bios = args.Length == 2 ? args[1] : null;
            string dir = Subfolder("TestResults", $"checkpoint-open-{Guid.NewGuid():N}");
            try
            {
                string library = Subfolder(dir, "moved ROMs");
                string ledger = Place(Path.Combine(dir, "Ledger.gba"), LinkLedgerRom.Build());
                string other = MakeMediaRom(dir, "Other", "SRAM_V113");
                File.Copy(ledger, Path.Combine(Subfolder(library, "nested"), "renamed.GBA"));
                File.Copy(other, Path.Combine(library, "another.gba"));
                string solo = Place(Path.Combine(library, "nested", "renamed.sav"), [0x44, 0x55, 0x66]);
                for (int count = 2; count <= 4; count++) ReopenLedger(dir, library, ledger, bios, count);
                Console.WriteLine("Checkpoint open: 2/3/4 GBA in flight; every saved screen and both immediate and continued files matched");
                ReopenSerial(dir, library, ledger, other, bios);
                Console.WriteLine("Checkpoint cables: normal 8/32-bit shifts, full-duplex UART with queued bytes, STOP and RTC PASS");
                CheckpointGuards(dir, library, ledger, other, bios);
                CopyEqual(solo, [0x44, 0x55, 0x66], "Direct launch wrote a solo battery");
                Console.WriteLine("Checkpoint guards: incomplete, cancelled, corrupt, stale and mismatched inputs refused; no archive or solo save changed");
                return 0;
            }
            finally { Directory.Delete(dir, true); }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void SaveLink(Cable wire, string path)
    {
        if (wire.PlayerCount == 2) wire.SavePairState(path);
        else wire.SaveGroupState(path);
    }

    // The comparison includes all machine registers, full frames, cartridge data,
    // clock leads and serial event state, not only the visible transfer counter.
    private static void CompareReopened(string dir, string library, string? bios, string name,
                                        Cable original, GBACore[] machines, Action<Cable, GBACore[]> continueGame)
    {
        string ext = machines.Length == 2 ? ".gbalink" : ".gbagroup";
        string file = Path.Combine(dir, name + ext), expected = Path.Combine(dir, "reference" + ext), actual = Path.Combine(dir, "resumed" + ext);
        SaveLink(original, file);
        byte[] before = File.ReadAllBytes(file);
        var preview = Checkpoint.Open(file);
        Require(preview.SeatCount == machines.Length && preview.Kind == original.Kind && preview.TransferInProgress &&
                preview.CompletedTransfers == original.CompletedTransfers, name + ": incorrect cable description");
        Require((preview.BiosSha256 == null) == (bios == null), "Incorrect firmware mode");
        preview.VerifyFirmware(bios);
        var plan = preview.FindTeamRoms(library);
        Require(plan.Complete && plan.Summary.Needed == (original.Kind == CableKind.Multiplayer ? 1 : 2), name + ": ROM discovery");
        var seats = plan.PathsForLaunch().Select(path => Boot(path, bios)).ToArray();
        using var fresh = preview.Kind switch
        {
            CableKind.NormalSerial => Cable.ConnectNormal(seats[0], seats[1]),
            CableKind.Uart => Cable.ConnectUart(seats[0], seats[1]),
            _ => TeamCable(seats)
        };
        preview.Restore(fresh);
        Require(!fresh.HasCartridgeArchive && fresh.CompletedTransfers == original.CompletedTransfers, name + ": attached storage or wrong counter");
        for (int i = 0; i < seats.Length; i++)
        {
            Require(seats[i].TotalCycles == machines[i].TotalCycles && seats[i].FramePixels.SequenceEqual(machines[i].FramePixels) &&
                    seats[i].SRAM.SequenceEqual(machines[i].SRAM), $"{name}: P{i+1} did not reopen at the saved boundary");
        }
        SaveLink(fresh, actual);
        CopyEqual(actual, before, name + ": immediate file");
        continueGame(original, machines);
        continueGame(fresh, seats);
        SaveLink(original, expected);
        SaveLink(fresh, actual);
        CopyEqual(actual, File.ReadAllBytes(expected), name + ": resumed timeline");
        CopyEqual(file, before, name + ": opening changed the original checkpoint");
        Console.WriteLine($"  {name} | {preview.Kind} | {preview.SeatCount} seats | {preview.CompletedTransfers} -> {fresh.CompletedTransfers}");
    }

    private static void ReopenLedger(string dir, string library, string rom, string? bios, int count)
    {
        var seats = Seats(rom, bios, count);
        using var wire = TeamCable(seats);
        string bank = Bank(dir, "original-" + count);
        wire.OpenCartridgeArchive(bank);
        Frames(wire, seats, 12);
        Frames(wire, seats, 3, 1, 2, 3, 2);
        Frames(wire, seats, 3);
        if (count == 4) Frames(wire, seats, 3, 0, 0, 0, 2);
        Frames(wire, seats, 6);
        int[] current = new[] { 1, 4, 5, 8 }.Take(count).ToArray();
        LedgerValues(seats, new int[count], current, false);
        wire.FlushCartridgeArchive();
        byte[] saved = File.ReadAllBytes(bank);
        wire.Advance(LinkFrame, true);
        // Stop during a real guest-initiated packet, not a scripted replay of the inputs.
        for (int step = 0; step < 4000 && (seats[0].Peek16(SioControl) & 128) == 0; step++) wire.Advance(149, true);
        Require((seats[0].Peek16(SioControl) & 128) != 0 && wire.CompletedTransfers > 0, "Ledger packet not in flight");
        long completed = wire.CompletedTransfers;
        CompareReopened(dir, library, bios, "ledger-" + count, wire, seats, (link, cores) =>
        {
            LedgerValues(cores, new int[count], current, false);
            link.Advance(153);
            for (int i = 0; i < 4; i++) link.Advance(LinkFrame, true);
            Require(link.CompletedTransfers > completed, "Reopened Ledger packet never finished");
            LedgerValues(cores, new int[count], current, false);
        });
        CopyEqual(bank, saved, "Direct resume wrote the source team's progress");
    }

    private static void ReopenSerial(string dir, string library, string ledger, string other, string? bios)
    {
        var a = Boot(ledger, bios);
        var b = Boot(other, bios);
        a.IsHalted = b.IsHalted = true;
        a.FramePixels[0] = unchecked((int)0xFFFF0055);
        b.FramePixels[^1] = unchecked((int)0xFF3311FF);
        foreach (int bits in new[] { 8, 32 })
        {
            using var wire = Cable.ConnectNormal(a, b);
            int mode = bits == 32 ? 0x1000 : 0;
            a.Write16(SioControl, (ushort)mode);
            b.Write16(SioControl, (ushort)(mode | 11));
            if (bits == 32)
            {
                a.Write32(SioData, 0xAABBCCDD);
                b.Write32(SioData, 0x01234567);
            }
            else
            {
                a.Write8(SioSend, 0xDD);
                b.Write8(SioSend, 0x67);
            }
            a.Write16(SioControl, (ushort)(mode | 0x88));
            b.Write16(SioControl, (ushort)(mode | 0x8B)); // P2 drives the fast clock.
            wire.Advance(44); // Five sampled bits and a launched sixth bit.
            CompareReopened(dir, library, bios, "serial-" + bits, wire, [a, b], (link, cores) =>
            {
                link.Advance(bits * 8 - 45);
                Require(link.CompletedTransfers == 0, "Early serial edge");
                link.Advance(1);
                uint data = bits == 8 ? SioSend : SioData;
                Require(link.CompletedTransfers == 1 && cores[0].Read8(data) == 0x67 && cores[1].Read8(data) == 0xDD, "Shift did not complete on the last clock");
            });
        }
        using (var wire = Cable.ConnectUart(a, b))
        {
            // Seven data bits, even parity, FIFO, flow control and 57600 baud.
            a.Write16(SioControl, 0x7F06);
            b.Write16(SioControl, 0x3002);
            foreach (byte value in new byte[] { 0xEA, 0x82, 0x35 }) a.Write8(SioSend, value);
            b.Write16(SioControl, 0x7F06);
            b.Write8(SioSend, 0x21);
            b.Write8(SioSend, 0xCB);
            wire.Advance(1000);
            CompareReopened(dir, library, bios, "uart", wire, [a, b], (link, cores) =>
            {
                link.Advance(20000);
                Require(link.CompletedTransfers == 5 && cores[0].Read8(SioSend) == 0x21 && cores[0].Read8(SioSend) == 0x4B &&
                        cores[1].Read8(SioSend) == 0x6A && cores[1].Read8(SioSend) == 2 && cores[1].Read8(SioSend) == 0x35,
                        "Queued UART bytes lost or delivered out of order");
            });
        }
        // Enter STOP through the guest SWI (cartridge code cannot write HALTCNT).
        string rtc = Place(Path.Combine(library, "clock.gba"), [.. SleepBeaconRom.Build(), .. "SIIRTC_V001"u8]);
        string sidecar = Place(Path.ChangeExtension(rtc, ".rtc"), [0x42, 0x37]);
        var sleeper = Boot(rtc, bios);
        string file = Path.Combine(dir, "sleep.gbalink");
        using (var pair = Cable.Connect(sleeper, b))
        {
            GBACore[] nodes = [sleeper, b];
            Frames(pair, nodes, 10);
            pair.Advance(LinkFrame, true);
            Frames(pair, nodes, 2, 1, 0);
            Frames(pair, nodes, 10);
            Require(sleeper.IsStopped && sleeper.HasRtc && sleeper.FramePixels.Any(pixel => pixel != 0), "Sleep Beacon fixture");
            pair.SavePairState(file);
        }
        var state = Checkpoint.Open(file);
        Require(state.IsStopped(1) && !state.IsStopped(2) && !state.TransferInProgress, "STOP frame layout");
        var restored = state.FindTeamRoms(library).PathsForLaunch().Select(path => Boot(path, bios)).ToArray();
        using var game = TeamCable(restored);
        state.Restore(game);
        Require(restored[0].HasRtc && restored[0].IsStopped && restored[0].FramePixels.SequenceEqual(sleeper.FramePixels) &&
                restored[1].FramePixels.SequenceEqual(b.FramePixels), "Embedded STOP frame or RTC not restored");
        CopyEqual(sidecar, [0x42, 0x37], "Reopening wrote a solo RTC sidecar");
    }

    private static void CheckpointGuards(string dir, string library, string ledger, string other, string? bios)
    {
        string file = Path.Combine(dir, "ledger-4.gbagroup");
        var preview = Checkpoint.Open(file);
        byte[] saved = File.ReadAllBytes(file);
        byte[] decoy = File.ReadAllBytes(ledger);
        decoy[^1] ^= 1;
        Place(Path.Combine(library, "Ledger.gba"), decoy);
        var incomplete = preview.FindTeamRoms(library, false);
        Require(!incomplete.Complete && incomplete.Summary.Found == 0, "Accepted same-name decoy");
        Refused<InvalidOperationException>(() => incomplete.PathsForLaunch(), "incomplete checkpoint");
        using var cancel = new CancellationTokenSource();
        var callback = new ScanCallback(p => { if (p.Hashed > 0) cancel.Cancel(); });
        Refused<OperationCanceledException>(() => preview.FindTeamRoms(library, true, cancel.Token, callback), "cancelled search");
        var plan = preview.FindTeamRoms(library);
        string[] paths = plan.PathsForLaunch();
        Require(paths.Distinct().Count() == 1 && paths[0].EndsWith("renamed.GBA"), "Wrong duplicated ROM preference");
        Place(paths[0], decoy);
        Refused<InvalidDataException>(() => plan.PathsForLaunch(), "replaced ROM");
        var wrongSeats = Seats(ledger, bios, 4);
        wrongSeats[^1] = Boot(paths[^1], bios);
        using (var link = TeamCable(wrongSeats))
        {
            Refused<InvalidDataException>(() => preview.Restore(link), "substituted last ROM after verification");
            Require(wrongSeats.All(c => c.TotalCycles == 0 && c.Read8(Backup) == 255), "Failed restore touched an earlier seat");
        }
        File.Copy(ledger, paths[0], true);
        var seats = Seats(ledger, bios, 4);
        using (var wire = TeamCable(seats))
        {
            preview.Restore(wire);
            seats[3].FramePixels[0] ^= 1;
            wire.SaveGroupState(file); // Another completely valid frame of the same team.
            Require(Checkpoint.Open(file).SeatCount == 4, "Invalid replacement fixture");
            Refused<IOException>(() => plan.PathsForLaunch(), "a stale checkpoint selection");
            Refused<IOException>(() => preview.Restore(wire), "another frame after path verification");
            File.Delete(file);
            Refused<FileNotFoundException>(() => preview.FindTeamRoms(library), "a missing checkpoint");
            Place(file, saved);
        }
        string badBios = Place(Path.Combine(dir, "other.bin"), new byte[16384]);
        Refused<InvalidDataException>(() => preview.VerifyFirmware(badBios), "unrelated BIOS or unwanted HLE override");
        if (bios != null) Refused<InvalidDataException>(() => preview.VerifyFirmware(null), "silent fallback to HLE");
        string mixed = Path.Combine(dir, "mixed.gbalink");
        using (var wire = Cable.Connect(Boot(ledger, bios), Boot(other, badBios))) wire.SavePairState(mixed);
        Refused<InvalidDataException>(() => Checkpoint.Open(mixed), "inconsistent firmware");
        using (var wire = TeamCable(Seats(ledger, badBios, 4)))
            Refused<InvalidDataException>(() => preview.Restore(wire), "wrong firmware loaded at launch");
        string bank = Bank(dir, "original-4");
        byte[] before = File.ReadAllBytes(bank);
        using (var wire = TeamCable(Seats(ledger, bios, 4)))
        {
            wire.OpenCartridgeArchive(bank);
            Refused<InvalidOperationException>(() => preview.Restore(wire), "direct launch with a live progress archive");
        }
        CopyEqual(bank, before, "Archive changed on a rejected launch");
        Refused<InvalidDataException>(() => Checkpoint.Open(bank), "a cartridge archive");
        using (var wrongCount = TeamCable(Seats(ledger, bios, 3)))
            Refused<InvalidDataException>(() => preview.Restore(wrongCount), "wrong number of seats");
        using (var wrongCable = TeamCable(Seats(ledger, bios, 2)))
            Refused<InvalidDataException>(() => Checkpoint.Open(Path.Combine(dir, "uart.gbalink")).Restore(wrongCable), "wrong cable");
        string bad = Path.Combine(dir, "damaged.gbagroup");
        Boot(ledger, bios).SaveState(bad);
        Refused<InvalidDataException>(() => Checkpoint.Open(bad), "a renamed solo slot");
        Refused<InvalidDataException>(() => Checkpoint.Open(Place(bad, saved[..^1])), "truncated group");
        void RejectPayload(string path, byte[] data)
        {
            // A valid outer checksum must not suppress the normal F9 decoder's inner checks.
            SHA256.HashData(data.AsSpan(0, data.Length - 32), data.AsSpan(data.Length - 32));
            Refused<InvalidDataException>(() => Checkpoint.Open(Place(path, data)), "invalid internal state");
        }
        byte[] damaged = (byte[])saved.Clone();
        damaged[damaged.AsSpan().LastIndexOf("VBGASLOT"u8) + 128] ^= 4;
        RejectPayload(bad, damaged);
        damaged = (byte[])saved.Clone();
        damaged[13] = 5; // Invalid participant count; all four slots still valid.
        RejectPayload(bad, damaged);
        var uartFile = File.ReadAllBytes(Path.Combine(dir, "uart.gbalink"));
        uartFile[57] = 5; // Outgoing FIFO cannot hold five bytes.
        RejectPayload(Path.Combine(dir, "invalid.gbalink"), uartFile);
        CopyEqual(file, saved, "Guard checks changed a checkpoint");
    }
}
