using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using WinFormsApp1;
using static AffineSceneRom;

internal static class BiosAffineChecks
{
    internal const string Usage = "HeadlessTest --bios-affine [16 KiB BIOS] | --write-affine-rom <new file>";
    private readonly record struct Matrix(int A, int B, int C, int D);
    private sealed record Batch(long Cycles, uint[] Registers, uint Cpsr);
    private sealed record Result(bool Ok, List<Batch> Batches);
    private sealed record Layout(string Name, bool Bg, bool Thumb, uint Source, uint First, int Stride);
    // Fingerprints captured with the local BIOS, including the untouched guard
    // bytes. The two BG layouts differ only in the ignored low byte of the angle.
    private const string BgDigest = "398A0B1A9DC3955407A605C40DCF8AF186DC40A4FFA6EFCF89B64A104AE52E76";
    private static readonly string[] MatrixDigests = [BgDigest, BgDigest,
        "274DC8A243E50709AA460456CD1FE1053087FD62C44D755A3E2E84AF1B5CECB0",
        "CEDD77762EA7CE7B18593B53C6323329B2D89B763AEC84A4FFAE2158E8535258"];
    private static readonly Layout[] Layouts =
    [
        new("BG / ARM / EWRAM to IWRAM", true, false, 0x02004000, 0x03003010, 2),
        new("BG / Thumb / IWRAM to EWRAM", true, true, 0x03004000, 0x02003010, 2),
        new("OBJ / Thumb / packed", false, true, 0x02004000, 0x03003010, 2),
        new("OBJ / ARM / interleaved OAM", false, false, 0x03004000, 0x07000026, 8)
    ];

    // Independent numerical model: full-circle trigonometry, floor division
    // and 64-bit products. Never call the VB core's lookup/matrix routines.
    private static Matrix Expected(Transform t)
    {
        double angle = (t.Angle >> 8) * (Math.Tau / 256.0);
        int sin = (int)Math.Truncate(16384 * Math.Sin(angle));
        int cos = (int)Math.Truncate(16384 * Math.Cos(angle));
        static int Mul(int s, int q) => (int)Math.Floor((long)s * q / 16384.0);
        return new(Mul(t.X, cos), -Mul(t.X, sin), Mul(t.Y, sin), Mul(t.Y, cos));
    }

    private static Background Sample(int phase, bool fractional)
    {
        short[] xs = [-32768, 0, 1, 256, -13813, 32767, 257, -365];
        short[] ys = [-32768, 301, -1, 32767, 23983, -257, 0, 256];
        var t = new Transform(xs[phase & 7], ys[phase & 7], (ushort)((phase << 8) | (fractional ? 255 : 0)));
        int u = unchecked((int)(0x7FFF2345u + (uint)phase * 300671u));
        int v = unchecked((int)(0x80004ACBu - (uint)phase * 196613u));
        return new(u, v, (short)(phase * 157 - 16410), (short)(15670 - phase * 173), t);
    }

    private static Batch Invoke(GBACore core, Layout layout, int count)
    {
        const uint code = 0x03000080;
        int service = layout.Bg ? 14 : 15;
        core.CPSR = 0xA000001F;
        core.ThumbMode = layout.Thumb;
        core.set_R(15, code);
        if (layout.Thumb) core.Write16(code, (ushort)(0xDF00 | service));
        else core.Write32(code, 0xEF000000u | ((uint)service << 16));
        core.set_R(0, layout.Source);
        core.set_R(1, layout.First);
        core.set_R(2, (uint)count);
        core.set_R(3, (uint)layout.Stride);
        for (int r = 4; r <= 12; r++) core.set_R(r, (uint)(0x5A001100 + 3 * r));
        core.set_R(13, 0x03007C00);
        core.set_R(14, 0x03000124);
        long enter = core.TotalCycles;
        uint ret = code + (layout.Thumb ? 2u : 4u);
        for (int i = 0; i == 0 || core.PC != ret; i++)
        {
            if (!core.IsRunning || i > 10000) throw new InvalidDataException($"Affine SWI stalled at {core.PC:X8}");
            core.StepCycle();
        }
        return new(core.TotalCycles - enter, Enumerable.Range(0, 16).Select(core.get_R).ToArray(), core.CPSR);
    }

    private static byte[] ReadBuffer(GBACore core, uint start, int length)
    {
        var bytes = new byte[length];
        for (int k = 0; k < bytes.Length; k += 2)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(k), core.Peek16(start + (uint)k));
        return bytes;
    }

    private static int Sweep(GBACore core, Layout layout, List<Batch> batches, out bool guardsAndReturns, out string fingerprint)
    {
        bool oam = layout.First >> 24 == 7;
        uint start = oam ? 0x07000000u : layout.First - 16u;
        int destOffset = (int)(layout.First - start);
        int inputSize = layout.Bg ? 20 : 8, outputSize = layout.Bg ? 16 : layout.Stride * 4;
        int matched = 0;
        guardsAndReturns = true;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int[] sizes = [1, 3, 17, 24, 6, 19, 11];
        // Begin with a zero-count call. Check the entire guarded range afterwards,
        // including all real object attributes for interleaved OAM writes.
        for (int first = 0, group = -1; first < 256; group++)
        {
            int count = group < 0 ? 0 : Math.Min(sizes[group % sizes.Length], 256 - first);
            int length = oam ? 1024 : destOffset + outputSize * count + 16;
            byte[] expected = new byte[length];
            for (int k = 0; k < length; k++) expected[k] = unchecked((byte)(0xA5 + 37 * k));
            for (int k = 0; k < length; k += 2)
                core.Write16(start + (uint)k, BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(k)));
            for (int j = 0; j < count; j++)
            {
                var bg = Sample(first + j, layout.Thumb);
                var input = Enumerable.Repeat((byte)0x79, inputSize).ToArray(); // Nonzero ignored padding.
                if (layout.Bg) BackgroundBytes(input, 0, bg);
                else TransformBytes(input, 0, bg.Scale);
                for (int k = 0; k < inputSize; k += 2)
                    core.Write16(layout.Source + (uint)(inputSize * j + k), BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(k)));
                var m = Expected(bg.Scale);
                int off = destOffset + j * outputSize;
                int[] values = [m.A, m.B, m.C, m.D];
                for (int k = 0; k < values.Length; k++)
                    BinaryPrimitives.WriteInt16LittleEndian(expected.AsSpan(off + k * layout.Stride), unchecked((short)values[k]));
                if (!layout.Bg) continue;
                // The wide intermediate can be +32768 even if the stored halfword is negative.
                int x = unchecked((int)(bg.U - (long)m.A * bg.X - (long)m.B * bg.Y));
                int y = unchecked((int)(bg.V - (long)m.C * bg.X - (long)m.D * bg.Y));
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(off + 8), x);
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(off + 12), y);
            }
            var result = Invoke(core, layout, count);
            batches.Add(result);
            byte[] actual = ReadBuffer(core, start, length);
            hash.AppendData(actual);
            guardsAndReturns &= actual.AsSpan().SequenceEqual(expected) && result.Registers[0] == layout.Source + inputSize * count &&
                result.Registers[1] == layout.First + outputSize * count && result.Registers[2] == count &&
                result.Registers[3] == (layout.Bg && count > 0 ? unchecked((uint)Expected(Sample(first + count - 1, layout.Thumb).Scale).A) : (uint)layout.Stride) &&
                result.Cpsr == (layout.Thumb ? 0xA000003Fu : 0xA000001Fu);
            for (int j = 0; j < count; j++)
            {
                int off = destOffset + outputSize * j;
                int recordBytes = layout.Bg ? 16 : 3 * layout.Stride + 2;
                if (actual.AsSpan(off, recordBytes).SequenceEqual(expected.AsSpan(off, recordBytes))) matched++;
            }
            first += count;
        }
        fingerprint = Convert.ToHexString(hash.GetHashAndReset());
        return matched;
    }

    private static int ToArgb(ushort raw)
    {
        static int Expand(int v) => (v << 3) | (v >> 2);
        return unchecked((int)0xFF000000) | (Expand(raw & 31) << 16) | (Expand((raw >> 5) & 31) << 8) | Expand(raw >> 10);
    }

    private static int[] ReferenceFrame(Pose p)
    {
        int[] frame = new int[240 * 160];
        var m = Expected(p.Map.Scale);
        Matrix[] objects = [Expected(p.First), Expected(p.Second)];
        for (int y = 0; y < 160; y++)
        for (int x = 0; x < 240; x++)
        {
            int u = (p.Map.U + m.A * (x - p.Map.X) + m.B * (y - p.Map.Y)) >> 8;
            int v = (p.Map.V + m.C * (x - p.Map.X) + m.D * (y - p.Map.Y)) >> 8;
            ushort color = BgColors[p.Bg ? BgTexel(u & 127, v & 127) : 0];
            for (int i = Centers.Length - 1; p.Obj && i >= 0; i--)
            {
                var t = objects[i];
                int dx = x - Centers[i].X, dy = y - Centers[i].Y;
                if (dx is < -32 or >= 32 || dy is < -32 or >= 32) continue;
                int ox = ((t.A * dx + t.B * dy) >> 8) + 16;
                int oy = ((t.C * dx + t.D * dy) >> 8) + 16;
                if ((uint)ox >= 32 || (uint)oy >= 32) continue;
                int sample = ObjTexel(i, ox, oy);
                if (sample != 0) color = ObjColors[sample];
            }
            frame[y * 240 + x] = ToArgb(color);
        }
        return frame;
    }

    private static GBACore Boot(string path, string? bios)
    {
        var core = new GBACore();
        core.APU = new GBACore.GBA_APU(core, playAudio: false);
        core.LoadTestROM(path, bios);
        return core;
    }

    private static Result Verify(string path, string? bios)
    {
        string mode = bios == null ? "HLE" : "BIOS";
        var core = Boot(path, bios);
        core.Write16(0x04000000, 0x0080);
        var batches = new List<Batch>();
        bool valid = true;
        int records = 0;
        for (int i = 0; i < Layouts.Length; i++)
        {
            Layout layout = Layouts[i];
            int n = Sweep(core, layout, batches, out bool intact, out string digest);
            bool pinned = digest == MatrixDigests[i];
            Console.WriteLine($"{layout.Name}: {n}/256, guarded buffers and return {(intact ? "PASS" : "FAIL")}, reference digest {(pinned ? "PASS" : "FAIL")}");
            if (!pinned) Console.WriteLine($"Actual matrix digest: {digest}");
            valid &= intact && pinned;
            records += n;
        }
        var play = Boot(path, bios);
        HardwareChecks.Advance(play, 8);
        using var frameHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int scenes = 0;
        for (int i = 0; i < Poses.Length; i++)
        {
            if (i > 0)
            {
                HardwareChecks.Advance(play, 2, 1); // A then release: the ROM advances the pose.
                HardwareChecks.Advance(play, 3);
            }
            if (play.Peek16(CurrentPose) != i) throw new InvalidDataException("Guest did not select the requested pose");
            play.RenderFrame();
            frameHash.AppendData(MemoryMarshal.AsBytes(play.FramePixels.AsSpan()));
            int[] expected = ReferenceFrame(Poses[i]);
            int diff = play.FramePixels.Zip(expected).Count(pair => pair.First != pair.Second);
            Console.WriteLine($"{Poses[i].Name}: {diff} differing pixels");
            if (diff == 0) scenes++;
        }
        string framesDigest = Convert.ToHexString(frameHash.GetHashAndReset());
        bool pinnedFrames = framesDigest == "D8382707293ED8D52597829026126A791710D0CE141C70A58D8EE547EDCB7778";
        if (!pinnedFrames) Console.WriteLine($"Unexpected scene digest: {framesDigest}");
        valid &= pinnedFrames;
        Console.WriteLine($"Affine matrices: {records}/1024 ({mode})");
        Console.WriteLine($"Affine scenes: {scenes}/{Poses.Length} ({mode}; complete frames)");
        return new(valid && records == 1024 && scenes == Poses.Length, batches);
    }

    internal static int Run(string[] args)
    {
        try
        {
            if (args is ["--write-affine-rom", var output])
            {
                byte[] bytes = AffineSceneRom.Build();
                using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(bytes);
                Console.WriteLine("Wrote original direct-boot affine scene (MIT). Press and release A for the next pose.");
                return 0;
            }
            if (args.Length is < 1 or > 2 || args[0] != "--bios-affine")
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }
            string dir = Path.Combine("TestResults", $"affine-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "atlas.gba");
                File.WriteAllBytes(path, AffineSceneRom.Build());
                var hle = Verify(path, null);
                if (args.Length == 1) return hle.Ok ? 0 : 1;
                var reference = Verify(path, args[1]);
                var pairs = hle.Batches.Zip(reference.Batches).ToArray();
                int registers = pairs.Count(p => p.First.Registers.SequenceEqual(p.Second.Registers) && p.First.Cpsr == p.Second.Cpsr);
                int clocks = pairs.Count(p => p.First.Cycles == p.Second.Cycles);
                long worst = pairs.Max(p => Math.Abs(p.First.Cycles - p.Second.Cycles));
                Console.WriteLine($"Registers and CPSR {registers}/{pairs.Length}; exact SWI durations {clocks}/{pairs.Length}, max delta {worst} clocks (timing informational)");
                return hle.Ok && reference.Ok && registers == pairs.Length ? 0 : 1;
            }
            finally { Directory.Delete(dir, recursive: true); }
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
    }
}
