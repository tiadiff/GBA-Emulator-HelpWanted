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
        Console.WriteLine("Timing, DMA, timer cascade and save-state checks passed.");
        return 0;
    }

    private static void Check(bool valid, string description)
    {
        if (!valid) throw new InvalidOperationException($"Check failed: {description}");
    }
}
