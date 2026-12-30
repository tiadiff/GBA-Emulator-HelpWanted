using System.Security.Cryptography;
using System.Text;
using WinFormsApp1;

// Rodrigo Alfonso's unmodified v8.0.5 diagnostic redraws its tiled console
// after reading RCNT. Check the guest's text as well as the bus register.
internal static class LinkGpioChecks
{
    internal const string Usage = "HeadlessTest --link-gpio <LinkGPIO_demo.gba> [16 KiB BIOS]";
    private const uint Io=0x04000000, Reg=Io+0x134, Flags=Io+0x202;
    private const ushort Serial=0x80;
    private const string RomHash="4B6DB51C35968D3258A252D8D30011472FE16CFCCD19DC8FCE4B8D8FFEFECDF6";

    private static string[] Screen(GBACore c)
    {
        uint block=(uint)((c.Peek16(Io+8)>>8)&31);
        uint map=0x06000000+block*2048;
        int origin=(c.Peek16(map)&1023)-'L'; // first character of the known header
        var rows=new string[20];
        for(uint y=0;y<20;y++)
        {
            var row=new StringBuilder(30);
            for(uint x=0;x<30;x++)
            {
                int code=(c.Peek16(map+y*64+x*2)&1023)-origin;
                row.Append(code is >=32 and <127 ? (char)code : ' ');
            }
            rows[y]=row.ToString().TrimEnd();
        }
        if(!rows[0].Contains("LinkGPIO_demo")) throw new InvalidDataException("Unknown guest screen: "+rows[0]);
        return rows;
    }
    private static void Advance(GBACore c,int buttons=0,int frames=4) => HardwareChecks.Advance(c,frames,buttons);
    private static GBACore Boot(string path,string? bios)
    {
        var c=WindowChecks.Boot(path,bios);
        Advance(c,0,24);
        return c;
    }
    private static bool Standalone(string rom,string? bios)
    {
        var c=Boot(rom,bios);
        string[] names=["SC","SD","SI","SO"];
        int passed=0,total=0;
        void Expect(string name,int dir,int pins,bool irq=false,int edges=0)
        {
            string[] rows=Screen(c);
            bool ok=c.Peek16(Reg)==(0x8000|dir<<4|pins|(irq?0x100:0));
            for(int bit=0;bit<4;bit++)
            {
                bool output=(dir & (1<<bit))!=0;
                ok &= rows.Contains($"{names[bit]}: {(output?"OUTPUT":"INPUT")}");
                ok &= rows.Contains($"{(output?">":"<")} {names[bit]}: {(pins>>bit)&1}");
            }
            if((dir&4)==0)
            {
                string line=$"SI IRQ: {(irq?1:0)}"+(edges==0?"":edges==1?" !!!":$" !!! (x{edges})");
                ok &= rows.Contains(line);
            }
            total++;
            if(ok)passed++;
            Console.WriteLine($"{name}: {(ok?"PASS":"FAIL")} RCNT={c.Peek16(Reg):X4}");
            if(total==1 && !ok) Console.WriteLine(string.Join('\n',rows));
        }
        Expect("Disconnected inputs",0,15);
        Advance(c,128); Advance(c); Expect("SC output, low",1,14);
        Advance(c,1); Expect("SC output, high",1,15);
        Advance(c); Advance(c,64); Advance(c); Expect("SD output, low",3,12);
        Advance(c,3); Expect("SC and SD high",3,15);
        Advance(c); Advance(c,16); Advance(c); Expect("SO output, low",11,4);
        Advance(c,256); Expect("SO output, high",11,12);
        Advance(c); Advance(c,8); Advance(c); Expect("SI IRQ armed",11,4,true);
        Advance(c,256); Advance(c); Expect("No cable: no SI IRQ",11,4,true);
        Advance(c,32); Advance(c); Expect("SI output, low",15,0,true);
        Advance(c,512); Expect("SI output, high",15,4,true);
        Advance(c); Advance(c,32); Advance(c); Expect("SI input, pulled high",11,4,true);
        Console.WriteLine($"GPIO standalone: {passed}/{total} guest screens");
        return passed==total;
    }
    private static bool LoopbackDemo(string path, string? bios)
    {
        var c = Boot(path, bios);
        using var adapter = GBACore.GpioLink.Loopback(c);
        Advance(c, 8); // Arm interrupts, then release Start.
        Advance(c);
        Advance(c, 16 | 256); // Select SO output while R holds it high.
        Advance(c, 256);
        bool high = Screen(c).Contains("SI IRQ: 1") && Screen(c).Contains("< SI: 1");
        Advance(c);
        bool low = Screen(c).Contains("SI IRQ: 1 !!!") && Screen(c).Contains("< SI: 0");
        Advance(c, 256);
        Advance(c);
        bool twice = Screen(c).Contains("SI IRQ: 1 !!! (x2)");
        c.RenderFrame();
        string frame = Convert.ToHexString(SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(c.FramePixels.AsSpan())));
        Console.WriteLine($"Loopback two-fall frame: {frame}");
        Advance(c, 4); // Select acknowledges the observed count in the guest UI.
        Advance(c);
        bool reset = Screen(c).Contains("SI IRQ: 1") && Screen(c).Contains("< SI: 0");
        Console.WriteLine($"GPIO loopback: {(high && low && twice && reset ? "PASS" : "FAIL")} (high, fall, second fall, guest counter reset)");
        return high && low && twice && reset;
    }

    private static bool PairedDemo(string rom,string? bios,string dir)
    {
        var tx=Boot(rom,bios);
        var rx=Boot(rom,bios);
        using var wire=GBACore.GpioLink.Connect(tx,rx);
        int passes=0,total=0;
        void Expect(string phase,string pin,int level,int edges)
        {
            var lines=Screen(rx);
            string text=edges==0?"SI IRQ: 1":edges==1?"SI IRQ: 1 !!!":$"SI IRQ: 1 !!! (x{edges})";
            bool ok=lines.Contains($"< {pin}: {level}") && lines.Contains(text);
            Console.WriteLine($"  {phase}: {(ok?"PASS":"FAIL")} ({pin}={level}, IRQs={edges})");
            if(ok) passes++;
            total++;
        }
        Advance(rx,8);Advance(rx); // Start enables serial IRQs on the receiver.
        Expect("Armed on idle wire","SI",1,0);
        Advance(tx,16|256);Advance(tx,256);Advance(rx); // Right sets SO output; R holds high.
        Expect("Peer SO high","SI",1,0);
        long clock=rx.TotalCycles;
        Advance(tx); // Real guest store, high to low; receiver has not been stepped.
        if(rx.TotalCycles!=clock || (rx.Peek16(Flags)&Serial)==0) throw new InvalidDataException("Missing asynchronous SI edge");
        Advance(rx); Expect("First falling edge","SI",0,1);
        Advance(tx); Advance(rx); Expect("Held low does not retrigger","SI",0,1);
        Advance(tx,256);Advance(rx);Expect("Rising edge is silent","SI",1,1);
        Advance(tx);Advance(rx);Expect("Second falling edge","SI",0,2);
        Advance(tx,128);Advance(tx);Advance(rx);Expect("Shared SC low","SC",0,2);
        Advance(tx,1);Advance(rx);Expect("Shared SC high","SC",1,2);
        Advance(tx,64);Advance(tx);Advance(rx);Expect("Shared SD low","SD",0,2);
        Advance(tx,2);Advance(rx);Expect("Shared SD high","SD",1,2);
        // Restore both machines at the same event boundary. The virtual fixture
        // is an external connection: attach without inventing an edge.
        string left=Path.Combine(dir,"left.state"),right=Path.Combine(dir,"right.state");
        tx.SaveState(left);rx.SaveState(right);
        var againTx=Boot(rom,bios);var againRx=Boot(rom,bios);
        againTx.LoadState(left);againRx.LoadState(right);
        if((againRx.Peek16(Reg)&4)==0) throw new InvalidDataException("Unattached restored SI failed to float high");
        using var againWire=GBACore.GpioLink.Connect(againTx,againRx);
        if((againRx.Peek16(Reg)&4)!=0 || (againRx.Peek16(Flags)&Serial)!=0) throw new InvalidDataException("Phantom IRQ on link restore");
        void Pulse(GBACore a,GBACore b)
        {
            Advance(a,256);Advance(b);Advance(a);Advance(b);
        }
        Pulse(tx,rx);Pulse(againTx,againRx);
        Expect("After paired checkpoint","SI",0,3);
        bool replay=Screen(rx).SequenceEqual(Screen(againRx));
        foreach(var (a,b,n) in new[] {(tx,againTx,"tx"),(rx,againRx,"rx")})
        {
            string x=Path.Combine(dir,n+"-a.state"),y=Path.Combine(dir,n+"-b.state");
            a.SaveState(x);b.SaveState(y);
            replay &= File.ReadAllBytes(x).SequenceEqual(File.ReadAllBytes(y));
        }
        Console.WriteLine($"GPIO paired ROMs: {passes}/{total} observations; restored endpoints {(replay?"identical":"differ")}");
        return passes==total && replay;
    }

    private static bool Wake(string rom,string? bios,string dir)
    {
        string beacon=Path.Combine(dir,"link-beacon.gba");
        File.WriteAllBytes(beacon,SleepBeaconRom.Build(serial:true));
        int passed=0;
        foreach(int choose in new[] {1,5,2,6}) // ARM/Thumb Stop and CustomHalt
        {
            var tx=Boot(rom,bios);
            var rx=WindowChecks.Boot(beacon,bios);
            using var wire=GBACore.GpioLink.Connect(tx,rx);
            Advance(tx,16|256);Advance(tx,256); // high before the receiver arms
            Advance(rx,0,8);Advance(rx,choose,2);rx.KeyState=0x3FF;
            for(int n=0;n<600000 && !rx.IsStopped;n++) rx.StepCycle(true);
            if(!rx.IsStopped || rx.Peek16(SleepBeaconRom.Record)!=2 || rx.StopWakePending)
                throw new InvalidDataException("Receiver did not enter a quiet STOP");
            long frozen=rx.TotalCycles;
            Advance(tx,256|128); Advance(tx,256|1); // activity on SC only; R keeps SO high
            for(int n=0;n<256;n++) rx.StepCycle(true);
            bool held=rx.IsStopped && rx.TotalCycles==frozen && (rx.Peek16(Flags)&Serial)==0;
            Advance(tx); // release R: the external program drives SO low
            bool edge=rx.StopWakePending && rx.TotalCycles==frozen && (rx.Peek16(Flags)&Serial)!=0;
            for(int n=0;n<150000 && rx.Peek16(SleepBeaconRom.Record)<3;n++) rx.StepCycle(true);
            bool ok=held && edge && rx.Peek16(SleepBeaconRom.Record)==3 && !rx.IsStopped && rx.Peek16(SleepBeaconRom.Record+8)==Serial;
            Console.WriteLine($"  serial wake {choose}: frozen {held}, pending {edge}, guest IF {rx.Peek16(SleepBeaconRom.Record+8):X4}, {(ok?"PASS":"FAIL")}");
            if(ok)passed++;
        }
        Console.WriteLine($"STOP via peer SO to SI: {passed}/4 guest paths");
        return passed==4;
    }

    private static int Pins()
    {
        var a=new GBACore();var b=new GBACore();
        int n=0;
        void Check(bool good,string name)
        {
            if(!good) throw new InvalidDataException(name);
            n++;
        }
        bool Raised() => (b.Peek16(Flags)&Serial)!=0;
        void Ack() => b.Write16(Flags,Serial);
        a.Write16(Reg,0x8000);b.Write16(Reg,0x8100);
        using var wire=GBACore.GpioLink.Connect(a,b);
        Check(a.Read32(Reg)==0x800F && b.Read8(Reg+1)==0x81,"RCNT reset levels or access width");
        int[] to=[0,1,3,2];
        for(int i=0;i<4;i++)
        {
            a.Write16(Reg,(ushort)(0x8000 | (16<<i)));
            Check((b.Read16(Reg)&15)==(15^(1<<to[i])),"Wire map");
            Check(Raised()==(i==3),"Only incoming SI can raise serial IRQ");
            Ack();a.Write8(Reg,(byte)((16<<i)|(1<<i)));
            Check((b.Read16(Reg)&15)==15 && !Raised(),"Release or high fired an IRQ");
        }
        b.Write16(Reg,0x8000);a.Write16(Reg,0x8080);
        Check((b.Peek16(Reg)&4)==0 && !Raised(),"Disabled receiver");
        b.Write8(Reg+1,0x81);Check(!Raised(),"Arming a held low pin created an edge");
        a.Write16(Reg,0x8080);Check(!Raised(),"Repeated store duplicated SI edge");
        a.Write16(Reg,0x8088);a.Write16(Reg,0x8080);Check(Raised(),"New SI falling edge");
        b.Write8(Flags,0x80);Check(!Raised(),"IF.serial W1C");
        b.Write16(Reg,0x8144);a.Write16(Reg,0x8088);a.Write16(Reg,0x8080);
        Check((b.Peek16(Reg)&4)!=0 && !Raised(),"SI output should read its latch and ignore external edge");
        b.Write16(Reg,0xC100);a.Write16(Reg,0x8088);a.Write16(Reg,0x8080);
        Check(!Raised(),"Non-GPIO mode raised the GP interrupt");
        a.Write16(Reg,0x8000);b.Write32(Reg,0xFFFFBFFF);
        Check(b.Read32(Reg)==0x81FF,"Reserved bits or unconnected upper halfword");
        a.Write8(Reg+1,0x81);b.Write16(Reg,0x8080);
        Check((a.Read16(Reg)&4)==0 && (a.Read16(Flags)&Serial)!=0,"Reverse direction");
        bool denied=false;
        try{using var duplicate=GBACore.GpioLink.Loopback(a);}catch(InvalidOperationException){denied=true;}
        Check(denied,"Cannot attach two drivers to the same endpoint");
        wire.Dispose();wire.Dispose();
        Check((a.Peek16(Reg)&15)==15,"Disconnect must release the pins");
        a.Write8(Flags,0x80);a.Write16(Reg,0x8188);
        using var loop=GBACore.GpioLink.Loopback(a);
        a.Write8(Reg,0x80);Check((a.Peek16(Reg)&4)==0 && (a.Peek16(Flags)&Serial)!=0,"Loopback falling");
        a.Write8(Flags,0x80);a.Write8(Reg,0x80);Check((a.Peek16(Flags)&Serial)==0,"Loopback held low");
        a.Write8(Reg,0x88);Check((a.Peek16(Reg)&4)!=0 && (a.Peek16(Flags)&Serial)==0,"Loopback rising");
        Console.WriteLine($"GPIO pin and access checks: {n} passed");
        return n;
    }

    internal static int Run(string[] args)
    {
        if(args.Length is <2 or >3 || args[0]!="--link-gpio") {Console.Error.WriteLine(Usage);return 2;}
        try
        {
            using var file=File.OpenRead(args[1]);
            if(file.Length!=40704 || Convert.ToHexString(SHA256.HashData(file))!=RomHash)
                throw new InvalidDataException("Use the author's original LinkGPIO_demo v8.0.5 release");
            string? bios=args.Length==3?args[2]:null;
            string dir=Path.Combine("TestResults",$"gpio-{Guid.NewGuid():N}");Directory.CreateDirectory(dir);
            try
            {
                Pins();
                bool ok=Standalone(args[1],bios);
                ok &= LoopbackDemo(args[1],bios);
                ok &= PairedDemo(args[1],bios,dir);
                ok &= Wake(args[1],bios,dir);
                return ok?0:1;
            }
            finally {Directory.Delete(dir,recursive:true); }
        }
        catch(Exception e) {Console.Error.WriteLine(e.Message);return 2;}
    }
}
