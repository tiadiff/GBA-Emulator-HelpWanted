using System.Security.Cryptography;
using WinFormsApp1;

// Unmodified diagnostics published by Vulcalien. Supply the two ROMs instead of
// bundling them. The first verdict covers the active 16x16 square and its border;
// the second covers all 240x160 pixels. Both use only normal guest input to advance.
internal static class WindowChecks
{
    internal const string Usage = "HeadlessTest --obj-windows <ROM directory> [16 KiB BIOS]";
    private const string PriorityRom = "Vulcalien-OBJ-Priority.gba";
    private const string PriorityHash = "DD54E53372B324FC5C2AB98287045254FF65CC091D305607A6E53898C679A43A";
    private const string BrightnessRom = "Vulcalien-OBJ-Brightness.gba";
    private const string BrightnessHash = "F14B8ED1D41ABE785EC6DDDAEA251DAA045F9C26656BA42358C51FA257003819";

    internal static int Rgb(int r, int g, int b)
    {
        static int Expand(int n) => (n << 3) | (n >> 2);
        return unchecked((int)0xFF000000) | (Expand(r) << 16) | (Expand(g) << 8) | Expand(b);
    }

    internal static GBACore Boot(string rom, string? bios)
    {
        var core = new GBACore();
        core.APU = new GBACore.GBA_APU(core, playAudio: false);
        core.LoadTestROM(rom, bios);
        return core;
    }

    private static GBACore BootVerified(string dir, string name, string sha, string? bios)
    {
        string path = Path.Combine(dir, name);
        using var file = File.OpenRead(path);
        if (file.Length is < 192 or > 33554432 || Convert.ToHexString(SHA256.HashData(file)) != sha)
            throw new InvalidDataException($"Unexpected test ROM revision: {name}");
        return Boot(path, bios);
    }

    private static void Next(GBACore core)
    {
        HardwareChecks.Advance(core, 2, 1);
        HardwareChecks.Advance(core, 3);
    }

    private static int Priority(GBACore core)
    {
        HardwareChecks.Advance(core, 8);
        int passes = 0, red = Rgb(31, 0, 0), black = Rgb(0, 0, 0); // BG0 space tile uses its black palette entry.
        for (int page = 0; page < 64; page++)
        {
            int bg = page >> 4, obj = (page >> 2) & 3, mask = page & 3;
            if (page > 0) Next(core);
            // Confirm that the guest really advanced to this page and didn't just
            // show the same captured frame for every input.
            if ((core.Peek16(0x04000008) & 3) != bg || ((core.Peek16(0x07000004) >> 10) & 3) != obj ||
                ((core.Peek16(0x0700000C) >> 10) & 3) != mask || ((core.Peek16(0x07000008) >> 10) & 3) != 2)
                throw new InvalidDataException($"Guest did not select priorities {bg}/{obj}/{mask}");
            core.RenderFrame();
            int diff = 0;
            for (int y = -2; y < 18; y++)
            for (int x = -2; x < 18; x++)
            {
                bool square = (uint)x < 16 && (uint)y < 16;
                bool hole = (x & 7) is >= 2 and <= 5 && (y & 7) is >= 2 and <= 5;
                // In the opaque rim BG0 is disabled. In a hole the red OBJ may
                // keep its colour but acquire the transparent mask texel's priority.
                int expected = square && (!hole || Math.Min(obj, mask) <= bg) ? red : black;
                if (core.FramePixels[(72 + y) * 240 + 112 + x] != expected) diff++;
            }
            if (diff == 0) passes++;
            else Console.WriteLine($"  BG {bg}, OBJ {obj}, mask {mask}: {diff} differing target pixels");
        }
        Console.WriteLine($"OBJ-window priority: {passes}/64 settings (20x20 target and border)");
        return passes;
    }

    private static int Brightness(GBACore core)
    {
        HardwareChecks.Advance(core, 12);
        int passes = 0;
        for (int swapped = 0; swapped <= 1; swapped++)
        {
            if (swapped != 0) Next(core);
            if (((core.Peek16(0x07000000) >> 10) & 3) != 2 * swapped ||
                ((core.Peek16(0x07000008) >> 10) & 3) != 2 * (1 - swapped))
                throw new InvalidDataException("Guest did not switch the two OAM entries");
            core.RenderFrame();
            int diff = 0;
            for (int y = 0; y < 160; y++)
            for (int x = 0; x < 240; x++)
            {
                // Rewritten 2025 diagnostic: the author's mask is now smaller
                // than the red square in the original report's screenshots.
                int expected = x < 32 && y < 32 ? Rgb(31, 0, 0) : x < 64 && y < 64 ? Rgb(31, 19, 19) : Rgb(19, 19, 19);
                if (core.FramePixels[y * 240 + x] != expected) diff++;
            }
            if (diff == 0) passes++;
            else Console.WriteLine($"  Brightness order {swapped}: {diff} differing pixels");
        }
        Console.WriteLine($"OBJ-window brightness: {passes}/2 full frames");
        return passes;
    }

    internal static int Run(string[] args)
    {
        if (args.Length is < 2 or > 3 || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        try
        {
            string? bios = args.Length == 3 ? args[2] : null;
            Console.WriteLine(bios == null ? "Firmware: HLE (no BIOS)" : "Firmware: local BIOS");
            int priority = Priority(BootVerified(args[1], PriorityRom, PriorityHash, bios));
            int brightness = Brightness(BootVerified(args[1], BrightnessRom, BrightnessHash, bios));
            return priority == 64 && brightness == 2 ? 0 : 1;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
    }
}
