using WinFormsApp1;

// Synthetic PPU fixtures: these are not additional test ROMs or hardware captures.
// Construct the scene via the bus, run full scanlines, and compare every LCD pixel
// with geometry/colour rules independent of the emulator's sprite rasterizer.
internal static class WindowSceneChecks
{
    private const uint Io = 0x04000000, Palette = 0x05000000, Vram = 0x06000000, Oam = 0x07000000;
    private const ushort Back = 0x1022, Blue = 0x65A5, Amber = 0x0A9D, Green = 0x1F08, Violet = 0x6CF4;
    private sealed record Mask(string Name, int Tile = 4, bool Bpp8 = false, bool Sheet = false,
        bool FlipX = false, bool FlipY = false, bool Affine = false, bool Mosaic = false,
        bool Union = false, int Rects = 0, int X = 61, int Y = 45, bool LateSlot = false);
    private static readonly Mask[] Masks =
    [
        new("Transparent texels"), new("Flipped 4 bpp", FlipX:true, FlipY:true),
        new("1D odd-base 8 bpp", Tile:9, Bpp8:true), new("2D low bit ignored", Tile:7, Bpp8:true, Sheet:true),
        new("2D row wrap / 4 bpp", Tile:31, Sheet:true), new("2D row wrap / 8 bpp", Tile:31, Bpp8:true, Sheet:true),
        new("Double-area affine quarter turn", Tile:8, Bpp8:true, Affine:true),
        new("Wrapped top and left", X:-5, Y:-3, FlipX:true), new("OBJ-window ignores mosaic", Mosaic:true),
        new("Union of two mask sprites", Union:true), new("WIN0 over WIN1 over OBJ", Rects:1, Union:true),
        new("Wrapped rectangle bounds", Rects:2, Union:true), new("Disabled OBJ entries do not hide mask", LateSlot:true)
    ];

    private static GBACore Fresh()
    {
        var c = new GBACore();
        c.APU = new GBACore.GBA_APU(c, playAudio: false);
        c.ResetCore();
        c.SkipBIOS();
        c.CPSR = 0x1F;
        c.Write32(0x03000000, 0xEAFFFFFE); // ARM B . ; no firmware services
        c.set_R(15, 0x03000000);
        c.IsRunning = true;
        c.Write16(Io, 0x0080);
        c.Write16(Palette, Back);
        c.Write16(Palette + 2, Blue);
        c.Write16(Palette + 4, Amber);
        c.Write16(Palette + 0x202, Green);
        c.Write16(Palette + 0x204, Violet);
        for (uint i = 0; i < 32; i += 4)
        {
            c.Write32(Vram + 32 + i, 0x11111111);
            c.Write32(Vram + 64 + i, 0x22222222);
        }
        for (uint i = 0; i < 2048; i += 4)
        {
            c.Write32(Vram + 14 * 2048 + i, 0x00010001);
            c.Write32(Vram + 15 * 2048 + i, 0x00020002);
        }
        c.Write16(Io + 8, (14 << 8) | 1);
        c.Write16(Io + 10, (15 << 8) | 2);
        for (uint i = 0; i < 128; i++) c.Write16(Oam + 8 * i, 0x0200);
        return c;
    }

    private static bool Ink(int u, int v) => (u is >= 0 and < 16 && v is >= 0 and < 16) &&
        ((u + 2 * v < 24 && (u < 3 || v < 3 || (u & 3) != 0)) || (u > 10 && v > 11));

    private static void WriteTiles(GBACore c, Mask m)
    {
        int units = m.Bpp8 ? 2 : 1;
        int first = m.Sheet && m.Bpp8 ? m.Tile & ~1 : m.Tile;
        for (int row = 0; row < 2; row++)
        for (int col = 0; col < 2; col++)
        {
            // Lay out a 2x2 tile patch on a 32-unit-wide sheet or in a flat array.
            int slot = m.Sheet ? 32 * (first / 32 + row) + (first % 32 + units * col) % 32
                               : first + units * (2 * row + col);
            byte[] tile = new byte[32 * units];
            for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                if (Ink(8 * col + x, 8 * row + y))
                {
                    if (m.Bpp8) tile[8 * y + x] = 7;
                    else tile[4 * y + x / 2] |= (byte)(7 << (4 * (x % 2)));
                }
            for (int i = 0; i < tile.Length; i += 2)
                c.Write16(Vram + 0x10000 + (uint)(32 * slot + i), (ushort)(tile[i] | tile[i + 1] << 8));
        }
    }

    private static bool Covers(Mask m, int x, int y, int shiftX = 0, int shiftY = 0)
    {
        int u = x - m.X - shiftX, v = y - m.Y - shiftY;
        if (m.Affine) return (uint)u < 32 && (uint)v < 32 && Ink(24 - v, u - 8);
        return Ink(m.FlipX ? 15 - u : u, m.FlipY ? 15 - v : v);
    }

    private static int Pixel(ushort raw) => WindowChecks.Rgb(raw & 31, (raw >> 5) & 31, (raw >> 10) & 31);
    private static int Light(ushort raw) => WindowChecks.Rgb(
        (raw & 31) + (31 - (raw & 31)) / 2, ((raw >> 5) & 31) + (31 - ((raw >> 5) & 31)) / 2,
        (raw >> 10) + (31 - (raw >> 10)) / 2);
    private static int Mixed(ushort a, ushort b) => WindowChecks.Rgb(
        ((a & 31) * 5 + (b & 31) * 11) / 16, (((a >> 5) & 31) * 5 + ((b >> 5) & 31) * 11) / 16,
        ((a >> 10) * 5 + (b >> 10) * 11) / 16);

    private static bool Compare(GBACore c, string name, Func<int, int, int> expected)
    {
        HardwareChecks.Advance(c, 3);
        c.RenderFrame();
        int diff = 0;
        for (int y = 0; y < 160; y++)
        for (int x = 0; x < 240; x++)
            if (c.FramePixels[240 * y + x] != expected(x, y)) diff++;
        Console.WriteLine($"{name}: {diff} differing pixels");
        return diff == 0;
    }

    private static bool TestMask(Mask m)
    {
        var c = Fresh();
        WriteTiles(c, m);
        if (m.LateSlot)
        {
            // Disabled large/small entries still require OAM scanning but never
            // fetch their tile rows. Their nominal widths cannot use up 1210 clocks.
            for (uint i = 0; i < 127; i++)
            {
                c.Write16(Oam + 8 * i, (ushort)(0x200 | m.Y));
                c.Write16(Oam + 8 * i + 2, (ushort)(i < 18 ? 0xC000 : i == 18 ? 0x8000 : 0));
            }
        }
        for (int i = 0; i < (m.Union ? 2 : 1); i++)
        {
            uint slot = Oam + (uint)(m.LateSlot ? 127 : i) * 8;
            c.Write16(slot, (ushort)(((m.Y + 6 * i) & 255) | 0x0800 | (m.Bpp8 ? 0x2000 : 0) |
                                     (m.Affine ? 0x300 : 0) | (m.Mosaic ? 0x1000 : 0)));
            c.Write16(slot + 2, (ushort)(((m.X + 11 * i) & 511) | 0x4000 | (m.FlipX ? 0x1000 : 0) | (m.FlipY ? 0x2000 : 0)));
            c.Write16(slot + 4, (ushort)m.Tile);
        }
        if (m.Affine)
        {
            c.Write16(Oam + 6, 0); c.Write16(Oam + 14, 0xFF00);
            c.Write16(Oam + 22, 0x0100); c.Write16(Oam + 30, 0);
        }
        c.Write16(Io + 0x4A, 0x0201); // Outside: BG0; OBJ window: BG1, but not FX.
        c.Write16(Io + 0x48, 0x0022); // WIN0: BG1 + FX; WIN1: backdrop only.
        c.Write16(Io + 0x40, m.Rects == 2 ? (ushort)0xE643 : (ushort)0x4D75);
        c.Write16(Io + 0x44, m.Rects == 2 ? (ushort)0x9636 : (ushort)0x374B);
        c.Write16(Io + 0x42, 0x405F); c.Write16(Io + 0x46, 0x3050);
        c.Write16(Io + 0x4C, 0x4500); // 6x5 OBJ mosaic if enabled.
        c.Write16(Io + 0x50, 0x82); c.Write16(Io + 0x54, 8);
        c.Write16(Io, (ushort)(0x9300 | (m.Sheet ? 0 : 0x40) | (m.Rects > 0 ? 0x6000 : 0)));
        return Compare(c, m.Name, (x, y) =>
        {
            bool first = m.Rects == 1 ? x is >= 77 and < 117 && y is >= 55 and < 75 :
                         m.Rects == 2 && (x >= 230 || x < 67) && (y >= 150 || y < 54);
            bool second = m.Rects != 0 && x is >= 64 and < 95 && y is >= 48 and < 80;
            bool shape = Covers(m, x, y) || (m.Union && Covers(m, x, y, 11, 6));
            return first ? Light(Amber) : second ? Pixel(Back) : shape ? Pixel(Amber) : Pixel(Blue);
        });
    }

    private static void Solid(GBACore c, int id, int tile, int ink, int priority, bool semi)
    {
        uint data = (uint)ink * 0x11111111u;
        for (int off = 0; off < 128; off += 4) c.Write32(Vram + 0x10000 + (uint)(32 * tile + off), data);
        uint slot = Oam + 8u * (uint)id;
        c.Write16(slot, (ushort)(20 | (semi ? 0x400 : 0)));
        c.Write16(slot + 2, 0x4024); // 16x16 at (36,20)
        c.Write16(slot + 4, (ushort)(tile | priority << 10));
    }

    private static bool TestEffects(string name, bool semi, int mode, bool second)
    {
        var c = Fresh();
        Solid(c, 0, 64, 1, 0, semi);
        c.Write16(Io + 0x40, 0x242C); c.Write16(Io + 0x44, 0x1424); // WIN0 covers left half of OBJ.
        c.Write16(Io + 0x48, 0x11); c.Write16(Io + 0x4A, 0x31);
        c.Write16(Io + 0x50, (ushort)(16 | mode << 6 | (second ? 0x0100 : 0)));
        c.Write16(Io + 0x52, 0x0B05); c.Write16(Io + 0x54, 8);
        c.Write16(Io, 0x3140);
        return Compare(c, name, (x, y) =>
        {
            if (x is < 36 or >= 52 || y is < 20 or >= 36) return Pixel(Blue);
            if (second && (semi || (mode == 1 && x >= 44))) return Mixed(Green, Blue);
            if (mode == 2 && x >= 44) return Light(Green);
            return Pixel(Green);
        });
    }

    private static bool TestOverlap(bool tied)
    {
        var c = Fresh();
        Solid(c, 0, 64, 1, tied ? 0 : 1, false);
        Solid(c, 1, 80, 2, 0, false);
        c.Write16(Io, 0x1140);
        return Compare(c, tied ? "Equal priority keeps first OBJ" : "Higher priority later OBJ", (x, y) =>
            Pixel(x is >= 36 and < 52 && y is >= 20 and < 36 ? (tied ? Green : Violet) : Blue));
    }

    private static bool TestPromotionKeepsAlpha()
    {
        var c = Fresh();
        Solid(c, 0, 64, 1, 2, true);   // Behind priority-1 BG0 until promoted.
        Solid(c, 1, 80, 0, 0, false);  // Transparent priority-0 window texels.
        c.Write16(Oam + 8, 0x0814);
        c.Write16(Io + 0x4A, 0x1111);
        c.Write16(Io + 0x50, 0x0100);
        c.Write16(Io + 0x52, 0x0B05);
        c.Write16(Io, 0x9140);
        return Compare(c, "Priority promotion preserves OBJ alpha", (x, y) =>
            x is >= 36 and < 52 && y is >= 20 and < 36 ? Mixed(Green, Blue) : Pixel(Blue));
    }

    internal static int Run()
    {
        int passed = Masks.Count(TestMask);
        if (TestEffects("Regular alpha gated by WIN0", false, 1, true)) passed++;
        if (TestEffects("Forced OBJ alpha inside WIN0", true, 2, true)) passed++;
        if (TestEffects("Forced OBJ alpha in mode zero", true, 0, true)) passed++;
        if (TestEffects("No second target: ordinary brightness", true, 2, false)) passed++;
        if (TestOverlap(false)) passed++;
        if (TestOverlap(true)) passed++;
        if (TestPromotionKeepsAlpha()) passed++;
        int total = Masks.Length + 7;
        Console.WriteLine($"Window compositor scenes: {passed}/{total} (full analytical frames)");
        return passed == total ? 0 : 1;
    }
}
