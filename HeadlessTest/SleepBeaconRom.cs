using System.Buffers.Binary;

// Direct-entry MIT diagnostic. A guest IF read decides the verdict, not the host.
// Timer 2 is deliberately enabled in IE: it may wake HALT but must NOT wake STOP.
internal sealed class SleepBeaconRom : GbaTestImage
{
    internal const uint Record = 0x02002000;
    private const uint Io = 0x04000000, Map = 0x0600F800;
    private static byte[] Screen(string status, int bank, string message, bool serial)
    {
        byte[] map = new byte[2048];
        void Text(int y, string text, int colour = 0)
        {
            for (int x = 0; x < text.Length; x++)
                BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(2 * (32 * y + x + 1)), (ushort)((colour << 12) | text[x]));
        }
        Text(1,serial ? "VB-GBA / LINK BEACON" : "VB-GBA / SLEEP BEACON");
        Text(3,"----------------------------");
        Text(6,status,bank);
        Text(9,message);
        Text(13,"A STOP    B CUSTOM STOP");
        Text(15,"HOLD SELECT FOR THUMB");
        Text(18,serial ? "WAKE / SI FALLING" : "WAKE / L AND R",1);
        return map;
    }
    internal static byte[] Build(bool serial = false) => new SleepBeaconRom().Assemble(serial);
    private byte[] Assemble(bool serial)
    {
        void H(uint address, ushort value)
        {
            Literal(0,address); Literal(1,value); Word(0xE1C010B0); // strh r1,[r0]
        }
        void Status(int value)
        {
            Word(0xE3A00000u | (uint)value); Word(0xE5840000); // str r0,[r4]
        }
        Label("start");
        H(Io,0x80);
        Copy("font",0x06000000,4096); Copy("palette",0x05000000,96);
        H(Io+8,0x1F00); H(Io+0x208,0); // map 31; no IRQ handler required
        Literal(4,Record); Literal(5,Io+0x130);
        Label("ready");
        Copy("home",Map,2048); H(Io,0x0100); Status(1);
        Label("choose");
        Word(0xE1D510B0); // ldrh r1,[r5] : active-low keys
        Word(0xE2010003); Word(0xE3500003); Jump("choose",0x0A000000);
        Address(9,"armStop"); Address(2,"armCustom");
        Word(0xE3110002); Word(0x01A09002); // B selects SWI 27h
        Word(0xE3110004); Jump("release",0x1A000000); // no Select: use ARM
        Address(9,"thumbStop"); Address(2,"thumbCustom");
        Word(0xE3110002); Word(0x01A09002); Word(0xE3899001); // Thumb bit
        Label("release");
        Word(0xE1D510B0); Word(0xE2010007); Word(0xE3500007); Jump("release",0x1A000000);
        Copy("asleep",Map,2048);
        Jump("vblank",0xEB000000); Jump("vblank",0xEB000000); // show the prompt for a complete frame
        H(Io,0x0080); H(Io+0x84,0); // force blank and mute before stopping
        if (serial) H(Io+0x134,0x8100); // all inputs; SI falling IRQ enabled
        H(Io+0x132,serial ? (ushort)0 : (ushort)0xC300);
        H(Io+0x200,serial ? (ushort)0x00A0 : (ushort)0x1020); // serial or keypad, plus TM2 as negative control
        H(Io+0x202,0x3FFF);
        Literal(0,Io+0x100); Literal(1,0x00800000); Word(0xE5801000); // TM0 clock counter
        Literal(1,0x00C00000); Word(0xE5801008); // TM2 normal overflow IRQ, not a STOP wake source
        Status(2);
        Literal(6,Io+0x100); Literal(7,Io+0x202);
        Word(0xE1D610B0); Word(0xE5841004); // timer before the call
        Word(0xE3A02080); Word(0xE1A0E00F); Word(0xE12FFF19); // mov r2,#0x80; mov lr,pc; bx r9
        Word(0xE1D710B0); Word(0xE5841008); // store IF before acknowledging anything
        Word(0xE1D610B0); Word(0xE584100C); // timer after return
        H(Io+0x102,0); H(Io+0x10A,0); H(Io+0x132,0); H(Io+0x200,0); H(Io+0x202,0x3FFF);
        Word(0xE5941008); Word(serial ? 0xE3110080u : 0xE3110A01u); // test guest IF.serial or IF.keypad
        Jump("early",0x0A000000);
        Copy("awake",Map,2048); H(Io,0x0100); Status(3); Jump("again");
        Label("early"); Copy("fail",Map,2048); H(Io,0x0100); Status(4);
        Label("again");
        Word(0xE1D510B0); Word(0xE3110008); Jump("again",0x1A000000); // Start to return
        Jump("ready");
        Label("vblank"); Literal(0,Io+6);
        Label("out"); Word(0xE1D010B0); Word(0xE35100A0); Jump("out",0x2A000000);
        Label("in"); Word(0xE1D010B0); Word(0xE35100A0); Jump("in",0x3A000000); Word(0xE12FFF1E);
        CopyRoutine();
        Label("armStop"); Word(0xEF030000); Word(0xE12FFF1E);
        Label("armCustom"); Word(0xEF270000); Word(0xE12FFF1E);
        Label("thumbStop"); Word(0x4770DF03);
        Label("thumbCustom"); Word(0x4770DF27);
        Label("home"); Data(Screen("READY",1,"CHOOSE A SERVICE",serial));
        Label("asleep"); Data(Screen("SLEEP REQUEST",2,serial ? "WAITING FOR SI FALLING" : "PRESS L AND R TO WAKE",serial));
        Label("awake"); Data(Screen(serial ? "AWAKE / SERIAL IRQ" : "AWAKE / KEYPAD IRQ",1,"START TO TEST AGAIN",serial));
        Label("fail"); Data(Screen("EARLY RETURN",2,serial ? "NO SERIAL IRQ" : "NO KEYPAD IRQ",serial));
        Label("font"); Data(TestFont());
        byte[] pal = new byte[96];
        foreach (var (at,value) in new[] {(0,0x2062),(2,0x7BDE),(34,0x4FEA),(66,0x2DDF)})
            BinaryPrimitives.WriteUInt16LittleEndian(pal.AsSpan(at), (ushort)value);
        Label("palette"); Data(pal);
        return serial ? Finish("LINK BEACON","VBLG") : Finish("SLEEP BEACON","VBSL");
    }
}
