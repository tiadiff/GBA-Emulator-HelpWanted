using System.Buffers.Binary;
using System.Text;

// Minimal writer for our direct-entry diagnostics. No firmware, SDK, external
// assembler or Nintendo logo. Instructions are documented beside their callers.
internal abstract class GbaTestImage
{
    private const uint Cart = 0x08000000;
    private readonly List<byte> bytes = new(new byte[0xC0]);
    private readonly Dictionary<string, int> labels = new();
    private readonly List<(int At, string Name, bool Branch, uint Op)> fixups = new();
    protected uint Position => Cart + (uint)bytes.Count;
    protected uint Location(string name) => Cart + (uint)labels[name];
    protected void Label(string name) => labels.Add(name, bytes.Count);
    protected void Data(IEnumerable<byte> data) => bytes.AddRange(data);
    protected void Word(uint value) => bytes.AddRange([(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)]);
    protected void Align() { while ((bytes.Count & 3) != 0) bytes.Add(0); }

    private void Fixup(string name, bool branch, uint op)
    {
        fixups.Add((bytes.Count, name, branch, op));
        Word(0);
    }
    protected void Jump(string name, uint opcode = 0xEA000000) => Fixup(name, true, opcode);
    protected void Pointer(string name, bool thumb = false) => Fixup(name, false, thumb ? 1u : 0u);
    // ldr rN,[pc]; b after_literal; .word value/address
    protected void Literal(int reg, uint value)
    {
        Word(0xE59F0000 | (uint)(reg << 12));
        Word(0xEA000000);
        Word(value);
    }
    protected void Address(int reg, string name)
    {
        Word(0xE59F0000 | (uint)(reg << 12));
        Word(0xEA000000);
        Pointer(name);
    }
    protected void Copy(string label, uint dest, int length)
    {
        if (length <= 0 || length % 4 != 0) throw new ArgumentOutOfRangeException(nameof(length));
        Address(0, label);
        Literal(1, dest);
        Literal(2, (uint)length / 4);
        Jump("copy", 0xEB000000);
    }
    protected void CopyRoutine()
    {
        Label("copy");
        Word(0xE4903004); // ldr r3,[r0],#4
        Word(0xE4813004); // str r3,[r1],#4
        Word(0xE2522001); // subs r2,r2,#1
        Jump("copy", 0x1A000000);
        Word(0xE12FFF1E); // bx lr
    }
    protected static byte[] TestFont()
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
        return font;
    }
    protected byte[] Finish(string title, string code)
    {
        if (title.Length > 12 || code.Length != 4) throw new ArgumentException("Invalid cartridge header");
        byte[] rom = bytes.ToArray();
        foreach (var (at, name, branch, op) in fixups.Append((0, "start", true, 0xEA000000u)))
        {
            int target = labels[name];
            uint value = branch ? op | ((uint)((target - at - 8) >> 2) & 0xFFFFFF) : op | (Cart + (uint)target);
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(at), value);
        }
        Encoding.ASCII.GetBytes(title).CopyTo(rom, 0xA0);
        Encoding.ASCII.GetBytes(code + "00").CopyTo(rom, 0xAC);
        rom[0xB2] = 0x96;
        rom[0xBD] = (byte)(-0x19 - rom[0xA0..0xBD].Sum(b => b));
        return rom;
    }
}
