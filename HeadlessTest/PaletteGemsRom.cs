using System.Buffers.Binary;

// All three gems use the same two BG palette entries in a static mode-4 bitmap.
// Real ARM stores in IWRAM change the pair during the two neutral gutters.
// The gutters make the full-frame verdict independent of polling-loop jitter;
// the bus fixtures test the individual sampling clocks separately.
internal sealed class PaletteGemsRom : GbaTestImage
{
    private const uint Io=0x04000000, Pram=0x05000000;
    private const string Title="VB-GBA / PALETTE GEMS", Hint="A ONE PALETTE   B SWAP";
    private static readonly int[] Base = [0x0C1728,0x15283A,0xA64651,0xFA9B7B,0x1D384B,0x284557,
        0x426273,0x79919A,0xDEDCC1,0xEEE5D1,0x374E60,0x1A3441];
    private static readonly (int Low,int High)[] Sets = [(0xA64651,0xFA9B7B),(0x20877F,0x83E0AE),(0x685095,0xC6A8EF)];
    private static ushort Bgr(int rgb) => (ushort)(((rgb>>19)&31)|((rgb>>6)&992)|((rgb<<7)&31744));
    private static uint Pair(int set) => Bgr(Sets[set].Low)|((uint)Bgr(Sets[set].High)<<16);

    private static byte Ink(int x,int y,byte[] font)
    {
        if(y<19 || y>=144)
        {
            int row=y<19?y-5:y-148, col=x/8-2;
            string message=y<19?Title:Hint;
            if((uint)row<8 && (uint)col<message.Length &&
                ((font[message[col]*32+row*4+(x%8)/2]>>(4*(x&1)))&15)!=0) return 9;
            return (byte)(y is 17 or 144?6:0);
        }
        int cx=(x%80)-39, cy=y-80, a=Math.Abs(cx), b=Math.Abs(cy);
        byte background=(byte)(((x&7)==0 || (y&7)==0)?4:1);
        if(a>=34 && ((y+2)&15)==0) return 7;
        if(a>=34 || b>48) return background;
        if(3*a+2*b>132)
        {
            if(3*a+2*b is >=144 and <=148) return 5;
            return background;
        }
        if(a>=30 || 3*a+2*b>=126 || b>=46) return (byte)(cx+cy<0?8:10);
        if(2*a+b<35) return (byte)(cx+cy/2<0?3:2);
        if(Math.Abs(2*a+b-35)<2 || (b<3 && a>17) || (a<2 && b>33)) return 8;
        return (byte)(((cx<0)==(cy<0))?2:3);
    }
    internal static byte[] Build() => new PaletteGemsRom().Assemble();
    private byte[] Assemble()
    {
        Label("scan"); uint first=Position;
        Literal(4,Io);Literal(5,Pram+4);Literal(6,Pair(0));Literal(7,Pair(1));Literal(8,Pair(2));Literal(9,Io+0x130);
        Word(0xE1D4A0B6); // ldrh r10,[r4,#6]
        Label("next");Word(0xE1D410B6);Word(0xE151000A);Jump("next",0x0A000000);
        Word(0xE1A0A001);Word(0xE35100A0);Jump("next",0x2A000000);
        Word(0xE1A02007);Word(0xE1A03008); // colours for the middle and right columns
        Word(0xE1D910B0); Word(0xE3110002); // B held: reverse the two later sets
        Word(0x01A02008);Word(0x01A03007);
        Word(0xE3110001);Word(0x01A02006);Word(0x01A03006); // A held: one palette
        for(int i=0;i<350;i++) Word(0xE1A00000);
        Word(0xE5852000); // str r2,[r5] : entries 2 and 3
        for(int i=0;i<316;i++) Word(0xE1A00000);
        Word(0xE5853000);
        Label("blank");Word(0xE1D410B4);Word(0xE3110002);Jump("blank",0x0A000000);
        Word(0xE5856000);Jump("next"); // restore the first pair during HBlank
        int size=(int)(Position-first);
        Label("start");Literal(0,Io);Word(0xE3A01080);Word(0xE1C010B0);
        Copy("art",0x06000000,38400);Copy("palette",Pram,512);Copy("scan",0x03000000,size);
        // Explicit identity matrix. Do not depend on power-on BG2PA/BG2PD.
        Literal(0,Io+0x20);Literal(1,0x0100);Word(0xE5801000);
        Literal(1,0x01000000);Word(0xE5801004);Word(0xE3A01000);Word(0xE5801008);Word(0xE580100C);
        Literal(0,Io);Literal(1,0x0404);Word(0xE1C010B0);Literal(0,0x03000000);Word(0xE12FFF10);
        CopyRoutine();
        byte[] font=TestFont(), pixels=new byte[38400], pal=new byte[512];
        for(int y=0;y<160;y++) for(int x=0;x<240;x++) pixels[y*240+x]=Ink(x,y,font);
        for(int i=0;i<Base.Length;i++) BinaryPrimitives.WriteUInt16LittleEndian(pal.AsSpan(2*i),Bgr(Base[i]));
        Label("art");Data(pixels);Label("palette");Data(pal);
        return Finish("PALETTE GEMS","VBPG");
    }
    internal static int[] Reference(int keys)
    {
        var result=new int[38400];byte[] font=TestFont();
        for(int y=0;y<160;y++) for(int x=0;x<240;x++)
        {
            int set=(keys&1)!=0?0:x/80;
            if((keys&2)!=0 && set!=0) set=3-set;
            int i=Ink(x,y,font);
            ushort raw=Bgr(i==2?Sets[set].Low:i==3?Sets[set].High:Base[i]);
            result[y*240+x]=WindowChecks.Rgb(raw&31,(raw>>5)&31,raw>>10);
        }
        return result;
    }
}
