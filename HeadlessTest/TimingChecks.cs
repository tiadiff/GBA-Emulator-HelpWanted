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
        CheckAudioVideo(core);
        CheckHalt(core);
        CheckPersistence(core);
        CartridgeChecks.CheckBus();
        Console.WriteLine("Timing, HALT, DMA, timer cascade, save state, backup, VRAM, CPU, HLE BIOS, audio and video checks passed.");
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

        // Literal byte followed by a five-byte run: the halfword crosses a block boundary.
        byte[] rl = { 0x30, 6, 0, 0, 0, 65, 0x82, 66 };
        for (int i = 0; i < rl.Length; i++) core.Write8(src + (uint)i, rl[i]);
        Swi(21, src, 0x06000300);
        Check(core.Read32(0x06000300) == 0x42424241 && core.Read16(0x06000304) == 0x4242,
            "HLE VRAM RLE spanning raw and repeated blocks");
        core.Write32(src, 0x9C);
        core.Write32(src + 8, 0x04020002); // two bytes of 2-bit indices to 4 bpp
        core.Write32(src + 12, 0x80000001);
        Swi(16, src, dst, src + 8);
        Check(core.Read32(dst) == 0x11113241, "HLE BitUnPack offset including zero");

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

    private static void CheckAudioVideo(GBACore core)
    {
        core.ResetCore();
        core.SkipBIOS();
        core.IsRunning = true;
        var apu = core.APU;
        core.Write8(0x04000084, 0x80);
        core.Write8(0x04000068, 0xBF); // length = 1; 50% duty
        core.Write8(0x04000069, 0xC0);
        core.Write8(0x0400006C, 0xFF);
        core.Write8(0x0400006D, 0xC7);
        Check(apu.Pulse2.GetSample() == 12, "audio register byte pairs");
        apu.StepAPU(16);
        Check(apu.Pulse2.GetSample() == -12, "16 master cycles per fastest square step");
        core.Write8(0x0400006C, 0xE0);
        apu.StepAPU(32752);
        Check((core.Read16(0x04000084) & 2) == 0, "PSG length expiration");
        core.Write16(0x04000070, 0x40);
        core.Write8(0x04000090, 0xF0);
        core.Write16(0x04000070, 0xA0);
        core.Write8(0x04000090, 0x10);
        core.Write16(0x04000072, 0x2000);
        core.Write16(0x04000074, 0x87FF);
        Check(apu.Wave.GetSample() == 7 && core.Read8(0x04000090) == 0x10, "CPU sees inactive wave bank");
        apu.StepAPU(256);
        Check(apu.Wave.GetSample() == -7 && core.Read8(0x04000090) == 0xF0, "64-sample bank switch");
        core.Write8(0x040000A0, 0xFF);
        core.Write16(0x040000A2, 0x807F);
        Check(apu.FIFOA.SequenceEqual(new sbyte[] { -1, 127, -128 }), "FIFO byte and halfword writes");
        core.Write8(0x04000083, 8);
        Check(apu.FIFOA.Count == 0, "FIFO A reset");
        core.Write8(0x04000084, 0);

        core.Write32(0x03000000, 0xEAFFFFFE); // B .
        core.set_R(15, 0x03000000);
        int Pixel(int x, int y) => core.FramePixels[y * 240 + x] & 0xFFFFFF;
        void Render()
        {
            HardwareChecks.Advance(core, 2);
            core.RenderFrame();
        }
        // Opaque, equal-priority red BG0 over blue BG1, green backdrop.
        core.Write16(0x05000000, 0x03E0);
        core.Write16(0x05000002, 0x001F);
        core.Write16(0x05000004, 0x7C00);
        for (uint i = 0; i < 32; i += 4)
        {
            core.Write32(0x06000020 + i, 0x11111111);
            core.Write32(0x06000040 + i, 0x22222222);
            core.Write32(0x06010000 + i, 0x11111111);
        }
        for (uint i = 0; i < 2048; i += 4)
        {
            core.Write32(0x06004000 + i, 0x00010001);
            core.Write32(0x06004800 + i, 0x00020002);
        }
        core.Write16(0x04000008, 0x0800);
        core.Write16(0x0400000A, 0x0900);
        core.Write16(0x04000000, 0x2300);
        core.Write16(0x04000040, 0xC80A); // WIN0 wraps around the screen
        core.Write16(0x04000044, 0x00A0);
        core.Write16(0x04000048, 3);      // no effects inside WIN0
        core.Write16(0x0400004A, 0x23);
        core.Write16(0x04000050, 0x0241);
        core.Write16(0x04000052, 0x0808);
        Render();
        Check(Pixel(9,32) == 0xFF0000 && Pixel(200,32) == 0xFF0000 && Pixel(10,32) == 0x7B007B,
            "window wrap, layer tie and five-bit alpha");
        core.Write16(0x04000050, 0x2041);
        Render();
        Check(Pixel(30,32) == 0xFF0000, "opaque BG1 prevents blending BG0 with backdrop");
        core.Write16(0x04000050, 0x81);
        core.Write16(0x04000054, 8);
        Render();
        Check(Pixel(30,32) == 0xFF7B7B, "brightness increase");
        core.Write16(0x04000050, 0xC1);
        core.Write16(0x04000054, 31);
        Render();
        Check(Pixel(30,32) == 0 && Pixel(5,32) == 0xFF0000, "brightness decrease clamped at 16");
        for (uint i = 8; i < 1024; i += 8) core.Write16(0x07000000+i, 0x0200);
        core.Write16(0x07000000, 0x0410); // semi-transparent, y=16
        core.Write16(0x07000002, 16);
        core.Write16(0x05000202, 0x03E0);
        core.Write16(0x04000000, 0x1300);
        core.Write16(0x04000050, 0x0100);
        Render();
        Check(Pixel(16,16) == 0x7B7B00 && Pixel(24,16) == 0xFF0000, "semi-transparent OBJ priority");
    }

    // Compare with debugger stepping, including the single-clock timer load,
    // timer cascade, DirectSound requests, HBlank and VCOUNT interrupt delay.
    private static void CheckHalt(GBACore core)
    {
        for (int test = 0; test < 6; test++)
        {
            (long cycles, ushort irq, ushort timer, int fifo, uint source) UntilWake(bool batch)
            {
                core.ResetCore();
                core.SkipBIOS();
                core.IsRunning = true;
                core.IsHalted = true;
                core.Write16(0x04000200, (ushort)(test < 4 ? 0x10 : test == 4 ? 2 : 4));
                if (test < 4)
                {
                    core.Write32(0x040000BC, 0x03000000);
                    core.Write32(0x040000C0, 0x040000A0);
                    core.Write32(0x040000C4, 0xB6400004);
                    core.Write32(0x04000100, 0x0080FFFBu | (uint)test << 16);
                    core.Write32(0x04000104, 0x00C4FFFD);
                }
                else core.Write16(0x04000004, (ushort)(test == 4 ? 0x10 : 0x320));
                while (core.IsHalted && core.TotalCycles < 20000) core.StepCycle(batchHalt: batch);
                Check(!core.IsHalted, $"wake from HALT {test}");
                return (core.TotalCycles, core.Read16(0x04000202), core.TM_Counter[0],
                    core.APU.FIFOA.Count, core.DMASrc[1]);
            }
            var reference = UntilWake(false);
            Check(reference == UntilWake(true), $"batched HALT event boundaries {test}");
            if (test < 4) Check(reference.source > 0x03000000, "sound DMA during HALT");
        }
    }

    private static void CheckPersistence(GBACore core)
    {
        string scratch = Path.Combine("TestResults", $"saves-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        string slot = Path.Combine(scratch, "game.st1");
        string bad = Path.Combine(scratch, "invalid.st1");
        string sav = Path.Combine(scratch, "game.sav");
        string cart = Path.Combine(scratch, "fixture.gba");
        try
        {
            // Exercise the raw file formats independently of any game protocol.
            foreach (var (media, size) in new[] {
                (GBACore.BackupMediaType.SRAM, 65536),
                (GBACore.BackupMediaType.FLASH, 65536),
                (GBACore.BackupMediaType.FLASH512, 65536),
                (GBACore.BackupMediaType.FLASH512, 131072),
                (GBACore.BackupMediaType.FLASH1M, 131072),
                (GBACore.BackupMediaType.EEPROM, 512),
                (GBACore.BackupMediaType.EEPROM, 8192) })
            {
                core.ResetCore();
                core.CartBackupType = media;
                byte[] image = new byte[size];
                image[0] = 0xAA;
                image[^1] = 0x55;
                File.WriteAllBytes(sav, image);
                core.LoadBattery(sav);
                var data = media switch
                {
                    GBACore.BackupMediaType.SRAM => core.SRAM,
                    GBACore.BackupMediaType.EEPROM => core.EEPROMData,
                    _ => core.FlashData
                };
                data[140] = image[140] = 0x49;
                core.SaveBattery(sav);
                Check(File.ReadAllBytes(sav).SequenceEqual(image), $"raw {media} {size} preserves length and padding");
            }
            File.Delete(sav);

            var rom = new byte[512];
            "SRAM_V113"u8.CopyTo(rom.AsSpan(256));
            File.WriteAllBytes(cart, rom);
            core.LoadTestROM(cart);
            core.Write8(0x0E000040, 0xC3);
            core.SaveBattery(sav);
            Check(!core.BatteryModified && new FileInfo(sav).Length == 32768, "SRAM save");
            core.Write8(0x0E000040, 0x70);
            // This Windows file handle denies rename and replacement. The old
            // file must survive, the writer must report failure and retry later.
            using (var locked = File.Open(sav, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try
                {
                    core.SaveBattery(sav);
                    Check(false, "save to locked destination must fail");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                Check(core.BatteryModified && File.ReadAllBytes(sav)[0x40] == 0xC3 &&
                    !Directory.EnumerateFiles(scratch, "*.tmp").Any(), "failed write keeps progress and old file");
            }
            core.SaveBattery(sav);
            core.SRAM[0x40] = 0;
            core.LoadBattery(sav);
            Check(core.SRAM[0x40] == 0x70 && !core.BatteryModified, "SRAM retry and load");
            File.WriteAllBytes(bad, new byte[42]);
            try
            {
                core.LoadBattery(bad);
                Check(false, "short battery image must not be accepted");
            }
            catch (InvalidDataException) { }
            Check(core.SRAM[0x40] == 0x70, "invalid battery does not change SRAM");

            core.IsHalted = true;
            core.Write16(0x04000000, 0);
            core.Write16(0x05000000, 0x001F);
            core.Write16(0x04000084, 0x80);
            core.Write16(0x04000080, 0xFF77);
            core.Write16(0x04000082, 0x330E);
            core.Write16(0x04000062, 0xF280);
            core.Write16(0x04000064, 0x8700);
            core.Write16(0x04000070, 0x40);
            core.Write32(0x04000090, 0xF02135C9);
            core.Write16(0x04000070, 0xA0);
            core.Write32(0x04000090, 0x158098FF);
            core.Write16(0x04000072, 0x2000);
            core.Write16(0x04000074, 0x87E0);
            core.Write16(0x04000078, 0xB200);
            core.Write16(0x0400007C, 0x8014);
            while (core.TotalCycles < 1232 * 50) core.StepCycle();
            core.Write16(0x05000000, 0x03E0);
            core.Write32(0x040000A0, 0xC0708022);
            core.Write32(0x040000A4, 0x7379FFAF);
            core.Write32(0x04000100, 0x0080FC00);
            core.SaveState(slot);
            var audio = core.APU.WaveProvider;
            byte[] FinishFrame()
            {
                HardwareChecks.Advance(core, 1);
                core.RenderFrame();
                byte[] bytes = new byte[audio.BufferedBytes];
                audio.Read(bytes, 0, bytes.Length);
                return bytes;
            }
            var pcm = FinishFrame();
            int[] pixels = (int[])core.FramePixels.Clone();
            Check(pcm.Any(b => b != 0) && pixels[15 * 240] != pixels[110 * 240], "nontrivial mid-frame reference");
            core.APU.Reset();
            audio.AddSamples(pcm, 0, pcm.Length);
            core.Write16(0x05000000, 0x7C00);
            core.LoadState(slot);
            Check(audio.BufferedBytes == 0 && core.APU.FIFOA.Count == 4 && core.APU.FIFOB.Count == 4,
                "reload clears stale host audio but keeps both device FIFOs");
            Check(FinishFrame().SequenceEqual(pcm) && pixels.SequenceEqual(core.FramePixels),
                "reload reproduces a partially drawn frame and pending PCM block");

            void Reject(string path)
            {
                core.Write8(0x0E000040, 0xAC);
                long clocks = core.TotalCycles;
                try
                {
                    core.LoadState(path);
                    Check(false, "invalid slot must not be accepted");
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { }
                Check(core.TotalCycles == clocks && core.SRAM[0x40] == 0xAC && core.BatteryModified,
                    "rejected slot leaves live game intact");
            }
            byte[] saved = File.ReadAllBytes(slot);
            File.WriteAllBytes(bad, saved[..^1]);
            Reject(bad);
            saved[500] ^= 1;
            File.WriteAllBytes(bad, saved);
            Reject(bad);
            File.WriteAllBytes(bad, new byte[550000]); // Truncated legacy image
            Reject(bad);
            core.UseBIOS = true;
            Reject(slot);
            core.UseBIOS = false;
            rom[300] = 1;
            File.WriteAllBytes(cart, rom);
            core.LoadTestROM(cart);
            Reject(slot); // Same path, header and backup type; different cartridge data.
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static void Check(bool valid, string description)
    {
        if (!valid) throw new InvalidOperationException($"Check failed: {description}");
    }
}
