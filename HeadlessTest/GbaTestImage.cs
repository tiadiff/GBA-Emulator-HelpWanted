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
