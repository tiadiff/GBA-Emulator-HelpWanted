using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using WinFormsApp1;

internal static class PaletteRasterChecks
{
    internal const string Usage="HeadlessTest --raster-palette [16 KiB BIOS] | --write-palette-gems <new file>";
    private const uint Io=0x04000000, P=0x05000000, V=0x06000000, O=0x07000000;
    private const ushort Blue=0x7C00, Red=0x001F, Green=0x03E0, Gold=0x03FF, White=0x7FFF;
    private static int Color(int c) => WindowChecks.Rgb(c&31,(c>>5)&31,(c>>10)&31);
    private static int Mix(int a,int b) => WindowChecks.Rgb(((a&31)+(b&31))/2,(((a>>5)&31)+((b>>5)&31))/2,(((a>>10)&31)+((b>>10)&31))/2);
    private static GBACore Fixture(string path,Action<GBACore>? setup=null) => RasterWindowChecks.Fixture(path,c=>
    {
        c.Write16(P,0);c.Write16(P+2,Blue);c.Write16(P+4,Red);c.Write16(Io,0x0300);
        setup?.Invoke(c);
    });
    private static void At(GBACore c,int x,int offset=0) => RasterWindowChecks.At(c,64,46+4*x+offset);
    private static bool BusCases(string rom)
    {
        int passed=0, total=0;
        int b=Color(Blue), r=Color(Red), g=Color(Green), k=Color(0), w=Color(White);
        void Case(string name, Action<GBACore>? init, Action<GBACore> write, Func<int,int> row, Func<int,int>? next=null)
        {
            var c=Fixture(rom,init);
            write(c);
            HardwareChecks.Advance(c,1); c.RenderFrame();
            bool ok=RasterWindowChecks.Row(c,64,row) && (next==null || RasterWindowChecks.Row(c,65,next));
            Console.WriteLine($"{name,-40} {(ok?"PASS":"FAIL")}");
            total++;if(ok) passed++;
        }
        void Blend(GBACore c) { c.Write16(Io+0x50,0x0241); c.Write16(Io+0x52,0x0808); }
        void Sprite(GBACore c, bool wide, bool alpha)
        {
            for(uint j=0;j<256;j+=4) c.Write32(V+0x10000+j,wide?0x01010101u:0x11111111u);
            c.Write16(O,(ushort)(64 | (wide?0x2000:0) | (alpha?0x0400:0)));
            c.Write16(O+2,0x4028); c.Write16(O+4,(ushort)(wide?0:0x3000));
            c.Write16(P+0x200+2*(wide?1u:49u),Green); c.Write16(Io,0x1340);
        }
        for(int i=0;i<=1;i++)
        {
            int late=i;
            Case($"Top BG at phase + {late}",null,c=>{At(c,72,late);c.Write16(P+2,Green);},x=>x<72+late?b:g);
            Case($"Second BG at colour phase + {late}",Blend,c=>{At(c,88,2+late);c.Write16(P+4,Green);},
                x=>Mix(Blue,x<88+late?Red:Green));
        }
        Case("Same entry sampled twice for one dot",c=>
        {
            Blend(c);
            for(uint i=0;i<32;i+=4) c.Write32(V+64+i,0x11111111);
        },c=>{At(c,80,1);c.Write16(P+2,Red);},x=>x<80?b:x==80?Mix(Blue,Red):r);
        Case("Backdrop as front",c=>c.Write16(Io,0),c=>{At(c,42);c.Write16(P,Green);},x=>x<42?k:g);
        Case("Backdrop as second target",c=>{c.Write16(Io,0x0100); c.Write16(Io+0x50,0x2041); c.Write16(Io+0x52,0x0808);},
            c=>{At(c,71,2);c.Write16(P,Red);},x=>Mix(Blue,x<71?0:Red));
        Case("4-bpp OBJ palette bank",c=>Sprite(c,false,false),c=>{At(c,48);c.Write16(P+0x262,Red);},
            x=>x is <40 or >=56?b:x<48?g:r);
        Case("8-bpp OBJ and forced alpha",c=>{Sprite(c,true,true); c.Write16(Io+0x50,0x0100); c.Write16(Io+0x52,0x0808);},
            c=>{At(c,48,1);c.Write16(P+2,Red);},x=>x is >=40 and <56?Mix(Green,x<48?Blue:Red):x<49?b:r);
        Case("Byte duplicates, mirrored aperture",null,c=>{At(c,38);c.Write8(P+0x403,0x21);},x=>x<38?b:Color(0x2121));
        Case("Untimed word touches adjacent entries",Blend,c=>{At(c,59,1);c.Write32(P+4,0xCAFE03E0);},x=>Mix(Blue,x<59?Red:Green));
        Case("Opaque middle layer prevents blend",c=>{c.Write16(Io+0x50,0x2041); c.Write16(Io+0x52,0x0808);},
            c=>{At(c,91);c.Write16(P,White);},x=>b);
        Case("Pre-scan write replaces line base",null,c=>{At(c,0);c.Write16(P+2,Green);},x=>g);
        Case("First top read already complete",null,c=>{At(c,0,1);c.Write16(P+2,Green);},x=>x==0?b:g);
        Case("Last top pixel",null,c=>{At(c,239);c.Write16(P+2,Green);},x=>x==239?g:b,x=>g);
        Case("Last second pixel already read",Blend,c=>{At(c,239,3);c.Write16(P+4,Green);},x=>Mix(Blue,Red),x=>Mix(Blue,Green));
        Case("Mode 4 indexed bitmap",c=>
        {
            for(uint j=0;j<38400;j+=4)c.Write32(V+j,0x01010101);
            c.Write16(Io,0x0404);
        },c=>{At(c,85);c.Write16(P+2,Red);},x=>x<85?b:r);
        Case("Mode 4 index zero is transparent",c=>
        {
            for(uint j=0;j<38400;j+=4)c.Write32(V+j,0);
            c.Write16(Io,0x0404); c.Write16(Io+0x50,0x84); c.Write16(Io+0x54,16);
        },c=>{At(c,85);c.Write16(P,Red);},x=>x<85?k:r);
        foreach(int mode in new[] {3,5})
        {
            Case($"Mode {mode} direct bit 15 is not an index",c=>
            {
                int pixels=mode==3?240*160:160*128;
                for(uint j=0;j<pixels*2;j+=4)c.Write32(V+j,0x801F801F);
                c.Write16(Io,(ushort)(0x400|mode));
            },c=>{At(c,75);c.Write16(P+62,Green);},x=>mode==5 && x>=160?k:r);
        }
        Case("HBlank DMA only changes next row",null,c=>
        {
            c.Write16(0x03001000,Green); At(c,38); c.Write32(Io+0xD4,0x03001000);
            c.Write32(Io+0xD8,P+2); c.Write32(Io+0xDC,0xA0400001);
        },x=>b,x=>g);
        Case("Last of several changes is not global",null,c=>
        {
            At(c,24);c.Write16(P+2,Red);At(c,72);c.Write16(P+2,Green);At(c,180);c.Write16(P+2,White);
            RasterWindowChecks.At(c,64,1040);c.Write16(P+2,Blue);
        },x=>x<24?b:x<72?r:x<180?g:w,x=>b);
        Console.WriteLine($"Palette bus fixtures: {passed}/{total}");
        return passed==total;
    }

    // Use identical timing for the two layouts: only which entry the top BG
    // reads changes. Across a four-clock sweep the first store of the 32-bit
    // transfer should win exactly one additional dot relative to the second.
    private static bool WordBeats(string rom,bool dma)
    {
        int[] lo=new int[4], hi=new int[4];
        for(int offset=0;offset<4;offset++)
        for(int entry=0;entry<2;entry++)
        {
            var c=Fixture(rom,core=>
            {
                uint nibble=(uint)(2+entry)*0x11111111u;
                for(uint i=0;i<32;i+=4)core.Write32(V+32+i,nibble);
                core.Write32(P+4,0x7C007C00);
            });
            const uint address=0x03000200, pair=0x001F001F;
            if(dma)
            {
                c.Write32(address,pair);c.Write32(Io+0xD4,address);c.Write32(Io+0xD8,P+4);
                At(c,84,offset);c.Write32(Io+0xDC,0x84000001);
            }
            else
            {
                c.Write32(address,0xE5801000);c.Write32(address+4,0xEAFFFFFE); // STR r1,[r0]; B .
                c.CPSR=0x1F;c.set_R(0,P+4);c.set_R(1,pair);c.set_R(15,address);
                At(c,84,offset);c.IsHalted=false;c.StepCycle();c.IsHalted=true;
            }
            HardwareChecks.Advance(c,1);c.RenderFrame();
            var pixels=c.FramePixels.AsSpan(64*240,240);
            int cut=pixels.IndexOf(Color(Red));
            if(cut<84 || cut>102 || pixels[..cut].ContainsAnyExcept(Color(Blue)) || pixels[cut..].ContainsAnyExcept(Color(Red)))
                cut=-1000;
            (entry==0?lo:hi)[offset]=cut;
        }
        int[] gaps=hi.Zip(lo).Select(p=>p.First-p.Second).ToArray();
        bool ok=lo.Concat(hi).All(x=>x>=84) && gaps.All(g=>g is 0 or 1) && gaps.Sum()==1;
        Console.WriteLine($"{(dma?"DMA3":"ARM STR")} word: low [{string.Join(',',lo)}], high [{string.Join(',',hi)}], {(ok?"PASS":"FAIL")}");
        return ok;
    }

    private static bool Slots(string rom,string dir)
    {
        var c=Fixture(rom,core=>
        {
            for(uint j=0;j<32;j+=4)core.Write32(V+64+j,0x11111111);
            core.Write16(Io+0x50,0x0241);core.Write16(Io+0x52,0x0808);
        });
        int Save(GBACore core,string name)
        {
            string p=Path.Combine(dir,name);core.SaveState(p);
            return BinaryPrimitives.ReadInt32LittleEndian(File.ReadAllBytes(p).AsSpan(8));
        }
        At(c,25);c.Write16(P+2,Red);c.Write16(P+4,Green);c.Write16(P+2,Blue);c.Write16(P+4,Red);
        c.Write16(P+2,Blue|0x8000); // bus bit preserved, no colour delta
        bool v3=Save(c,"uniform.state")==3 && c.Peek16(P+2)==(Blue|0x8000);
        At(c,46);c.Write16(Io+0x52,0x0C04);
        bool v4=Save(c,"blend.state")==4;
        At(c,68);c.Write16(Io+0x52,0x0808);
        At(c,90,1);c.Write16(P+2,Red);c.Write16(P+4,Green);
        bool v5=Save(c,"split.state")==5;
        void Finish(GBACore core,string name)
        {
            // Same unconsumed second-layer phase; cancel the unrelated entry
            // after restoring, exercising reconstruction of the original value.
            core.Write16(P+4,Red);
            At(core,180);core.Write16(P+2,Green);
            HardwareChecks.Advance(core,1);core.RenderFrame();Save(core,name);
        }
        var restored=WindowChecks.Boot(rom,null);restored.LoadState(Path.Combine(dir,"split.state"));
        Finish(c,"a.state");Finish(restored,"b.state");
        bool replay=c.FramePixels.SequenceEqual(restored.FramePixels) &&
            File.ReadAllBytes(Path.Combine(dir,"a.state")).SequenceEqual(File.ReadAllBytes(Path.Combine(dir,"b.state"))) &&
            RasterWindowChecks.Row(c,64,x=>x<90?Color(Blue):x==90?Mix(Blue,Red):x<180?Color(Red):Color(Green));
        restored.LoadState(Path.Combine(dir,"blend.state"));
        bool cleared=Save(restored,"back4.state")==4;
        restored.LoadState(Path.Combine(dir,"uniform.state"));
        cleared &= Save(restored,"back3.state")==3;
        HardwareChecks.Advance(c,2);cleared &= Save(c,"clean.state")==3;
        Console.WriteLine($"Palette slots: uniform v3 {(v3?"PASS":"FAIL")}, effects v4 {(v4?"PASS":"FAIL")}, palette v5 {(v5?"PASS":"FAIL")}, replay {(replay?"identical":"FAIL")}, old histories {(cleared?"cleared":"FAIL")}");
        return v3&&v4&&v5&&replay&&cleared;
    }

    private static bool Dense(string rom,string dir)
    {
        var c=Fixture(rom,core=>
        {
            for(uint j=0;j<32;j+=4)core.Write32(V+64+j,0x11111111);
            core.Write16(Io+0x50,0x0241);core.Write16(Io+0x52,0x0808);
        });
        for(int x=0;x<240;x++)
        {
            At(c,x);c.Write16(P+2,(x&1)==0?Blue:Green);
            At(c,x,2);c.Write16(P+2,(x&1)==0?Red:White);
        }
        string path=Path.Combine(dir,"dense.state");c.SaveState(path);
        var loaded=WindowChecks.Boot(rom,null);loaded.LoadState(path);HardwareChecks.Advance(loaded,1);loaded.RenderFrame();
        bool ok=RasterWindowChecks.Row(loaded,64,x=>(x&1)==0?Mix(Blue,Red):Mix(Green,White));
        Console.WriteLine($"All 480 sample phases, restored: {(ok?"PASS":"FAIL")}");return ok;
    }

    // Full native 240x160 captures of this exact ROM in NanoBoyAdvance 1.8.3,
    // unfiltered and with colour correction and LCD ghosting disabled.
    private static readonly string[] Captures = ["463DA861D6879EA73FF4DCCEB826DCD0ED209960F2C8D9C31BBC52976B8EB18C","DE882D2C7A6678D270119756487CA9B3070775306865AD0507CCB4362C77C1BC","E9FCC19B44D8E962FA7160B8AB9F228C9D85274AA7789F0F6D056972C1191E2A"];
    private static bool Guest(string path,string? bios)
    {
        var c=WindowChecks.Boot(path,bios);HardwareChecks.Advance(c,14);
        int passed=0;
        foreach(int keys in new[] {0,1,2,0})
        {
            HardwareChecks.Advance(c,3,keys);c.RenderFrame();
            int diff=c.FramePixels.Zip(PaletteGemsRom.Reference(keys)).Count(p=>p.First!=p.Second);
            string sha=Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(c.FramePixels.AsSpan())));
            bool pinned=sha==Captures[keys];
            Console.WriteLine($"Palette Gems, input {keys}: {diff} differing pixels; native reference {(pinned?"PASS":"FAIL")}");
            if(diff==0 && pinned) passed++;
        }
        Console.WriteLine($"Palette Gems frames: {passed}/4 ({(bios==null?"HLE":"BIOS")}; three distinct poses)");
        return passed==4;
    }
    internal static int Run(string[] args)
    {
        string? dir=null;
        try
        {
            byte[] bytes=PaletteGemsRom.Build();
            if(args is ["--write-palette-gems",var output])
            {
                using var file=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                file.Write(bytes);Console.WriteLine("Wrote original direct-boot Palette Gems ROM. Hold A for one palette, B to swap colours.");return 0;
            }
            if(args.Length is <1 or >2 || args[0]!="--raster-palette") { Console.Error.WriteLine(Usage);return 2; }
            dir=Path.Combine("TestResults",$"palette-{Guid.NewGuid():N}");Directory.CreateDirectory(dir);
            string rom=Path.Combine(dir,"gems.gba");File.WriteAllBytes(rom,bytes);
            bool ok=BusCases(rom);
            ok &= WordBeats(rom,false); ok &= WordBeats(rom,true);
            ok &= Slots(rom,dir); ok &= Dense(rom,dir);
            ok &= Guest(rom,null);
            if(args.Length==2) ok &= Guest(rom,args[1]);
            return ok?0:1;
        }
        catch(Exception e) {Console.Error.WriteLine(e.Message);return 2;}
        finally {if(dir!=null) Directory.Delete(dir,true);}
    }
}
