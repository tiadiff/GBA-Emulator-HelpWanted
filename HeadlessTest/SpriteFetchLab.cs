using System.Buffers.Binary;
using WinFormsApp1;

// Original MIT direct-boot ROM. Invisible, active objects consume slots; a red
// probe and a later green object make the cutoff observable. A changes OAM and
// DISPCNT on the guest. Expected widths are not used to construct the ROM.
internal sealed class SpriteFetchLab : GbaTestImage
{
    internal const string Usage = "HeadlessTest --sprite-fetch | --write-sprite-fetch-rom <new file>";
    private const uint Io = 0x04000000, Oam = 0x07000000, Map = 0x0600F800, Page = 0x0203F100;
    private sealed record Item(int Size = 64, int X = 8, int Y = 64, bool Affine = false,
        bool Double = false, bool Hidden = false, bool Window = false, bool Wide = false, bool Flip = false);
    private sealed record Case(string Name, bool Short, Item[] Load, Item Probe, int Width, int Tail);
    private static readonly Item Flat = new(), Rot = new(Affine:true), Double = new(Affine:true, Double:true);
    private static readonly Item Idle = new(Hidden:true), Marker = new(X:80), Tail = new(Size:8, X:222);
    private static Item[] Repeat(Item item, int n) => Enumerable.Repeat(item, n).ToArray();
    private static readonly Case[] Cases =
    [
        new("CONTROL", false, [], Marker, 64, 8),
        new("REGULAR CUTOFF", false, Repeat(Flat,19), Marker, 12, 0),
        new("SHORT EXACT END", true, Repeat(Flat,14), Marker, 64, 0),
        new("SHORT PARTIAL", true, [..Repeat(Flat,14), new(Size:32)], Marker, 32, 0),
        new("FIVE HIDDEN", false, [..Repeat(Idle,5), ..Repeat(Flat,19)], Marker, 2, 0),
        new("SIX CULLED", false, [..Repeat(new(Y:148),6), ..Repeat(Flat,19)], Marker, 0, 0),
        new("AFFINE FULL", false, Repeat(Rot,8), Marker with { Affine=true }, 57, 0),
        new("AFFINE SHORT", true, Repeat(Rot,6), Marker with { Affine=true }, 61, 0),
        new("DOUBLE FULL", false, Repeat(Double,4), Marker with { Affine=true, Double=true }, 77, 0),
        new("DOUBLE SHORT", true, Repeat(Double,3), Marker with { Affine=true, Double=true }, 76, 0),
        new("LEFT PAIR CLIP", false, [..Repeat(Flat,18), new(X:-49)], Marker, 60, 0),
        new("LEFT AFFINE CLIP", false, [..Repeat(Flat,18), new(X:-49, Affine:true)], Marker, 36, 0),
        new("RIGHT EDGE", false, [..Repeat(Flat,18), new(X:235)], Marker, 12, 0),
        new("FULLY OFFSCREEN", false, [..Repeat(Flat,18), new(X:256)], Marker, 64, 8),
        new("ONE BEAT BUBBLE", false, [..Repeat(Flat,19), new(X:-63)], Marker, 8, 0),
        new("8 BPP AND FLIP", false, Repeat(Flat,19), Marker with { Wide=true, Flip=true }, 12, 0),
        new("OBJ WINDOW", false, Repeat(Flat,19), Marker with { Window=true }, 12, 0),
        new("WRAPPED TALL OBJ", false, Repeat(Double with { Y = 145 },16), Marker with { Y = 144 }, 64, 8)
    ];

    private static void U16(byte[] data, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), (ushort)value);
    private static byte[] Objects(Case c)
    {
        byte[] table = new byte[1024];
        for (int i = 0; i < 128; i++) U16(table, i * 8, 0x200);
        void Set(int n, Item item, int tile)
        {
            int flags = (item.Affine ? 0x100 : 0) | (item.Hidden || item.Double ? 0x200 : 0) |
                        (item.Window ? 0x800 : 0) | (item.Wide ? 0x2000 : 0);
            int size = item.Size switch { 8 => 0, 16 => 1, 32 => 2, 64 => 3, _ => throw new ArgumentException() };
            U16(table, 8 * n, flags | (item.Y & 255));
            U16(table, 8 * n + 2, (size << 14) | (item.X & 511) | (item.Flip ? 0x1000 : 0) | (item.Double ? 1 << 9 : 0));
            U16(table, 8 * n + 4, tile);
        }
        int index = 0;
        foreach (var item in c.Load) Set(index++, item, 0); // fully transparent tiles
        Set(index++, c.Probe, c.Probe.Wide ? 384 : 256);
        Set(index, Tail with { Y=c.Probe.Y }, 600);
        // Identity and half scale: all pixels in the double-size field are valid.
        U16(table, 6, 256); U16(table, 30, 256);
        U16(table, 38, 128); U16(table, 62, 128);
        return table;
    }

    private static byte[] TextMap(Case c, int index)
    {
        byte[] map = new byte[2048];
        void Text(int row, int col, string value)
        {
            for (int i = 0; i < value.Length; i++) U16(map, 2 * (32 * row + col + i), value[i]);
        }
        Text(1,2,"VB-GBA / SPRITE FETCH");
        Text(3,2,$"{index+1:D2}  {c.Name}");
        Text(5,2,c.Short ? "HBLANK FREE" : "FULL INTERVAL");
        Text(7,10,"PROBE");
        Text(17,2,"GREEN / NEXT OBJ");
        Text(19,2,"A / NEXT CASE");
        return map;
    }

    private byte[] Assemble()
    {
        Label("start");
        Literal(0,Io); Word(0xE3A01080); Word(0xE1C010B0); // forced blank
        Copy("font", 0x06000000, 4096);
        Copy("red4", 0x06012000, 2048); Copy("red8", 0x06013000, 4096);
        Copy("green", 0x06014B00, 32); Copy("palette", 0x05000000, 1024);
        Literal(0,Io+8); Literal(1,31u<<8); Word(0xE1C010B0);
        Literal(0,Io+0x4A); Literal(1,0x3111); Word(0xE1C010B0); // inside: brighten backdrop
        Literal(0,Io+0x50); Literal(1,0xA0); Word(0xE1C010B0);
        Literal(0,Io+0x54); Word(0xE3A01010); Word(0xE1C010B0);
        Word(0xE3A08000); // mov r8,#0 : page
        Address(9,"cases");
        Label("apply");
        Literal(0,Io); Word(0xE3A01080); Word(0xE1C010B0);
        Word(0xE0894208); // add r4,r9,r8,lsl #4 : descriptor of 16 bytes
        Word(0xE5940000); Literal(1,Oam); Literal(2,256); Jump("copy",0xEB000000);
        Word(0xE5940004); Literal(1,Map); Literal(2,512); Jump("copy",0xEB000000);
        Literal(0,Io); Word(0xE5941008); Word(0xE1C010B0);
        Literal(0,Page); Word(0xE5808000); // str r8,[r0]
        Literal(0,Io+0x130);
        Label("press"); Word(0xE1D010B0); Word(0xE3110001); Jump("press",0x1A000000);
        Label("release"); Word(0xE1D010B0); Word(0xE3110001); Jump("release",0x0A000000);
        Word(0xE2888001); Word(0xE3580000u | (uint)Cases.Length); Word(0x03A08000); Jump("apply");
        CopyRoutine();
        Label("cases");
        for (int i = 0; i < Cases.Length; i++)
        {
            Pointer($"oam{i}"); Pointer($"map{i}");
            Word((uint)(0x9140 | (Cases[i].Short ? 0x20 : 0)));
            Word(0);
        }
        for (int i = 0; i < Cases.Length; i++)
        {
            Label($"oam{i}"); Data(Objects(Cases[i])); Label($"map{i}"); Data(TextMap(Cases[i], i));
        }
        Label("font"); Data(TestFont());
        Label("red4"); Data(Enumerable.Repeat((byte)0x11,2048));
        Label("red8"); Data(Enumerable.Repeat((byte)1,4096));
        Label("green"); Data(Enumerable.Repeat((byte)0x22,32));
        byte[] pal = new byte[1024];
        U16(pal,2,0x778E); U16(pal,514,0x001F); U16(pal,516,0x03E0);
        Label("palette"); Data(pal);
        return Finish("SPRITE FETCH","VBFQ");
    }

    private static GBACore Boot(string rom, string? bios)
    {
        var core = new GBACore();
        core.APU = new GBACore.GBA_APU(core, playAudio:false);
        core.LoadTestROM(rom, bios);
        return core;
    }
    private static bool CheckRows(GBACore c, Case test, bool limited, out int width, out int tail)
    {
        c.RenderFrame();
        int target = test.Probe.Window ? 0xFFFFFF : 0xFF0000;
        width = 0; tail = 0;
        int expected = limited ? test.Width : test.Probe.Size * (test.Probe.Double ? 2 : 1);
        int last = limited ? test.Tail : 8;
        bool matches = true;
        for (int y = test.Probe.Y; y < test.Probe.Y + 8; y++)
        for (int x = 0; x < 240; x++)
        {
            int actual = c.FramePixels[240 * y + x] & 0xFFFFFF;
            int want = x >= 80 && x < 80 + expected ? target : x >= 222 && x < 222 + last ? 0x00FF00 : 0;
            matches &= actual == want;
            if (y == test.Probe.Y + 4 && actual == target && x is >= 80 and < 208) width++;
            if (y == test.Probe.Y + 4 && actual == 0x00FF00) tail++;
        }
        return matches;
    }
    private static bool CheckIntervalRestore(string rom, string? bios, string scratch)
    {
        var c = Boot(rom, bios);
        HardwareChecks.Advance(c, 9);
        HardwareChecks.Advance(c, 2, 1);
        HardwareChecks.Advance(c, 4);
        if (c.Peek16(Page) != 1) throw new InvalidDataException("Latch fixture is on the wrong page");
        // The idle guest polls KEYINPUT; steps cannot jump past a whole line.
        static void At(GBACore c, int y, int clock)
        {
            for (int i = 0; i < 200000; i++)
            {
                int phase = (int)(c.TotalCycles % 1232);
                if (c.Peek16(Io + 6) == y && phase >= clock && phase < clock + 24) return;
                c.StepCycle();
            }
            throw new InvalidDataException($"Missed line {y}, clock {clock}");
        }
        At(c, 65, 2);
        ushort display = c.Peek16(Io);
        c.Write16(Io, (ushort)(display | 32)); // Before clock 40: short interval for line 66.
        At(c, 65, 90);
        c.Write16(Io, display); // After clock 40: line 66 remains short.
        string slot = Path.Combine(scratch, "scanline.state");
        c.SaveState(slot);
        static int[] Finish(GBACore core)
        {
            HardwareChecks.Advance(core,1);
            core.RenderFrame();
            return (int[])core.FramePixels.Clone();
        }
        int[] refFrame = Finish(c);
        var replay = Boot(rom,bios);
        replay.LoadState(slot);
        bool same = Finish(replay).SequenceEqual(refFrame);
        int Red(int y) => refFrame.AsSpan(y * 240 + 80,64).ToArray().Count(p => (p & 0xFFFFFF) == 0xFF0000);
        bool ok = same && Red(65) == 12 && Red(66) == 0 && Red(67) == 12;
        Console.WriteLine($"Interval latch: {Red(65)}/{Red(66)}/{Red(67)} red pixels; restored frame {(same ? "identical" : "differs")}; {(ok ? "PASS" : "FAIL")}");
        return ok;
    }
    internal static int Run(string[] args)
    {
        string? scratch = null;
        try
        {
            byte[] cart = new SpriteFetchLab().Assemble();
            if (args is ["--write-sprite-fetch-rom", var path])
            {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(cart);
                Console.WriteLine("Wrote original MIT direct-boot OBJ fetch diagnostic. A selects the next workload.");
                return 0;
            }
            if (args.Length is < 1 or > 2 || args[0] != "--sprite-fetch") { Console.Error.WriteLine(Usage); return 2; }
            scratch = Path.Combine("TestResults", $"fetch-{Guid.NewGuid():N}");
            Directory.CreateDirectory(scratch);
            string rom = Path.Combine(scratch,"workloads.gba");
            File.WriteAllBytes(rom,cart);
            var c = Boot(rom, args.Length == 2 ? args[1] : null);
            bool initial = ConfigManager.CurrentConfig.EnforceSpriteLimit;
            try
            {
                HardwareChecks.Advance(c,9);
                int scored = 0, controls = 0;
                for (int i = 0; i < Cases.Length; i++)
                {
                    if (i != 0) { HardwareChecks.Advance(c,2,1); HardwareChecks.Advance(c,4); }
                    if (c.Peek16(Page) != i) throw new InvalidDataException("Wrong guest workload");
                    ConfigManager.CurrentConfig.EnforceSpriteLimit = true;
                    bool ok = CheckRows(c, Cases[i], true, out int width, out int tail);
                    if (ok) scored++;
                    Console.WriteLine($"{Cases[i].Name,-20} probe {width,3}/{Cases[i].Width,-3}  next {tail}/{Cases[i].Tail}  {(ok ? "PASS" : "FAIL")}");
                    ConfigManager.CurrentConfig.EnforceSpriteLimit = false;
                    if (CheckRows(c, Cases[i], false, out _, out _)) controls++;
                }
                Console.WriteLine($"OBJ fetch workloads: {scored}/{Cases.Length}; unlimited controls: {controls}/{Cases.Length}");
                ConfigManager.CurrentConfig.EnforceSpriteLimit = true;
                bool restored = CheckIntervalRestore(rom, args.Length == 2 ? args[1] : null, scratch);
                return scored == Cases.Length && controls == Cases.Length && restored ? 0 : 1;
            }
            finally { ConfigManager.CurrentConfig.EnforceSpriteLimit = initial; }
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
        finally { if (scratch != null) Directory.Delete(scratch, recursive:true); }
    }
}
