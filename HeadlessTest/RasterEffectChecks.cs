using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WinFormsApp1;

internal static class RasterEffectChecks
{
    internal const string Usage = "HeadlessTest --raster-effects [16 KiB BIOS] | --write-prism-rom <new file>";
    private const uint Io=0x04000000, Cnt=Io+0x50, Alpha=Io+0x52, Fade=Io+0x54;
    private const ushort Front=29 | 14<<5 | 7<<10, Back=11 | 17<<5 | 30<<10, Lime=4 | 30<<5 | 9<<10;
    private const ushort Blend=0x0241, Light=0x0081, Dark=0x00C1;
    private static int Argb(ushort a) => WindowChecks.Rgb(a&31,(a>>5)&31,a>>10);
    private static int Mix(ushort a,ushort b,int wa,int wb)
    {
        int Channel(int bit) => Math.Min(31,(((a>>bit)&31)*Math.Min(16,wa)+((b>>bit)&31)*Math.Min(16,wb))/16);
        return WindowChecks.Rgb(Channel(0),Channel(5),Channel(10));
    }
    private static int Shade(ushort a,int k,bool up)
    {
        int Channel(int bit)
        {
            int v=(a>>bit)&31;
            return up ? v+(31-v)*Math.Min(16,k)/16 : v-v*Math.Min(16,k)/16;
        }
        return WindowChecks.Rgb(Channel(0),Channel(5),Channel(10));
    }
    private static GBACore Bus(string path,ushort cnt=Blend,ushort ab=0x0808,ushort y=8,Action<GBACore>? init=null) =>
        RasterWindowChecks.Fixture(path,c=>
        {
            c.Write16(Io,0x0300); c.Write16(0x05000002,Front); c.Write16(0x05000004,Back);
            c.Write16(Cnt,cnt); c.Write16(Alpha,ab); c.Write16(Fade,y);
            init?.Invoke(c);
        });
    private static void Dot(GBACore c,int x,int offset=0) => RasterWindowChecks.At(c,64,48+4*x+offset);

    private static bool BusCases(string path)
    {
        int passed=0,total=0;
        int f=Argb(Front),b=Argb(Back),mixed=Mix(Front,Back,8,8),lit=Shade(Front,8,true),dim=Shade(Front,8,false);
        void Case(string name,GBACore c,Action<GBACore> writes,Func<int,int> expected,Func<int,int>? following=null)
        {
            writes(c);
            HardwareChecks.Advance(c,1); c.RenderFrame();
            bool ok=RasterWindowChecks.Row(c,64,expected) && (following==null || RasterWindowChecks.Row(c,65,following));
            Console.WriteLine($"{name,-39} {(ok?"PASS":"FAIL")}");
            total++; if (ok) passed++;
        }
        for(int offset=0;offset<=1;offset++)
        {
            int late=offset;
            Case($"BLDALPHA at phase + {late}",Bus(path,Blend,0x0010),c=>{Dot(c,71,late);c.Write16(Alpha,0x1000);},
                x=>x<71+late?f:b);
        }
        Case("BLDY brighten",Bus(path,Light,y:0),c=>{Dot(c,50);c.Write8(Fade,16);},x=>x<50?f:Shade(Front,16,true));
        Case("BLDY darken",Bus(path,Dark,y:0),c=>{Dot(c,83);c.Write16(Fade,8);},x=>x<83?f:dim);
        Case("BLDCNT changes the mode",Bus(path,Light),c=>{Dot(c,94);c.Write8(Cnt,(byte)Dark);},x=>x<94?lit:dim);
        Case("Remove visible first target",Bus(path,Light),c=>{Dot(c,101);c.Write8(Cnt,0x82);},x=>x<101?lit:f);
        Case("Backdrop hidden by opaque BG1",Bus(path),c=>{Dot(c,63);c.Write8(Cnt+1,0x20);},x=>x<63?mixed:f);
        Case("Independent EVA/EVB byte writes",Bus(path),c=>
        {
            Dot(c,36);c.Write8(Alpha,31); Dot(c,162);c.Write8(Alpha+1,0);
        },x=>x<36?mixed:x<162?Mix(Front,Back,16,8):f);
        Case("Word sets mode and both weights",Bus(path,Dark),c=>{Dot(c,88);c.Write32(Cnt,0x0C040241);},
            x=>x<88?dim:Mix(Front,Back,4,12));
        Case("Weighted sum saturates per channel",Bus(path),c=>{Dot(c,18);c.Write16(Alpha,0x1F1F);},
            x=>x<18?mixed:Mix(Front,Back,16,16));
        Case("Brighten coefficient clamps at 16",Bus(path,Light,y:3),c=>{Dot(c,125);c.Write16(Fade,31);},
            x=>x<125?Shade(Front,3,true):Shade(Front,16,true));
        Case("First pixel on sample clock",Bus(path,Light,y:0),c=>{Dot(c,0);c.Write16(Fade,8);},x=>lit);
        Case("First pixel already sampled",Bus(path,Light,y:0),c=>{Dot(c,0,1);c.Write16(Fade,8);},x=>x==0?f:lit);
        Case("Last visible pixel",Bus(path,Light,y:0),c=>{Dot(c,239);c.Write16(Fade,8);},x=>x==239?lit:f,x=>lit);
        Case("After last sample",Bus(path,Light,y:0),c=>{Dot(c,239,1);c.Write16(Fade,8);},x=>f,x=>lit);
        Case("Window gates ordinary alpha",Bus(path,Blend,0x0010,init:c=>
        {
            c.Write16(Io+0x40,0x5078);c.Write16(Io+0x48,3);c.Write16(Io+0x4A,0x23);c.Write16(Io,0x2300);
        }),c=>{Dot(c,60);c.Write16(Alpha,0x0808);},x=>x<60 || x is >=80 and <120 ? f : mixed);
        Case("Semi-transparent OBJ bypasses SFX gate",Bus(path,0x0100,0x0010,init:c=>
        {
            c.Write16(0x05000202,Lime);
            for(uint i=0;i<128;i+=4)c.Write32(0x06010000+i,0x11111111);
            c.Write16(0x07000000,0x0440);c.Write16(0x07000002,0x4028);c.Write16(0x07000004,0);
            c.Write16(Io+0x40,0x00F0);c.Write16(Io+0x48,0x13);c.Write16(Io,0x3340);
        }),c=>{Dot(c,48);c.Write16(Alpha,0x0B05);},x=>x is <40 or >=56?f:x<48?Argb(Lime):Mix(Lime,Front,5,11));
        Case("Three changes; restore during HBlank",Bus(path,Light,y:0),c=>
        {
            Dot(c,20);c.Write16(Fade,2);Dot(c,70);c.Write16(Fade,9);Dot(c,180);c.Write16(Fade,15);
            RasterWindowChecks.At(c,64,1040);c.Write16(Fade,0);
        },x=>x<20?f:Shade(Front,x<70?2:x<180?9:15,true),x=>f);
        Case("HBlank DMA affects next row only",Bus(path,Dark,y:0),c=>
        {
            c.Write16(0x03001000,8);Dot(c,70);c.Write32(Io+0xD4,0x03001000);
            c.Write32(Io+0xD8,Fade);c.Write32(Io+0xDC,0xA0400001);
        },x=>f,x=>dim);
        Case("Reserved bits do not change output",Bus(path),c=>
        {
            Dot(c,73);c.Write16(Alpha,0xE8E8); Dot(c,133);c.Write16(Cnt,0xC241);
        },x=>mixed);
        Console.WriteLine($"Raster colour bus fixtures: {passed}/{total}");
        return passed==total;
    }

    private static bool Slots(string rom,string dir)
    {
        var c=Bus(rom,Light,y:0);
        static int Version(string path) => BinaryPrimitives.ReadInt32LittleEndian(File.ReadAllBytes(path).AsSpan(8));
        string flat=Path.Combine(dir,"flat.state"), split=Path.Combine(dir,"split.state");
        Dot(c,0);c.Write16(Fade,6); // applies to the entire line
        Dot(c,63,1);c.Write16(Fade,15);c.Write16(Fade,6); // cancelled before the next sample
        c.Write16(Fade,0xFFE6); // same effective coefficient, reserved bits only
        c.SaveState(flat);
        bool v3=Version(flat)==3;
        Dot(c,84,1);c.Write16(Fade,12);c.SaveState(split);
        bool v4=Version(split)==4;
        void Finish(GBACore core,string end)
        {
            Dot(core,150);core.Write16(Cnt,Dark);HardwareChecks.Advance(core,1);core.RenderFrame();core.SaveState(end);
        }
        string a=Path.Combine(dir,"a.state"),b=Path.Combine(dir,"b.state");
        Finish(c,a);
        bool row=RasterWindowChecks.Row(c,64,x=>x<85?Shade(Front,6,true):Shade(Front,12,x<150));
        var restored=WindowChecks.Boot(rom,null);
        restored.LoadState(split);Finish(restored,b);
        bool same=c.FramePixels.SequenceEqual(restored.FramePixels)&&File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));
        restored.LoadState(flat); // switching back to v3 must drop any old v4 overrides
        HardwareChecks.Advance(restored,1);restored.RenderFrame();
        bool clean=RasterWindowChecks.Row(restored,64,x=>Shade(Front,6,true));
        restored.SaveState(b);clean &= Version(b)==3;
        HardwareChecks.Advance(c,2);c.SaveState(a);clean &= Version(a)==3;
        Console.WriteLine($"Slot paths: uniform v3 {(v3?"PASS":"FAIL")}, split v4 {(v4?"PASS":"FAIL")}, replay {(row&&same?"identical":"FAIL")}, return to v3 {(clean?"PASS":"FAIL")}");
        return v3&&v4&&row&&same&&clean;
    }

    private static bool DenseRow(string rom,string dir)
    {
        var c=Bus(rom,Light,y:0);
        // All 239 possible breaks. Multiple writes within a dot must coalesce;
        // many writes cannot grow a line beyond its physical width.
        for(int x=1;x<240;x++)
        {
            Dot(c,x);c.Write8(Fade,5);c.Write8(Fade,(byte)((x&1)*16));
        }
        string f=Path.Combine(dir,"dense.state");c.SaveState(f);
        var other=WindowChecks.Boot(rom,null);other.LoadState(f);HardwareChecks.Advance(other,1);other.RenderFrame();
        bool ok=RasterWindowChecks.Row(other,64,x=>Shade(Front,(x&1)*16,true));
        Console.WriteLine($"Dense 239-boundary row and restore: {(ok?"PASS":"FAIL")}");
        return ok;
    }

    // Native captures of the same ROM in the official NanoBoyAdvance 1.8.3
    // Windows build, colour correction and ghosting off. Compare raw output
    // separately from the timing check using the other DAC's rounding rule.
    private static readonly string[] ReferenceDigests =
    [
        "9112DC50F56110931005F26E40FD5E9FB638E47CF019295B511D74DE3B002530", "F211148B4721808C7B55F7643773B64F0506756C7ABAA5F60D08F03903002E48", "AFBEBB0804DFCDDDEE2931CB8CD0544B07492E2910CF1F1A0375BEEDC6E72CE4", "D4D62684F7CB32053CEDF5D2188D31F03C7B972F9FFC643A4F763E900BD8A01B"
    ];
    private static string FrameDigest(int[] pixels) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(pixels.AsSpan())));

    private static bool Guest(string rom, string? bios)
    {
        var core = WindowChecks.Boot(rom,bios);
        HardwareChecks.Advance(core,20);
        int passed=0;
        string[] names = ["alpha","lighten","darken","flat"];
        foreach (int keys in new[] {0,1,2,3,0})
        {
            HardwareChecks.Advance(core,4,keys);
            core.RenderFrame();
            int[] expected = PrismBandsRom.Reference(keys);
            int diff = core.FramePixels.Zip(expected).Count(p=>p.First!=p.Second);
            int[] independent = PrismBandsRom.Reference(keys,referenceDac:true);
            bool pinned = FrameDigest(independent) == ReferenceDigests[keys];
            int rawDiff = core.FramePixels.Zip(independent).Count(p=>p.First!=p.Second);
            Console.WriteLine($"{names[keys],-8} {diff} functional differences; reference-DAC schedule {(pinned?"PASS":"FAIL")}; " +
                $"raw RGB differs at {rawDiff} pixels versus the independent capture");
            if(diff==0 && pinned) passed++;
        }
        Console.WriteLine($"Prism Bands frames: {passed}/5 ({(bios==null?"HLE":"BIOS")}; four distinct inputs)");
        return passed==5;
    }

    internal static int Run(string[] args)
    {
        string? directory=null;
        try
        {
            byte[] cart=PrismBandsRom.Build();
            if(args is ["--write-prism-rom",var output])
            {
                using var f=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                f.Write(cart);
                Console.WriteLine("Wrote original direct-entry Prism Bands ROM. A brightens, B darkens, A+B disables the effect.");
                return 0;
            }
            if(args.Length is <1 or >2 || args[0]!="--raster-effects") { Console.Error.WriteLine(Usage); return 2; }
            directory=Path.Combine("TestResults",$"prism-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            string rom=Path.Combine(directory,"prism.gba"); File.WriteAllBytes(rom,cart);
            bool ok=BusCases(rom);
            ok &= Slots(rom,directory);
            ok &= DenseRow(rom,directory);
            ok &= Guest(rom,null);
            if(args.Length==2) ok &= Guest(rom,args[1]);
            return ok?0:1;
        }
        catch(Exception error) { Console.Error.WriteLine(error.Message); return 2; }
        finally { if(directory!=null) Directory.Delete(directory,true); }
    }
}
