using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WinFormsApp1;

// These bus-level fixtures are intentionally independent of the VB edge code:
// the expected results below are explicit pixel spans, not a second state machine.
internal static class RasterWindowChecks
{
    internal const string Usage = "HeadlessTest --raster-windows [16 KiB BIOS] | --write-window-loom <new file>";
    private const uint Io = 0x04000000, H = Io+0x40, V = Io+0x44, Masks = Io+0x48;
    private const int Black = unchecked((int)0xFF000000), Blue = unchecked((int)0xFF0000FF), Red = unchecked((int)0xFFFF0000);
    private static readonly int PaleBlue = WindowChecks.Rgb(15,15,31), PaleRed = WindowChecks.Rgb(31,15,15);
    private static readonly int Enabled = 0x2300;
    private static ushort Bounds(int first, int last) => (ushort)((first << 8) | last);
    private static GBACore Boot(string path, string? bios)
    {
        var c = new GBACore();
        c.APU = new GBACore.GBA_APU(c, playAudio:false);
        c.LoadTestROM(path,bios);
        return c;
    }
    internal static GBACore Fixture(string rom, Action<GBACore>? setup = null)
    {
        var c = Boot(rom,null);
        c.IsHalted = true; // one CPU clock per StepCycle(false), no interrupts enabled
        c.Write16(Io,0x80);
        c.Write16(0x05000002,0x7C00); c.Write16(0x05000004,0x001F);
        for (uint i=0;i<32;i+=4)
        {
            c.Write32(0x06000020+i,0x11111111); c.Write32(0x06000040+i,0x22222222);
        }
        for (uint i=0;i<2048;i+=4)
        {
            c.Write32(0x06007000+i,0x00010001); c.Write32(0x06007800+i,0x00020002);
        }
        for (uint i=0;i<128;i++) c.Write16(0x07000000+8*i,0x0200);
        c.Write16(Io+8,14<<8); c.Write16(Io+10,(15<<8)|1);
        c.Write16(H,Bounds(20,100)); c.Write16(H+2,0);
        c.Write16(V,Bounds(1,140)); c.Write16(V+2,Bounds(1,140));
        c.Write16(Masks,0x0201); c.Write16(Masks+2,0);
        c.Write16(Io,(ushort)Enabled);
        setup?.Invoke(c);
        HardwareChecks.Advance(c,2);
        return c;
    }
    internal static void At(GBACore c,int line,int clock)
    {
        for (int n=0; c.Peek16(Io+6)!=line || c.TotalCycles%1232>clock; n++)
        {
            if (n>1400) throw new InvalidDataException("Missed scanline");
            c.StepCycle(batchHalt:true);
        }
        while (c.TotalCycles%1232<clock) c.StepCycle();
        if (c.Peek16(Io+6)!=line || c.TotalCycles%1232!=clock) throw new InvalidDataException("Missed dot");
    }
    internal static bool Row(GBACore c,int line,Func<int,int> wanted)
    {
        for (int x=0;x<240;x++)
            if (c.FramePixels[line*240+x]!=wanted(x)) return false;
        return true;
    }
    private static Func<int,int> Band(int lo,int hi) => x => x>=lo && x<hi ? Blue : Black;

    private static bool Edges(string path)
    {
        int passed=0,total=0;
        void Case(string name,Action<GBACore>? setup,Action<GBACore> change,params (int Y,Func<int,int> Color)[] rows)
        {
            var c = Fixture(path,setup);
            change(c);
            HardwareChecks.Advance(c,1); c.RenderFrame();
            bool ok = rows.All(r => Row(c,r.Y,r.Color));
            total++;
            if (ok) passed++;
            Console.WriteLine($"{name,-39} {(ok ? "PASS" : "FAIL")}");
        }
        const int y=64;
        void Put(GBACore c,int t,ushort bounds) { At(c,y,t); c.Write16(H,bounds); }
        Action<GBACore> full = c => c.Write16(H,Bounds(0,240));
        Action<GBACore> late = c => c.Write16(H,Bounds(80,160));
        Action<GBACore> fx = c => { full(c); c.Write16(Io+0x50,0x83); c.Write16(Io+0x54,8); };
        Case("New stop ahead",null,c => Put(c,201,Bounds(20,180)),(y,Band(20,180)));
        Case("Missed stop carries into next line",null,c => Put(c,241,Bounds(20,40)),(y,Band(20,240)),(y+1,Band(0,40)));
        Case("Missed start does not open",late,c => Put(c,209,Bounds(20,160)),(y,Band(0,0)),(y+1,Band(20,160)));
        Case("Equal edges: stop wins",null,c => Put(c,241,Bounds(80,80)),(y,Band(20,80)));
        Case("Start write on compare clock",late,c => Put(c,320,Bounds(81,160)),(y,Band(81,160)));
        Case("Start write one clock late",late,c => Put(c,321,Bounds(81,160)),(y,Band(80,160)));
        foreach (int offset in new[] {0,1})
        {
            Case($"Hidden dot 252 + {offset}", c => c.Write16(H,0), c =>
            {
                At(c,y-1,1008+offset); c.Write16(H,Bounds(252,16));
            },(y,Band(0,offset==0?16:0)));
        }
        Case("Moving Y bounds while already on", c => {full(c); c.Write16(V,Bounds(16,80));}, c =>
        {
            At(c,40,600); c.Write16(V,Bounds(120,131));
        },(41,Band(0,240)),(119,Band(0,240)),(131,Band(0,0)));
        Case("Moving Y start behind VCOUNT", c => {full(c); c.Write16(V,Bounds(110,130));}, c =>
        {
            At(c,y,413); c.Write16(V,Bounds(12,82));
        },(y+1,Band(0,0)));
        foreach (int top in new[] {200,240})
        {
            Case($"VBlank Y comparison {top}", c => {full(c); c.Write16(V,0);}, c =>
            {
                At(c,170,100); c.Write16(V,Bounds(top,12));
                At(c,4,100);
            },(4,Band(0,top==200?240:0)),(12,Band(0,0)));
        }
        foreach (int offset in new[] {0,1})
        {
            Case($"WININ byte at layer phase + {offset}",full,c =>
            {
                At(c,y,46+4*60+offset); c.Write8(Masks,2);
            },(y,x=>x<60+offset?Blue:Red));
        }
        foreach (int offset in new[] {1,3})
        {
            Case($"FX gate after layer phase + {offset}",fx,c =>
            {
                At(c,y,46+4*84+offset); c.Write8(Masks,0x22);
            },(y,x=>x<84?Blue:x==84?(offset==1?PaleBlue:Blue):PaleRed));
        }
        Case("Enabling WIN1 keeps WIN0 priority",c => {c.Write16(H,Bounds(32,136)); c.Write16(H+2,Bounds(0,240));},c =>
        {
            At(c,y,46+4*14); c.Write8(Io+1,0x63);
        },(y,x=>x<14?Black:x is >=32 and <136?Blue:Red));
        Case("Disable the last window",c => {full(c); c.Write8(Masks,2);},c =>
        {
            At(c,y,46+4*100); c.Write8(Io+1,3);
        },(y,x=>x<100?Red:Blue));
        Case("OBJ conditioned masks / STR word",c =>
        {
            for (uint i=0; i<128; i+=4) c.Write32(0x06010000+i,0x11111111);
            c.Write16(0x07000000,0x0840); c.Write16(0x07000002,0x4028); c.Write16(0x07000004,0);
            c.Write16(Masks+2,0x0201); c.Write16(Io,0x9340);
        }, c => {At(c,y,46+4*48); c.Write32(Masks,0x01020000);},
            (y,x=>(x<40 || x is >=48 and <56)?Blue:Red));
        Case("DMA3 extends the open edge",null,c =>
        {
            c.Write16(0x03001000,Bounds(20,180)); At(c,y,205);
            c.Write32(Io+0xD4,0x03001000); c.Write32(Io+0xD8,H); c.Write32(Io+0xDC,0x80400001);
        },(y,Band(20,180)));
        Case("HBlank DMA only alters next row",full,c =>
        {
            c.Write16(0x03001000,2); At(c,y,205);
            c.Write32(Io+0xD4,0x03001000); c.Write32(Io+0xD8,Masks); c.Write32(Io+0xDC,0xA0400001);
        },(y,Band(0,240)),(y+1,x=>Red));
        Console.WriteLine($"Raster window bus fixtures: {passed}/{total}");
        return passed==total;
    }

    private static bool Slot(string path,string dir)
    {
        var c = Fixture(path, c => {c.Write16(H,Bounds(0,240)); c.Write16(Io+0x50,0x83); c.Write16(Io+0x54,8);});
        At(c,64,46+4*84+1);
        c.Write8(Masks,0x22); // Dot 84 selected BG0, but has not yet sampled SFX.
        string slot=Path.Combine(dir,"mid-dot.state"); c.SaveState(slot);
        int[] Finish(GBACore core,string state)
        {
            At(core,64,600); core.Write16(H,Bounds(0,200));
            HardwareChecks.Advance(core,1); core.RenderFrame(); core.SaveState(state);
            return (int[])core.FramePixels.Clone();
        }
        string a=Path.Combine(dir,"a.state"), b=Path.Combine(dir,"b.state");
        int[] actual=Finish(c,a);
        var restored=Boot(path,null); restored.LoadState(slot);
        bool same = Finish(restored,b).SequenceEqual(actual) && File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));
        bool colors = Row(c,64,x=>x<84?Blue:x==84?PaleBlue:x<200?PaleRed:Black);
        Console.WriteLine($"Between-phase slot: reference row {(colors?"PASS":"FAIL")}, frame and state {(same?"identical":"differ")}");
        return same && colors;
    }

    private static bool Guest(string path,string? bios)
    {
        var core=Boot(path,bios);
        HardwareChecks.Advance(core,10);
        int passed=0;
        foreach (bool held in new[] {false,true,false})
        {
            HardwareChecks.Advance(core,3,held?1:0);
            core.RenderFrame();
            int diff=core.FramePixels.Zip(WindowLoomRom.Reference(held)).Count(p=>p.First!=p.Second);
            // Pinned from independent NanoBoyAdvance 1.8.3 native captures with
            // nearest scaling, no colour correction and no LCD ghosting.
            string digest=Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(core.FramePixels.AsSpan())));
            string pinned=held ? "CA5977EEFAFC907A3E630B06AFB1A5A8C5DBFDF5B9A8308457DA6A7A28DEB76A" : "1764A39D8958357E711C5E24548BA5657ED6E0A2869D3039819B36A0F1DAED1D";
            Console.WriteLine($"Window Loom / {(held?"held":"live")}: {diff} differing pixels, independent reference {(digest==pinned?"PASS":"FAIL")}");
            if (diff==0 && digest==pinned) passed++;
        }
        Console.WriteLine($"Window Loom frames: {passed}/3 ({(bios==null?"HLE":"BIOS")}; two distinct poses)");
        return passed==3;
    }
    internal static int Run(string[] args)
    {
        string? dir=null;
        try
        {
            byte[] rom=WindowLoomRom.Build();
            if (args is ["--write-window-loom",var output])
            {
                using var f=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                f.Write(rom); Console.WriteLine("Wrote original MIT direct-entry window raster ROM; hold A for the short edge."); return 0;
            }
            if (args.Length is <1 or >2 || args[0]!="--raster-windows") {Console.Error.WriteLine(Usage); return 2;}
            dir=Path.Combine("TestResults",$"window-raster-{Guid.NewGuid():N}"); Directory.CreateDirectory(dir);
            string path=Path.Combine(dir,"loom.gba"); File.WriteAllBytes(path,rom);
            bool ok=Edges(path);
            ok &= Slot(path,dir);
            ok &= Guest(path,null);
            if (args.Length==2) ok &= Guest(path,args[1]);
            return ok?0:1;
        }
        catch (Exception e) {Console.Error.WriteLine(e.Message); return 2;}
        finally {if (dir!=null) Directory.Delete(dir,recursive:true);}
    }
}
