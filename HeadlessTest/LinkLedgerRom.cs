using System.Buffers.Binary;

// Original SRAM + 16-bit link diagnostic. The GBA program itself loads, checks
// and stores a four-byte record; no host writes to the game RAM or display.
internal sealed class LinkLedgerRom : GbaTestImage
{
    internal const uint Record = 0x02002800;
    private const uint Io = 0x04000000, Map = 0x0600F800;
    internal static byte[] Build() => new LinkLedgerRom().Assemble();

    private static byte[] Page()
    {
        var map = new byte[2048];
        void Line(int row, string message, int ink = 0)
        {
            for (int i = 0; i < message.Length; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(2 * (row * 32 + i + 1)), (ushort)((ink << 12) | message[i]));
        }
        Line(1, "VB-GBA / CARTRIDGE LAB", 2);
        Line(3, "LINK LEDGER", 1);
        Line(4, "----------------------------", 1);
        Line(6, "SEAT");
        Line(8, "COLD BOOT");
        Line(10, "COUNTER");
        Line(12, "CABLE");
        Line(15, "A / ADD 1     B / ADD 4", 2);
        Line(17, "SRAM     0-F PER CARTRIDGE", 2);
        return map;
    }

    private void H(uint address, ushort value)
    {
        Literal(0, address);
        Literal(1, value);
        Word(0xE1C010B0); // strh r1,[r0]
    }

    private void Digit(int row, int col, int reg, bool blankMissing = false)
    {
        Literal(0, Map + (uint)(2 * (32 * row + col)));
        Word(0xE200100Fu | ((uint)reg << 16)); // and r1,reg,#15
        Word(0xE351000A);
        Word(0x32811030); // addlo r1,r1,#'0'
        Word(0x22811037); // addhs r1,r1,#('A'-10)
        if (blankMissing)
        {
            Word(0xE152000B); // cmp r2,r11 (empty receive slot)
            Word(0x03A0102D); // moveq r1,#'-'
        }
        Word(0xE1C010B0);
    }

    private byte[] Assemble()
    {
        Label("start");
        H(Io, 0x80);
        H(Io + 8, 0x1F00);
        Copy("font", 0x06000000, 4096);
        Copy("palette", 0x05000000, 96);
        Copy("page", Map, 2048);
        H(Io + 0x134, 0);
        H(Io + 0x128, 0x2003);
        Literal(4, 0x0E000000);
        Literal(8, Record);
        Literal(9, Io + 0x128);
        Literal(10, Io + 0x120);
        Literal(11, 0xFFFF);
        Word(0xE5D40000); // ldrb r0,[r4]
        Word(0xE350004C);
        Jump("blank", 0x1A000000);
        Word(0xE5D40001);
        Word(0xE3500047);
        Jump("blank", 0x1A000000);
        Word(0xE5D45002); // saved counter
        Word(0xE355000F);
        Jump("blank", 0x8A000000);
        Word(0xE5D41003);
        Word(0xE22520FF); // counter's complement
        Word(0xE1510002);
        Jump("blank", 0x1A000000);
        Word(0xE3A07001);
        Jump("ready");
        Label("blank");
        Word(0xE3A05000);
        Word(0xE3A07000);
        Label("ready");
        Word(0xE5885000); // actual cold-boot value, untouched for the rest of the run
        Word(0xE5885004);
        Word(0xE588700C); // guest verdict: found a complete saved record
        Word(0xE3A06000); // previous button mask
        Digit(8, 17, 5);
        H(Io, 0x100);
        Label("loop");
        Literal(0, Io + 0x130);
        Word(0xE1D000B0);
        Word(0xE1E00000);
        Word(0xE2000003);
        Word(0xE1C02006); // bic r2,r0,r6: new A/B presses
        Word(0xE1A06000);
        Word(0xE3520000);
        Jump("link", 0x0A000000);
        Word(0xE3120001);
        Word(0x12855001);
        Word(0xE3120002);
        Word(0x12855004);
        Word(0xE205500F);
        Word(0xE5C45002); // strb counter and check byte to cartridge SRAM
        Word(0xE22500FF);
        Word(0xE5C40003);
        Word(0xE3A00047);
        Word(0xE5C40001);
        Word(0xE3A0004C);
        Word(0xE5C40000);
        Word(0xE5885004);
        Word(0xE5981008);
        Word(0xE2811001);
        Word(0xE5881008);
        Label("link");
        Digit(10, 17, 5);
        Word(0xE1D920B0); // SIOCNT, including physical seat ID
        Word(0xE1A02222); // lsr r2,r2,#4
        Word(0xE2022003);
        Word(0xE2822001);
        Digit(6, 17, 2);
        for (int i = 0; i < 4; i++)
        {
            Word(0xE1DA20B0u | (uint)(i * 2)); // ldrh r2,[r10,#2*i]
            Digit(12, 14 + 3 * i, 2, true);
        }
        Word(0xE3851C01); // orr r1,r5,#0x100; never confuse zero progress with an empty lane
        Word(0xE1C910B2); // SIOMLT_SEND
        Word(0xE1D910B0);
        Word(0xE201208C);
        Word(0xE3520008); // only P1, all ready, not busy
        Word(0x03811080);
        Word(0x01C910B0);
        Literal(0, Io + 6);
        Label("visible");
        Word(0xE1D010B0);
        Word(0xE35100A0);
        Jump("visible", 0x2A000000);
        Label("vblank");
        Word(0xE1D010B0);
        Word(0xE35100A0);
        Jump("vblank", 0x3A000000);
        Jump("loop");
        CopyRoutine();
        Label("font");
        Data(TestFont());
        Label("page");
        Data(Page());
        Label("palette");
        byte[] palette = new byte[96];
        foreach (var (offset, value) in new[] { (0, 0x2022), (2, 0x7FFF), (34, 0x5790), (66, 0x7F4C) })
            BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(offset), (ushort)value);
        Data(palette);
        Data("SRAM_V113"u8.ToArray());
        Data(new byte[16]);
        return Finish("LINK LEDGER", "VBLL");
    }
}
