using System.Buffers.Binary;

// Original two-cart, direct-entry diagnostic. Both copies are byte-identical;
// the guest reads its SIOCNT cable role to choose its pitch and speaker side.
internal sealed class LinkDuetRom : GbaTestImage
{
    internal const uint Record = 0x02002000;
    private const uint Io = 0x04000000, Map = 0x0600F800;
    internal static byte[] Build() => new LinkDuetRom().Assemble();

    private static byte[] Page(bool child)
    {
        byte[] map = new byte[2048];
        int accent = child ? 2 : 1;
        void Line(int x, int y, string value, int ink = 0)
        {
            for (int k = 0; k < value.Length; k++)
                BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(2 * (32 * y + x + k)), (ushort)((ink << 12) | value[k]));
        }
        Line(2, 1, "VB-GBA / AUDIO LAB", 3);
        Line(2, 3, "LINK DUET", accent);
        Line(2, 4, "--------------------------", accent);
        Line(2, 6, child ? "02  CHILD / RIGHT" : "01  PARENT / LEFT", accent);
        Line(2, 8, child ? "PULSE     512 HZ" : "PULSE     256 HZ");
        Line(2, 10, "VOICE     BASE");
        Line(2, 12, "CABLE     WAIT", 3);
        Line(2, 15, "A / OCTAVE UP");
        Line(2, 16, "B / REST");
        Line(2, 18, "STEREO       LINK MODE 16", 3);
        return map;
    }

    private void H(uint address, ushort value)
    {
        Literal(0, address);
        Literal(1, value);
        Word(0xE1C010B0); // strh r1,[r0]
    }

    private void Caption(int row, string value)
    {
        Literal(0, Map + 2u * (uint)(row * 32 + 12));
        Literal(1, (uint)value[0] | (uint)value[1] << 16);
        Word(0xE5801000);
        Literal(1, (uint)value[2] | (uint)value[3] << 16);
        Word(0xE5801004);
    }

    private byte[] Assemble()
    {
        Label("start");
        H(Io, 0x80);
        H(Io + 8, 0x1F00);
        Copy("font", 0x06000000, 4096);
        Copy("palette", 0x05000000, 128);
        H(Io + 0x134, 0);
        H(Io + 0x128, 0x2003);
        H(Io + 0x84, 0x80);
        H(Io + 0x82, 2);
        H(Io + 0x68, 0x8080); // Pulse 2, 50 percent duty, fixed envelope.
        Literal(9, Record);
        Literal(0, Io + 0x128);
        Word(0xE1D010B0);
        Word(0xE2114004); // ands r4,r1,#4: hardware SI level, not the cartridge identity
        Jump("child", 0x1A000000);
        Copy("left", Map, 2048);
        Literal(5, 0x8600);
        Literal(6, 0x8700);
        Literal(7, 0x2077); // Left PSG channel 2 only.
        H(Io + 0x12A, 0xA110);
        Jump("setup");
        Label("child");
        Copy("right", Map, 2048);
        Literal(5, 0x8700);
        Literal(6, 0x8780);
        Literal(7, 0x0277); // Right only.
        H(Io + 0x12A, 0xB220);
        Label("setup");
        H(Io, 0x0100);
        Word(0xE5894000); // role observed by the program
        Word(0xE3A080FF); // force first note change
        Label("loop");
        Literal(0, Io + 0x130);
        Word(0xE1D010B0);
        Word(0xE1E01001); // mvn r1,r1
        Word(0xE2011003); // and r1,r1,#3
        Word(0xE1510008); // cmp r1,r8
        Jump("link", 0x0A000000);
        Word(0xE1A08001);
        Word(0xE5898008); // input actually seen by this guest
        Literal(0, Io + 0x80);
        Word(0xE3180002); // B disconnects this PSG from the output while held.
        Word(0xE1A01007);
        Word(0x13A01000);
        Word(0xE1C010B0);
        Jump("rest", 0x1A000000);
        Literal(0, Io + 0x6C);
        Word(0xE3180001);
        Word(0xE1A01005);
        Word(0x11A01006); // A selects the next octave
        Word(0xE1C010B0);
        Jump("high", 0x1A000000);
        Caption(10, "BASE");
        Jump("link");
        Label("high");
        Caption(10, "HIGH");
        Jump("link");
        Label("rest");
        Caption(10, "REST");
        Label("link");
        Literal(0, Io + 0x120);
        Word(0xE5901000); // Actual two receive registers from the previous exchange
        Word(0xE5891004);
        Literal(0, 0xB220A110);
        Word(0xE1510000);
        Jump("startword", 0x1A000000);
        Caption(12, "SYNC");
        Label("startword");
        Word(0xE3540000);
        Jump("vblank", 0x1A000000); // Only P1 supplies the clock.
        Literal(0, Io + 0x128);
        Word(0xE1D010B0);
        Word(0xE2012088); // ready and not busy?
        Word(0xE3520008);
        Word(0x03811080); // orreq r1,r1,#0x80
        Word(0x01C010B0); // strheq r1,[r0]
        Label("vblank");
        Literal(0, Io + 6);
        Label("visible");
        Word(0xE1D010B0);
        Word(0xE35100A0);
        Jump("visible", 0x2A000000);
        Label("blank");
        Word(0xE1D010B0);
        Word(0xE35100A0);
        Jump("blank", 0x3A000000);
        Jump("loop");
        CopyRoutine();
        Label("left");
        Data(Page(false));
        Label("right");
        Data(Page(true));
        Label("font");
        Data(TestFont());
        byte[] palette = new byte[128];
        foreach (var (offset, value) in new[] { (0, 0x2042), (2, 0x7FDE), (34, 0x7F0B), (66, 0x2E7F), (98, 0x6A94) })
            BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(offset), (ushort)value);
        Label("palette");
        Data(palette);
        return Finish("LINK DUET", "VBLD");
    }
}
