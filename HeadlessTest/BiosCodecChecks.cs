using System.Buffers.Binary;
using WinFormsApp1;

// Valid streams generated from known plaintext, independently of the BIOS decoder.
// The same ROM runs standalone in the emulator. It contains no firmware or SDK assets.
internal static class BiosCodecChecks
{
    internal const int PerGroup = 8;
    internal static readonly string[] Names = { "HUFFMAN 4", "HUFFMAN 8", "DIFF8 WRAM", "DIFF8 VRAM", "DIFF16" };
    internal const uint ResultBase = 0x0203E000, Done = ResultBase + 0x400, Magic = 0x434F4443;
    internal sealed record Fixture(int Group, int Index, int Service, bool Thumb, uint Destination,
        byte[] Source, byte[] Expected);

    private static byte[] Header(byte kind, int length) =>
        [kind, (byte)length, (byte)(length >> 8), (byte)(length >> 16)];

    // Three hand-described prefix codes. Index 0 of the table is the size byte;
    // padding positions in the last table deliberately put children away from their parent.
    private static (byte[] Tree, string[] Codes, byte[] Symbols) Tree(int form, bool nibble)
    {
        byte[] leaf = nibble ? [0xF, 0, 5, 0xA, 1, 8] : [0xE3, 0, 0x5A, 0xB7, 1, 0x90];
        return form switch
        {
            0 => ([1, 0xC0, leaf[0], leaf[1]], ["0", "1"], leaf),
            1 => ([3, 0x80, leaf[0], 0xC0, leaf[1], leaf[2], 0, 0], ["0", "10", "11"], leaf),
            _ => ([7, 0x00, 0xC1, 0x02, 0, 0, leaf[0], leaf[1], 0xC1, 0xC2, 0, 0,
                   leaf[2], leaf[3], leaf[4], leaf[5]], ["00", "01", "100", "101", "110", "111"], leaf)
        };
    }

    private static (byte[] Encoded, byte[] Plain) Huff(int width, int index, int length)
    {
        var (tree, codes, symbols) = Tree(index % 3, width == 4);
        List<byte> source = [..Header((byte)(0x20 | width), length), ..tree];
        var plain = new byte[length];
        uint random = 0x67D4AFu + (uint)index;
        uint word = 0;
        int bits = 0;
        for (int i = 0; i < length * 8 / width; i++)
        {
            random = unchecked(random * 1664525u + 1013904223u);
            int n = i < codes.Length ? i : (int)((random >> 16) % codes.Length);
            byte value = symbols[n];
            if (width == 8) plain[i] = value;
            else plain[i / 2] |= (byte)(value << (4 * (i % 2)));
            foreach (char c in codes[n])
            {
                word = (word << 1) | (uint)(c - '0');
                if ((++bits & 31) == 0)
                {
                    AddWord(source, word);
                    word = 0;
                }
            }
        }
        if ((bits & 31) != 0) AddWord(source, word << (32 - (bits & 31)));
        return (source.ToArray(), plain);
    }

    internal static void AddWord(List<byte> bytes, uint value) =>
        bytes.AddRange([(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)]);

    internal static Fixture[] Cases()
    {
        int[] huffLengths = [4, 8, 12, 20, 32, 60, 96, 256];
        int[] diffLengths = [1, 3, 4, 15, 32, 65, 127, 195];
        uint[] ram = [0x02004004, 0x03001404, 0x06008004];
        var cases = new List<Fixture>();
        for (int g = 0; g < Names.Length; g++)
        for (int i = 0; i < PerGroup; i++)
        {
            bool thumb = (i & 1) != 0;
            if (g < 2)
            {
                var (source, plain) = Huff(g == 0 ? 4 : 8, i, huffLengths[i]);
                // Complete encoded word and room in the destination, even when the
                // declared byte count stops before the end of that final word.
                if (i == 2 || i == 5) source[1] -= (byte)(i == 2 ? 1 : 3);
                cases.Add(new(g, i, 0x13, thumb, ram[i % ram.Length], source, plain));
                continue;
            }
            // The VRAM entry packs two byte results per store. The 16-bit entry
            // filters one halfword per unit. All halfword destinations are aligned.
            int length = diffLengths[i] * (g == 2 ? 1 : 2);
            byte[] expected = new byte[length];
            byte[] encoded = new byte[4 + length];
            Header((byte)(g == 4 ? 0x82 : 0x81), length).CopyTo(encoded, 0);
            int previous = 0;
            for (int k = 0; k < length; k += g == 4 ? 2 : 1)
            {
                int value = ((k + i) % 5) switch { 0 => 0, 1 => 0xFFFF, 2 => 0x8001, _ => k * 997 + i * 39 };
                if (g == 4)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(k), (ushort)value);
                    BinaryPrimitives.WriteUInt16LittleEndian(encoded.AsSpan(4 + k), (ushort)(value - previous));
                }
                else
                {
                    expected[k] = (byte)value;
                    encoded[4 + k] = (byte)(value - previous);
                }
                previous = value;
            }
            uint dest = g == 2 ? ram[i % 2] + (uint)(i % 4)
                               : (g == 3 ? ram[2] : ram[i % 3]) + (uint)(2 * (i % 2));
            if (g >= 3 && (i == 2 || i == 4))
            {
                encoded[1]--; // Full padded input and output buffers on all configurations.
                if (g == 3) expected = expected[..^2]; // Only complete byte pairs get stored.
            }
            cases.Add(new(g, i, 0x14 + g, thumb, dest, encoded, expected));
        }
        return cases.ToArray();
    }

    internal static int Run(string[] args)
    {
        if (args is ["--write-codec-rom", var destination])
        {
            try
            {
                byte[] bytes = BiosCodecRom.Build(Cases()).Bytes;
                using var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(bytes);
                Console.WriteLine("Wrote original direct-boot GBA codec diagnostic (MIT); no BIOS or Nintendo logo.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
        }
        if (args.Length is < 1 or > 2 || args[0] != "--bios-codecs")
        {
            Console.Error.WriteLine("Usage: HeadlessTest --bios-codecs [16 KiB BIOS] | --write-codec-rom <new file>");
            return 2;
        }
        string scratch = Path.Combine("TestResults", $"codec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            var cases = Cases();
            var cart = BiosCodecRom.Build(cases);
            string path = Path.Combine(scratch, "diagnostic.gba");
            File.WriteAllBytes(path, cart.Bytes);
            var hle = Verify(path, null, cart, cases, 0);
            if (args.Length == 1) return hle.Passed ? 0 : 1;
            var reference = Verify(path, args[1], cart, cases, 0);
            bool ok = CompareCalls(hle, reference, 0);
            // Same input again, not another 40 distinct cases. Change only the WS0
            // wait-state configuration to check that ROM accesses use the bus model.
            const ushort alternate = 0x18;
            ok &= CompareCalls(Verify(path, null, cart, cases, alternate),
                               Verify(path, args[1], cart, cases, alternate), alternate);
            return ok ? 0 : 1;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    private sealed record Call(long Clocks, uint[] Registers, uint Status);
    private sealed record RunResult(bool Passed, Call[] Calls);

    private static bool CompareCalls(RunResult hle, RunResult reference, ushort wait)
    {
        int registers = 0, exactCycles = 0;
        long maxDelta = 0;
        foreach (var (actual, expected) in hle.Calls.Zip(reference.Calls))
        {
            if (actual.Status == expected.Status && actual.Registers.SequenceEqual(expected.Registers)) registers++;
            long delta = Math.Abs(actual.Clocks - expected.Clocks);
            if (delta == 0) exactCycles++;
            maxDelta = Math.Max(maxDelta, delta);
        }
        Console.WriteLine($"WAITCNT={wait:X4}: registers and CPSR {registers}/{hle.Calls.Length}; " +
            $"exact SWI durations {exactCycles}/{hle.Calls.Length}, max difference {maxDelta} clocks (timing informational)");
        return hle.Passed && reference.Passed && registers == hle.Calls.Length;
    }

    private static RunResult Verify(string path, string? bios, BiosCodecRom.Image cart, Fixture[] cases, ushort wait)
    {
        var core = new GBACore();
        core.APU = new GBACore.GBA_APU(core, playAudio: false);
        core.LoadTestROM(path, bios);
        core.Write16(0x04000204, wait);
        string mode = bios == null ? "HLE" : "BIOS";
        int calls = 0, passed = 0;
        var observations = new Call[cases.Length];
        // The guest compares complete guarded buffers. Independently inspect each
        // buffer just after SWI returns, before the guest can overwrite it.
        bool[] returned = new bool[cases.Length];
        long enteredAt = 0;
        for (int step = 0; core.PC != cart.Idle; step++)
        {
            if (step >= 2000000 || !core.IsRunning) throw new InvalidDataException($"Codec ROM stalled at {core.PC:X8}");
            if (calls < cases.Length && core.PC + (cases[calls].Thumb ? 2u : 4u) == cart.Returns[(cases[calls].Service, cases[calls].Thumb)])
            {
                enteredAt = core.TotalCycles;
            }
            if (calls < cases.Length && core.PC == cart.Returns[(cases[calls].Service, cases[calls].Thumb)])
            {
                var fixture = cases[calls];
                uint start = (fixture.Destination & ~3u) - 4;
                byte[] expected = BiosCodecRom.Guarded(fixture);
                bool equal = true;
                for (int i = 0; i < expected.Length; i++)
                {
                    uint addr = start + (uint)i;
                    int value = (core.Peek16(addr & ~1u) >> (8 * (int)(addr & 1))) & 255;
                    equal &= value == expected[i];
                }
                observations[calls] = new(core.TotalCycles - enteredAt,
                    Enumerable.Range(0, 16).Select(core.get_R).ToArray(), core.CPSR);
                returned[calls++] = equal;
            }
            core.StepCycle();
        }
        if (core.Peek16(Done) != (ushort)(Magic & 0xffff) || core.Peek16(Done + 2) != (ushort)(Magic >> 16) || calls != cases.Length)
            throw new InvalidDataException("Missing guest completion record or SWI return");
        for (int g = 0; g < Names.Length; g++)
        {
            int count = 0;
            for (int i = 0; i < PerGroup; i++)
            {
                int n = g * PerGroup + i;
                bool guest = core.Peek16(ResultBase + (uint)n * 4) == 1;
                if (guest && returned[n]) count++;
                else Console.WriteLine($"  {Names[g]} #{i + 1}: guest={guest} expected bytes={returned[n]}");
            }
            passed += count;
            Console.WriteLine($"{Names[g],-12} {count}/{PerGroup}");
        }
        Console.WriteLine($"BIOS codec fixtures: {passed}/{cases.Length} ({mode}; guarded output)");
        return new(passed == cases.Length, observations);
    }
}
