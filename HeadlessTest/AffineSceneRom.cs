using System.Buffers.Binary;

// Original Mode 1 calibration scene. The ROM only supplies source transforms:
// SWI 0Eh writes BG2PA..BG2Y, and SWI 0Fh writes the two matrices into live OAM.
internal sealed class AffineSceneRom : GbaTestImage
{
    internal readonly record struct Transform(short X, short Y, ushort Angle);
    internal readonly record struct Background(int U, int V, short X, short Y, Transform Scale);
    internal sealed record Pose(string Name, bool Bg, bool Obj, Background Map, Transform First, Transform Second);
    internal static readonly (int X, int Y)[] Centers = [(73, 86), (175, 66)];
    internal const uint CurrentPose = 0x0203F000;
    internal static readonly Pose[] Poses =
    [
        new("Orbit", true, true, new(0x4085, 0x40B2, 120, 80, new(208, 232, 0x217D)), new(158, 177, 0xD98B), new(166, 211, 0x2FFF)),
        new("Subpixel", true, false, new(0x1F41, 0x239A, -17, 21, new(313, 195, 0x00FF)), new(256, 256, 0), new(256, 256, 0)),
        new("Quarter turn", true, false, new(-0x133, 0x5281, 60, 92, new(256, 256, 0x40F7)), new(256, 256, 0), new(256, 256, 0)),
        new("Sprites only", false, true, new(0, 0, 0, 0, new(256, 256, 0)), new(-377, 134, 0x14FD), new(179, -343, 0x61FF)),
        new("Reflection", true, true, new(0x7243, -0x533, 141, 71, new(-218, 367, 0xA121)), new(202, -151, 0x3BAD), new(161, 255, 0xE497)),
        new("Zoom", true, true, new(0x2183, 0x36CF, 111, 58, new(109, 187, 0xEBF1)), new(146, 180, 0x5899), new(-188, 144, 0x99E1))
    ];

    // Tile art and palette entries are generated from geometry, not screenshots.
    private static ushort Rgb(int r, int g, int b) => (ushort)((r >> 3) | ((g >> 3) << 5) | ((b >> 3) << 10));
    internal static readonly ushort[] BgColors = [Rgb(15, 25, 42), Rgb(18, 42, 61), Rgb(24, 48, 68),
        Rgb(36, 64, 85), Rgb(52, 86, 103), Rgb(23, 60, 77), Rgb(34, 76, 87), Rgb(104, 174, 161),
        Rgb(83, 203, 183), Rgb(224, 159, 91), Rgb(246, 216, 151), Rgb(187, 222, 202), Rgb(56, 111, 117)];
    internal static readonly ushort[] ObjColors = [0, Rgb(86, 42, 51), Rgb(220, 86, 66), Rgb(252, 148, 81),
        Rgb(255, 214, 147), Rgb(255, 242, 208), Rgb(28, 79, 104), Rgb(51, 175, 179), Rgb(129, 231, 204), Rgb(229, 255, 221)];

    internal static int BgTexel(int x, int y)
    {
        int dx = x - 64, dy = y - 64, ax = Math.Abs(dx), ay = Math.Abs(dy), radius = dx * dx + dy * dy;
        int c = 1 + (((x >> 4) ^ (y >> 4)) & 1);
        if ((x & 15) == 0 || (y & 15) == 0) c = 3;
        if ((x & 63) == 0 || (y & 63) == 0) c = 4;
        if (radius < 51 * 51) c = 5 + ((dx ^ dy) < 0 ? 1 : 0);
        if (radius is >= 2304 and <= 2401 || radius is >= 2500 and <= 2601) c = 7;
        if (radius is >= 1444 and < 1521 || radius is >= 196 and < 225) c = 12;
        if (radius is > 1650 and < 2470 && (ax < 2 || ay < 2 || Math.Abs(ax - ay) < 2)) c = 11;
        if (3 * ax + ay < 39) c = dy < 0 ? (dx < 0 ? 10 : 9) : (dx < 0 ? 7 : 8);
        if (ax + 3 * ay < 31) c = dx < 0 ? (dy < 0 ? 7 : 12) : (dy < 0 ? 10 : 8);
        if (radius < 14) c = 11;
        if (x is >= 5 and <= 15 && y is >= 5 and <= 8) c = 9;
        if (x is >= 5 and <= 8 && y is >= 5 and <= 15) c = 9;
        return c;
    }

    private static bool Tri(int x, int y, int ax, int ay, int bx, int by, int cx, int cy)
    {
        int p = (bx - ax) * (y - ay) - (by - ay) * (x - ax);
        int q = (cx - bx) * (y - by) - (cy - by) * (x - bx);
        int r = (ax - cx) * (y - cy) - (ay - cy) * (x - cx);
        return (p >= 0 && q >= 0 && r >= 0) || (p <= 0 && q <= 0 && r <= 0);
    }

    internal static int ObjTexel(int id, int x, int y)
    {
        if (id == 0) // Orange origami kite: deliberately asymmetric.
        {
            if (Tri(x,y, 3,14, 29,3, 10,19)) return 5;
            if (Tri(x,y, 10,19, 29,3, 14,29)) return 3;
            if (Tri(x,y, 10,19, 13,20, 7,25)) return 2;
            if (Tri(x,y, 10,19, 29,3, 12,21)) return 1;
            return 0;
        }
        if (Tri(x,y, 16,16, 16,1, 4,8)) return 8;
        if (Tri(x,y, 16,16, 30,16, 23,5)) return 7;
        if (Tri(x,y, 16,16, 16,30, 27,23)) return 6;
        if (Tri(x,y, 16,16, 2,16, 7,26)) return 9;
        return 0;
    }

    private static void Half(byte[] data, int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), (ushort)value);
    internal static void TransformBytes(byte[] data, int offset, Transform t)
    {
        Half(data, offset, t.X);
        Half(data, offset + 2, t.Y);
        Half(data, offset + 4, t.Angle);
    }
    internal static void BackgroundBytes(byte[] data, int offset, Background bg)
    {
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), bg.U);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset + 4), bg.V);
        Half(data, offset + 8, bg.X);
        Half(data, offset + 10, bg.Y);
        TransformBytes(data, offset + 12, bg.Scale);
    }

    internal static byte[] Build() => new AffineSceneRom().Assemble();
    private byte[] Assemble()
    {
        Label("start");
        Literal(0, 0x04000000);
        Word(0xE3A01080); // mov r1,#0x80 : forced blank
        Word(0xE1C010B0); // strh r1,[r0]
        Copy("tiles", 0x06000000, 16384);
        Copy("map", 0x0600F800, 256);
        Copy("obj", 0x06010000, 2048);
        Copy("pal", 0x05000000, 1024);
        Copy("oam", 0x07000000, 1024);
        Literal(0, 0x0400000C);
        Literal(1, 0x3F02); // BG2: 128x128, wrap, char block 0, map block 31, priority 2
        Word(0xE1C010B0);
        Address(9, "poses");
        Word(0xE3A08000); // mov r8,#0
        Label("apply");
        Word(0xE0894308); // add r4,r9,r8,lsl #6 : one 64-byte descriptor
        Word(0xE2840004); // add r0,r4,#4
        Literal(1, 0x04000020);
        Word(0xE3A02001); // one BG transform
        Word(0xEF0E0000); // swi 0Eh (ARM)
        Word(0xE2840018); // add r0,r4,#24 : two OBJ transforms
        Literal(1, 0x07000006);
        Word(0xE3A02002);
        Word(0xE3A03008); // stride 8: only the fourth halfword of each OAM record
        Word(0xEF0F0000); // swi 0Fh
        Word(0xE1D410B0); // ldrh r1,[r4]
        Literal(0, 0x04000000);
        Word(0xE1C010B0); // DISPCNT
        Literal(0, CurrentPose);
        Word(0xE5808000); // str r8,[r0]
        Literal(0, 0x04000130);
        Label("press");
        Word(0xE1D010B0); // ldrh r1,[r0] : KEYINPUT, active low
        Word(0xE3110001); // tst r1,#1 (A)
        Jump("press", 0x1A000000);
        Label("release");
        Word(0xE1D010B0);
        Word(0xE3110001);
        Jump("release", 0x0A000000);
        Word(0xE2888001); // add r8,r8,#1
        Word(0xE3580000u | (uint)Poses.Length);
        Word(0x03A08000); // moveq r8,#0
        Jump("apply");
        CopyRoutine();
        Label("poses");
        foreach (var p in Poses)
        {
            byte[] record = new byte[64];
            Half(record, 0, 0x41 | (p.Bg ? 0x400 : 0) | (p.Obj ? 0x1000 : 0));
            BackgroundBytes(record, 4, p.Map);
            TransformBytes(record, 24, p.First);
            TransformBytes(record, 32, p.Second);
            Data(record);
        }
        Label("tiles");
        byte[] tiles = new byte[16384];
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
            tiles[64 * (16 * (y / 8) + x / 8) + 8 * (y % 8) + x % 8] = (byte)BgTexel(x, y);
        Data(tiles);
        Label("map"); Data(Enumerable.Range(0, 256).Select(i => (byte)i));
        Label("obj");
        byte[] obj = new byte[2048];
        for (int id = 0; id < Centers.Length; id++)
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
            obj[id * 1024 + 64 * (4 * (y / 8) + x / 8) + 8 * (y % 8) + x % 8] = (byte)ObjTexel(id, x, y);
        Data(obj);
        Label("pal");
        byte[] palette = new byte[1024];
        for (int i = 0; i < BgColors.Length; i++) Half(palette, i * 2, BgColors[i]);
        for (int i = 0; i < ObjColors.Length; i++) Half(palette, 512 + i * 2, ObjColors[i]);
        Data(palette);
        Label("oam");
        byte[] attributes = new byte[1024];
        for (int i = 0; i < 128; i++) Half(attributes, i * 8, 0x200); // disable unused objects
        for (int i = 0; i < Centers.Length; i++)
        {
            Half(attributes, i * 8, 0x2300 | (Centers[i].Y - 32)); // square, double-size, affine, 8 bpp
            Half(attributes, i * 8 + 2, 0x8000 | (i << 9) | (Centers[i].X - 32)); // 32x32
            Half(attributes, i * 8 + 4, 32 * i);
        }
        Data(attributes);
        return Finish("AFFINE ATLAS", "VBAX");
    }
}
