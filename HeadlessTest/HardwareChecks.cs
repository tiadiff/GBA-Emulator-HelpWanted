using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using WinFormsApp1;

// External diagnostics: no ROM or BIOS bytes are part of this project.
internal static class HardwareChecks
{
    private const string Smolka = "jsmolka/gba-tests/";
    private const string Nba = "nba-emu/hw-test/";
    private const string PpuMenu = "ppu/status-irq-dma/status-irq-dma";
    private static readonly string[] SmolkaTests =
    {
        "arm/arm", "thumb/thumb", "bios/bios", "memory/memory",
        "save/none", "save/sram", "save/flash64", "save/flash128"
    };

    private static readonly (string File, int Rows)[] NbaTests =
    {
        ("bus/128kb-boundary/128kb-boundary", 18),
        ("dma/burst-into-tears/burst-into-tears", 3),
        ("dma/force-nseq-access/force-nseq-access", 2),
        ("dma/latch/latch", 4), ("dma/start-delay/start-delay", 1),
        ("haltcnt/haltcnt", 6), ("irq/irq-delay/irq-delay", 3),
        ("ppu/vram-mirror/vram-mirror", 10),
        ("timer/reload/reload", 7), ("timer/start-stop/start-stop", 2)
    };

    // Samples are bounded in emulated frames, not wall time. Reboot for each menu item.
    private static readonly (string Name, int Rows, int Frames)[] PpuTests =
    {
        ("DISPSTAT", 5, 1750), ("VCOUNT", 1, 275), ("IRQ (IF)", 3, 1390), ("DMA", 3, 120)
    };

    public static int Run(string[] args)
    {
        if (args.Length is < 2 or > 3 ||
            (args.Length == 3 && (!File.Exists(args[2]) || new FileInfo(args[2]).Length != 16384)))
        {
            Console.Error.WriteLine("Usage: HeadlessTest <--hardware|--av> <ROM directory or zip> [16 KiB BIOS]");
            return 2;
        }

        string? bios = args.Length == 3 ? args[2] : null;
        Console.WriteLine(bios == null ? "Firmware: HLE (no BIOS)" : "Firmware: local BIOS");
        string scratch = Path.Combine("TestResults", $"hardware-{Guid.NewGuid():N}");
        try
        {
            using ZipArchive? archive = Directory.Exists(args[1]) ? null : ZipFile.OpenRead(args[1]);
            GBACore Boot(string file)
            {
                string name = file + ".gba";
                string path = Path.Combine(args[1], name);
                if (archive != null)
                {
                    // Only the requested ROM is read; never use the archive's paths for output.
                    var entry = archive.GetEntry(name) ?? throw new FileNotFoundException(name);
                    if (entry.Length is < 192 or > 33554432) throw new InvalidDataException(name);
                    Directory.CreateDirectory(scratch);
                    path = Path.Combine(scratch, "test.gba");
                    entry.ExtractToFile(path, overwrite: true);
                }
                var core = new GBACore();
                core.APU = new GBACore.GBA_APU(core, playAudio: false);
                core.LoadTestROM(path, bios);
                return core;
            }

            if (args[0] == "--av") return AvChecks.Run(Boot);

            int passed = 0;
            foreach (string file in SmolkaTests)
            {
                var core = Boot(Smolka + file);
                Advance(core, 90);
                bool ok = PassScreen(core);
                if (ok) passed++;
                Console.WriteLine($"{file,-38} {(ok ? "PASS" : "No pass screen")} ({core.CartBackupType})");
            }
            foreach (var test in NbaTests)
            {
                var core = Boot(Nba + test.File);
                Advance(core, 105);
                if (VerifyConsole(core, test.File, test.Rows)) passed++;
            }

            bool ppuOk = true;
            for (int index = 0; index < PpuTests.Length; index++)
            {
                var test = PpuTests[index];
                var core = Boot(Nba + PpuMenu);
                Advance(core, 15);
                for (int i = 0; i < index; i++)
                {
                    Advance(core, 2, 128); // Down
                    Advance(core, 3);
                }
                if (!ConsoleText(core).Contains("> " + test.Name))
                    throw new InvalidDataException($"Could not select {test.Name}");
                Advance(core, 2, 1); // A, then release
                Advance(core, test.Frames);
                ppuOk &= VerifyConsole(core, $"PPU status / {test.Name}", test.Rows);
            }
            if (ppuOk) passed++;
            int count = SmolkaTests.Length + NbaTests.Length + 1;
            Console.WriteLine($"Automated hardware ROMs: {passed}/{count} (visual tests and raw measurements excluded)");
            return passed == count ? 0 : 1;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
    }

    internal static void Advance(GBACore core, int frames, int buttons = 0)
    {
        core.KeyState = (ushort)(0x3ff ^ buttons);
        for (int frame = 0; frame < frames; frame++)
        {
            for (int step = 0; ; step++)
            {
                if (core.IsStopped && !core.StopWakePending)
                    throw new InvalidOperationException("No VBlank in STOP: deliver a qualifying external input before advancing frames.");
                if (!core.IsRunning || core.DebuggerPaused || step > 300000 ||
                    core.PC is >= 0x4000 and < 0x02000000 or >= 0x0E010000)
                    throw new InvalidDataException($"CPU stopped at {core.PC:X8}");
                if (core.StepCycle(batchHalt: true)) break;
            }
        }
    }

    private static bool PassScreen(GBACore core)
    {
        // Golden 240x160 'All tests passed' frame, one byte per pixel (black=1).
        // Test the actual renderer as well: blank mode 4 is NOT a pass.
        core.RenderFrame();
        byte[] ink = new byte[240 * 160];
        for (int i = 0; i < ink.Length; i++)
            ink[i] = (byte)((core.FramePixels[i] & 0xFF) < 128 ? 1 : 0);
        return Convert.ToHexString(SHA256.HashData(ink)) ==
            "D4DA1082FB46FA64BE340F91577A029CDCD92464D4F9E5E9A32B452C3530826D";
    }

    internal static string ConsoleText(GBACore core)
    {
        // libgba console uses ASCII tile numbers. Inspect BG0's map without driving the bus.
        uint map = 0x06000000u + (((uint)core.Peek16(0x04000008) >> 8) & 31u) * 2048u;
        var screen = new StringBuilder();
        for (uint y = 0; y < 20; y++)
        {
            for (uint x = 0; x < 30; x++)
            {
                int tile = core.Peek16(map + y * 64 + x * 2) & 1023;
                screen.Append(tile is >= 32 and < 127 ? (char)tile : ' ');
            }
            screen.AppendLine();
        }
        return screen.ToString();
    }

    private static bool VerifyConsole(GBACore core, string name, int expected)
    {
        string screen = ConsoleText(core);
        int passed = screen.Split('\n').Count(line => line.Contains(": PASS "));
        bool ok = passed == expected && !screen.Contains("FAIL");
        Console.WriteLine($"{name,-38} {passed}/{expected} {(ok ? "PASS" : "FAIL")}");
        if (!ok) Console.WriteLine(screen.TrimEnd());
        return ok;
    }
}
