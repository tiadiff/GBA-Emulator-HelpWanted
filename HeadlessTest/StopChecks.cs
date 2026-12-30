using WinFormsApp1;

internal static class StopChecks
{
    internal const string Usage = "HeadlessTest --stop [16 KiB BIOS] | --write-sleep-rom <new file>";
    private const uint Io = 0x04000000, State = SleepBeaconRom.Record;
    private static bool Until(GBACore c, Func<bool> done, int limit)
    {
        for (int i=0; i<limit && !done(); i++)
        {
            if (!c.IsRunning || c.DebuggerPaused) return false;
            c.StepCycle(batchHalt:true);
        }
        return done();
    }

    private static GBACore Boot(string path, string? bios) => WindowChecks.Boot(path,bios);
    private static bool Guest(string path, string? bios)
    {
        int passed=0;
        foreach (var (name,keys) in new[] { ("ARM Stop",1),("Thumb Stop",5),("ARM CustomHalt",2),("Thumb CustomHalt",6) })
        {
            var c=Boot(path,bios);
            if(!Until(c,()=>c.Peek16(State)==1,400000)) throw new InvalidDataException("Missing ready record");
            HardwareChecks.Advance(c,2,keys); c.KeyState=0x3FF;
            if(!Until(c,()=>c.Peek16(State)==2,500000)) throw new InvalidDataException("Guest did not request sleep");
            bool sleeping=Until(c,()=>c.IsHalted || c.Peek16(State)>=3,12000) && c.IsHalted;
            long first=c.TotalCycles;
            ushort timer=c.Peek16(Io+0x100), line=c.Peek16(Io+6);
            bool frame=false;
            for(int i=0;i<4000 && c.Peek16(State)==2;i++) frame |= c.StepCycle(batchHalt:true);
            bool held=sleeping && c.IsHalted && !frame && c.TotalCycles==first && c.Peek16(Io+0x100)==timer && c.Peek16(Io+6)==line;
            if(held)
            {
                c.KeyState=0x2FF; // R alone is not the L+R chord
                for(int i=0;i<30;i++) c.StepCycle();
                held=c.IsHalted && c.TotalCycles==first;
                c.KeyState=0x0FF;
            }
            bool awake=Until(c,()=>c.Peek16(State)>=3,160000) && c.Peek16(State)==3 && (c.Peek16(State+8)&0x1000)!=0;
            Console.WriteLine($"{name,-17} frozen {held}, guest stage {c.Peek16(State)}, IF at return {c.Peek16(State+8):X4}, {(held&&awake?"PASS":"FAIL")}");
            if(held&&awake) passed++;
        }
        Console.WriteLine($"Sleep Beacon: {passed}/4 guest paths ({(bios==null?"HLE":"BIOS")})");
        return passed==4;
    }

    private sealed class ManualTime : TimeProvider
    {
        public long Tick;
        public override long GetTimestamp() => Tick;
    }

    private sealed record Trace(long Entry, long Exit, uint[] Registers, uint Cpsr);
    private static List<Trace> Devices(string path, string? bios, string dir)
    {
        const uint code = 0x03000200, dma = 0x040000D4, timer = 0x04000100;
        const ushort key = 0x1000;
        var traces = new List<Trace>();
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidDataException(name);
        }
        // Keep all CPU, IME and IE setup in the caller. Never write IF to set a
        // fake interrupt. IF is only raised by the emulated timer or keypad.
        foreach (bool thumb in new[] { false, true })
        foreach (var (service, selector, sleep) in new[] { (2, 0x56, false), (0x27, 0, false), (3, 0x56, true), (0x27, 0x80, true) })
        {
            var c = Boot(path, bios);
            c.CPSR = 0xA000001F;
            c.ThumbMode = thumb;
            c.set_R(15, code);
            if (thumb) c.Write16(code, (ushort)(0xDF00 | service));
            else c.Write32(code, 0xEF000000u | ((uint)service << 16));
            for (int r=0; r<=12; r++) c.set_R(r, 0x31570000u + (uint)r);
            c.set_R(2, 0x12345600u + (uint)selector);
            c.set_R(13, 0x03007B00); c.set_R(14, 0x03000128);
            c.Write16(Io+0x208,0); c.Write16(Io+0x200,key); c.Write16(Io+0x132,0x4001);
            long begin=c.TotalCycles;
            Check(Until(c,()=>c.IsHalted,256),"Firmware did not suspend");
            long entered=c.TotalCycles;
            Check(c.IsStopped==sleep,"Wrong power mode");
            uint ret=code+(thumb?2u:4u);
            if (!sleep)
            {
                c.StepCycle();
                Check(c.IsHalted && c.TotalCycles==entered+1,"HALT should leave the system clock on");
            }
            else
            {
                for(int i=0;i<1000;i++) Check(!c.StepCycle((i&1)!=0),"STOP manufactured a frame");
                Check(c.TotalCycles==entered,"STOP advanced on a host poll");
            }
            long wake = c.TotalCycles;
            c.KeyState=0x3FE;
            Check(Until(c,()=>!c.IsHalted && c.PC==ret,256),"Firmware didn't return to the guest");
            Check(c.ThumbMode==thumb && !c.IsStopped && (c.Read16(Io+0x202)&key)!=0,"Wake flags or return state");
            traces.Add(new(entered-begin,c.TotalCycles-wake,Enumerable.Range(0,16).Select(c.get_R).ToArray(),c.CPSR));
        }

        var core=Boot(path,bios);
        // Set up an actual timer IF before STOP. IME is clear and CPSR.I set.
        core.CPSR=0x9F; core.set_R(15,code);core.Write32(code,0xEAFFFFFE);
        core.Write16(Io+0x208,0);core.Write16(Io+0x200,8);core.Write16(Io+0x132,0xC300);
        core.Write32(timer,0x00C0FFF0);
        Check(Until(core,()=>(core.Peek16(Io+0x202)&8)!=0,200),"No real timer IF");
        core.Write32(code,0xEF030000);core.Write32(code+4,0xEAFFFFFE);core.set_R(15,code);
        Check(Until(core,()=>core.IsStopped,200),"Timer already pending incorrectly bypassed STOP");
        // An immediate DMA request queued by the debugger during STOP cannot run
        // until the bus restarts. Old timer IF and IE are still both set.
        core.Write32(0x03001000,0x1234ABCD);core.Write32(0x02001000,0x55AA55AA);
        core.Write32(dma,0x03001000);core.Write32(dma+4,0x02001000);core.Write32(dma+8,0x84000001);
        long frozen=core.TotalCycles;
        uint sleepingPC=core.PC;
        ushort t0=core.Peek16(timer),vcount=core.Peek16(Io+6);
        int buffered=core.APU.WaveProvider.BufferedBytes;
        int[] pixels=(int[])core.FramePixels.Clone();
        string stop=Path.Combine(dir,"clock-off.state"), still=Path.Combine(dir,"still.state");
        core.SaveState(stop);
        Check(BitConverter.ToInt32(File.ReadAllBytes(stop),8)==6,"Sleeping slot should be v6");
        for(int i=0;i<4096;i++) Check(!core.StepCycle((i&1)!=0),"False VBlank in STOP");
        core.RenderFrame();core.SaveState(still);
        Check(core.PC==sleepingPC && core.TotalCycles==frozen && core.Peek16(timer)==t0 && core.Peek16(Io+6)==vcount &&
            core.Read32(0x02001000)==0x55AA55AA && core.APU.WaveProvider.BufferedBytes==buffered &&
            pixels.SequenceEqual(core.FramePixels) && File.ReadAllBytes(stop).SequenceEqual(File.ReadAllBytes(still)),"Stopped peripherals, DMA or slot changed");
        var replay=Boot(path,bios);replay.LoadState(stop);
        Check(replay.IsStopped && replay.IsHalted && replay.TotalCycles==frozen,"Stopped slot did not restore STOP");
        replay.RenderFrame();Check(pixels.SequenceEqual(replay.FramePixels),"Stopped presentation not retained");
        void Resume(GBACore c,string end)
        {
            // L+R latches IF.keypad even when IE.keypad is zero. Timer IRQ alone
            // cannot wake; opening IE.keypad then wakes even with IME=0/CPSR.I=1.
            c.KeyState=0x2FF;c.StepCycle();
            Check(c.IsStopped && !c.StopWakePending && (c.Peek16(Io+0x202)&key)==0,"Incomplete chord woke STOP");
            c.KeyState=0x0FF;c.StepCycle(true);
            Check(c.IsStopped && !c.StopWakePending && c.TotalCycles==frozen && (c.Peek16(Io+0x202)&key)!=0,"IE gate or external IF latch");
            c.Write16(Io+0x200,0x1008);
            Check(c.StopWakePending,"Pending keypad not admitted by IE");
            Check(Until(c,()=>!c.IsHalted && c.PC==code+4,300),"Masked CPU did not resume");
            Check((c.CPSR&0x9F)==0x9F && (c.Peek16(Io+0x202)&0x1008)==0x1008,"Wake consumed IF or took unwanted IRQ");
            Check(Until(c,()=>c.Read32(0x02001000)==0x1234ABCD,80),"DMA did not resume");
            c.SaveState(end);
            Check(BitConverter.ToInt32(File.ReadAllBytes(end),8)==3,"Awake simple machine should use v3 again");
        }
        string refEnd=Path.Combine(dir,"end-a.state"),testEnd=Path.Combine(dir,"end-b.state");
        Resume(core,refEnd);Resume(replay,testEnd);
        Check(File.ReadAllBytes(refEnd).SequenceEqual(File.ReadAllBytes(testEnd)),"Restored wake replay differs");

        // A frontend may already have scheduled a real tap at later guest clocks,
        // or it may first arrive after STOP. Neither case can rely on future VBlank.
        foreach(bool queued in new[]{false,true})
        {
            var host=Boot(path,bios);var wall=new ManualTime();var input=new KeypadTimeline(wall);
            input.BeginRun(); input.BeginFrame(host);
            if(queued)
            {
                wall.Tick=100;input.SetKeyboard(0x1FF);wall.Tick=300;input.SetGamepad(0x2FF);
                wall.Tick=600;input.SetKeyboard(0x3FF);wall.Tick=1000;input.BeginFrame(host);
            }
            host.LoadState(stop);host.Write16(Io+0x200,key);
            if(!queued)
            {
                wall.Tick=100;input.SetKeyboard(0x1FF);wall.Tick=300;input.SetGamepad(0x2FF);
                wall.Tick=600;input.SetKeyboard(0x3FF);wall.Tick=1000;
            }
            Check(input.PumpStopped(host) && host.TotalCycles==frozen && host.KeyState==0x0FF,"Lost host wake chord or early release");
            host.StepCycle(true);
            long next=input.ApplyDue(host);
            Check(!host.IsStopped && next>host.TotalCycles && next!=long.MaxValue && host.KeyState==0x0FF,"Queued release was lost or applied early");
            input.EndRun();
        }
        // HALTCNT cannot be programmed directly by ordinary cart/RAM code.
        var protectedBus=Boot(path,bios);
        protectedBus.set_R(15,code);protectedBus.CPSR=0x1F;
        protectedBus.set_R(0,Io+0x301);protectedBus.set_R(1,0x80);
        protectedBus.Write32(code,0xE5C01000); // strb r1,[r0]
        protectedBus.StepCycle();
        Check(!protectedBus.IsHalted && !protectedBus.IsStopped,"Non-BIOS HALTCNT write accepted");
        Console.WriteLine($"STOP device checks PASS ({(bios==null?"HLE":"BIOS")}; clocks, LCD, PCM, DMA, IE/IF, input, v6 slot, v3 fallback)");
        // A stopped slot retains the last real LCD image, not a newly rendered
        // approximation from partially changed VRAM or a fabricated new VBlank.
        var screen = Boot(path,bios);
        HardwareChecks.Advance(screen,5);
        HardwareChecks.Advance(screen,3,1);
        screen.KeyState=0x3FF;
        for (int step=0; !screen.IsStopped; step++)
        {
            Check(step < 500000,"Missing stopped presentation");
            if (screen.StepCycle(true)) screen.RenderFrame();
        }
        int[] lcd=(int[])screen.FramePixels.Clone();
        Check(lcd.Distinct().Count()>=3,"Sleeping presentation was blank or uninitialised");
        screen.SaveState(stop);
        var reopened=Boot(path,bios);reopened.LoadState(stop);reopened.RenderFrame();
        Check(reopened.IsStopped && reopened.FramePixels.SequenceEqual(lcd),"Sleeping slot lost the visible LCD");
        // Real IRQ dispatch is distinct from wake: IME=1, unmasked caller, guest
        // ISR acknowledges IF and records the source before returning via firmware.
        var irq=Boot(path,bios);
        const uint handler=0x03001040, result=0x02001080;
        uint[] isr=[0xE59F0010,0xE1D010B0,0xE1C010B0,0xE59F2008,
                    0xE5821000,0xE12FFF1E,Io+0x202,result];
        for (int k=0;k<isr.Length;k++) irq.Write32(handler+4u*(uint)k,isr[k]);
        irq.Write32(0x03007FFC,handler);irq.Write32(code,0xEF030000);irq.Write32(code+4,0xEAFFFFFE);
        irq.CPSR=0x1F;irq.set_R(15,code);irq.Write16(Io+0x200,key);
        irq.Write16(Io+0x132,0x4001);irq.Write16(Io+0x208,1);
        Check(Until(irq,()=>irq.IsStopped,200),"IRQ test did not sleep");
        irq.KeyState=0x3FE;
        Check(Until(irq,()=>irq.Read32(result)==key && irq.PC==code+4 && irq.CPSR==0x1F,500),"Guest ISR or exception return failed");
        Check((irq.Peek16(Io+0x202)&key)==0,"Guest key IRQ not acknowledged");
        Console.WriteLine($"STOP display and IRQ handler PASS ({(bios==null?"HLE":"BIOS")})");
        return traces;
    }

    internal static int Run(string[] args)
    {
        string? dir=null;
        try
        {
            byte[] cart=SleepBeaconRom.Build();
            if(args is ["--write-sleep-rom",var output])
            {
                using var file=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                file.Write(cart);Console.WriteLine("Wrote original direct-boot Sleep Beacon ROM. A/B to sleep, L+R to wake.");return 0;
            }
            if(args.Length is <1 or >2 || args[0]!="--stop") {Console.Error.WriteLine(Usage);return 2;}
            dir=Path.Combine("TestResults",$"sleep-{Guid.NewGuid():N}");Directory.CreateDirectory(dir);
            string path=Path.Combine(dir,"sleep.gba");File.WriteAllBytes(path,cart);
            bool ok=Guest(path,null);
            var hle=Devices(path,null,dir);
            if(args.Length==2)
            {
                ok &= Guest(path,args[1]);
                var reference=Devices(path,args[1],dir);
                var pairs=hle.Zip(reference).ToArray();
                int registers=pairs.Count(p=>p.First.Cpsr==p.Second.Cpsr && p.First.Registers.SequenceEqual(p.Second.Registers));
                int timing=pairs.Count(p=>p.First.Entry==p.Second.Entry && p.First.Exit==p.Second.Exit);
                Console.WriteLine($"ARM/Thumb power SWIs: registers and CPSR {registers}/{pairs.Length}; entry/return clocks {timing}/{pairs.Length} (same emulated hardware, not oscillator timing)");
                ok &= registers==pairs.Length;
            }
            return ok?0:1;
        }
        catch(Exception e) {Console.Error.WriteLine(e.Message);return 2;}
        finally {if(dir!=null) Directory.Delete(dir,recursive:true);}
    }
}
