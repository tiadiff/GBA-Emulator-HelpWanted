using System.Buffers.Binary;

// Original direct-entry raster demo. Each line starts with the short WIN0 edge.
// Real ARM code in IWRAM extends it while the window is already open, before its
// original stop would be compared. HBlank restores the short edge for the next row.
internal sealed class WindowLoomRom : GbaTestImage
{
    private const uint Io = 0x04000000;
    internal static int EndAt(int y)
    {
        int t = y & 63;
        return 148 + 2 * Math.Min(t, 63 - t);
    }
    internal static int Cloth(int x, int y)
    {
        int u = x & 31, v = y & 31;
        int d = Math.Abs(u - 16) + Math.Abs(v - 16);
        if (d < 4) return 8;
        if (d is 9 or 10) return 6;
        if (u == 0 || v == 0) return 5;
        int weft = (x + y) & 15, warp = (x - y) & 15;
        bool over = (((x >> 4) ^ (y >> 4)) & 1) == 0;
        if (weft < 4 && (over || warp >= 4)) return weft == 0 ? 4 : 3;
        if (warp < 4) return warp == 0 ? 7 : 2;
        return 1;
    }
    private static ushort Color(int rgb) => (ushort)(((rgb >> 19) & 31) | ((rgb >> 6) & 992) | ((rgb << 7) & 31744));
    private static readonly int[][] Inks =
    [
        [0x102132,0x703843,0xA95543,0xCC7650,0xF5AF74,0x85444E,0xEB8D68,0xF2CD9C,0xFFE2A2],
        [0x102132,0x15374A,0x1C5460,0x256E74,0x40958F,0x224B61,0x43A5A3,0x63B6A9,0xB5DDC1]
    ];
    private const string Title = "VB-GBA / WINDOW LOOM";
    private const string Hint = "HOLD A / SHORT EDGE";

    internal static byte[] Build() => new WindowLoomRom().Assemble();
    private byte[] Assemble()
    {
        Label("raster");
        uint origin = Position;
        Literal(0, Io); Literal(8, Io + 0x130); Literal(7, 0x1C50);
        Word(0xE1D040B6); // ldrh r4,[r0,#6] : VCOUNT
        Label("nextLine");
        Word(0xE1D050B6); Word(0xE1550004); Jump("nextLine",0x0A000000);
        Word(0xE1A04005); Word(0xE35500A0); Jump("nextLine",0x2A000000);
        Word(0xE205103F); // and r1,r5,#63
        Word(0xE3510020); Word(0x2261103F); // rsbhs r1,r1,#63
        Word(0xE3A02094); Word(0xE0822081); // mov r2,#148; add r2,r2,r1,lsl #1
        Literal(3, 28u << 8); Word(0xE1822003);
        for (int n = 0; n < 156; n++) Word(0xE1A00000); // IWRAM NOPs, inside the old window
        Word(0xE1D810B0); Word(0xE3110001); Word(0x01A02007); // A held: keep the short edge
        Word(0xE1C024B0); // strh r2,[r0,#0x40] : live WIN0H write
        Label("hblank"); Word(0xE1D010B4); Word(0xE3110002); Jump("hblank",0x0A000000);
        Word(0xE1C074B0); Jump("nextLine");
        int size = (int)(Position - origin);

        Label("start");
        Literal(0,Io); Word(0xE3A01080); Word(0xE1C010B0);
        Copy("cloth",0x06000000,8192); Copy("font",0x06008000,4096);
        Copy("front",0x0600F000,2048); Copy("back",0x0600F800,2048); Copy("text",0x0600E800,2048);
        Copy("palette",0x05000000,512); Copy("raster",0x03000000,size);
        void Reg(int offset, ushort value)
        {
            Literal(0,Io + (uint)offset); Literal(1,value); Word(0xE1C010B0);
        }
        Reg(8,0x1E01); Reg(10,0x1F02); Reg(12,0x1D08);
        Reg(0x40,0x1C50); Reg(0x42,0x08E8); Reg(0x44,0x1090); Reg(0x46,0x0898);
        Reg(0x48,0x0605); Reg(0x4A,0x0004); Reg(0,0x6700);
        Literal(0,0x03000000); Word(0xE12FFF10); // bx r0
        CopyRoutine();
        byte[] tiles = new byte[8192];
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
        {
            int tile = 16 * (y / 8) + x / 8;
            tiles[32 * tile + 4 * (y % 8) + (x % 8) / 2] |= (byte)(Cloth(x,y) << ((x & 1) * 4));
        }
        Label("cloth"); Data(tiles); Label("font"); Data(TestFont());
        for (int bank = 0; bank < 2; bank++)
        {
            byte[] map = new byte[2048];
            for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
                BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(2*(32*y+x)), (ushort)(bank << 12 | 16*(y%16) + x%16));
            Label(bank == 0 ? "front" : "back"); Data(map);
        }
        byte[] text = new byte[2048];
        void Write(int y, string message)
        {
            for (int i = 0; i < message.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(text.AsSpan(2*(32*y+2+i)), (ushort)(0xF000 | message[i]));
        }
        Write(0,Title); Write(19,Hint); Label("text"); Data(text);
        byte[] pal = new byte[512];
        for (int k = 0; k < 2; k++)
        for (int i = 0; i < Inks[k].Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(pal.AsSpan(2*(16*k+i)),Color(Inks[k][i]));
        BinaryPrimitives.WriteUInt16LittleEndian(pal.AsSpan(2*241),Color(0xE8E4CA));
        Label("palette"); Data(pal);
        return Finish("WINDOW LOOM","VBWL");
    }

    internal static int[] Reference(bool held)
    {
        byte[] font = TestFont();
        var pixels = new int[240*160];
        for (int y = 0; y < 160; y++)
        for (int x = 0; x < 240; x++)
        {
            bool warm = y is >= 16 and < 144 && x >= 28 && x < (held ? 80 : EndAt(y));
            bool cool = y is >= 8 and < 152 && x is >= 8 and < 232;
            ushort ink = warm || cool ? Color(Inks[warm ? 0 : 1][Cloth(x,y)]) : Color(Inks[0][0]);
            string msg = y < 8 ? Title : y >= 152 ? Hint : "";
            int col = (x / 8) - 2;
            if (col >= 0 && col < msg.Length)
            {
                int pair = font[msg[col]*32 + (y%8)*4 + (x%8)/2];
                if (((pair >> ((x&1)*4)) & 15) != 0) ink = Color(0xE8E4CA);
            }
            pixels[y*240+x] = WindowChecks.Rgb(ink & 31, (ink >> 5) & 31, (ink >> 10) & 31);
        }
        return pixels;
    }
}
