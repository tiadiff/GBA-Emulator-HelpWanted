using System.Buffers.Binary;

// Original direct-boot ROM. An HBlank-triggered DMA3 repeats each scanline. Its
// EWRAM reads and halfword writes continue into the following visible scanline.
// No host callbacks, firmware data, proprietary logo or expected frames in the ROM.
internal sealed class PrismBandsRom : GbaTestImage
{
    private const uint Io = 0x04000000, Table = 0x02002000;
    private const int Count = 300;
    private const string Title = "VB-GBA / PRISM BANDS";
    private const string Hint = "A LIGHT  B DARK  AB FLAT";
    private static readonly int[][] Colours =
    [
        [0x101B2D,0x163550,0x20566F,0x23798A,0x3C9E9C,0x76CCC0,0xABE3CD,0x34857F,0xDDF0D2],
        [0x101B2D,0x582D49,0x813848,0xA84C4B,0xD96B46,0xEE974F,0xF5BA6B,0xA25B61,0xFFE0A3]
    ];
    private static ushort C15(int rgb) => (ushort)(((rgb >> 19) & 31) | ((rgb >> 6) & 992) | ((rgb << 7) & 31744));
    private static int Texel(int bank, int x, int y)
    {
        int u = (x & 63) - 32, v = (y & 63) - 32;
        int a = Math.Abs(u), b = Math.Abs(v);
        if (bank == 0)
        {
            int d = a + b;
            if (d < 4 || d is 17 or 18) return 8;
            if (d is 27 or 28 || a == b) return 6;
            if (d < 17) return u < 0 ? 5 : 4;
            if (d < 28) return v < 0 ? 3 : 7;
            return 1 + (((x >> 3) ^ (y >> 3)) & 1);
        }
        int r = u*u + v*v;
        if (r < 14 || r is >= 240 and < 285) return 8;
        if (r is >= 765 and < 845) return 6;
        if (a < 2 || b < 2) return 5;
        if (r < 256) return v > 0 ? 4 : 7;
        if (r < 800) return (u < 0) != (v < 0) ? 4 : 3;
        return 1 + (((x + 2*y) >> 3) & 1);
    }
    private static int Weight(int x, int y)
    {
        if (x < 5 || x >= 226) return 0;
        int v = y & 63;
        int t = (x + 2 * Math.Min(v, 63-v)) & 63;
        return (Math.Min(t, 63-t) + 1) / 2;
    }
    internal static byte[] Build() => new PrismBandsRom().Assemble();
    private byte[] Assemble()
    {
        Label("start");
        void Reg(int offset, ushort value)
        {
            Literal(0,Io+(uint)offset); Literal(1,value); Word(0xE1C010B0);
        }
        Reg(0,0x80);
        Copy("front",0x06000000,8192); Copy("back",0x06004000,8192);
        Copy("font",0x06008000,4096);
        Copy("map0",0x0600F000,2048); Copy("map1",0x0600F800,2048); Copy("text",0x0600E800,2048);
        Copy("pal",0x05000000,512); Copy("stream",Table,160*Count*2);
        Reg(8,0x1E01); Reg(10,0x1F06); Reg(12,0x1D08);
        Reg(0x40,0x00F0); Reg(0x44,0x1090); Reg(0x48,0x27); Reg(0x4A,4);
        Reg(0x208,0); Reg(0x200,1); Reg(4,8); Reg(0,0x2700);
        Literal(4,Io); Literal(5,Io+0xD4); Literal(6,Io+0x130); Literal(7,Io+0x202);
        Label("frame");
        Word(0xE3A00001); Word(0xE1C700B0); // acknowledge VBlank IF
        Word(0xEF020000); // SWI Halt: VBlank wakes the CPU even with IME disabled
        Word(0xE3A00000); Word(0xE1C500BA); // disable DMA3 before changing source/destination
        Word(0xE1D610B0); Word(0xE2011003); // r1 = KEYINPUT & 3
        Word(0xE3510000); Jump("flat",0x0A000000);
        Word(0xE3510003); Jump("alpha",0x0A000000);
        Word(0xE3510002); // A held: brighten; B held: darken
        Word(0x03A02081); Word(0x13A020C1);
        Literal(3,Io+0x54); Jump("arm");
        Label("alpha"); Literal(2,0x241); Literal(3,Io+0x52);
        Label("arm"); Word(0xE1C425B0); // strh r2,[r4,#0x50] : BLDCNT
        Literal(0,Table); Word(0xE5850000); Word(0xE5853004);
        Literal(0,0xA2400000u | Count); Word(0xE5850008); // DMA3 repeat, HBlank, fixed destination
        Jump("frame");
        Label("flat"); Word(0xE3A00000); Word(0xE1C405B0); Jump("frame");
        CopyRoutine();
        for (int bank=0;bank<2;bank++)
        {
            byte[] tiles = new byte[8192], map = new byte[2048];
            for (int y=0;y<128;y++)
            for (int x=0;x<128;x++)
                tiles[(16*(y/8)+x/8)*32 + (y%8)*4+(x%8)/2] |= (byte)(Texel(bank,x,y) << (4*(x%2)));
            for (int y=0;y<32;y++)
            for (int x=0;x<32;x++)
                BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(2*(32*y+x)),(ushort)(bank<<12 | (y%16)*16 + x%16));
            Label(bank==0?"front":"back"); Data(tiles);
            Label(bank==0?"map0":"map1"); Data(map);
        }
        Label("font"); Data(TestFont());
        byte[] text = new byte[2048], palette = new byte[512];
        void Caption(int row,string s)
        {
            for(int i=0;i<s.Length;i++) BinaryPrimitives.WriteUInt16LittleEndian(text.AsSpan(2*(32*row+2+i)),(ushort)(0xF000 | s[i]));
        }
        Caption(0,Title); Caption(19,Hint); Label("text"); Data(text);
        for(int bank=0;bank<2;bank++)
        for(int i=0;i<Colours[bank].Length;i++) BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(bank*32+2*i),C15(Colours[bank][i]));
        BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(482),C15(0xEBE2C8));
        Label("pal"); Data(palette);
        byte[] stream = new byte[160*Count*2];
        for (int row=0;row<160;row++)
        for (int j=0;j<Count;j++)
        {
            // EWRAM halfword -> IO costs 4 clocks. Word 66 is sampled at the
            // first pixel's colour phase on the following line at default waits.
            int k = Weight(j-66,row+1);
            BinaryPrimitives.WriteUInt16LittleEndian(stream.AsSpan(2*(row*Count+j)),(ushort)(k | (16-k)<<8));
        }
        Label("stream"); Data(stream);
        return Finish("PRISM BANDS","VBPB");
    }
    internal static int[] Reference(int buttons, bool referenceDac = false)
    {
        byte[] font=TestFont();
        var frame=new int[240*160];
        for(int y=0;y<160;y++)
        for(int x=0;x<240;x++)
        {
            int k=Weight(x,y);
            ushort front=C15(Colours[0][Texel(0,x,y)]), back=C15(Colours[1][Texel(1,x,y)]);
            int channel(int shift)
            {
                int a=(front>>shift)&31, b=(back>>shift)&31;
                if (!referenceDac)
                    return buttons switch { 0=>(a*k+b*(16-k))/16, 1=>a+(31-a)*k/16, 2=>a-a*k/16, _=>a };
                // Independent comparison only, NOT the arithmetic in VB-GBA.
                // For this art: no palette bit 15, reference green has one extra
                // internal bit; it rounds interpolation before returning BGR555.
                int unit = shift == 5 ? 2 : 1;
                int full = unit == 2 ? 63 : 31;
                int from = (buttons == 0 ? b : a) * unit;
                int to = buttons switch { 0 => a * unit, 1 => full, 2 => 0, _ => a * unit };
                return ((from * (16-k) + to * k + 8) / 16) / unit;
            }
            int pixel=WindowChecks.Rgb(channel(0),channel(5),channel(10));
            if (y<16 || y>=144)
            {
                ushort ink=C15(Colours[0][0]);
                string message=y<8?Title:y>=152?Hint:"";
                int col=x/8-2;
                if (col>=0 && col<message.Length && ((font[message[col]*32+(y%8)*4+(x%8)/2] >> (4*(x&1))) & 15) != 0)
                    ink=C15(0xEBE2C8);
                pixel=WindowChecks.Rgb(ink&31,(ink>>5)&31,(ink>>10)&31);
            }
            frame[y*240+x]=pixel;
        }
        return frame;
    }
}
