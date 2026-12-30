using WinFormsApp1;
using Seat = WinFormsApp1.LocalPlayerInput.Seat;
using PadStatus = WinFormsApp1.LocalPlayerInput.PadStatus;

internal static partial class MultiplayerChecks
{
    internal const string PadUsage = "HeadlessTest --link-gamepads <LinkCable_basic.gba directory> [16 KiB BIOS] | --gamepad-status";

    // Deterministic XInput samples enter where native GetState returns. No driver,
    // virtual device, window automation, or fabricated write to guest memory.
    private sealed class SampleReader : IGamepadReader
    {
        internal readonly GamepadSample[] Ports = new GamepadSample[4];
        internal readonly int[] Reads = new int[4];

        public GamepadSample Read(int slot)
        {
            Reads[slot]++;
            return Ports[slot];
        }
    }

    private static GamepadSample Pad(ushort buttons = 0, short x = 0, short y = 0) => new(buttons, x, y);

    private static void DecodePads()
    {
        // A lookup per native bit is independent of the production bitwise tests.
        int[] keyForBit = [64, 128, 32, 16, 8, 4, 0, 0, 512, 256, 0, 0, 1, 2, 2, 0];
        for (int buttons = 0; buttons <= ushort.MaxValue; buttons++)
        {
            int expected = 0;
            for (int bit = 0; bit < keyForBit.Length; bit++)
                if ((buttons & (1 << bit)) != 0) expected |= keyForBit[bit];
            var sample = Pad((ushort)buttons);
            Require(sample.Connected && sample.PressedKeys() == expected, $"Digital gamepad mask {buttons:X4}");
        }
        short[] positions = [short.MinValue, -16001, -16000, -15999, 0, 15999, 16000, 16001, short.MaxValue];
        int[] horizontal = [32, 32, 0, 0, 0, 0, 0, 16, 16];
        int[] vertical = [128, 128, 0, 0, 0, 0, 0, 64, 64];
        for (int x = 0; x < positions.Length; x++)
        for (int y = 0; y < positions.Length; y++)
            Require(Pad(0x1210, positions[x], positions[y]).PressedKeys() == (1 | 256 | 8 | horizontal[x] | vertical[y]),
                    $"Gamepad dead zone {positions[x]}, {positions[y]}");
        Require(!default(GamepadSample).Connected && default(GamepadSample).PressedKeys() == 0, "Missing gamepad not neutral");
        Console.WriteLine("Gamepad decoding: 65536/65536 button masks; 81/81 stick positions");
    }

    private static void PadAssignments()
    {
        var source = new SampleReader();
        var input = new LocalPlayerInput(source);
        const Seat p = Seat.Parent, q = Seat.Child;
        int Keys(Seat side) => input.Pins(side) ^ 0x3FF;
        input.Poll(0);
        Require(source.Reads.Sum() == 0 && Keys(p) == 0 && Keys(q) == 0, "Suspended player received a sample");
        source.Ports[1] = Pad(0x2000);
        input.EnableInput(true);
        input.Poll(0);
        Require(input.SlotFor(p) == 0 && input.SlotFor(q) == 1 && input.StatusFor(p) == PadStatus.Disconnected &&
                input.StatusFor(q) == PadStatus.WaitForNeutral && Keys(q) == 0, "Initial slots / held on attach");
        source.Ports[0] = Pad();
        source.Ports[1] = Pad();
        input.Poll(999);
        Require(source.Reads[0] == 1 && source.Reads[1] == 2 && input.StatusFor(q) == PadStatus.Ready, "Disconnected slot throttled the live one");
        input.Poll(1000);
        Require(input.StatusFor(p) == PadStatus.Ready && source.Reads[0] == 2, "Missing reconnect scan");
        input.KeyChange(p, 1, true);
        source.Ports[0] = Pad(0x1000);
        source.Ports[1] = Pad(0x6000);
        input.Poll(1007);
        input.KeyChange(p, 1, false);
        Require(Keys(p) == 1 && Keys(q) == 2, "Releasing the keyboard released the pad");
        input.KeyChange(p, 1, true);
        source.Ports[0] = default;
        source.Ports[1] = Pad(0x4000);
        input.Poll(1014);
        Require(Keys(p) == 1 && Keys(q) == 2, "Removing one source released another source/alias");
        input.KeyChange(q, 4, true);
        input.Assign(p, 1);
        Require(input.SlotFor(q) == 0 && Keys(p) == 1 && Keys(q) == 4, "Occupied slot did not swap or keyboard followed the pad");
        input.Poll(1020);
        Require(input.StatusFor(p) == PadStatus.WaitForNeutral && Keys(p) == 1, "Held button crossed seats");
        input.Assign(p, LocalPlayerInput.NoPad);
        int calls = source.Reads[1];
        input.Poll(3000);
        Require(source.Reads[1] == calls && input.StatusFor(p) == PadStatus.KeyboardOnly && Keys(p) == 1, "Keyboard-only seat was polled");
        input.Assign(p, 3);
        input.Assign(q, 2);
        source.Ports[2] = Pad();
        source.Ports[3] = Pad();
        input.Poll(3020);
        source.Ports[2] = Pad(0x10);
        source.Ports[3] = Pad(0x20);
        input.Poll(3030);
        Require(Keys(p) == 5 && Keys(q) == 12, "Nonconsecutive/reversed XInput slots");
        input.EnableInput(false);
        input.KeyChange(q, 16, true);
        int previousReads = source.Reads.Sum();
        input.Poll(5000);
        Require(source.Reads.Sum() == previousReads && Keys(p) == 0 && Keys(q) == 0, "Focus loss or modal input leaked");
        input.EnableInput(true);
        input.Poll(5020);
        Require(Keys(p) == 0 && Keys(q) == 0 && input.StatusFor(q) == PadStatus.WaitForNeutral, "Resume replayed held buttons");
        input.Assign(q, LocalPlayerInput.NoPad);
        input.SwapPads();
        Require(input.SlotFor(p) == LocalPlayerInput.NoPad && input.SlotFor(q) == 3, "Swap with a keyboard-only seat");
        input.Assign(q, LocalPlayerInput.NoPad);
        input.SwapPads();
        Require(input.SlotFor(p) == -1 && input.SlotFor(q) == -1, "Two keyboard-only seats must be valid");
        bool rejected = false;
        try { input.Assign(q, 4); }
        catch (ArgumentOutOfRangeException) { rejected = true; }
        Require(rejected && input.SlotFor(q) == -1, "Invalid slot changed the assignment");
        input.EnableInput(false);
        source.Ports[0] = default;
        source.Ports[1] = Pad(0x1000);
        source.Ports[2] = default;
        source.Ports[3] = Pad(0x2000);
        int[] beforeScan = (int[])source.Reads.Clone();
        bool[] present = input.InspectSlots();
        Require(present.SequenceEqual(new[] { false, true, false, true }) &&
                Enumerable.Range(0, 4).All(i => source.Reads[i] == beforeScan[i] + 1) &&
                Keys(p) == 0 && Keys(q) == 0 && input.SlotFor(p) == -1 && input.SlotFor(q) == -1,
                "Menu discovery changed input or failed to scan unassigned slots");
        Console.WriteLine("Gamepad seats: exclusive slots, reconnect retry, neutral gate, keyboard merge and focus PASS");
    }

    private static void PadGuestScreens(string dir, string? bios, string scratch)
    {
        var a = Verified(dir, "LinkCable_basic.gba", BasicHash, bios);
        var b = Verified(dir, "LinkCable_basic.gba", BasicHash, bios);
        using var wire = GBACore.MultiplayerCable.Connect(a, b);
        var source = new SampleReader();
        var input = new LocalPlayerInput(source);
        const Seat p = Seat.Parent, q = Seat.Child;
        int now = 0, checks = 0;
        void Advance(int count)
        {
            for (int i = 0; i < count; i++)
            {
                input.Poll(now);
                a.KeyState = input.Pins(p);
                b.KeyState = input.Pins(q);
                wire.Advance(FrameClocks);
                now += 17;
            }
        }
        source.Ports[0] = Pad();
        source.Ports[1] = Pad();
        input.EnableInput(true);
        Advance(35);
        int fontA = TextBase(a, 'L'), fontB = TextBase(b, 'L');
        void Check(string name, int first, int second, int frames = 8)
        {
            Advance(frames);
            var left = Rows(a, fontA);
            var right = Rows(b, fontB);
            Require(left.Contains("Players: 2") && right.Contains("Players: 2") && left.Contains("_pID: 0") && right.Contains("_pID: 1") &&
                    left.Contains($"_keys: {first}") && right.Contains($"_keys: {second}") &&
                    left.Contains($"(0, {second})") && right.Contains($"({first}, 0)"),
                    $"{name}: P1={Visible(left)}; P2={Visible(right)}");
            Console.WriteLine($"  {name}: two guest screens agree on {first} / {second}");
            checks++;
        }
        Check("Both neutral", 0, 0);
        source.Ports[0] = Pad(0x1000, 20000, -20000);
        source.Ports[1] = Pad(0x4100);
        Check("Independent pad and diagonal stick", 145, 514);
        input.KeyChange(p, 1, true);
        input.KeyChange(q, 4, true);
        Check("Keyboard and controller together", 145, 518);
        source.Ports[0] = default;
        Check("Unplug P1 while pressed", 1, 518);
        input.KeyChange(p, 1, false);
        source.Ports[0] = Pad(0x2010);
        Check("Reconnect with held Start/B", 0, 518, 65);
        Require(input.StatusFor(p) == PadStatus.WaitForNeutral, "Held reconnect was never sampled");
        source.Ports[0] = Pad();
        input.KeyChange(q, 4, false);
        Advance(2);
        source.Ports[0] = Pad(0x1101);
        source.Ports[1] = Pad(0x021A);
        Check("Fresh chords after reconnect", 577, 408);
        input.SwapPads();
        Check("Swap while both pressed", 0, 0);
        source.Ports[0] = Pad();
        source.Ports[1] = Pad();
        Advance(2);
        source.Ports[0] = Pad(0x1000);
        source.Ports[1] = Pad(0x2000);
        Check("Swapped pads, unchanged GBA IDs", 2, 1);
        input.Assign(p, -1);
        input.KeyChange(p, 32, true);
        Check("Keyboard-only P1", 32, 1);
        input.Assign(p, 3);
        input.Assign(q, 2);
        source.Ports[2] = Pad();
        source.Ports[3] = Pad();
        Advance(2);
        source.Ports[3] = Pad(0x10);
        source.Ports[2] = Pad(0x20);
        Check("Third and fourth Windows slots", 40, 4);
        input.EnableInput(false);
        input.KeyChange(q, 256, true);
        Check("Window inactive", 0, 0);
        input.EnableInput(true);
        Check("Focus returned with held inputs", 0, 0);
        source.Ports[2] = Pad();
        source.Ports[3] = Pad();
        Advance(2);
        source.Ports[3] = Pad(0x1000);
        source.Ports[2] = Pad(0x2000);
        Check("Rearmed after focus", 1, 2);
        string slot = Path.Combine(scratch, "two-seats.gbalink");
        wire.SavePairState(slot);
        long savedTransfers = wire.CompletedTransfers;
        input.SwapPads();
        Advance(10);
        input.EnableInput(false);
        wire.LoadPairState(slot);
        Require(wire.CompletedTransfers == savedTransfers && a.KeyState == 0x3FE && b.KeyState == 0x3FD &&
                input.SlotFor(p) == 2 && input.SlotFor(q) == 3, "Rewind lost guest pins or overwrote host seat choices");
        input.EnableInput(true);
        Check("Restore while switches are held", 0, 0);
        source.Ports[2] = Pad();
        source.Ports[3] = Pad();
        Advance(2);
        source.Ports[2] = Pad(0x2000);
        source.Ports[3] = Pad(0x1000);
        Check("New assignment survives checkpoint", 2, 1);
        Require(checks == 15, "Incomplete guest protocol");
        Console.WriteLine("Gamepad link ROM: 15/15 paired guest screens; host assignments survive checkpoint");
    }

    private static void PadWake(string scratch, string? bios)
    {
        string rom = Path.Combine(scratch, "sleep.gba");
        File.WriteAllBytes(rom, SleepBeaconRom.Build());
        var a = WindowChecks.Boot(rom, bios);
        var b = WindowChecks.Boot(rom, bios);
        using var wire = GBACore.MultiplayerCable.Connect(a, b);
        var source = new SampleReader();
        var input = new LocalPlayerInput(source);
        int now = 0;
        void Advance(int n)
        {
            for (int i = 0; i < n; i++)
            {
                input.Poll(now);
                a.KeyState = input.Pins(Seat.Parent);
                b.KeyState = input.Pins(Seat.Child);
                wire.Advance(FrameClocks);
                now += 17;
            }
        }
        const uint state = SleepBeaconRom.Record;
        source.Ports[0] = Pad();
        source.Ports[1] = Pad();
        input.EnableInput(true);
        Advance(10);
        Require(a.Peek16(state) == 1 && b.Peek16(state) == 1, "Wake ROMs not ready");
        source.Ports[0] = Pad(0x1000);
        source.Ports[1] = Pad(0x2000);
        Advance(2);
        source.Ports[0] = Pad();
        source.Ports[1] = Pad();
        Advance(10);
        Require(a.IsStopped && b.IsStopped, "Two guests did not enter STOP");
        long tA = a.TotalCycles, tB = b.TotalCycles;
        source.Ports[0] = Pad(0x100);
        source.Ports[1] = Pad(0x200);
        Advance(4);
        Require(a.IsStopped && b.IsStopped && tA == a.TotalCycles && tB == b.TotalCycles, "Shoulders crossed seats to form a wake chord");
        source.Ports[0] = Pad(0x300);
        Advance(4);
        Require(!a.IsStopped && a.Peek16(state) == 3 && (a.Peek16(state + 8) & 0x1000) != 0 &&
                b.IsStopped && tB == b.TotalCycles, "P1 wake affected P2");
        source.Ports[1] = default;
        Advance(1);
        source.Ports[1] = Pad(0x300);
        Advance(65);
        Require(b.IsStopped && tB == b.TotalCycles && input.StatusFor(Seat.Child) == PadStatus.WaitForNeutral,
                "Reconnect woke the sleeping child");
        source.Ports[1] = Pad();
        Advance(2);
        source.Ports[1] = Pad(0x300);
        Advance(4);
        Require(!b.IsStopped && b.Peek16(state) == 3 && (b.Peek16(state + 8) & 0x1000) != 0, "Fresh P2 chord did not wake the guest");
        Console.WriteLine("Gamepad STOP: split shoulders do not wake; each fresh same-seat chord wakes only its GBA");
    }

    internal static int RunGamepads(string[] args)
    {
        if (args is ["--gamepad-status"])
        {
            var native = new WindowsGamepads();
            var present = Enumerable.Range(0, 4).Select(i => native.Read(i).Connected).ToArray();
            Console.WriteLine(native.ApiName);
            for (int i = 0; i < present.Length; i++) Console.WriteLine($"Pad {i + 1}: {(present[i] ? "connected" : "not detected")}");
            return 0; // No hardware is a normal, usable keyboard-only configuration.
        }
        if (args.Length is < 2 or > 3 || args[0] != "--link-gamepads" || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine(PadUsage);
            return 2;
        }
        string scratch = Path.Combine("TestResults", $"pads-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        try
        {
            string? bios = args.Length == 3 ? args[2] : null;
            DecodePads();
            PadAssignments();
            PadGuestScreens(args[1], bios, scratch);
            PadWake(scratch, bios);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally { Directory.Delete(scratch, true); }
    }
}
