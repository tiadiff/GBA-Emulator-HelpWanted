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
        CheckHle(core);
        Console.WriteLine("Timing, DMA, timer cascade, save state, backup, VRAM, CPU and HLE BIOS checks passed.");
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

    // Execute actual SWI opcodes, including the pipeline and the IRQ return path.
    private static void CheckHle(GBACore core)
    {
        core.ClearBIOS();
        core.ResetCore();
        core.SkipBIOS();
        core.IsRunning = true;
        const uint code = 0x03000000, src = 0x03001000, dst = 0x03002000;
        const uint flags = 0x03007FF8, ie = 0x04000200;
        long Swi(uint id, uint a, uint b = 0, uint c = 0, bool thumb = false)
        {
            core.CPSR = 0x1F;
            core.ThumbMode = thumb;
            core.set_R(15, code);
            core.set_R(0, a);
            core.set_R(1, b);
            core.set_R(2, c);
            if (thumb) core.Write16(code, (ushort)(0xDF00 | id));
            else core.Write32(code, 0xEF000000 | id << 16);
            long before = core.TotalCycles;
            core.StepCycle();
            return core.TotalCycles - before;
        }
        uint R(int n) => core.get_R(n);

        Swi(6, 0x80000000, uint.MaxValue);
        Check(R(0) == 0x80000000 && R(1) == 0 && R(3) == R(0), "HLE signed division overflow");
        Swi(7, 3, unchecked((uint)-17), thumb: true);
        Check((int)R(0) == -5 && (int)R(1) == -2 && R(3) == 5 && core.PC == code + 2, "HLE DivArm");
        Swi(6, 0, 0);
        Check(R(0) == 1 && R(1) == 0 && R(3) == 1, "HLE zero quotient edge");
        Check(Swi(8, 35) == 216 && R(0) == 5 && R(1) == 6 && R(3) == 7, "HLE integer sqrt and cycles");
        Swi(8, uint.MaxValue);
        Check(R(0) == 65535 && core.Read32(0) == 0xE3A02004, "HLE unsigned sqrt, protected BIOS read");
        Swi(9, 0x4000);
        Check(R(0) == 0x2000 && R(1) == 0xFFFFC000 && R(3) == 0x8000, "HLE fixed-point ArcTan");
        Swi(10, 2, unchecked((uint)-3));
        Check(R(0) == 0xD7F5 && R(3) == 0x170, "HLE ArcTan2 quadrant");

        core.Write32(src, 0x98765432);
        core.Write32(dst, 0xDEADBEEF);
        Swi(11, src, dst, 0);
        Swi(11, 0, dst, 2);
        Check(core.Read32(dst) == 0xDEADBEEF, "HLE zero count and invalid BIOS source");
        Swi(11, src + 1, dst, 2);
        Check(core.Read32(dst) == 0x00980054, "HLE odd LDRH and STRH");
        Swi(11, src + 1, dst + 3, 0x04000001);
        Check(core.Read32(dst) == 0x98765432 && R(1) == dst + 7, "HLE word block alignment");
        for (uint i = 0; i < 8; i++) core.Write32(src + i * 4, 17 + i);
        Swi(12, src, src + 4, 1);
        Check(core.Read32(src + 32) == 24 && R(0) == src + 32, "HLE overlapping eight-word burst");
        Swi(12, src, dst, 0x01000009);
        Check(core.Read32(dst + 60) == 17 && R(1) == dst + 64, "HLE rounded-up fill");

        // Two literal bytes and a back-reference with length 6 and distance 2.
        byte[] stream = { 0x10, 8, 0, 0, 0x20, 65, 66, 0x30, 1 };
        for (int i = 0; i < stream.Length; i++) core.Write8(src + (uint)i, stream[i]);
        foreach (uint output in new[] { dst, 0x06000200u })
        {
            Swi(output == dst ? 17u : 18u, src, output);
            Check(core.Read32(output) == 0x42414241 && core.Read32(output + 4) == 0x42414241 &&
                R(0) == src + 9 && R(1) == output + 8, "HLE LZ77 overlap and output width");
        }

        core.Write16(flags, 5);
        Swi(4, 0, 1);
        Check(!core.IsHalted && core.Read16(flags) == 4 && core.Read16(ie + 8) == 1,
            "HLE IntrWait consumes only matched BIOS flags and enables IME");

        // The ROM handler acknowledges IF and records the IRQ in the BIOS flag word.
        uint[] handler = {
            0xE2801C02, 0xE1D120B2, 0xE1C120B2, // r1 = IO+0x200; load and acknowledge IF
            0xE5101008, 0xE1811002, 0xE5001008, // BIOS flags |= IF
            0xE1A0F00E                         // MOV pc,lr
        };
        for (int i = 0; i < handler.Length; i++) core.Write32(dst + 4u * (uint)i, handler[i]);
        core.Write32(0x03007FFC, dst);
        core.Write16(flags, 0x12);
        core.Write16(ie, 0x18);
        core.Write32(0x04000100, 0x00C0F400); // TM0 first: unrelated, must not return
        core.Write32(0x04000104, 0x00C0F000); // TM1 later: requested event
        Swi(4, 1, 0x10, thumb: true);
        Check(core.IsHalted && core.Read16(flags) == 2, "HLE IntrWait discards stale TM1");
        string path = Path.Combine("TestResults", $"wait-{Guid.NewGuid():N}.state");
        try
        {
            core.SaveState(path);
            long completed = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass != 0) core.LoadState(path);
                Check(core.IsHalted, "HLE waiting state restored");
                for (int i = 0; i < 6000 && core.PC != code + 2; i++) core.StepCycle();
                Check(!core.IsHalted && core.PC == code + 2 && core.ThumbMode && R(0) == 0x10 &&
                    core.Read16(flags) == 0xA, "HLE IRQ return to Thumb after matching TM1");
                if (pass != 0) Check(completed == core.TotalCycles, "HLE identical wake cycle on reload");
                completed = core.TotalCycles;
            }
        }
        finally
        {
            File.Delete(path);
        }
        core.Write16(flags, 3);
        Swi(5, 0);
        Check(core.IsHalted && core.Read16(flags) == 2 && core.Read16(ie) == 0x18,
            "HLE VBlankIntrWait discards stale VBlank without rewriting IE");
    }

    private static void Check(bool valid, string description)
    {
        if (!valid) throw new InvalidOperationException($"Check failed: {description}");
    }
}
