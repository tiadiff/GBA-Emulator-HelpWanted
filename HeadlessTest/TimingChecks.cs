using WinFormsApp1;

// Small bus checks with no external ROM, BIOS or audio device.
internal static class TimingChecks
{
    public static int Run()
    {
        var core = new GBACore();
        core.APU = new GBACore.GBA_APU(core, playAudio: false);
        core.ResetCore();
        core.SkipBIOS();
        core.IsRunning = true;
        core.CPSR = 0x1F;

        long Step()
        {
            long before = core.TotalCycles;
            core.StepCycle();
            return core.TotalCycles - before;
        }

        // Empty cartridge space contains zeroes here: condition EQ fails, so just fetch.
        Check(Step() == 20 && Step() == 6, "default WS0 ARM refill and sequential fetch");
        core.Write8(0x04000204, 0x14);
        core.set_R(15, 0x08000000);
        Check(Step() == 14 && Step() == 4, "byte write to WAITCNT");
        core.ThumbMode = true;
        core.set_R(15, 0x08000000);
        Check(Step() == 8 && Step() == 2, "WS0 Thumb refill and sequential fetch");

        core.CPSR = 0x1F;
        core.set_R(15, 0x03000000);
        for (uint i = 0; i < 128; i++) core.Write32(0x03000000 + 4 * i, 0xE1A00000); // MOV r0,r0
        Check(Step() == 3 && Step() == 1, "IWRAM ARM refill and sequential fetch");
        long start = core.TotalCycles;
        core.Write32(0x04000100, 0x0080FFFE); // TM0 overflows every two cycles
        core.Write32(0x04000104, 0x00840010); // TM1 counts TM0 overflows
        core.Write32(0x03000400, 0xABCD1234);
        core.Write32(0x03000404, 0x89ABCDEF);
        core.Write32(0x040000D4, 0x03000400);
        core.Write32(0x040000D8, 0x02001000);
        core.Write32(0x040000DC, 0x84000002); // Immediate DMA3, two words
        Check(core.TotalCycles == start && core.Peek16(0x02001000) == 0, "DMA queued; debugger accesses are untimed");

        string path = Path.Combine(Environment.CurrentDirectory, "TestResults", $"timing-{Guid.NewGuid():N}.state");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            core.SaveState(path);
            Check(File.Exists(path) && new FileInfo(path).Length > 0, "save pending transfers");
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1) core.LoadState(path);
                Check(core.TotalCycles == start && core.Peek16(0x02001000) == 0, "initial clock and destination");
                Check(Step() == 1 && core.Peek16(0x02001000) == 0, "first DMA startup cycle leaves bus free");
                Check(Step() == 17 && core.TotalCycles == start + 18, "DMA blocks CPU during two IWRAM to EWRAM writes");
                Check(core.Read32(0x02001000) == 0xABCD1234 && core.Read32(0x02001004) == 0x89ABCDEF, "DMA data");
                Check(core.TM_Counter[0] == 0xFFFE && core.TM_Counter[1] == 0x18, "timer cascade through DMA stall");
            }
        }
        finally
        {
            File.Delete(path);
        }
        CheckCartridgeBus(core);
        CheckTransfers(core);
        Console.WriteLine("Timing, DMA, timer cascade, save state, backup, VRAM and CPU checks passed.");
        return 0;
    }

    private static void CheckCartridgeBus(GBACore core)
    {
        core.ResetCore();
        core.SkipBIOS();
        const uint save = 0x0E000000;
        Check(core.Read32(save) == uint.MaxValue, "unconnected backup bus");
        core.CartBackupType = GBACore.BackupMediaType.SRAM;
        Check(core.Read8(save) == 0xFF, "empty SRAM");
        core.Write32(save + 3, 0x12345678);
        Check(core.Read16(save + 3) == 0x1212, "SRAM byte lane");
        core.CartBackupType = GBACore.BackupMediaType.FLASH1M;
        Check(core.Read32(save) == uint.MaxValue, "erased flash");
        core.Write8(save + 0x5555, 0xAA);
        core.Write8(save + 0x2AAA, 0x55);
        core.Write8(save + 0x5555, 0xA0);
        core.Write16(save + 1, 0x3010);
        Check(core.Read32(save + 1) == 0x30303030 && core.Read8(save) == 0xFF,
              "flash program accepts command-like data on the selected lane");

        const uint video = 0x06000000;
        core.Write32(video + 0x18000, 0xABCDEF12);
        Check(core.Read32(video + 0x10000) == 0xABCDEF12, "text-mode OBJ mirror");
        core.Write16(0x04000000, 3);
        core.Write32(video + 0x18000, 0x12345678);
        Check(core.Read32(video + 0x10000) == 0xABCDEF12 && core.Read32(video + 0x18000) == 0,
              "bitmap VRAM mirror hole");
        core.Write16(video + 0x1C000, 0xBEEF);
        Check(core.Read16(video + 0x14000) == 0xBEEF, "bitmap OBJ mirror");
        core.Write16(0x04000300, 0);
        Check(!core.IsHalted && core.Read8(0x04000300) == 1, "protected POSTFLG and HALTCNT");
    }

    private static void CheckTransfers(GBACore core)
    {
        core.ResetCore();
        core.SkipBIOS();
        core.IsRunning = true;
        const uint code = 0x03000000;
        const uint data = 0x03000200;
        core.Write32(code, 0xE321F011); // MSR CPSR_c, #FIQ (no rotation)
        core.Write32(code + 4, 0xE361F01F); // MSR SPSR_c, #SYS
        core.Write32(code + 8, 0xE15FF000); // CMP with Rd=PC restores SPSR, no branch
        core.set_R(15, code);
        core.StepCycle();
        Check((core.CPSR & 31) == 17, "MSR immediate rotation zero");
        core.StepCycle();
        core.StepCycle();
        Check((core.CPSR & 31) == 31 && core.PC == code + 12, "PSR restore without pipeline flush");
        core.Write16(code + 12, 0x9800); // LDR r0, [sp]
        core.Write16(code + 14, 0xC100); // STMIA r1!, {} (ARM7 empty list)
        core.Write32(data, 0x44332211);
        core.set_R(13, data + 1);
        core.set_R(1, data + 4);
        core.ThumbMode = true;
        core.set_R(15, code + 12);
        core.StepCycle();
        Check(core.get_R(0) == 0x11443322, "Thumb unaligned stack-relative word");
        core.StepCycle();
        Check(core.Read32(data + 4) == code + 20 && core.get_R(1) == data + 68, "Thumb empty store list");
    }

    private static void Check(bool valid, string description)
    {
        if (!valid) throw new InvalidOperationException($"Check failed: {description}");
    }
}
