using System.Buffers.Binary;
using System.Text;

// Original polling UART client. The other endpoint is the author's unmodified
// LinkUART_demo. Only the ROM writes these records and updates the display.
internal sealed class UartPostcardRom : GbaTestImage
{
    internal const uint Record = 0x02002100;
    private const uint Io = 0x04000000, Map = 0x0600F800;
    private const string Reply = ">> gba\n";
    internal static byte[] Build() => new UartPostcardRom().Assemble();

    private static byte[] Page(string status, string sent, bool success)
    {
        var map = new byte[2048];
        void Line(int y, string value, int bank = 0)
        {
            for (int x = 0; x < value.Length; x++)
                BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(2 * (32 * y + x + 1)), (ushort)((bank << 12) | value[x]));
        }
        Line(1, "VB-GBA / LINK LAB", 2);
        Line(3, "UART POSTCARD", 1);
        Line(4, "----------------------------", 1);
        Line(6, "UART  9600 / 8N1 / FIFO", 2);
        Line(8, "TX    " + sent);
        Line(10, "RX    " + (success ? "GBA REPLY" : "WAIT"));
        Line(12, status, success ? 1 : 2);
        Line(15, "A / HELLO UART");
        Line(17, "B / GBA MAIL");
        return map;
    }

    private void H(uint address, ushort value)
    {
        Literal(0, address);
        Literal(1, value);
        Word(0xE1C010B0); // strh r1,[r0]
    }

    private byte[] Assemble()
    {
        Label("start");
        H(Io, 0x80);
        H(Io + 8, 0x1F00);
        Copy("font", 0x06000000, 4096);
        Copy("palette", 0x05000000, 96);
        Copy("home", Map, 2048);
        H(Io, 0x100);
        H(Io + 0x134, 0);
        H(Io + 0x128, 0x3080); // UART, no FIFO during setup
        H(Io + 0x128, 0x3D80); // FIFO, TX/RX, 9600 baud, 8N1. No serial ISR.
        Literal(4, Io + 0x128);
        Literal(5, Io + 0x12A);
        Literal(6, Io + 0x130);
        Literal(7, Record);
        Label("release");
        Word(0xE1D610B0); // ldrh r1,[r6]
        Word(0xE2011003);
        Word(0xE3510003);
        Jump("release", 0x1A000000);
        Label("button");
        Word(0xE1D610B0);
        Word(0xE3110001);
        Jump("first", 0x0A000000);
        Word(0xE3110002);
        Jump("button", 0x1A000000);
        Address(8, "mail");
        Word(0xE3A09002); // r9 = message number
        Copy("sending2", Map, 2048);
        Jump("send");
        Label("first");
        Address(8, "hello");
        Word(0xE3A09001);
        Copy("sending1", Map, 2048);
        Label("send");
        Word(0xE5879000); // record[0] = chosen line
        Word(0xE3A00000);
        Word(0xE5870004); // count of received bytes
        Word(0xE5870008); // verdict
        Label("character");
        Word(0xE4D82001); // ldrb r2,[r8],#1
        Word(0xE3520000);
        Jump("reply", 0x0A000000);
        Label("txspace");
        Word(0xE1D410B0);
        Word(0xE3110010);
        Jump("txspace", 0x1A000000);
        Word(0xE5C52000); // strb r2,[r5]
        Jump("character");
        Label("reply");
        Address(8, "expected");
        Word(0xE287A010); // r10 = received byte log
        Word(0xE3A0B000); // r11 = count
        Label("receive");
        Word(0xE1D410B0);
        Word(0xE3110020);
        Jump("receive", 0x1A000000);
        Word(0xE5D52000); // ldrb r2,[r5]
        Word(0xE4CA2001); // strb r2,[r10],#1
        Word(0xE28BB001);
        Word(0xE587B004);
        Word(0xE4D83001); // ldrb r3,[r8],#1
        Word(0xE1520003);
        Jump("bad", 0x1A000000);
        Word(0xE352000A);
        Jump("receive", 0x1A000000);
        Word(0xE597100C);
        Word(0xE2811001);
        Word(0xE587100C); // successful round-trips
        Word(0xE3A00001);
        Word(0xE5870008);
        Word(0xE3590001);
        Jump("done1", 0x0A000000);
        Copy("received2", Map, 2048);
        Jump("release");
        Label("done1");
        Copy("received1", Map, 2048);
        Jump("release");
        Label("bad");
        Word(0xE3A00002);
        Word(0xE5870008);
        Copy("failure", Map, 2048);
        Jump("release");
        CopyRoutine();
        foreach (var (name, content) in new[] {
            // A FIFO-full interrupt is not a character timeout. Four empty lines
            // clock out the final partial batch and let the remote ISR service TX.
            // LinkUART's readLine ignores empty lines. These are actual wire bytes.
            ("hello", "HELLO UART\n\n\n\n\n"), ("mail", "GBA MAIL\n\n\n\n\n"), ("expected", Reply) })
        {
            Label(name);
            Data(Encoding.ASCII.GetBytes(content + '\0'));
            Align();
        }
        foreach (var (name, image) in new[] {
            ("home", Page("CHOOSE A MESSAGE", "READY", false)),
            ("sending1", Page("AWAITING REPLY", "HELLO UART", false)),
            ("sending2", Page("AWAITING REPLY", "GBA MAIL", false)),
            ("received1", Page("EXACT REPLY MATCH", "HELLO UART", true)),
            ("received2", Page("EXACT REPLY MATCH", "GBA MAIL", true)),
            ("failure", Page("REPLY MISMATCH", "SENT", false)) })
        {
            Label(name);
            Data(image);
        }
        Label("font");
        Data(TestFont());
        byte[] palette = new byte[96];
        foreach (var (offset, value) in new[] { (0, 0x2882), (2, 0x7FFF), (34, 0x47EA), (66, 0x7EED) })
            BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(offset), (ushort)value);
        Label("palette");
        Data(palette);
        return Finish("UART POST", "VBUA");
    }
}
