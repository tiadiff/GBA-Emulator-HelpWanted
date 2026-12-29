using System.Buffers.Binary;
using System.Text;
using static BiosCodecChecks;

// Original direct-entry GBA cartridge. The few ARM instructions below have their
// assembly beside them. All checks and the screen run on the guest CPU, not a host overlay.
internal static class BiosCodecRom
{
    internal sealed record Image(byte[] Bytes, uint Idle, Dictionary<(int, bool), uint> Returns);
    private const uint Rom = 0x08000000, Map = 0x0600F800;

    internal static byte[] Guarded(Fixture c)
    {
        int prefix = 4 + (int)(c.Destination & 3);
        int size = (prefix + c.Expected.Length + 7) & ~3;
        var bytes = Enumerable.Repeat((byte)0xA5, size).ToArray();
        c.Expected.CopyTo(bytes, prefix);
        return bytes;
    }

    internal static Image Build(Fixture[] cases)
    {
        List<byte> rom = new(new byte[0xC0]);
        var labels = new Dictionary<string, int>();
        var fixups = new List<(int At, string Name, bool Branch, uint Base)>();
        void Label(string name) => labels.Add(name, rom.Count);
        void Word(uint value) => AddWord(rom, value);
        void Align() { while ((rom.Count & 3) != 0) rom.Add(0); }
        void Patch(string target, bool branch, uint opcode)
        {
            fixups.Add((rom.Count, target, branch, opcode));
            Word(0);
        }
        void Jump(string target, uint op = 0xEA000000) => Patch(target, true, op);
        void Pointer(string target, bool thumb = false) => Patch(target, false, thumb ? 1u : 0u);
        // ldr rN,[pc]; b after_literal; .word value/address
        void Literal(int reg, uint value)
        {
            Word(0xE59F0000 | (uint)(reg << 12));
            Word(0xEA000000);
            Word(value);
        }
        void Address(int reg, string name)
        {
            Word(0xE59F0000 | (uint)(reg << 12));
            Word(0xEA000000);
            Pointer(name);
        }
        void Copy(string name, uint dest, int bytes)
        {
            Address(0, name);
            Literal(1, dest);
            Literal(2, (uint)bytes / 4);
            Jump("copy", 0xEB000000);
        }
        var (font, map, palette) = Display();
        Label("start");
        Literal(0, 0x04000000);
        Word(0xE3A01080); // mov r1,#0x80 : forced blank during setup
        Word(0xE1C010B0); // strh r1,[r0]
        Copy("font", 0x06000000, font.Length);
        Copy("map", Map, map.Length);
        Copy("palette", 0x05000000, palette.Length);
        Literal(0, 0x04000000);
        Literal(1, 31u << 8);
        Word(0xE1C010B8); // strh r1,[r0,#8] : BG0CNT
        Literal(1, 0x0100);
        Word(0xE1C010B0); // mode 0, BG0 enabled
        Address(10, "table");
        Literal(11, ResultBase);
        Word(0xE3A09001); // mov r9,#1 : all passed so far
        Label("next");
        Word(0xE8BA11F6); // ldmia r10!,{r1,r2,r4-r8,r12}: staging,words,src,dst,ref,count,cell,service
        Word(0xE3510000); // cmp r1,#0 : zero keeps compressed input in cartridge ROM
        Jump("sourceReady", 0x0A000000);
        Word(0xE1A00004); // mov r0,r4 : copy compressed words to work RAM
        Word(0xE1A04001); // mov r4,r1 : source pointer passed to the BIOS
        Jump("copy", 0xEB000000);
        Label("sourceReady");
        Word(0xE3C50003); // bic r0,r5,#3
        Word(0xE2400004); // sub r0,r0,#4 : first guard word
        Word(0xE1A01007); // mov r1,r7
        Literal(3, 0xA5A5A5A5);
        Label("fill");
        Word(0xE4803004); // str r3,[r0],#4
        Word(0xE2511001); // subs r1,r1,#1
        Jump("fill", 0x1A000000);
        Word(0xE1A00004); // mov r0,r4
        Word(0xE1A01005); // mov r1,r5
        Word(0xE1A0E00F); // mov lr,pc
        Word(0xE12FFF1C); // bx r12 : ARM or Thumb SWI wrapper
        Word(0xE3C50003); // bic r0,r5,#3
        Word(0xE2400004); // sub r0,r0,#4
        Word(0xE3A03001); // mov r3,#1 : current case passed
        Label("compare");
        Word(0xE4901004); // ldr r1,[r0],#4
        Word(0xE4962004); // ldr r2,[r6],#4
        Word(0xE1510002); // cmp r1,r2
        Word(0x13A03000); // movne r3,#0
        Word(0xE2577001); // subs r7,r7,#1
        Jump("compare", 0x1A000000);
        Word(0xE48B3004); // str r3,[r11],#4
        Word(0xE0099003); // and r9,r9,r3
        Literal(1, 0x1000 + 'P');
        Literal(2, 0x2000 + 'F');
        Word(0xE3530000); // cmp r3,#0
        Word(0x01A01002); // moveq r1,r2
        Word(0xE1C810B0); // strh r1,[r8] : verdict tile
        Address(0, "tableEnd");
        Word(0xE15A0000); // cmp r10,r0
        Jump("next", 0x1A000000);
        Address(0, "pass");
        Address(2, "fail");
        Word(0xE3590000); // cmp r9,#0
        Word(0x01A00002); // moveq r0,r2
        Literal(1, Map + 16 * 64 + 4);
        Word(0xE3A0200C); // mov r2,#12 : 24 tiles
        Jump("copy", 0xEB000000);
        Literal(1, Done);
        Literal(2, Magic);
        Word(0xE5812000); // str r2,[r1]
        Label("idle");
        Jump("idle");
        Label("copy");
        Word(0xE4903004); // ldr r3,[r0],#4
        Word(0xE4813004); // str r3,[r1],#4
        Word(0xE2522001); // subs r2,r2,#1
        Jump("copy", 0x1A000000);
        Word(0xE12FFF1E); // bx lr

        var returns = new Dictionary<(int, bool), uint>();
        foreach (int id in cases.Select(c => c.Service).Distinct())
        foreach (bool thumb in new[] { false, true })
        {
            Label($"swi{id}/{thumb}");
            returns[(id, thumb)] = Rom + (uint)rom.Count + (thumb ? 2u : 4u);
            if (thumb) Word(0x4770DF00u | (uint)id); // swi #id; bx lr
            else
            {
                Word(0xEF000000u | ((uint)id << 16));
                Word(0xE12FFF1E);
            }
        }
        Label("table");
        foreach (var c in cases)
        {
            Word((c.Index % 3) switch { 1 => 0x02001000u, 2 => 0x03003000u, _ => 0u });
            Word((uint)(c.Source.Length + 3) / 4);
            Pointer($"src{c.Group}/{c.Index}");
            Word(c.Destination);
            Pointer($"ref{c.Group}/{c.Index}");
            Word((uint)Guarded(c).Length / 4);
            Word(Map + (uint)((5 + 2 * c.Group) * 64 + (17 + c.Index) * 2));
            Pointer($"swi{c.Service}/{c.Thumb}", c.Thumb);
        }
        Label("tableEnd");
        foreach (var c in cases)
        {
            Label($"src{c.Group}/{c.Index}");
            rom.AddRange(c.Source);
            Align();
            Label($"ref{c.Group}/{c.Index}");
            rom.AddRange(Guarded(c));
        }
        Label("font"); rom.AddRange(font);
        Label("map"); rom.AddRange(map);
        Label("palette"); rom.AddRange(palette);
        foreach (var (name, banner, bank) in new[] { ("pass", "ALL TESTS PASSED", 1), ("fail", "CHECKS FAILED", 2) })
        {
            Label(name);
            foreach (char c in banner.PadRight(24)) rom.AddRange([(byte)c, (byte)(bank << 4)]);
        }
        byte[] bytes = rom.ToArray();
        fixups.Add((0, "start", true, 0xEA000000));
        foreach (var (at, name, branch, opcode) in fixups)
        {
            int target = labels[name];
            uint v = branch ? opcode | ((uint)((target - at - 8) >> 2) & 0xFFFFFF) : opcode | (Rom + (uint)target);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), v);
        }
        Encoding.ASCII.GetBytes("VB BIOS DATA").CopyTo(bytes, 0xA0);
        Encoding.ASCII.GetBytes("VBCD00").CopyTo(bytes, 0xAC);
        bytes[0xB2] = 0x96;
        bytes[0xBD] = (byte)(-0x19 - bytes[0xA0..0xBD].Sum(b => b));
        return new(bytes, Rom + (uint)labels["idle"], returns);
    }

    private static (byte[] Font, byte[] Map, byte[] Palette) Display()
    {
        // Original 5x7 uppercase tile font; each hex byte is one five-pixel row.
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.-/";
        string[] patterns = {
            "0E11111F111111", "1E11111E11111E", "0F10101010100F", "1E11111111111E",
            "1F10101E10101F", "1F10101E101010", "0F10101311110F", "1111111F111111",
            "0E04040404040E", "0702020212120C", "11121418141211", "1010101010101F",
            "111B1515111111", "11191915131311", "0E11111111110E", "1E11111E101010",
            "0E11111115120D", "1E11111E141211", "0F10100E01011E", "1F040404040404",
            "1111111111110E", "11111111110A04", "1111111515150A", "11110A040A1111",
            "11110A04040404", "1F01020408101F", "0E11131519110E", "040C040404040E",
            "0E11010204081F", "1E01010E01011E", "02060A121F0202", "1F10101E01011E",
            "0E10101E11110E", "1F010204080808", "0E11110E11110E", "0E11110F01010E",
            "00000000000C0C", "0000001F000000", "01020204080810"
        };
        byte[] font = new byte[128 * 32];
        for (int i = 0; i < letters.Length; i++)
        {
            byte[] rows = Convert.FromHexString(patterns[i]);
            for (int y = 0; y < 7; y++)
            for (int x = 0; x < 5; x++)
                if ((rows[y] & (16 >> x)) != 0) font[letters[i] * 32 + y * 4 + (x + 1) / 2] |= (byte)(1 << (4 * ((x + 1) % 2)));
        }
        byte[] map = new byte[2048];
        void Text(int row, int col, string value)
        {
            for (int i = 0; i < value.Length; i++) map[row * 64 + (col + i) * 2] = (byte)value[i];
        }
        Text(1, 2, "VB-GBA / BIOS DATA TESTS");
        Text(3, 2, "SERVICE        12345678");
        for (int i = 0; i < Names.Length; i++)
        {
            Text(5 + 2 * i, 2, Names[i]);
            Text(5 + 2 * i, 17, "........");
        }
        Text(18, 2, "P PASS  F FAIL  /  40 CASES");
        byte[] palette = new byte[96];
        BinaryPrimitives.WriteUInt16LittleEndian(palette, 0x2062);
        BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(2), 0x7FBC);
        BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(34), 0x4FEC);
        BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(66), 0x299F);
        return (font, map, palette);
    }
}
