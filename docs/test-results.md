# VB-GBA accuracy report

[Hardware diagnostics: 19/19 ROMs](#additional-hardware-roms) · [mGBA: 6,914/6,914 checks](#mgba-suite-v0-r83) · [Video comparisons](#independent-video-checks) · [Known limits](#revisions-and-test-order-matter)

## BIOS modes

The packaged binaries from this revision were tested twice. **HLE** means the emulator implements BIOS services itself; the alternative is to provide your own original 16 KiB BIOS. Both paths start at the cartridge entry point, not the boot animation.

| Firmware mode | mGBA v0-r83 | Self-checking hardware ROMs | Video pairs with zero differing pixels |
| :--- | ---: | ---: | ---: |
| HLE, no file | 6,914 / 6,914 | 19 / 19 | 5 / 5 |
| Local BIOS | 6,914 / 6,914 | 19 / 19 | 5 / 5 |

Before these changes HW19 scored 6,115 / 6,914 **in HLE mode**. The improvements were in memory (1,415 to 1,552), timing (1,880 to 2,020), timer count-up (721 to 936), BIOS math (314 to 615) and miscellaneous edge cases (4 to 10). The [HLE scorecard](images/vb-gba-hle.png) includes an actual Windows screenshot of the BIOS math group. The HLE implementation is still partial: these results do not validate every BIOS service, a full firmware boot, or every game.

## mGBA suite v0-r83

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
3. Start without a BIOS file. To compare against the original firmware, repeat the run with a local BIOS dump as the last argument. No firmware or test ROMs are included.

From the repository root in PowerShell, adjust the paths to your local files:

```powershell
$rom = 'C:\GBA\suite.gba'
Get-FileHash $rom -Algorithm SHA256

dotnet build HeadlessTest -c Release
dotnet run --project HeadlessTest -c Release --no-build -- --self-test
dotnet run --project HeadlessTest -c Release --no-build -- $rom all
dotnet run --project HeadlessTest -c Release --no-build -- $rom video

# Optional comparison with a local BIOS
$bios = 'C:\GBA\gba_bios.bin'
Get-FileHash $bios -Algorithm SHA1
dotnet run --project HeadlessTest -c Release --no-build -- $rom all $bios
dotnet run --project HeadlessTest -c Release --no-build -- $rom video $bios
```

| Input | Fingerprint of the uncompressed file |
| :--- | :--- |
| v0-r83 ROM, SHA-256 | `b4f775ee02eef4846a66938ecca9e8a9b939e06f6babc81768402e07b0f454cd` |
| GBA BIOS, SHA-1 | `300c20df6731a33952ded8c436f7f186d25d3492` |

`all` selects each menu item using emulated button presses. It reads the displayed score from the text tiles in VRAM, without patching the ROM, loading a previous state or persisting SRAM. The runner exits with code 0 for success, 1 for a failed comparison, or 2 for invalid inputs, missing results or a timeout. Use an index from 0 to 10 instead of `all` to get the individual SRAM log. `--self-test` requires no external files. It exercises instruction fetches, WAITCNT, delayed DMA, timer cascading, backup memory, VRAM, HLE math, copies, LZ77 and interrupt waits. It saves and restores both a pending DMA and a Thumb call waiting for a timer interrupt, checking the exact wake cycle.

To see the actual ROM menu in Windows, launch the emulator directly in test mode:

```powershell
dotnet run --project WinFormsApp1.vbproj -c Release -- --test-rom $rom $bios
```

Use the arrow keys and **A** to select a group, **B** to return. Relaunch for each independent measurement. Test mode leaves the battery save on disk untouched.

## Independent video checks

The suite does not include video in its numeric score. `video` hides the navigation label and compares the 240 × 160 **Actual** and **Expected** images rendered by VB-GBA. All five scenes matched, with zero differing pixels each: Basic Mode 3, Basic Mode 4, Degenerate OBJ transforms, Layer toggle and OAM Update Delay. These are comparisons against the ROM's reference scenes, not captures from a physical console.

## Revisions and test order matter

The following observations are from the earlier [r83 milestone](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-r83). Only the fresh-instance protocol is used for the current mGBA score.

- **v0-r76:** 6,806 / 6,807 checks with the same independent-group protocol. The only mismatch is H-blank `Flip 1`: VB-GBA reads `0x85` while r76 expects `0x84`. This was also [reported on physical hardware](https://github.com/mgba-emu/suite/issues/19). The [upstream change](https://github.com/mgba-emu/suite/commit/91f019f697bf6784e8897734d5be750afe4f8623) corrects the expectation. r83 also adds 107 automated checks.
- **Running r83 in menu order without restarting** produced 1,244 / 1,256 for DMA and 9 / 10 for Misc. Memory leaves nonzero VRAM that DMA0 can read through its truncated source address. Running a timer group first also changed the DMA Prefetch break position. These results are not counted as passes. See the upstream reports on [state left in memory](https://github.com/mgba-emu/suite/issues/17) and [DMA test dependencies](https://github.com/mgba-emu/suite/issues/18).
- Booting *GTA Advance* and *Mario Kart: Super Circuit* for 360 emulated frames each was a smoke test only. It does not establish gameplay, audio or save compatibility.

## Additional hardware ROMs

The updated core also passes **19 of 19 self-checking ROMs** in two independent sets. The unit here is a ROM, **not** an assertion in the mGBA suite. This does not change its denominator. Build this revision to run with or without firmware. The [HW19 package](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-hw19) supports this command with a BIOS only. The earlier `vb-gba-r83` package predates the hardware runner.

| Diagnostic set | Reproduction target | Result |
| :-- | :-- | --: |
| [Julian Smolka / gba-tests](https://github.com/jsmolka/gba-tests/tree/a7113b67e63f83a9b321696ddd7042ccfad6c881) | ARM, Thumb, BIOS, memory, no chip, SRAM, Flash 64 KiB and 128 KiB | 8/8 |
| [NanoBoyAdvance / hw-test](https://github.com/nba-emu/hw-test/tree/3932a0e54dbb5d94b84798d2d5e462e080b95599) | Bus boundaries, four DMA ROMs, HALTCNT, IRQ delay, VRAM mirror, PPU status and two timer ROMs | 11/11 |

Put the original test trees at `jsmolka/gba-tests/` and `nba-emu/hw-test/` inside one directory or ZIP file. Use the revisions linked above and retain the original path layout and licenses. Set `$tests` to that directory or archive. Do not put a BIOS in the archive. The runner expects paths such as `jsmolka/gba-tests/arm/arm.gba` and `nba-emu/hw-test/dma/latch/latch.gba` without an extra enclosing directory.

```powershell
$tests = 'C:\GBA\hardware-tests.zip'
dotnet run --project HeadlessTest -c Release --no-build -- --hardware $tests
# Optional comparison with the BIOS specified above
dotnet run --project HeadlessTest -c Release --no-build -- --hardware $tests $bios
```

When using the compiled binaries, replace `dotnet run --project HeadlessTest -c Release --no-build --` with `.\HeadlessTest.exe`. To inspect the suite in the Windows GUI, launch `.\WinFormsApp1.exe --test-rom $rom` and look for `Test · HLE` in the status bar. Add `$bios` for `Test · BIOS`.

The runner cold-starts each test with no battery file, using the same direct boot as `--test-rom`. The Smolka checks compare the rendered black-and-white “All tests passed” screen; an empty frame fails. The NBA checks require the expected number of PASS lines with no FAIL in the BG0 text map. Each of the four choices of the PPU status menu is entered from a fresh boot. Together the eleven NBA ROMs reported 68/68 checks. As a negative control, substituting a visual demo for the ARM ROM in a temporary copy produced 18/19 and a non-zero exit status.

Nine additional ROMs were inspected separately: three Smolka display demos, five NBA graphics references and two sample paths in one NBA RAM timing utility. These do not give an automated score and are not included. The timing utility uses SRAM for measurements despite having no save tag; the sample run selected SRAM explicitly. No commercial games, BIOS or test ROM images are bundled with this repository. The [scorecard](images/vb-gba-hw19.png) shows cropped output from Smolka’s ARM test and the NBA PPU status / DMA test, not a combined ROM screen.

## Implementation references

- GBA BIOS Reference: [integer square root](https://retrointernals.github.io/gba-bios-reference/swi_08_sqrt/), [fixed-point ArcTan](https://retrointernals.github.io/gba-bios-reference/swi_09_arctan/) and [ArcTan2](https://retrointernals.github.io/gba-bios-reference/swi_0A_arctan2/). The HLE timing model combines per-service overhead, operand-dependent operations and emulated bus costs.
- [GBATEK](https://problemkaputt.de/gbatek.htm): ARM7TDMI cycle types, wait states, Game Pak prefetch and memory behavior.
- [NanoBoyAdvance timer notes](https://nba-emu.github.io/hw-docs/timers.html) and [DMA timing observations](https://github.com/DaveTCode/GBADotnet/blob/main/DmaTiming.md).
- [Solving the Mystery of ARM7TDMI Multiply Carry Flag](https://bmchtech.github.io/post/multiply/): Booth recoding and carry-save arithmetic.
