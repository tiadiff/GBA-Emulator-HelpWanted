using System.Security.Cryptography;
using WinFormsApp1;

// GValiente's unmodified Butano diagnostic (mGBA #3081). The published 240x160
// reference uses 248 for full blue instead of 255. Compare colour categories,
// not RGB expansion; reject every colour other than black, full blue or full red.
internal static class SpriteBudgetChecks
{
    internal const string Usage = "HeadlessTest --max-sprites <max_sprites.gba> [16 KiB BIOS]";
    private const string RomHash = "BC88E3142A0B78B04710F512E96DE623625347F390032418FE24764284088AD2";
    private const string Reference = "5B5B34D37E57E30BEF14454135E66AE2D95EAF5447E9AA6D32E67A589389F36C";

    private static (string Digest, int Red, int Blue) Frame(GBACore c)
    {
        c.RenderFrame();
        byte[] values = new byte[c.FramePixels.Length];
        for (int i = 0; i < values.Length; i++)
        {
            int p = c.FramePixels[i] & 0xFFFFFF;
            values[i] = p switch
            {
                0 => 0,
                0xFF or 0xF8 => 1,
                0xFF0000 or 0xF80000 => 2,
                _ => throw new InvalidDataException($"Unexpected LCD colour {p:X6}")
            };
        }
        return (Convert.ToHexString(SHA256.HashData(values)), values.Count(p => p == 2), values.Count(p => p == 1));
    }

    internal static int Run(string[] args)
    {
        if (args.Length is < 2 or > 3) { Console.Error.WriteLine(Usage); return 2; }
        try
        {
            using var file = File.OpenRead(args[1]);
            if (file.Length != 99472 || Convert.ToHexString(SHA256.HashData(file)) != RomHash)
                throw new InvalidDataException("Use GValiente's original max_sprites ROM from mGBA issue 3081");
            var c = new GBACore();
            c.APU = new GBACore.GBA_APU(c, playAudio: false);
            c.LoadTestROM(args[1], args.Length == 3 ? args[2] : null);
            Console.WriteLine(args.Length == 3 ? "Firmware: local BIOS" : "Firmware: HLE (no BIOS)");
            HardwareChecks.Advance(c, 90);
            bool ok = true;
            string first = "";
            for (int page = 0; page < 3; page++)
            {
                if (page > 0)
                {
                    HardwareChecks.Advance(c, 2, 1); // A toggles the 92 reserved OAM handles.
                    HardwareChecks.Advance(c, 6);
                }
                int slot = Enumerable.Range(0, 128).FirstOrDefault(i => (c.Peek16(0x07000000u + (uint)i * 8) & 0x300) == 0x100, -1);
                var frame = Frame(c);
                Console.WriteLine($"OAM start {slot}: blue {frame.Blue}, red {frame.Red}, frame {frame.Digest}");
                if (page == 0) first = frame.Digest;
                if (page == 1) ok &= slot == 0 && frame.Red > 0 && frame.Digest != first;
                else ok &= slot == 92 && frame.Digest == Reference && (page == 0 || frame.Digest == first);
            }
            Console.WriteLine(ok ? "Max Sprites: reference frame and OAM toggle PASS" : "Max Sprites: FAIL");
            return ok ? 0 : 1;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
    }
}
