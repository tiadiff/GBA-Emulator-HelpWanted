using System.Security.Cryptography;
using WinFormsApp1;

// Tests the original zlib-licensed Telling LYs? 0.01 by Damian Yerrick.
// Input is genuinely delivered at the stated emulated time. No guest register,
// VCOUNT, sprite, tile or result is patched to make either verdict appear.
internal static class KeypadChecks
{
    internal const string Usage="HeadlessTest --keypad-rom <tellinglys.gba> [16 KiB BIOS]";
    private const uint Io=0x04000000, Key=Io+0x130, Control=Io+0x132, Flags=Io+0x202;
    private const ushort K=0x1000;
    private const string Hash="7F20650194F3A24336A26029C77E6D5D9EC851DD2ACA2ABAE050C09C32EA270F";
    private const string Pass="6103CF160788AA727AD2E046544AD5E7D2AB2FA8B82C2A8D5C2B92AF990E15B7", Fail="228D97F8FA12101910FE0165E88790F07ADD09A1AEB5CF771D26F90B9E38D776";

    private static bool Wait(GBACore c,Func<bool> ready,long budget)
    {
        long start=c.TotalCycles;
        while(!ready())
        {
            if(!c.IsRunning || c.DebuggerPaused || c.TotalCycles-start>=budget) return false;
            c.StepCycle(batchHalt:true);
        }
        return true;
    }
    private static string Verdict(GBACore c)
    {
        c.RenderFrame();
        byte[] image=new byte[232*160]; // ignore only the separate arrow in the last column
        for(int y=0;y<160;y++) for(int x=0;x<232;x++)
        {
            int rgb=c.FramePixels[240*y+x]&0xFFFFFF;
            image[232*y+x]=rgb switch { 0xFFFFFF=>0,0xBDBDBD=>1,0x7B7B7B=>2,0=>3,_=>255 };
        }
        return Convert.ToHexString(SHA256.HashData(image));
    }
    private static bool RunTrace(string path,string? bios,bool fixedLine)
    {
        var c=WindowChecks.Boot(path,bios);
        int[] requested=[16,83,132,31,101,53,149,67,114,44];
        if(fixedLine) Array.Fill(requested,83);
        List<int> observed=[];
        const int frameClocks=280896;
        for(int bit=0;bit<10;bit++)
        {
            c.KeyState=0x3FF;
            if(!Wait(c,()=>c.IsHalted && (c.Peek16(Control)&0x43FF)==0x43FF,5L*frameClocks))
                throw new InvalidDataException($"Guest did not arm keypad wait for key {bit}");
            // Leave the batched-HALT path to land exactly on a chosen clock. The
            // phase is far enough from a line boundary for the ROM's IRQ handler.
            int y=requested[bit];
            if(!Wait(c,()=>c.Peek16(Io+6)==y && c.TotalCycles%1232<=80,2L*frameClocks))
                throw new InvalidDataException("Did not reach scheduled line");
            while(c.TotalCycles%1232<80)c.StepCycle();
            c.KeyState=(ushort)(0x3FF^(1<<bit));
            if(!Wait(c,()=>c.Peek16(Control)==0,2L*frameClocks))
            {
                Console.WriteLine($"{(fixedLine?"fixed":"spread")} input: stuck before key {bit+1}/10; KEYINPUT={c.Peek16(Key):X3}, IF={c.Peek16(Flags):X4}");
                return false;
            }
            HardwareChecks.Advance(c,7,1<<bit); // first key also uploads the conversation tiles
            int arrow=(c.Peek16(0x07000000)+3)&255;
            if((c.Peek16(0x07000002)&511)!=232)throw new InvalidDataException($"Missing guest timing arrow after key {bit}: attr0={c.Peek16(0x07000000):X4}, attr1={c.Peek16(0x07000002):X4}, PC={c.PC:X8}");
            observed.Add(arrow);
        }
        c.KeyState=0x3FF;
        HardwareChecks.Advance(c,248);
        string digest=Verdict(c);
        bool screen=digest==(fixedLine?Fail:Pass);
        Console.WriteLine($"{(fixedLine?"Fixed-line control":"Spread input")}: VCOUNT read by guest [{string.Join(',',observed)}]; " +
                          $"{(fixedLine?"Incorrect behavior":"Pass")} screen {(screen?"matched":"MISMATCH")} ({digest})");
        return screen && requested.SequenceEqual(observed);
    }
    private sealed class ManualTime : TimeProvider
    {
        public long Tick;
        public override long GetTimestamp() => Tick;
    }

    internal static int RunCore()
    {
        string scratch=Path.Combine("TestResults",$"keypad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            var c=new GBACore();
            c.APU=new GBACore.GBA_APU(c,false);
            void Fresh()
            {
                c.ClearBIOS(); c.ResetCore(); c.SkipBIOS(); c.CPSR=0x1F;
                c.set_R(15,0x03000000); c.Write32(0x03000000,0xEAFFFFFE); c.IsRunning=true;
            }
            int passed=0;
            void Check(string name,bool ok)
            {
                if(!ok) throw new InvalidDataException(name);
                Console.WriteLine($"{name}: PASS"); passed++;
            }
            bool Irq() => (c.Peek16(Flags)&K)!=0;
            void Ack() => c.Write8(Flags+1,0x10);
            void Press(int bits) => c.KeyState=(ushort)(0x3FF ^ bits);
            void Step(int n) { for(int i=0;i<n;i++) c.StepCycle(); }
            Fresh();
            Check("Released pins on reset",c.Read16(Key)==0x3FF && c.Read16(Control)==0 && !Irq());
            c.Write8(Key,0);c.Write16(Key,0);c.Write32(Key,0xFFFF0000);
            Check("Read-only pins and reserved control bits",c.Read32(Key)==0xC3FF03FF && c.Read8(Control+1)==0xC3 && !Irq());
            c.Write16(Control,0);
            for(int i=0;i<10;i++)
            {
                int bit=1<<i;
                c.Write16(Control,(ushort)(0x4000|bit)); Press(bit);
                Check($"Single selected key {i}",c.Peek16(Key)==(0x3FF^bit) && Irq());
                Press(0); Ack();
            }
            c.Write16(Control,0x4003); Press(4);
            Check("Unselected key ignored",!Irq());
            Press(5); Press(0);
            Check("Request survives release without IE or IME",Irq()); Ack();
            Press(2); Ack(); Press(2); Step(20); c.Write16(Control,0x4003);
            Check("Held input or repeated control write does not reassert",!Irq());
            Press(0); Press(1); Check("Release re-arms OR",Irq());
            Press(0); Ack(); c.Write16(Control,0xC003); Press(5);
            Check("Incomplete AND chord",!Irq());
            Press(7); Check("Complete AND, unselected extra key held",Irq());
            Ack(); Press(3); Press(7);
            Check("Unselected transition keeps the AND condition",!Irq());
            Press(6);Press(7);Check("Breaking and completing the AND chord",Irq());
            Ack();c.Write16(Control,0);c.Write16(Control,0x4001);
            Check("Arm while A already down",Irq());
            Ack();Press(1);c.Write16(Control,0x4002);c.Write16(Control,0x8001);
            Check("Halfword KEYCNT write is atomic",!Irq());
            c.Write16(Control,0x4002);c.Write8(Control,1);
            Check("Byte KEYCNT writes only its own lane",Irq() && c.Read16(Control)==0x4001);
            Ack();Press(0);c.Write16(Control,0x4000);Press(0x3FF);
            Check("Empty OR mask never matches",!Irq());
            Press(0);c.Write16(Control,0xC000);
            Check("Empty AND model: match on enabling",Irq());
            Fresh();c.Write16(Control,0x4001);c.IsHalted=true;Press(1); Step(8);
            Check("HALT stays asleep with IE clear",c.IsHalted && Irq());
            uint pc=c.PC;c.Write16(Io+0x200,K);c.StepCycle();
            Check("Pending keypad wakes when IE opens despite IME zero",!c.IsHalted && c.PC==pc && (c.CPSR&31)==0x1F);
            Fresh();c.CPSR=0x9F;c.Write16(Control,0x4001);c.Write16(Io+0x200,K);c.Write16(Io+0x208,1);c.IsHalted=true;Press(1);c.StepCycle();
            Check("CPSR.I prevents vector entry but not wake",!c.IsHalted && (c.CPSR&31)==0x1F && Irq());
            c.CPSR=0x1F;
            Check("Unmasked request reaches ARM IRQ vector",Wait(c,()=>(c.CPSR&31)==0x12,200) && c.PC==0x18);
            Fresh();c.Write16(Control,0xC003);Press(3);Ack();
            string held=Path.Combine(scratch,"held.state"), pending=Path.Combine(scratch,"pending.state");
            c.SaveState(held);Press(0);Press(3);c.SaveState(pending);
            c.LoadState(held);Press(3);
            Check("Loading acknowledged held chord invents no IRQ",!Irq() && c.Peek16(Key)==0x3FC);
            Press(0);Press(3);Check("Restored chord re-arms normally",Irq());
            Ack();Press(0);c.LoadState(pending);Check("Pending IF survives slot replay",Irq() && c.Peek16(Key)==0x3FC);

            Fresh();c.IsHalted=true;HardwareChecks.Advance(c,1);
            long start=c.TotalCycles;
            var clock=new ManualTime();var timeline=new KeypadTimeline(clock);
            timeline.BeginRun();
            clock.Tick=100; timeline.SetKeyboard(0x3FE); timeline.SetKeyboard(0x3FE); // no autorepeat
            clock.Tick=130; timeline.SetGamepad(0x3FE);
            clock.Tick=150; timeline.SetKeyboard(0x3FF); // pad is still holding A
            clock.Tick=350; timeline.SetGamepad(0x3FF);
            clock.Tick=500; timeline.SetKeyboard(0x3FD);clock.Tick=505;timeline.SetKeyboard(0x3FF);
            Check("Producers do not touch the emulated core",c.KeyState==0x3FF);
            clock.Tick=1000;long next=timeline.BeginFrame(c);
            List<(long Clock,ushort Pins)> seen=[];
            while(next!=long.MaxValue)
            {
                while(c.TotalCycles<next)c.StepCycle(true,(int)(next-c.TotalCycles));
                next=timeline.ApplyDue(c);seen.Add((c.TotalCycles-start,c.KeyState));
            }
            int[] stamps=[100,350,500,505]; ushort[] pins=[0x3FE,0x3FF,0x3FD,0x3FF];
            Check("Ordered sub-frame input, shared ownership and short tap",seen.SequenceEqual(stamps.Select((s,i)=>((long)s*280896/1000,pins[i]))));
            clock.Tick+=10;timeline.SetKeyboard(0x3FE);timeline.EndRun();timeline.SetKeyboard(0x3FF);
            timeline.BeginRun();timeline.BeginFrame(c);
            Check("Paused events discarded on resume",c.KeyState==0x3FF && timeline.ApplyDue(c)==long.MaxValue);
            timeline.EndRun();
            Console.WriteLine($"Keypad bus, HALT, slot and host-timeline checks: {passed}/{passed}");
            return 0;
        }
        catch(Exception e) {Console.Error.WriteLine(e.Message);return 1;}
        finally {Directory.Delete(scratch,recursive:true);}
    }

    internal static int Run(string[] args)
    {
        try
        {
            if(args.Length is <2 or >3 || args[0]!="--keypad-rom") {Console.Error.WriteLine(Usage);return 2;}
            using var file=File.OpenRead(args[1]);
            if(file.Length!=13328 || Convert.ToHexString(SHA256.HashData(file))!=Hash)
                throw new InvalidDataException("Use the original Telling LYs? 0.01 GBA ROM");
            string? bios=args.Length==3?args[2]:null;
            bool spread=RunTrace(args[1],bios,false), control=RunTrace(args[1],bios,true);
            Console.WriteLine($"Telling LYs: spread and fixed-line verdicts {(spread&&control?"PASS":"FAIL")} ({(bios==null?"HLE":"BIOS")})");
            return spread&&control?0:1;
        }
        catch(Exception e) { Console.Error.WriteLine(e.Message);return 2; }
    }
}
