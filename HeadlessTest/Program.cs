using System.Text;
using System.Text.RegularExpressions;
using WinFormsApp1;

if (args is ["--checkpoint-roms" or "--test-checkpoint-open", ..]) return CartridgeChecks.RunCheckpointOpen(args);
if (args is ["--team-roms" or "--test-team-reopen", ..]) return CartridgeChecks.RunTeamRomSearch(args);
if (args is ["--cartridge-team" or "--test-cartridge-team", ..]) return CartridgeChecks.RunTeam(args);
if (args is ["--cartridge-list" or "--cartridge-import" or "--cartridge-export" or "--test-cartridge-exchange", ..])
    return CartridgeChecks.RunCartridgeExchange(args);
if (args is ["--link-batteries" or "--write-link-ledger", ..]) return CartridgeChecks.RunLinkBatteries(args);
if (args is ["--multiplayer-group", ..]) return MultiplayerChecks.RunGroupLink(args);
if (args is ["--joybus", ..]) return MultiplayerChecks.RunJoyBus(args);
if (args is ["--uart" or "--write-uart-postcard", ..]) return MultiplayerChecks.RunUart(args);
if (args is ["--normal-serial", ..]) return MultiplayerChecks.RunNormal(args);
if (args is ["--link-gamepads" or "--gamepad-status", ..]) return MultiplayerChecks.RunGamepads(args);
if (args is ["--link-audio" or "--write-link-duet" or "--write-link-duet-wav", ..]) return LinkAudioChecks.Run(args);
if (args is ["--multiplayer-state", ..]) return MultiplayerChecks.RunStates(args);
if (args is ["--multiplayer", ..]) return MultiplayerChecks.Run(args);
if (args is ["--link-gpio", ..]) return LinkGpioChecks.Run(args);
if (args is ["--stop" or "--write-sleep-rom", ..]) return StopChecks.Run(args);
if (args is ["--keypad"]) return KeypadChecks.RunCore();
if (args is ["--keypad-rom", ..]) return KeypadChecks.Run(args);
if (args is ["--raster-palette" or "--write-palette-gems", ..]) return PaletteRasterChecks.Run(args);
if (args is ["--raster-effects" or "--write-prism-rom", ..]) return RasterEffectChecks.Run(args);
if (args is ["--raster-windows" or "--write-window-loom", ..]) return RasterWindowChecks.Run(args);
if (args is ["--sprite-fetch" or "--write-sprite-fetch-rom", ..]) return SpriteFetchLab.Run(args);
if (args is ["--max-sprites", ..]) return SpriteBudgetChecks.Run(args);
if (args is ["--window-scenes"]) return WindowSceneChecks.Run();
if (args is ["--obj-windows", ..]) return WindowChecks.Run(args);
if (args is ["--bios-affine" or "--write-affine-rom", ..]) return BiosAffineChecks.Run(args);
if (args is ["--bios-codecs" or "--write-codec-rom", ..]) return BiosCodecChecks.Run(args);
if (args is ["--cartridge-roms", ..]) return CartridgeChecks.RunRoms(args);
if (args is ["--self-test"]) return TimingChecks.Run();
if (args is ["--session" or "--sessions", ..]) return SessionChecks.Run(args);
if (args is ["--hardware" or "--av", ..]) return HardwareChecks.Run(args);

// Eleven scored menu entries in mGBA suite v0-r76 and v0-r83.
const int groupCount = 11;
int selected = -1;
bool all = args.Length >= 2 && args[1] == "all";
bool video = args.Length >= 2 && args[1] == "video";
if (args.Length is < 2 or > 3 || !File.Exists(args[0]) ||
    (!all && !video && (!int.TryParse(args[1], out selected) || selected < 0 || selected >= groupCount)) ||
    (args.Length == 3 && (!File.Exists(args[2]) || new FileInfo(args[2]).Length != 16384)))
{
    Console.Error.WriteLine("Usage: HeadlessTest <suite.gba> <all|video|menu index 0-10> [16 KiB BIOS]");
    Console.Error.WriteLine("       HeadlessTest <--hardware|--av> <ROM directory or zip> [16 KiB BIOS]");
    Console.Error.WriteLine("       " + SessionChecks.Usage);
    Console.Error.WriteLine("       HeadlessTest --sessions <homebrew ROM directory>");
    Console.Error.WriteLine("       HeadlessTest --cartridge-roms <directory> [16 KiB BIOS]");
    Console.Error.WriteLine("       HeadlessTest --bios-codecs [16 KiB BIOS] | --write-codec-rom <new file>");
    Console.Error.WriteLine("       " + SpriteBudgetChecks.Usage);
    Console.Error.WriteLine("       " + SpriteFetchLab.Usage);
    Console.Error.WriteLine("       " + RasterWindowChecks.Usage);
    Console.Error.WriteLine("       " + RasterEffectChecks.Usage);
    Console.Error.WriteLine("       " + PaletteRasterChecks.Usage);
    Console.Error.WriteLine("       "+StopChecks.Usage);
    Console.Error.WriteLine("       "+LinkGpioChecks.Usage);
    Console.Error.WriteLine("       "+MultiplayerChecks.Usage);
    Console.Error.WriteLine("       " + MultiplayerChecks.StateUsage);
    Console.Error.WriteLine("       " + LinkAudioChecks.Usage);
    Console.Error.WriteLine("       " + MultiplayerChecks.PadUsage);
    Console.Error.WriteLine("       " + MultiplayerChecks.NormalUsage);
    Console.Error.WriteLine("       " + MultiplayerChecks.UartUsage);
    Console.Error.WriteLine("       " + MultiplayerChecks.JoyUsage);
    Console.Error.WriteLine("       " + MultiplayerChecks.GroupUsage);
    Console.Error.WriteLine("       " + CartridgeChecks.LinkBatteryUsage);
    Console.Error.WriteLine("       " + CartridgeChecks.ExchangeUsage);
    Console.Error.WriteLine("       " + CartridgeChecks.TeamUsage);
    Console.Error.WriteLine("       " + CartridgeChecks.ReopenUsage);
    Console.Error.WriteLine("       " + CartridgeChecks.CheckpointUsage);
    Console.Error.WriteLine("       HeadlessTest --keypad");
    Console.Error.WriteLine("       " + KeypadChecks.Usage);
    Console.Error.WriteLine("       HeadlessTest --window-scenes");
    Console.Error.WriteLine("       " + WindowChecks.Usage);
    Console.Error.WriteLine("       " + BiosAffineChecks.Usage);
    Console.Error.WriteLine("       HeadlessTest --self-test");
    return 2;
}

int passed = 0, total = 0;
try
{
    if (video)
    {
        Console.WriteLine(args.Length == 3 ? "Firmware: local BIOS" : "Firmware: HLE (no BIOS)");
        return CompareVideo();
    }
    foreach (int index in all ? Enumerable.Range(0, groupCount) : new[] { selected })
    {
        // Never carry RAM or device state from one group to the next.
        var core = BootSuite();
        var score = RunGroup(core, index);
        passed += score.Passed;
        total += score.Total;
        if (!all || score.Passed != score.Total)
            Console.WriteLine(Encoding.ASCII.GetString(core.SRAM).Split('\0')[0].TrimEnd());
    }
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
if (all) Console.WriteLine($"Automated checks: {passed}/{total} ({(args.Length == 3 ? "BIOS" : "HLE")})");
return passed == total ? 0 : 1;

GBACore BootSuite()
{
    var core = new GBACore();
    core.APU = new GBACore.GBA_APU(core, playAudio: false);
    core.LoadTestROM(args[0], args.Length == 3 ? args[2] : null);
    Advance(core, 25);
    if (!Row(core, 1).StartsWith("Select suite") || Row(core, 3 + groupCount).Trim() != "Video tests")
        throw new InvalidDataException("Unrecognized suite menu. Use a supported ROM such as v0-r83.");
    return core;
}

static (int Passed, int Total) RunGroup(GBACore core, int index)
{
    for (int i = 0; i < index; i++)
    {
        Advance(core, 2, 128); // Down
        Advance(core, 2);
    }
    string selection = Row(core, index + 3);
    if (!selection.StartsWith('>')) throw new InvalidOperationException($"Could not select group {index}");
    string title = selection[1..].Trim();
    Advance(core, 2, 1); // A
    for (int frame = 0; frame < 450; frame++)
    {
        Advance(core, 1);
        string header = Row(core, 1);
        if (!header.StartsWith(title)) continue;
        var score = Regex.Match(header, @"(\d+)/(\d+)$");
        if (!score.Success) continue;
        int passed = int.Parse(score.Groups[1].Value);
        int total = int.Parse(score.Groups[2].Value);
        if (total == 0 || passed > total) throw new InvalidDataException($"Invalid score: {header}");
        Console.WriteLine(header);
        return (passed, total);
    }
    throw new TimeoutException($"Timeout: {title}, PC={core.PC:X8}, screen: {Row(core, 1)}");
}

// Video is not scored by the ROM. Compare its Actual and Expected renderings
// separately, checking the navigation sprite really changed between the two.
int CompareVideo()
{
    int mismatches = 0;
    const int scenes = 5;
    for (int index = 0; index < scenes; index++)
    {
        var core = BootSuite();
        Advance(core, 2, 64); // Up wraps to Video tests
        Advance(core, 2);
        if (!Row(core, 14).StartsWith(">Video")) throw new InvalidDataException("Video menu missing");
        Advance(core, 2, 1);
        Advance(core, 5);
        for (int i = 0; i < index; i++)
        {
            Advance(core, 2, 128);
            Advance(core, 2);
        }
        string selection = Row(core, 3 + index);
        if (!selection.StartsWith('>')) throw new InvalidDataException("Video scene missing");
        Advance(core, 2, 1);
        Advance(core, 18);
        Advance(core, 2, 8); // Start hides navigation labels
        Advance(core, 5);
        ushort actualLabel = core.Peek16(0x07000004);
        core.RenderFrame();
        var actual = (int[])core.FramePixels.Clone();
        Advance(core, 2, 16); // Right selects Expected
        Advance(core, 17);
        core.RenderFrame();
        if (actualLabel == core.Peek16(0x07000004) || core.FramePixels.All(p => p == core.FramePixels[0]))
            throw new InvalidDataException($"Missing reference image: {selection}");
        int diff = actual.Zip(core.FramePixels).Count(p => p.First != p.Second);
        Console.WriteLine($"{selection[1..]}: {diff} differing pixels");
        if (diff != 0) mismatches++;
    }
    Console.WriteLine($"Video comparisons: {scenes - mismatches}/{scenes} (not part of ROM score)");
    return mismatches == 0 ? 0 : 1;
}

static void Advance(GBACore core, int frames, int buttons = 0)
{
    core.KeyState = (ushort)(0x3FF ^ buttons);
    for (int i = 0; i < frames; i++)
    {
        for (int step = 0; !core.StepCycle(batchHalt: true); step++)
        {
            if (core.IsStopped && !core.StopWakePending)
                throw new InvalidOperationException("STOP waits for external input; there is no next frame yet.");
            if (!core.IsRunning || step > 300000)
                throw new InvalidOperationException($"CPU stalled: PC={core.PC:X8}");
        }
    }
}

// Text tiles start at ASCII space in screen block zero. Do not disturb the CPU bus.
static string Row(GBACore core, int y)
{
    var line = new StringBuilder(30);
    for (int x = 0; x < 30; x++)
    {
        int tile = core.Peek16((uint)(0x06000000 + y * 64 + x * 2)) & 1023;
        line.Append((char)(tile + 32));
    }
    return line.ToString().TrimEnd();
}
