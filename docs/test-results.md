# VB-GBA accuracy report: mGBA suite v0-r83

**6,914 / 6,914 automated checks passed** on Windows x64, .NET 8 target, Release configuration. Each group started from a new emulator instance. This report applies to the specific upstream ROM below, not to every test suite revision or game. VB-GBA uses its own VB.NET core; mGBA supplies the diagnostic ROM.

| Group | Passed | Total |
| :--- | ---: | ---: |
| Memory | 1,552 | 1,552 |
| I/O reads | 130 | 130 |
| Timing | 2,020 | 2,020 |
| Timer count-up | 936 | 936 |
| Timer IRQ | 90 | 90 |
| Shifter | 140 | 140 |
| Carry | 93 | 93 |
| Multiply long | 72 | 72 |
| BIOS math | 615 | 615 |
| DMA | 1,256 | 1,256 |
| Miscellaneous edge cases | 10 | 10 |
| **Total** | **6,914** | **6,914** |

The [result image](images/vb-gba-mgba-r83.png) assembles the score rows captured from the Windows emulator. The ROM displays one group at a time. The automated total comes from the headless runner below, not from an edited ROM or a single continuous session.

## Reproduce the result

1. On Windows, install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and clone this repository.
2. Extract `suite.gba` from the [official v0-r83 archive](https://s3.amazonaws.com/mgba/tests/suite-v0-r83.zip). Use this pinned version rather than the moving `latest` build. [Suite project](https://github.com/mgba-emu/suite) · [Announcement and downloads](https://forums.mgba.io/showthread.php?tid=18).
3. Supply your own 16 KiB GBA BIOS dump. Neither the BIOS nor any ROM is included. The runner skips the boot animation and starts at the cartridge entry point, then uses the real BIOS for IRQs and SWIs. Omitting the BIOS selects HLE, **not** the configuration measured here.

From the repository root in PowerShell, adjust the paths to your local files:

```powershell
$rom = 'C:\GBA\suite.gba'
$bios = 'C:\GBA\gba_bios.bin'
Get-FileHash $rom -Algorithm SHA256
Get-FileHash $bios -Algorithm SHA1

dotnet build HeadlessTest -c Release
dotnet run --project HeadlessTest -c Release --no-build -- --self-test
dotnet run --project HeadlessTest -c Release --no-build -- $rom all $bios
dotnet run --project HeadlessTest -c Release --no-build -- $rom video $bios
```

| Input | Fingerprint of the uncompressed file |
| :--- | :--- |
| v0-r83 ROM, SHA-256 | `b4f775ee02eef4846a66938ecca9e8a9b939e06f6babc81768402e07b0f454cd` |
| GBA BIOS, SHA-1 | `300c20df6731a33952ded8c436f7f186d25d3492` |

`all` selects each menu item using emulated button presses. It reads the displayed score from the text tiles in VRAM, without patching the ROM, loading a previous state or persisting SRAM. The runner exits with code 0 for success, 1 for a failed comparison, or 2 for invalid inputs, missing results or a timeout. Use an index from 0 to 10 instead of `all` to get the individual SRAM log. `--self-test` requires no external files: it checks instruction fetches, WAITCNT, delayed DMA, timer cascading and a save-state round trip while a transfer is pending.

To see the actual ROM menu in Windows, launch the emulator directly in test mode:

```powershell
dotnet run --project WinFormsApp1.vbproj -c Release -- --test-rom $rom $bios
```

Use the arrow keys and **A** to select a group, **B** to return. Relaunch for each independent measurement. Test mode leaves the battery save on disk untouched.

## Independent video checks

The suite does not include video in its numeric score. `video` hides the navigation label and compares the 240 × 160 **Actual** and **Expected** images rendered by VB-GBA. All five scenes matched, with zero differing pixels each: Basic Mode 3, Basic Mode 4, Degenerate OBJ transforms, Layer toggle and OAM Update Delay. These are comparisons against the ROM's reference scenes, not captures from a physical console.

## Revisions and test order matter

- **v0-r76:** 6,806 / 6,807 checks with the same independent-group protocol. The only mismatch is H-blank `Flip 1`: VB-GBA reads `0x85` while r76 expects `0x84`. This was also [reported on physical hardware](https://github.com/mgba-emu/suite/issues/19). The [upstream change](https://github.com/mgba-emu/suite/commit/91f019f697bf6784e8897734d5be750afe4f8623) corrects the expectation. r83 also adds 107 automated checks.
- **Running r83 in menu order without restarting** produced 1,244 / 1,256 for DMA and 9 / 10 for Misc. Memory leaves nonzero VRAM that DMA0 can read through its truncated source address. Running a timer group first also changed the DMA Prefetch break position. These results are not counted as passes. See the upstream reports on [state left in memory](https://github.com/mgba-emu/suite/issues/17) and [DMA test dependencies](https://github.com/mgba-emu/suite/issues/18).
- Booting *GTA Advance* and *Mario Kart: Super Circuit* for 360 emulated frames each was a smoke test only. It does not establish gameplay, audio or save compatibility.

## Implementation references

- [GBATEK](https://problemkaputt.de/gbatek.htm): ARM7TDMI cycle types, wait states, Game Pak prefetch and memory behavior.
- [NanoBoyAdvance timer notes](https://nba-emu.github.io/hw-docs/timers.html) and [DMA timing observations](https://github.com/DaveTCode/GBADotnet/blob/main/DmaTiming.md).
- [Solving the Mystery of ARM7TDMI Multiply Carry Flag](https://bmchtech.github.io/post/multiply/): Booth recoding and carry-save arithmetic.
