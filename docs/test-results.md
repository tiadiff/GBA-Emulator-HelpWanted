# VB-GBA accuracy report

[Hardware diagnostics: 19/19 ROMs](#additional-hardware-roms) · [mGBA: 6,914/6,914 checks](#mgba-suite-v0-r83) · [Video comparisons](#independent-video-checks) · [Homebrew sessions](#homebrew-sessions) · [Known limits](#revisions-and-test-order-matter)

## BIOS modes

The diagnostic suites below were run with two firmware configurations. **HLE** means the emulator implements BIOS services itself; the alternative is to provide your own original 16 KiB BIOS. Both paths start at the cartridge entry point, not the boot animation.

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

### Public Windows CI (no BIOS)

The [Windows HLE workflow](../.github/workflows/windows-hle.yml) builds the emulator and runs its core self-test, all 11 mGBA v0-r83 score groups, five video comparisons, the RTC serial diagnostic and both EEPROM geometries. The [runner script](../scripts/Test-PublicRoms.ps1) fetches the pinned external inputs from the authors, verifies their SHA-256 digests before use, and removes its temporary directory afterwards. CI never uploads downloaded ROMs or uses a BIOS. The full hardware, audio and homebrew-session batches below are separate local validations, not implied by a green CI badge.

On Windows, with the .NET 8 SDK installed, run the same checks from the repository root:

```powershell
.\scripts\Test-PublicRoms.ps1 -AllCurrent
```

The optional `-IncludeCodecRom` and `-IncludeAffineRom` switches run the original diagnostics below. `-IncludeWindowRoms` also runs Vulcalien's two unmodified ROMs and the analytical window scenes. `-IncludeSpriteFetch` adds the public Max Sprites test and the generated fetch workloads. `-IncludeRasterWindows` adds the timed window bus fixtures, slot replay and the original Window Loom ROM. `-IncludeRasterEffects` adds live colour coefficients and Prism Bands. `-IncludeRasterPalette` adds the timed PRAM tests, two-beat stores, v5 replay and Palette Gems. `-IncludeKeypad` fetches the pinned Telling LYs? ROM and runs both the positive and negative input traces. `-IncludeStop` checks the original low-power diagnostic and frozen-state replay. `-IncludeLinkGpio` adds the pinned LinkGPIO v8.0.5 diagnostic, local link and serial-wake tests. `-IncludeMultiplayer` adds two external multiplayer ROMs, receive-register, timing and cable-lifecycle checks. `-IncludeMultiplayerState` includes those and checks paired checkpoint replay. `-IncludeLinkAudio` runs the original Link Duet cartridge and the stereo monitor tests without an output device. `-IncludeGamepads` tests controller assignment through the public LinkCable_basic ROM and the original Sleep Beacon ROM. `-IncludeCheckpointOpen` checks direct restore and replay from existing checkpoint formats. Omit it for the Reopen Team preview and older packages. `-IncludeTeamReopen` tests locating the exact cartridges after a move and reopening a saved roster. Omit it for the Team Builder release and older packages. `-IncludeCartridgeTeam` tests creating teams from multiple closed archives, the new seat order and real cold boots; omit it for Save Exchange and older binaries. `-IncludeCartridgeExchange` verifies offline, copy-only transfers and the Double Maze solo/link round trip; omit this switch for Link Ledger and older packages. `-IncludeLinkBatteries` runs the original Link Ledger diagnostic, storage fixtures and a cold-start comparison with Double Maze v1.2.0. Omit it for the Group Link download and earlier versions. `-IncludeGroupLink` adds the three/four-seat cable, group slots, controls, audio and two existing external ROMs. Omit it for the JoyBus preview and all earlier binaries. `-IncludeJoyBus` adds the four local host commands, the published LinkCube ROM and single-state replay. Omit it for UART Postcard and older packages. `-IncludeUart` runs the Postcard/LinkUART protocol and the UART register tests; omit it when checking the Normal Serial preview or older binaries. `-IncludeNormalSerial` tests a separate crossed-data cable using LinkSPI_demo v8.0.5; omit that switch for the Link Gamepads preview and all earlier downloads. Omit the gamepad switch for the Link Duet download, also omit audio for Link Checkpoints, and omit checkpoint, audio and gamepad switches for the original Local Link preview. `-AllCurrent` enables the complete current set. Omit all link and cartridge-management switches for the older Sleep Beacon preview. For old downloads keep the checks they support: none of the optional switches for HLE/RTC, only the codec and affine switches for Affine Atlas, and the five switches up through `-IncludeRasterWindows` for Raster Window. For the Palette Raster preview, use the switches through `-IncludeRasterPalette` but omit `-IncludeKeypad` and `-IncludeStop`; those packaged binaries predate the input checks. The script shipped at that preview tag still has its older `-AllCurrent` set. Those packages do not acquire new commands from this script. To check an extracted build instead of rebuilding, append `-Runner C:\GBA\VB-GBA\HeadlessTest.exe` and use the .NET 8 Desktop Runtime. See the [actual job logs](https://github.com/tiadiff/GBA-Emulator-HelpWanted/actions/workflows/windows-hle.yml).

### Manual suite run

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

The updated core also passes **19 of 19 self-checking ROMs** in two independent sets. The unit here is a ROM, **not** an assertion in the mGBA suite. This does not change its denominator. The [HLE/RTC package](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-hle-rtc) runs them with or without a firmware file. The [HW19 package](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-hw19) supports this command with a BIOS only. The earlier `vb-gba-r83` package predates the hardware runner.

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

## Audio and video checks

`--av` measures the emulator's digital output using three homebrew ROMs. It reported **20/20 both with HLE and with a local BIOS** on the packaged build. For a control, the same runner with the previous HLE core (`6d5452c`) reported **8/20**: ten PSG-related checks and two graphics checks failed. These checks are separate from the ROMs' own verdicts and from the mGBA counts.

Place these unmodified files at the root of one folder or ZIP. They are not part of the Windows package. Use the indicated revisions; inputs and screenshot comparisons are frame-specific.

| Author / version | File | SHA-256 |
| :--- | :--- | :--- |
| [Cajun Panda v1.1.0](https://github.com/cajunpanda/gba-audio-test/releases/download/v1.1.0/gba-audio-test.gba) | `gba-audio-test.gba` | `fb8b3a5677ae66fb80feedbfefb04c6e83e73e63c431a8a286494976113b2c03` |
| [160p Test Suite v0.23](https://github.com/pinobatch/240p-test-mini/releases/download/v0.23/240pee_mb.gba) | `240pee_mb.gba` | `47844f7140738a06f8f3bc09780da3ab095539a250b870f614feed561d9d6f34` |
| [Velipso sound demo cc5918e](https://raw.githubusercontent.com/velipso/gba-sound-demo/cc5918e9d6c298c7464a6815200f7e00f98f15c3/rates.gba) | `rates.gba` | `6a09846312bb96afe122466e8ae45d82fd404bfb84ac935f2456b0ef50900233` |

```powershell
$av = 'C:\GBA\ROM-AV.zip'
dotnet run --project HeadlessTest -c Release --no-build -- --av $av
# Optional alternate run using a local BIOS
dotnet run --project HeadlessTest -c Release --no-build -- --av $av $bios
```

- [Cajun Panda](https://github.com/cajunpanda/gba-audio-test/tree/v1.1.0) (MIT): reference and dual tones, isolated left/right, sweep and steps, descending volume, noise activity, wave playback, tone across all four SOUNDBIAS settings, DirectSound and silence. Three more checks match the author's stereo, PWM and DirectSound screens. For each reference PNG take the center of each 3-by-3 block, retain the high 5 bits of each RGB component and hash the row-major byte triples. Only the resulting hashes are stored in the runner.
- [Velipso](https://github.com/velipso/gba-sound-demo/tree/cc5918e9d6c298c7464a6815200f7e00f98f15c3) (Unlicense): check the 256 Hz and 4096 Hz presets on both channels.
- [Pinobatch](https://github.com/pinobatch/240p-test-mini/tree/v0.23/gba) (GPL): compare all 38,400 pixels of the 160p linearity pattern against the expected 12:4 grid blend, sample both directions of the 32-step gray ramp, and check for a nonblank three-tone sharpness pattern.

The silent runner reads stereo 16-bit PCM at 44,100 Hz. Tone checks use the frequency implied by the integer divider, require RMS of at least 80 and at least 48% of signal power at the expected frequency. Muted channels must have RMS no higher than 2. These checks do not certify analog output quality, every timing edge or full game compatibility. `--self-test` also covers bank switching, FIFO writes, RLE, BitUnPack, priority ties, wrapped windows, brightness and semi-transparent OBJ pixels without a ROM.

## Homebrew sessions

**Four scripted games, 38,300 frames of play, four successful cold restarts.** These are regression tests in HLE mode, separate from mGBA and the hardware ROMs. They check that a game can use its own save after a new boot and that a VB-GBA slot can resume the same execution. They are not measurements against a physical GBA.

| Author and build | Local cartridge name | Main run | Slot at frame | After restarting with only the battery file |
| :--- | :--- | ---: | ---: | :--- |
| griches · Double Maze v1.2.0 | `Double.Maze.gba` | 16,700 | 191 | Level selection shows all 40 completions |
| sudorandom · Bento Block v0.2.3 | `bento-block.gba` | 7,200 | 124 | Continue restores the board at 739 points |
| alexander-lazarov · Paws Off! 0.0.1 | `paws-off.gba` | 7,200 | 395 | Title screen shows a best score of 20 |
| abhuva · Dustline 48e0fa7 | `dustline.gba` | 7,200 | 930 | Continue loads the manually saved position |

Use the original releases from the authors. Dustline is a prototype with a moving release tag. Check the build against the [input traces and SHA-256 fingerprints](../HeadlessTest/SessionTraces.json); the runner rejects a different cartridge before testing. Place the four files together in one directory. From the repository root:

```powershell
dotnet run --project HeadlessTest -c Release -- --sessions C:\GBA\homebrew
```

The runner starts every cartridge from its entry point, renders every frame, and captures stereo PCM without opening a sound device. Input consists only of key presses. In Double Maze, 675 D-pad presses solve the 40 boards without the level-skip button. The tests use a unique directory under `TestResults` and remove it afterwards. They never look for saves beside the games.

1. **Play and save.** Compare the final screen and the complete raw battery file with reference fingerprints recorded in VB-GBA. These particular titles use 32 KiB SRAM. The reported uncapped frame times include emulation, rendering and draining PCM, not the first 60 frames, hash comparisons, disk I/O, Windows display or speaker latency. The performance numbers are informational.
2. **Cold restart.** Load the battery file into a new core, check every byte, run the restart controls, then compare the displayed frame with a previously inspected capture. Screens are hashed as 240 by 160 little-endian 32-bit pixels. Matching a saved buffer alone is not sufficient.
3. **Slot replay.** Restore an earlier slot into another new core and repeat the next 300 frames of input. For each frame, compare the clock, program counter, pixels and PCM against the uninterrupted run. Also compare the serialized state at the end of each replay. The four traces require nonzero PCM. All 1,200 comparisons matched for both video and PCM, and all four replay end states were byte-identical.

For the before/after check we also ran short traces of the same titles with the same checkpoints. The previous core (`45888f1`) matched every video frame but **none** of the 1,200 PCM buffers after reloading. The new core matched all 1,200 buffers. A separate short replay with a local BIOS also matched all 1,200 for both video and PCM. Only the HLE batch uses the full-length gameplay and restart references.

For a separate game, use `--session` with a total frame count and a checkpoint. The optional input string is a comma-separated list of `frame:buttons[:hold]`, with frames starting at 1 and holds defaulting to 3 frames. Masks: A 1, B 2, Select 4, Start 8, Right 16, Left 32, Up 64, Down 128, R 256, L 512. Overlapping holds combine. Use `-` for no input, then optionally append the path to your 16 KiB BIOS.

```powershell
dotnet run --project HeadlessTest -c Release -- --session C:\GBA\mygame.gba 600 150 '75:8,180:1,215:16:40'
```

This example presses Start and A and holds Right for 40 frames. Custom sessions check determinism for up to 300 frames after the checkpoint. They have no reference gameplay or restart image. A battery check is reported as **not exercised** when the game did not write a save. A deterministic result alone does not prove a game is playable.

`--self-test` compares batched HALT against single-clock stepping at timer, sound DMA and LCD boundaries. It also tests interrupted writes, raw save sizes and padding, invalid slots, ROM and firmware mismatch, and a mid-frame restore with changing palette, active sound channels and both DirectSound FIFOs. The cartridge tests below exercise the EEPROM protocol separately from raw file I/O.

## Cartridge clock and EEPROM

These are **two distinct ROMs**, not 19 new ROMs. The baseline was `c8b1156`. The same original binaries were run on the updated core with HLE and a local BIOS (direct entry, no external firmware distributed).

| Diagnostic | Previous build | New build, each firmware mode |
| :--- | :--- | :--- |
| [GBA RTC Test r2](https://github.com/CasualPokePlayer/gba-rtc-test/releases/tag/r2) | “RTC is not present” | Presence check succeeds; all **17 named serial/status tests** display “Passed” |
| [libsavgba v3.3.0 save detector](https://github.com/laqieer/libsavgba/releases/tag/v3.3.0), 512-byte chip | Displays “Size: 8KB” | Displays **“Size: 512B”**, raw 512-byte save matches |
| Same detector, 8-KiB chip | Displays “Size: 8KB” | Displays **“Size: 8KB”**, raw 8-KiB save matches |

Download `RtcTestROM.gba` and `detect-save-type.gba` from the two authors' releases and place them together. Nothing is installed next to those ROMs. The runner verifies their revisions, reads all 17 RTC verdicts, and compares the save detector's rendered screen and the entire raw save against the expected contents. For this generic detector, which has no EEPROM signature, the fixture supplies an EEPROM cartridge with an erased battery image of the specified capacity; the running ROM still has to probe the chip using its own code. No ROM patches or score overrides are used.

```powershell
dotnet run --project HeadlessTest -c Release -- --cartridge-roms C:\GBA\cart-tests
dotnet run --project HeadlessTest -c Release -- --cartridge-roms C:\GBA\cart-tests C:\GBA\my-bios.bin
dotnet run --project HeadlessTest -c Release -- --self-test
```

The external RTC ROM tests the serial interface, **not** the calendar. Separate bus-level checks use a controlled clock for leap day, custom weekday rollover, 12/24-hour readings, invalid dates, time advancing while the emulator is closed and resuming a partially shifted response. A normal play session uses the host clock; only the input replay runner uses an emulated-cycle clock for reproducibility. For EEPROM, the bus checks cover malformed and wrong-width frames, the 4-bit read prefix, the programming busy period, page addressing in both ROM mappings, a fresh save without a seed file, raw byte order and a cold read through DMA3.

Regular play keeps raw battery data and the clock sidecar (`.rtc`) separate; copy both when moving a game. The clock sidecar is tied to the exact ROM. A valid first command selects the EEPROM geometry when no save exists. An existing 512-byte image selects a small chip. An 8-KiB image may come from a previous build that padded a small save: a first 6-bit command selects the small chip without truncating the original file or discarding its tail. Save-state format v2 includes the serial cursor, busy deadline, GPIO pins and clock snapshot. Version 1 and older supported slots still load but cannot supply a peripheral snapshot they never recorded. Keep backups when changing versions.

**Limits:** RTC detection uses the `SIIRTC_V` signature. Alarm, cartridge IRQ and test-mode functions are not emulated. The tests are not a hardware certification or a compatibility score for all games.

## BIOS data decoding

New in the source build **after `vb-gba-hle-rtc`**. SWI 13h decodes 4- or 8-bit Huffman symbols from a prefix tree into word writes. SWIs 16h, 17h and 18h reconstruct differential data with byte writes, paired byte-to-halfword writes, or native halfword writes. These BIOS calls are distinct from the mGBA scored groups.

| Same original diagnostic, direct entry | `vb-gba-hle-rtc` release, HLE | Updated HLE | Local 16-KiB BIOS |
| :--- | ---: | ---: | ---: |
| Huffman 4-bit | 0/8 | 8/8 | 8/8 |
| Huffman 8-bit | 0/8 | 8/8 | 8/8 |
| Diff8, byte writes | 0/8 | 8/8 | 8/8 |
| Diff8, paired writes | 0/8 | 8/8 | 8/8 |
| Diff16, halfword writes | 0/8 | 8/8 | 8/8 |

![Original diagnostic running in the Windows emulator before and after adding the four BIOS services](images/vb-gba-bios-codecs.png)

The guest issues real ARM and Thumb SWIs and checks its own guarded destination buffer. Independently, the host reads that memory at the SWI return, **before** the guest comparison. Inputs include three prefix trees, symbols spanning 32-bit input words, wraparound deltas, work RAM and VRAM destinations, and sources in ROM, internal RAM and external RAM. Padded tails have room for the BIOS's natural write width: Huffman finishes the output word; Diff16 finishes the halfword; the byte-to-halfword filter consumes but does not store an unpaired final byte. Both guard regions must remain unchanged. The table counts **40 distinct fixtures**, not games or separate ROMs.

With an optional local BIOS the runner compares all 16 caller-visible registers and CPSR at return. In both tested WS0 configurations all 40 snapshots matched. At default `WAITCNT=0000`, 35/40 call durations matched exactly (largest difference: 3 emulated CPU clocks); at `0018`, 39/40 matched (largest difference: 1 clock). These are instruction-boundary comparisons with firmware running on the same emulator, **not physical-hardware measurements** or a claim of cycle-exact behavior under contention. Timing differences are reported separately from functional results.

```powershell
dotnet run --project HeadlessTest -c Release -- --bios-codecs
dotnet run --project HeadlessTest -c Release -- --bios-codecs C:\GBA\my-bios.bin
dotnet run --project HeadlessTest -c Release -- --write-codec-rom C:\GBA\bios-codecs.gba
```

The optional export creates a **new** file and refuses to overwrite an existing one. The small MIT-licensed ROM, including its font and guest ARM/Thumb code, is generated from [fixture definitions](../HeadlessTest/BiosCodecChecks.cs) and the [guest program](../HeadlessTest/BiosCodecRom.cs). This revision generates 14,768 bytes with SHA-256 `e16c8afc25240ad32c87089801a7e8c162485699890f1b3e5e1349b7859e4b67`. No proprietary logo or BIOS is embedded; select **direct ROM boot** to run it. Use the `--test-rom` option in the Windows GUI. A `P` or `F` is the guest's verdict for one fixture. The local BIOS itself is never uploaded or needed by CI. Format references: [GBATEK BIOS decompression functions](https://problemkaputt.de/gbatek-bios-decompression-functions.htm) and the [GBA BIOS Reference](https://retrointernals.github.io/gba-bios-reference/swi_13_huffuncomp/).

## Affine backgrounds and sprites

[Windows preview and the optional original Affine Atlas scene](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-affine-preview). The two HLE services in this preview are SWI 0Eh (`BgAffineSet`) and 0Fh (`ObjAffineSet`). BG output includes the 24.8 reference point that maps a chosen display pixel to a texture coordinate. OBJ accepts a byte stride; writing at stride 8 in OAM must not overwrite sprite attributes. The upper byte of the angle selects one of 256 phases. The quarter-wave coefficients are generated mathematically; the emulator does not contain a copy of a BIOS table.

The sweep varies signed and nonuniform scale, wrapped 32-bit origins, off-screen pivots and both endpoints of the unused low angle byte. It includes extreme scales where an intermediate is +32768 but the stored matrix halfword is negative. For each layout the host checks every matrix, guards, unused OAM attributes and return state. A digest of each guarded output sweep is pinned to the result obtained by running a local GBA BIOS on this core.

| 256 angular steps per layout | HLE before (`5003947`) | Updated HLE | Local BIOS |
| :--- | ---: | ---: | ---: |
| Background, ARM, EWRAM to IWRAM | 0/256 | 256/256 | 256/256 |
| Background, Thumb, IWRAM to EWRAM | 0/256 | 256/256 | 256/256 |
| Object, Thumb, packed coefficients in RAM | 0/256 | 256/256 | 256/256 |
| Object, ARM, stride 8 in OAM | 0/256 | 256/256 | 256/256 |

The 1,024 records are **four configurations of 256 phases**, not 1,024 ROMs. The separate memory test calls the guest SWI with zero, one and multiple entries. On the 100 batches exercised, registers, CPSR and call durations matched the local BIOS. This does not establish cycle accuracy on physical hardware or all bus conditions.

The original **Affine Atlas** ROM writes BG2 and OBJ parameters via real guest calls. Press and release **A** to cycle through six poses. The runner captures a full 240 by 160 frame for each pose and compares every pixel against a host-side sampler of the original artwork, **not** a render of the same scene by the emulator. All six match in HLE and local-BIOS modes; none matched in the previous HLE build. In the initial *Orbit* pose the previous build differed at 32,704 pixels. Both the code and the tile art are MIT-licensed; no firmware or proprietary logo is embedded. Use direct entry, not the boot animation.

```powershell
dotnet run --project HeadlessTest -c Release -- --bios-affine
dotnet run --project HeadlessTest -c Release -- --bios-affine C:\GBA\my-bios.bin
dotnet run --project HeadlessTest -c Release -- --write-affine-rom C:\GBA\atlas.gba
```

The generated image is 21,740 bytes (SHA-256 `1281f5172e46778d2210a6104f3c193a590e46f8982fbb58ee27c9fa17d8488d`). Export refuses to overwrite an existing file. Run it in the Windows GUI with `--test-rom`; the distinct matrix sweep and pixel comparison use `--bios-affine`. [Scene generator](../HeadlessTest/AffineSceneRom.cs) · [Reference sampler and sweep](../HeadlessTest/BiosAffineChecks.cs) · [GBATEK rotation/scaling interface](https://problemkaputt.de/gbatek-bios-rotation-scaling-functions.htm).

## Object windows and sprite priority

Source revision **after `vb-gba-affine-preview`**. A sprite in OBJ-window mode contributes coverage, not colour. Opaque mask texels mark the window independently of the visible object. Transparent mask texels can still change the priority of a previously selected sprite without erasing its colour or forced-alpha attribute. The window mask and ordinary objects now use the same OAM sampling path, tile mapping and affine transform. Window texels are not horizontally enlarged by the colour mosaic stage.

| What was measured | Before (`19ae595`) | Updated source |
| :--- | ---: | ---: |
| Vulcalien priority ROM: all four BG, OBJ and mask priority values | 54/64 | 64/64 |
| Vulcalien brightness ROM: both orderings of the two OAM entries | 2/2 | 2/2 |
| Separate bus-level scenes: exact match across a 240×160 frame | 12/20 | 20/20 |

![Real emulator captures of one priority setting before and after the fix](images/vb-gba-obj-window.png)

The **two external ROMs** were published by Vulcalien with [the original priority observation (#2809)](https://github.com/mgba-emu/mgba/issues/2809) and [the brightness comparison (#3258)](https://github.com/mgba-emu/mgba/issues/3258). In the first ROM the runner advances using A presses and checks the actual BG/OAM priority registers on each page. It checks the 16×16 square and a two-pixel border, not a full-screen pass message. The four 4×4 holes are visible in the old HLE capture at `BG 0 / TEST 1 / MASK 0`. The corrected square is solid red (256 red pixels, up from 192). Under the published sprite-buffer rule, the outcome for *each* setting is computed from the priorities; these are not 64 individual physical captures. For the second ROM the runner checks **every pixel** in both orders, including the brightened area outside the smaller 2025 mask. Both ROMs were run with HLE and a local BIOS. The BIOS runs share the emulator's PPU and are not hardware measurements.

The separate **20 analytical scenes** step the PPU on a silent core after configuring VRAM, OAM, palettes and registers via its bus. They cover normal, flipped and doubled affine masks, transparency, 1D odd-base 8-bpp and 2D row wrapping, screen-edge wrapping, two-mask union, rectangle priority, the OBJ-window mosaic exception, late OAM slots, forced versus window-gated alpha, and sprite priority ties. Each expected frame is generated independently of the core's sprite decoder. That revision still used a whole-object scanline estimate. The later [fetch-limit model](#sprite-fetch-limit) handles partial objects; neither test set establishes mid-scanline window-register behavior.

To supply the ROMs yourself, download the archives from the author. Extract **only** the top-level `test.gba` from each, give them the names below, and put them together. No ROM is added to source control or uploaded by CI.

| Source | Runner filename | ROM SHA-256 |
| :--- | :--- | :--- |
| [Priority ZIP](https://github.com/mgba-emu/mgba/files/10573825/test.zip) | `Vulcalien-OBJ-Priority.gba` | `dd54e53372b324fc5c2ab98287045254ff65cc091d305607a6e53898c679a43a` |
| [Brightness ZIP](https://github.com/user-attachments/files/20661726/test.zip) | `Vulcalien-OBJ-Brightness.gba` | `f14b8ed1d41abe785ec6dddaea251daa045f9c26656ba42358c51fa257003819` |

```powershell
dotnet run --project HeadlessTest -c Release -- --obj-windows C:\GBA\window-tests
dotnet run --project HeadlessTest -c Release -- --obj-windows C:\GBA\window-tests C:\GBA\my-bios.bin
dotnet run --project HeadlessTest -c Release -- --window-scenes
```

[Hardware follow-up on transparent vs opaque mask texels](https://codeberg.org/nba-emu/NanoBoyAdvance/issues/275) · [Sprite fetch stages](https://nba-emu.github.io/hw-docs/ppu/sprite.html) · [External ROM runner](../HeadlessTest/WindowChecks.cs) · [Analytical scenes](../HeadlessTest/WindowSceneChecks.cs).

## Sprite fetch limit

**External diagnostic.** [GValiente's Max Sprites report](https://github.com/mgba-emu/mgba/issues/3081) provides the [original ROM](https://github.com/mgba-emu/mgba/files/13465106/max_sprites.zip), [source](https://github.com/GValiente/butano/tree/master/issues/mgba_3081) and a 240×160 comparison image. The author reports that the red object is absent on hardware with 92 reserved OAM slots. The published example image is a comparison renderer's output consistent with that observation, **not a photograph taken by this project**. The runner accepts only the pinned ROM (`bc88e3142a0b78b04710f512e96de623625347f390032418fe24764284088ad2`), checks the selected OAM slot, and compares the entire reserved frame to the [published reference](https://github.com/mgba-emu/mgba/assets/13147012/53ae0e29-5694-4aeb-bd3f-d5428733e8e4). It treats full-strength blue 248 and 255 as the same colour; no spatial differences are tolerated.

| Original Max Sprites (HLE) | Before: blue / red pixels | After: blue / red pixels |
| :--- | ---: | ---: |
| 92 reserved slots | 22,140 / 0 | **22,980 / 0** (reference frame) |
| 0 reserved slots, after pressing A | 22,140 / 0 | **23,700 / 840** (observed; no published hardware image for this page) |

![Both OAM settings captured from the previous and updated Windows builds](images/vb-gba-obj-fetch.png)

The key is then pressed again: the original reference must reappear. Local BIOS and HLE runs use the same PPU, so their agreement is not a second hardware measurement. Neither the ROM nor the published reference image is redistributed. The before/after figure uses our own emulator captures.

**Original diagnostic.** Eighteen workload pages place transparent objects ahead of a red probe and a later green marker (a white mask for the OBJ-window case). The guest changes OAM and display settings on A press/release. An external checker compares all 240 pixels of eight rows on each page. These are analytical slot schedules, not 18 physical captures. The tests include one-beat clipped objects, right-edge overhang, skipped OAM entries, affine matrix setup, doubled fields, 4/8 bpp, HBlank interval free, and a wrapped tall object. The earlier core passed 2/18 limited workloads; the new one passes **18/18**. Both pass all **18 unlimited controls**. For example, with nineteen active 64-pixel regular fillers, 12 probe pixels fit and none of the later marker fits. Changing DISPCNT.bit5 across the previous line's clock 40 produces 12/0/12 visible probe pixels on three adjacent lines; loading a mid-line slot reproduces the complete frame. The sprite-fetch revision kept save-state format v2. The later raster-window preview uses v3 to preserve mid-line history.

**Timing scope.** This is an event-based, per-output-line fetch model, not a cycle-stepped PPU. OAM probes can overlap the first and last drawing slots; the model clips off-left pixels at fetch granularity and does not make unused screen pixels beyond the right edge free. The derived schedule is rebuilt from OAM bands, not serialized. The [NBA fetch-stage notes](https://nba-emu.github.io/hw-docs/ppu/sprite.html) document the two-stage timing. The full/short windows used here are 1,232/964 clocks **including** startup; [GBATEK's overview](https://problemkaputt.de/gbatek-lcd-obj-overview.htm) reports aggregate rendering budgets of 1,210/954, not a detailed bus trace. The exact HBlank-free boundary is still model-dependent, not independently measured by us on a physical GBA. Live OAM or tile edits during individual fetch beats are not reproduced by this change.

```powershell
dotnet run --project HeadlessTest -c Release -- --max-sprites C:\GBA\max_sprites.gba
dotnet run --project HeadlessTest -c Release -- --sprite-fetch
dotnet run --project HeadlessTest -c Release -- --write-sprite-fetch-rom C:\GBA\fetch.gba
```

Append a local 16-KiB BIOS to either test command to compare firmware modes. The optional export creates an original MIT direct-entry diagnostic without a proprietary logo. It never overwrites a file. [External checker](../HeadlessTest/SpriteBudgetChecks.cs) · [Workload generator](../HeadlessTest/SpriteFetchLab.cs).

## Mid-scanline window edges

[Raster Window preview and optional original demo](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-raster-preview). Before this change the renderer sampled the six window registers once per line. It could represent static rectangles but could not extend an open window mid-line, miss an edge already behind the beam, or change the window's layer selection for only the remaining pixels.

The rectangular comparators now keep start/stop flags, including horizontal comparisons at coordinates 240–255 and vertical comparisons during VBlank. A matched stop wins over a simultaneous start. For this timing model horizontal comparisons are at `4*x`, layer permissions at `46+4*x` and the SFX gate at `48+4*x` clocks after the start of the line. An MMIO write first completes the preceding clocks. The deferred renderer records two possible six-bit masks per visible pixel so OBJ coverage can still be resolved from the sprite path. No unbounded write log is retained. WIN0 has priority over WIN1, then OBJ window, then outside; the existing special rule for forced OBJ alpha is preserved.

| Check | Before (`0f29957`) | Raster preview |
| :--- | ---: | ---: |
| Timed bus fixtures, full width of the selected scanlines | 4/21 | **21/21** |
| Window Loom guest frames: live, hold A, release A | 1/3 | **3/3** |
| Differing pixels in the live 240×160 frame | 12,672 | **0** |

The 21 synthetic fixtures include same-clock vs one-clock-late writes, missed horizontal/vertical boundaries, VBlank and hidden X coordinates, byte/halfword/word writes, immediate and HBlank DMA, WIN0/WIN1 switching, OBJ-conditioned masks and a layer vs SFX transition at a single pixel. A separate slot saved between the layer and effect phases restores the expected row, full frame and byte-identical end state. The two firmware modes share this PPU; running the ROM with both is not a second hardware measurement.

**Independent frame check.** The exact same original direct-boot ROM was run in the official [NanoBoyAdvance 1.8.3 Windows release](https://codeberg.org/nba-emu/NanoBoyAdvance/releases/tag/v1.8.3). Native 3× nearest-neighbour captures were sampled at 240×160, with colour correction and LCD ghosting off. All RGB pixels matched VB-GBA at the three checkpoints. The runner checks the independent frame fingerprints as well as a mathematical sampling of the original tile art. The live and held poses differ at 12,672 pixels. Exact per-clock boundary tests are analytical and consistent with the reference [window comparator](https://codeberg.org/nba-emu/NanoBoyAdvance/src/commit/e8482c1efc6cde3f553e8170a51abea71cee426e/src/nba/src/hw/ppu/window.cc) and [layer merger](https://codeberg.org/nba-emu/NanoBoyAdvance/src/commit/e8482c1efc6cde3f553e8170a51abea71cee426e/src/nba/src/hw/ppu/merge.cc); the screenshots alone do not verify those phase offsets on real silicon. That revision does not make palette changes, global BG/OBJ pipeline enables or arbitrary VRAM writes dot-accurate. Later source builds extend the model to [colour-effect coefficients](#mid-line-colour-effects).

**Slots.** V3 stores the current comparator flags, sampled prefix and the collected raster masks. The reader still accepts v1, v2 and previously supported legacy slots. For old formats the past image is reconstructed from the information they actually stored. Genuine mid-line v1 and v2 slots written by earlier binaries were opened in the new core. With A held (the same intended image in all versions), the clock, PC and frame matched on load and after six further frames. Do not expect older executables to accept v3 slots. Back up old slots or use a new slot. In-game raw saves and clock sidecars use their previous formats.

```powershell
dotnet run --project HeadlessTest -c Release -- --raster-windows
dotnet run --project HeadlessTest -c Release -- --raster-windows C:\GBA\my-bios.bin
dotnet run --project HeadlessTest -c Release -- --write-window-loom C:\GBA\window-loom.gba
```

The optional MIT image is 20,512 bytes; SHA-256 `4c53efde9bba9a04094d156559191b4727cdab5fd3292d70a82aa641fec66ebb`. No BIOS, proprietary logo or game assets are embedded. The export refuses to overwrite an existing file. In the Windows UI use `--test-rom` and hold/release **A** to switch the edge. [Guest program and pattern sampler](../HeadlessTest/WindowLoomRom.cs) · [Bus and replay tests](../HeadlessTest/RasterWindowChecks.cs).

## Mid-line colour effects

**Source build after `vb-gba-raster-preview`.** BLDCNT, BLDALPHA and BLDY writes now take effect at the colour stage of the affected pixel. The model uses `48 + 4*x` clocks from line start, the same phase as the window's SFX permission. Writes on that clock affect dot x, one clock later affects the next dot. Each line starts with one baseline; only distinct effective states are stored. Writes falling on the same pending pixel coalesce, including a write that cancels another before sampling. There are at most 239 boundaries and no unbounded write log. Coefficients above 16 saturate. The older first/second target, forced OBJ alpha and 5-bit channel arithmetic are unchanged.

| What was measured | Previous source (`1aefe78`) | Current source |
| :--- | ---: | ---: |
| Timed bus fixtures: target, mode, weight, edge clock, DMA, window gating | 3/20 | **20/20** |
| Complete Prism Bands frames vs analytical VB-GBA colour rule (four inputs plus return to alpha) | 1/5 | **5/5** |
| Differing pixels on the alpha frame vs that rule | 27,404 | **0** |

![Same Prism Bands ROM in the Windows emulator, before and after live coefficient support](images/vb-gba-prism-bands.png)

**Guest method.** The original [Prism Bands ROM](../HeadlessTest/PrismBandsRom.cs) requests repeating HBlank DMA3 with 300 halfwords per line from EWRAM into one fixed colour register. DMA thus continues into the next visible line. The CPU sleeps until VBlank, resets the source and selects alpha, brighten, darken or a flat control according to button input. The host inspects all 38,400 pixels; the guest does not render expected frames into a bitmap. The same functional results were obtained with HLE and a local BIOS. The [bus and replay tests](../HeadlessTest/RasterEffectChecks.cs) also check the first and final visible pixel, an opaque intervening layer, a semitransparent OBJ with SFX disabled, a word changing both mode and weights, byte lane writes and HBlank DMA leaving the preceding line alone.

**Independent comparison and the remaining difference.** We also ran the unmodified ROM in official NanoBoyAdvance 1.8.3 for Windows (nearest, integer scaling, no colour correction or ghosting). This is **not raw RGB parity** for intermediate weights. On this image, VB-GBA retains its 5-bit integer arithmetic; the reference rounds interpolation and carries extra internal green precision. The 1,768 active-area samples with weight exactly 0 or 16 match directly in each pose. Without moving any sample, the same DMA weight sequence and the reference's published colour rule reproduce **every pixel** of its captures. The runner verifies those independent fingerprints separately from the VB-GBA arithmetic. Exact RGB differences between the two emulators were 21,182 pixels (alpha), 24,340 (brighten), 23,198 (darken), and 0 (flat); the maximum component difference was one 5-bit colour level. This shows where the bands land on these ROMs, not how a physical GBA rounds every intermediate colour. Palette writes and live colour-DAC rounding verification on physical hardware remain outside this milestone. [GBATEK colour-effect registers](https://problemkaputt.de/gbatek-lcd-i-o-color-special-effects.htm) · [Independent renderer, v1.8.3](https://codeberg.org/nba-emu/NanoBoyAdvance/src/tag/v1.8.3/src/nba/src/hw/ppu/merge.cpp).

**Slots.** The writer keeps the existing v3 format when all saved rows have a single effective colour-register state. A split row uses v4: the extension stores only the x positions and effective settings of recorded changes. Once a new complete frame needs no splits, saves return to v3. We tested a split mid-line replay, a row with all 239 boundaries, cancellation within a dot, and loading an old state after a split state. A v3 slot generated by the previous Raster Window release loaded in the new build and vice versa; with the flat scene, the two files were byte-identical. The previous release explicitly rejected v4. Keep backups or separate slots if switching versions; normal battery saves and RTC sidecars are unaffected.

```powershell
dotnet run --project HeadlessTest -c Release -- --raster-effects
dotnet run --project HeadlessTest -c Release -- --raster-effects C:\GBA\my-bios.bin
dotnet run --project HeadlessTest -c Release -- --write-prism-rom C:\GBA\prism.gba
```

**Prism Bands** is an original MIT direct-boot test image, 124,204 bytes, SHA-256 `48bae3266d7fb215eb50848aab7784ff97672717c7526e4f7345ad5645e06c28`. The export creates a new file only and contains neither firmware nor a proprietary logo. Use the GUI's `--test-rom` option; no buttons selects alpha, A brightens, B darkens and A+B is the no-effect control. No third-party emulator or reference binary is included in this project.

## Mid-line palette RAM

[Windows Palette Raster preview and optional original Palette Gems ROM](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-palette-preview). Before this change the deferred renderer used one palette snapshot per scanline. When the palette changes during the visible part of a line, the updated renderer now retains the indices of the top and next visible layers until their colour lookup. The top lookup uses `46+4*x`, the second uses `48+4*x` in the current model. The backdrop is BG palette entry zero; mode 4 is indexed (index zero is transparent), while mode 3/5 bitmap colour bypasses PRAM even if bit 15 of the VRAM value is set. Ordinary alpha, forced OBJ alpha and window permissions still decide whether the second colour contributes.

CPU, DMA and HLE word stores to PRAM commit as two halfwords in the charged bus interval. Direct debugger writes remain untimed. Byte writes still duplicate their lane. The sparse per-line journal records effective BGR555 changes by sample phase and palette entry, collapses repeated writes before a sample, and retains raw bit 15 for bus reads. **Scope:** these changes concern the colour seen at write completion. The PRAM bus timing model still does not arbitrate every CPU/DMA access against a data-dependent PPU fetch. This is not cycle-exact PRAM-stall certification. See the [GBA layer-compositing timing notes](https://nba-emu.github.io/hw-docs/ppu/composite.html).

| Measurement | Before (`2e12b5d`) | Palette Raster preview |
| :--- | ---: | ---: |
| Timed bus fixtures, whole selected rows | 5/22 | **22/22** |
| Palette Gems, live / A / B / release | 1/4 | **4/4** |
| Differing pixels on the live frame | 8,150 | **0** |

![Palette Gems before and after mid-line PRAM writes](images/vb-gba-palette-gems.png)

The byte/halfword/word fixtures exercise the two sample phases, even when both layers refer to the same entry, a visible or blended backdrop, both OBJ palette modes, mirrors, a hidden blend partner, indexed/direct bitmaps, first/last dots and HBlank DMA. Separate ARM STR and DMA3 tests sweep four initial clock offsets: the lower halfword reaches exactly one additional dot over the four runs relative to the upper halfword. One dense-line test changes the colour at all 480 sampling opportunities and restores the result. The core keeps the preceding 5-bit colour math; the fractional-blend rounding difference in the Prism Bands report is **not** claimed fixed here.

**Independent frame check.** The guest updates two adjacent palette entries using real IWRAM code, not a series of host-side draws. Its colour-neutral gutters separate the three illuminated panels and keep the scene test independent of single-clock CPU polling jitter. The 22 bus fixtures, not these gutters, check adjacent-dot boundaries. We ran the same ROM in official [NanoBoyAdvance 1.8.3](https://codeberg.org/nba-emu/NanoBoyAdvance/releases/tag/v1.8.3). All 38,400 raw RGB pixels matched VB-GBA in each capture with integer scaling, colour correction and LCD ghosting off. The runner checks both an independent catalogue of expected texels and fingerprints of those captures. Four checkpoints cover three distinct poses. This is an emulator comparison, not a physical console capture.

**Another author's homebrew.** Lifning's [Suzanne VE report and original test ROM](https://github.com/mgba-emu/mgba/issues/1996) document palette copies near HBlank. The original ROM (SHA-256 `6a388b0cc3a6ef3bfa514da710c05523819b168668b67d8bfcd465bf3b957887`) ran headless for 360 frames per firmware mode; reloading at frame 80 matched the next 280 frames for video, PCM, PC and clock. The old core also passed that replay check. It is a determinism test, **not** a verdict on flicker or a reproduction of the author's real-hardware result. The demo is not redistributed, and its flashing footage is not shown.

**Slots.** The writer selects the smallest supported format that can retain the saved frame: v3 for per-line state, v4 for extra colour-effect changes only, v5 for mid-line PRAM changes (v5 can hold both). A v5 checkpoint between the top and lower palette reads restores the expected mixed pixel, the entire frame and a byte-identical end state. Cancelled writes in a phase need no extension. Returning from a v5 slot to an old slot discards the now-inapplicable history. The previous v4 reader explicitly rejects v5; genuine v3 and v4 samples round-tripped between versions and were byte-identical in their tested scenes. Raw battery and RTC files are unaffected. Back up slots or use a separate slot when switching builds.

```powershell
dotnet run --project HeadlessTest -c Release -- --raster-palette
dotnet run --project HeadlessTest -c Release -- --raster-palette C:\GBA\my-bios.bin
dotnet run --project HeadlessTest -c Release -- --write-palette-gems C:\GBA\palette-gems.gba
```

[Original MIT generator](../HeadlessTest/PaletteGemsRom.cs) · [Runner and geometric checks](../HeadlessTest/PaletteRasterChecks.cs). The 42,192-byte guest image has SHA-256 `408b4c66a9fa7b7e8b6a1e09e49960364b3efe839cb72177aed14d827f427b2f`, contains no proprietary logo or firmware and requires direct boot. Hold **A** for a single palette or **B** to exchange the two later colour pairs; release for the live three-colour layout. Export creates a new file only.

## Keypad interrupts and sub-frame input

**Source build after the Palette Raster preview.** The original [Telling LYs? 0.01 by Damian Yerrick](https://github.com/mgba-emu/mgba/issues/2490) waits for keypad interrupts, reads VCOUNT in guest code, and gives its own verdict after all ten keys have been pressed. Its author reports *Pass* on an AGB-001. In VB-GBA `d1e2262`, pressing A changed KEYINPUT to `03FE` but never set IF bit 12; the unmodified ROM remained at its initial prompt. The updated Windows app reaches the actual *Pass* screen with ten keyboard messages delivered to its own window. No ROM patches, VCOUNT overrides or random input delays are used.

| Trace on the same original ROM | Before, HLE / local BIOS | Updated HLE / local BIOS |
| :--- | :--- | :--- |
| One press per key at scanlines `16,83,132,31,101,53,149,67,114,44` | Stuck on the first press | The guest reports those ten scanlines and shows **Pass** |
| Same inputs, always at line 83 | Stuck on the first press | The guest reports ten 83s and shows **Incorrect behavior**, as intended |

These are two input schedules on **one ROM**, not two passing games. The headless trace injects at clock 80 of each explicitly chosen line; this is separate from the Windows frontend clock. The runner checks the arrow position set by the guest and the displayed background against the author's indexed artwork, excluding only the rightmost 8-pixel sprite column. The ROM is zlib-licensed. [Author's archive](https://github.com/mgba-emu/mgba/files/8403149/tellinglys-gba-0.01.zip), ROM SHA-256 `7f20650194f3a24336a26029c77e6d5d9ec851dd2aca2abae050c09c32ea270f`. CI downloads the archive from the author, checks its digest and reads only `tellinglys.gba`; it never uploads the ROM. No physical console or physical XInput pad was measured in this run.

**Core behavior.** KEYINPUT is active low and read only. KEYCNT uses bits 0–9 and 14–15; byte writes update their own lane. The model latches IF bit 12 when the enabled OR/AND comparison changes from false to true, including when software arms an already-held match. Unselected extra keys do not veto an AND chord. Clearing IF while a chord is held does not itself request another interrupt. HALT wake follows IE/IF; taking the IRQ vector also requires IME and an unmasked CPSR. The 35 local fixtures exercise all ten bits, control transitions, wake-up, register masks, state restore and the frontend timeline. The empty-AND truth value and the retrigger policy during overlapping held chords are explicit model choices, not hardware findings from this ROM. Those keypad checks did not cover STOP. The later [Sleep Beacon tests](#stop-and-keypad-wake) exercise its separate clock/wake path. Switch bounce and exact keypad synchronizer latency remain outside these tests.

**Windows input.** Keyboard transitions are timestamped in the UI and consumed only by the emulation thread. XInput is sampled at a nominal 250 Hz while connected, including during frame pacing; actual sampling is subject to Windows scheduling. Keyboard and pad are merged before a transition is queued. The elapsed host interval is replayed at corresponding offsets in the following emulated frame: this intentionally buffers by approximately one host frame, rather than claiming zero lag. A running instruction remains indivisible; batched HALT stops at the next scheduled input. Focus loss clears host holds, and resuming discards stale queued events. Repeated identical states are ignored. At most 512 unsent transitions are retained; an exceptional overload drops the oldest snapshots, not the latest physical state. The host queue is not part of an emulator slot.

**Compatibility.** No new slot section or version is needed. KEYINPUT, IO registers, IF and processor state were already stored. Loading a held, acknowledged chord restores the pins without manufacturing a new edge. External .NET callers that previously accessed the public `KeyState` field directly must rebuild against the new property. Normal in-game saves are unchanged.

```powershell
dotnet run --project HeadlessTest -c Release -- --keypad
dotnet run --project HeadlessTest -c Release -- --keypad-rom C:\GBA\tellinglys.gba
dotnet run --project HeadlessTest -c Release -- --keypad-rom C:\GBA\tellinglys.gba C:\GBA\my-bios.bin
```

[GBATEK keypad registers](https://problemkaputt.de/gbatek-gba-keypad-input.htm) · [GBATEK HALT](https://problemkaputt.de/gbatek-bios-halt-functions.htm) · [Developer discussion of held keys and switch bounce](https://gbadev.net/forum-archive/thread/4/10363.html) · [Test runner](../HeadlessTest/KeypadChecks.cs).

## STOP and keypad wake

[Opt-in Sleep Beacon preview and demo](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-sleep-preview). These tests concern **digital clock gating**, not physical power draw. SWI 02h / CustomHalt with r2 bit 7 clear use HALT (CPU idle, hardware running). SWI 03h / CustomHalt 27h with r2 bit 7 set request STOP. The same rule applies to a BIOS-authorized HALTCNT store. A stopped step cannot execute an instruction, advance a timer, generate new PCM/VBlank or service a queued DMA. STOP is not the host's Pause button: keypad events can still latch IF. The Windows worker sleeps between bounded input polls and preserves the last presented frame instead of spinning toward a VBlank that cannot occur.

| Sleep Beacon, same original guest program | Previous HLE (`0a6d68f`) | Previous local-BIOS path | Updated HLE and local BIOS |
| :--- | :--- | :--- | :--- |
| ARM / Thumb SWI 03h | Returned without a key | Timer 2 incorrectly woke the machine | Both wait for L+R and return with keypad IF set |
| ARM / Thumb SWI 27h, r2=80h | Returned without a key | Timer 2 incorrectly woke the machine | Both wait for L+R and return with keypad IF set |

![Sleep Beacon waiting in STOP and returning with the keypad interrupt](images/vb-gba-sleep-beacon.png)

The program explicitly blanks the LCD, mutes audio, selects an L+R AND chord and uses IME=0. A timer IRQ is enabled in IE as a negative control. The guest checks IF itself, before clearing it. The direct tests exercise pending timer IF before entry, incomplete chords, disabled IE, wake without IRQ vector entry, and a separate IME-enabled guest ISR that acknowledges the request. Single steps and batched polls freeze at the same master clock. A queued DMA leaves its destination untouched until wake. A restored sleeping checkpoint reproduces the full return state byte for byte. The input tests cover both a chord already in the host timeline and one arriving **after** STOP; its release is not consumed before wake arbitration. The UI was also exercised with ordinary Windows key messages: L alone did not wake the ROM; holding R as well did.

Eight ARM/Thumb call configurations (Halt, Stop, CustomHalt 00h and 80h) matched all caller-visible registers, CPSR and measured entry/return cycles **against a local BIOS on the same emulated hardware**, not eight physical measurements. The [public GBA BIOS Reference measurement](https://retrointernals.github.io/gba-bios-reference/swi_03_stop/) reports that the original machine wakes on a button press with keypad IE set and IME clear, leaving keypad IF set. The timers did not count the wall-clock seconds asleep. Its reported 57,314 bracketed cycles are not an oscillator-delay constant and are not used as a time advance in VB-GBA. [GBATEK low-power services](https://problemkaputt.de/gbatek-bios-halt-functions.htm).

**Limits.** The wake filter admits enabled pending keypad, Game Pak and appropriately configured general-purpose SIO requests. Only the keypad was driven in that revision. A later [GPIO test](#link-port-gpio-and-si-wake) drives the serial pin from a second core. No external link cable, cartridge IRQ generator, analogue oscillator warm-up interval or physical controller latency is claimed. This model does not synthesize unstimulated interrupts. Frame-only headless traces need an external wake before a next LCD frame exists.

**Slot compatibility.** A checkpoint saved in STOP needs v6 to keep the clock-off state and the last LCD presentation. Saving an ordinary running/HALT machine still selects v3, v4 or v5 as before. Genuine v3/v4/v5 samples were interchangeable with the previous core and byte-identical in the tested scenarios; the previous reader rejected v6. Older snapshots cannot describe a STOP they never recorded. Back up old slots or use an unused slot when testing this preview. Raw battery saves and RTC sidecars are unchanged.

```powershell
dotnet run --project HeadlessTest -c Release -- --stop
dotnet run --project HeadlessTest -c Release -- --stop C:\GBA\my-bios.bin
dotnet run --project HeadlessTest -c Release -- --write-sleep-rom C:\GBA\sleep.gba
```

The original MIT [guest ROM generator](../HeadlessTest/SleepBeaconRom.cs) and [test runner](../HeadlessTest/StopChecks.cs) need no third-party assets. Export creates a new file only: 13,656 bytes, SHA-256 `e566a58935c416dac476c59ea31bba0b836280233e93c04444c4297b495a2be5`. Launch it using `--test-rom` for direct entry. Press/release A for Stop or B for CustomHalt; hold Select while choosing for Thumb. Wake with L+R; Start returns to the menu.

## Link-port GPIO and SI wake

**Source build after `vb-gba-sleep-preview`.** RCNT general-purpose mode now exposes SC, SD, SI and SO separately, with input pull-ups, four direction bits, output latch readback and serial IF bit 7 on an armed SI falling edge. A rising edge, a held low wire, an already-low input when IRQ is enabled, or a change on SC/SD does not create an SI request. An output reads its own programmed latch. The core treats direction/attachment synchronisation as such, not a new external interrupt. [GBATEK interface](https://problemkaputt.de/gbatek-sio-general-purpose-mode.htm).

The external ROM is the author's unmodified [LinkGPIO_demo v8.0.5](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkGPIO_demo.gba) from [Rodrigo Alfonso's gba-link-connection](https://github.com/afska/gba-link-connection/releases/tag/v8.0.5) (MIT). The runner verifies the 40,704-byte ROM's SHA-256 `4b6db51c35968d3258a252d8d30011472fe16cfccd19dc8fce4b8d8ffefecdf6` and decodes the text actually written by the program to its BG map. The Windows loopback screenshot was also checked against the rendered frame with two observed interrupts. CI fetches the original binary directly and does not redistribute it.

| Check | Result in HLE and with local BIOS |
| :--- | :--- |
| Standalone guest direction/value pages, four pins | **12/12**, up from 0/12 with the old `8000h` readback |
| Loopback | High, falling, second falling and guest counter reset matched |
| Two copies of the original guest | **11/11** observations; rising and held-low states do not increment the ISR counter |
| Peer-driven wake of the Link Beacon fixture | **4/4** ARM/Thumb Stop/CustomHalt paths; guest reads `IF=0080h` |
| Bus/API fixtures | 27 checks including byte lanes, reserved bits, no cable, direction, reverse direction and disconnect |

The sender runs the author's code and changes SO through **its own** RCNT writes. A receiver's local clock stays frozen while a non-waking pin toggles. Lowering SO requests the serial interrupt on the other core even without VBlank; a sleeping guest with serial IE enabled and IME clear then returns from STOP. No host code writes IF to force a pass. The keypad-only Sleep Beacon ROM still exports byte-for-byte identically.

To repeat the experiment after building on Windows:

```powershell
dotnet run --project HeadlessTest -c Release -- --link-gpio C:\GBA\LinkGPIO_demo.gba
dotnet run --project HeadlessTest -c Release -- --link-gpio C:\GBA\LinkGPIO_demo.gba C:\GBA\my-bios.bin
dotnet run --project WinFormsApp1.vbproj -c Release -- --test-gpio-loopback C:\GBA\LinkGPIO_demo.gba
```

In the Windows demo, press **Start** to arm SI interrupts, **Right** to select SO as output, and hold/release **R** to drive it high/low. **Select** clears the guest's counter. Ordinary `--test-rom` remains disconnected. Opening a normal cartridge removes the diagnostic plug.

**Wiring and slots.** `GBACore.GpioLink.Connect(a,b)` defines an in-process four-wire test harness: SO to the other SI in both directions, SC to SC and SD to SD. `Loopback(core)` connects only the two data pins. Attach/detach with the cores quiescent, step both peers on one owner thread, and dispose the connection when done. An edge is delivered at the guest register write, without advancing the other core. There is no claim of cycle-locked concurrent CPUs or electrical contention accuracy; do not infer physical cable wiring from this software harness. Guest latches and IF already reside in existing slots. The lead is external: save both endpoints at the same boundary, restore both, then reconnect; attachment itself generates no edge. The paired replay checks both resulting slots byte-for-byte. **No file-format change.**

**Limits:** these are software tests, not measurements on real consoles, link cables or accessories. The GPIO harness does not shift normal serial data, carry multiplayer packets, or implement UART, JoyBus or a physical transport. For the separate multiplayer mode, see below. The cartridge RTC GPIO is a different device. [Core](../Core/GBACore.LinkGpio.vb) · [Runner](../HeadlessTest/LinkGpioChecks.cs).

## Two-player local multiplayer

VB-GBA connects two independent guest CPUs in one Windows process. The cable exposes the multiplayer data registers, cable role, ready/busy status, ID and optional serial interrupt on each end. The parent starts the exchange; a child can set Start but must wait for the parent. Empty slots 2 and 3 read `FFFFh`. A 16-bit `0000h` or `FFFFh` is legal payload; only the guest application may reserve values for its protocol.

| What ran | HLE | Local 16 KiB BIOS |
| :--- | :--- | :--- |
| Two copies of **LinkCable_basic v8.0.5**, checking both screens, IDs and separate inputs | 4/4 | 4/4 |
| Two copies of **LinkRawCable_demo**, child starts first | Polling and IRQ-driven modes passed | Both passed |
| Halted-CPU bus checks: four baud settings, last clock, send latching, independently enabled IRQs, unused slots | 4/4 reference deadlines | 4/4 reference deadlines |

**Before/after:** the preceding GPIO-only build (`98b59e4`) displayed `Waiting...` on both screens for all four inputs, with either firmware choice. With the multiplayer connection, P1 (ID 0) pressing A and P2 (ID 1) pressing B produce `(0, 2)` on P1 and `(1, 0)` on P2. Chords and key releases also change the remote guest's own display. In the raw demo the child then stays busy alone for ten guest frames; a single parent request delivers `[1,1,65535,65535]` to both guest programs. The async path exercises their serial interrupt handlers; the polling path does not rely on those handlers to detect completion.

**Try it.** Open **File → Multiplayer locale (2 GBA)…**. Choose two compatible ROMs, or select the same ROM twice. The menu uses HLE. From PowerShell, after extracting the preview, use:

```powershell
.\WinFormsApp1.exe --local-multiplayer C:\GBA\LinkCable_basic.gba C:\GBA\LinkCable_basic.gba
.\HeadlessTest.exe --multiplayer C:\GBA\link-tests
```

Either command may take a final path to your own 16 KiB BIOS; both direct-boot the cartridges. For the runner place `LinkCable_basic.gba` and `LinkRawCable_demo.gba` together in the input directory. No BIOS or ROM is included in the preview.

| Control | P1 (parent) | P2 (child) |
| :--- | :--- | :--- |
| D-pad | Arrow keys | W/A/S/D |
| A / B | Z / X | J / K |
| L / R | C / V | U / I |
| Start / Select | Enter / Backspace | P / O |

**Original test inputs:** Rodrigo Alfonso's [LinkCable_basic v8.0.5](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkCable_basic.gba) (`5bf4d103898ac37105787973aaea4e2b5a62973875bcd0edba4658785cd5525b`) and the [raw ROM attached by the author](https://github.com/mgba-emu/mgba/files/13896875/LinkRawCable_demo.zip) to [the child-start hardware report](https://github.com/mgba-emu/mgba/issues/3110) (extracted ROM `34de89adb5a5c3bae1bd49e8d9eb99e00a88e4af59d8427c39eb3d425f9db574`). The runner verifies the binaries and decodes the text they actually wrote to BG memory. The Windows capture shows the actual two viewports. The upstream hardware observation motivated the test; our results are emulator runs, not new hardware measurements.

**Limits:** the [core](../Core/GBACore.Multiplayer.vb) samples the two send words at the parent's start and publishes the results together at completion. With two participants, the four baud settings use 63,427 / 16,241 / 10,998 / 5,755 ARM clocks respectively, from the [mGBA timing table](https://github.com/mgba-emu/mgba/blob/1eb130a28bd951b8e90ddc77a919f3aa84852d8b/src/gba/sio.c). This is a packet-level model, not bit-by-bit pin timing or visibility of individual words while busy. The scheduler advances the less-advanced core; instructions and DMA are indivisible. Leaving multiplayer mode during a transfer cancels it without a completion IRQ. The [runner](../HeadlessTest/MultiplayerChecks.cs) also checks an unready child, recovery after switching modes and a frozen STOP peer. That two-player release has no network, four-player, single-cart download or commercial-title validation. For the later three/four-seat 16-bit mode see [group multiplayer](#three-and-four-player-multiplayer). The separate [normal serial cable](#normal-serial-link) is not the 16-bit multiplayer transport. The earlier link previews used only a keyboard for paired play. The [Link Gamepads preview](#two-controllers-in-local-multiplayer) also accepts two Xbox-compatible controllers. The first two link previews were muted; the [stereo preview](#local-stereo-and-link-duet) adds host audio. It does not use battery files or individual save slots; saving or loading only one endpoint, rebooting or swapping cartridges/firmware while linked is rejected. The first Local Link preview has no paired checkpoint command. The standalone slot format is unchanged.

## Two-player checkpoints

In the [Link Checkpoints preview](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-link-states-preview), choose **Salva coppia… (F5)** in the local two-player window. To return, open the same P1 and P2 cartridges in the same seats and use **Apri coppia… (F9)**. The ROMs may be different from each other; each must match its saved seat, including its firmware. Choose **Pausa / Riprendi (F8)** to inspect a restored screen before either game advances. Opening a file dialog suspends emulation and closing it preserves the prior run/pause state.

![Actual Windows pair after reopening a saved checkpoint while paused: both screens retain the pre-save buttons and the counter is restored.](images/vb-gba-local-checkpoint.png)

A `VBGAPAIR` v1 file holds two ordinary state payloads, both last-displayed frames, and the shared serial transaction. It preserves separately the words sampled at transfer start and the current SEND registers, the remaining clocks on each participant, the two CPU instruction overruns and the completed-transfer count. Restore does not send another start or interrupt. Both endpoint records and the cable state are checked before either live game is updated. Replacing an existing checkpoint uses one file rename; failure to replace a locked destination leaves its previous contents untouched. No ROM, BIOS or audio output queue is stored in the file. Cartridge backup RAM is included as part of the emulated machine, but no raw battery or RTC sidecar on disk is read or written by the paired window.

| Check | Observed result |
| :--- | :--- |
| Child armed; both in flight with later SEND writes; pending IRQ after completion; parent alone while child is in STOP; one CPU already past its deadline | **5/5**: re-saving immediately, and again after continuing, matched the uninterrupted file byte-for-byte |
| LinkCable_basic v8.0.5 with independent buttons; LinkRawCable_demo with a child waiting in async mode | **97 paired frames** (24 basic, 73 raw) in HLE and again with local BIOS. Each frame compares both PCs, clocks, SIOCNT, IF, two receive registers, framebuffer and PCM. Both final checkpoint files and the expected guest replies match |
| Corrupt/truncated file, a single-player slot, a wrong second ROM or BIOS | Rejected; the two live games still serialize identically to before the attempt |
| Windows UI | Changed both guest screens after saving; reloaded while paused. Both restored screen regions matched the originals pixel-for-pixel |

Run `HeadlessTest.exe --multiplayer-state C:\GBA\link-tests [path-to-your-BIOS]` with the same two unmodified inputs listed above. The [runner](../HeadlessTest/MultiplayerStateChecks.cs) compares fresh core instances against the originals, including an exchange completed exactly one clock after the checkpoint. These are deterministic emulator replay checks, not measurements of physical hardware. The `.gbalink` format is distinct from ordinary slots (v1–v6) and is not readable by the previous multiplayer build. It is for the two-player, local packet mode only. [Pair codec](../Core/GBACore.MultiplayerState.vb).

## Local stereo and Link Duet

The two-player window sends one stereo mix to Windows. **F6** or the **Audio** menu selects **Entrambi** (each guest at half gain), **Solo P1**, **Solo P2** (one guest at full gain), or **Muto**. These are listening controls, not GBA buttons. The desktop audio setting chooses the initial mode and the configured volume scales the mix. If an output device cannot open, both games continue; choosing an audio mode again retries the device. The standalone player and both checkpoint formats are unchanged.

![Two actual Windows viewports running Link Duet. Each cartridge has identified its seat, plays a different note and displays SYNC after reading both receive registers.](images/vb-gba-link-duet.png)

**The original diagnostic:** load the same [Link Duet cartridge](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/download/vb-gba-link-audio-preview/VB-GBA-Link-Duet.gba) as P1 and P2. The ARM program reads its cable role, sets up pulse channel 2, and exchanges `A110h` and `B220h` through the multiplayer data registers. P1 deliberately routes 256 Hz left, P2 routes 512 Hz right: the mixer itself does **not** assign speakers to players. Each guest responds to its own A (up one octave) and B (rest). The [3.15-second WAV](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/download/vb-gba-link-audio-preview/VB-GBA-Link-Duet-stereo.wav) is actual 44.1 kHz, signed 16-bit stereo from this emulator, not a recording of room speakers. It contains the base notes, then P1 playing an octave up while P2 rests, then the reverse. [Cartridge source](../HeadlessTest/LinkDuetRom.cs).

| What ran | Observed result |
| :--- | :--- |
| Mixed, P1, P2, mute; asymmetric stereo signals and two PWM settings | All **4/4** modes matched **5,632 stereo frames each** against the APUs’ normal pre-device PCM at 75% volume |
| STOP, wake and PSG master off | The stopped or disabled sound source leaves silence on its side; the other voice continues. A keypad wake brings the sleeping guest back onto the common timeline |
| Route change, pause, close, underrun and overflow | An old reader returns silence and cannot consume the new output. Empty reads zero-fill, including partial frames. A slow consumer cannot grow the FIFO beyond 8,192 stereo frames |
| Mid-session rewind | The discarded future does not play. With the same subsequent guest clocks, PCM matched byte-for-byte even when the replay used irregular scheduling intervals |
| Two running copies of Link Duet | Actual guest words/roles verified. Frequency from zero crossings: base 256/512 Hz, octaves 512/1,024 Hz; the opposite channel went quiet. HLE and a local BIOS both passed |

Reproduce without a sound card on Windows (no BIOS required):

```powershell
.\HeadlessTest.exe --link-audio
.\HeadlessTest.exe --link-audio C:\GBA\my-bios.bin
.\HeadlessTest.exe --write-link-duet C:\GBA\link-duet.gba
.\HeadlessTest.exe --write-link-duet-wav C:\GBA\link-duet.wav
```

The two export commands require new filenames. To try the visual example, open the generated cartridge in both seats. In the Windows test all four routes were selected using F6, then both viewports were changed, paused and restored through a native file dialog. Audio restarted after resuming.

**Scope:** the [host mixer](../Core/APU/LocalLinkAudio.vb) references the cable's clock and delays publication by the longest PWM interval (512 GBA clocks). It neither drains the ordinary APU buffers nor adds audio to a checkpoint. Reopening a checkpoint clears presentation audio, not the restored mixer phase. The two-player window resets its single [NAudio WaveOutEvent](https://github.com/naudio/NAudio/blob/v2.3.0/NAudio.WinMM/WaveOutEvent.cs) on pause or an output change. The bounded buffer prioritises recent audio when the host is slow; the tests do not measure Windows driver latency, acoustic output, glitch-free playback on all machines or real GBA analogue fidelity. These are not additional hardware-ROM scores. [Runner](../HeadlessTest/LinkAudioChecks.cs).

## Two controllers in local multiplayer

The **Controller** menu lists the four Windows XInput slots as **Pad 1–4**. The two carts have separate assignments. By default P1 listens to slot 1 and P2 to slot 2 (native XInput indices 0 and 1). A seat can instead use only the keyboard. Selecting a slot already in use exchanges the two assignments; **F7** does the same without a menu. Neither action changes the cable role, guest player IDs or the two sets of keyboard bindings. Unplugging one controller doesn't move the other player. Assignments last for this paired window; checkpoints do not store or restore host devices.

![Windows guest screens with no controllers detected: P1 has been assigned the absent second slot, P2 is keyboard-only, and both ROMs report the other player's keyboard input.](images/vb-gba-local-gamepads.png)

| Xbox-compatible controller | GBA |
| :--- | :--- |
| D-pad or left stick | Up / down / left / right; each axis must pass ±16,000 |
| A; B or X | A; B |
| Back (View); Start (Menu) | Select; Start |
| LB; RB | L; R |

Keyboard and pad holds are combined **per seat**. Releasing one source doesn't cancel a hold from the other. After a reconnect, reassignment, focus change or modal dialog, the controller must return to neutral on its mapped controls before another press is accepted. This prevents a held Start or a shoulder chord from reaching the wrong game. No gamepad samples are delivered in the background. While the paired window is running, connected pads are polled on UI ticks; absent assigned slots are retried once a second. Opening the menu reads all four slots for display without delivering those samples. This is not a hardware latency measurement.

**Measured on Windows:** the same checks ran with HLE and a local 16 KiB BIOS. Deterministic samples at the native-reader boundary exercised every digital button mask (65,536) and 81 stick positions, including thresholds and signed endpoints. Two copies of Rodrigo Alfonso's original **LinkCable_basic v8.0.5** reported the correct local and remote inputs and their original IDs in **15/15 paired-screen cases**. These include disconnect with a key held, reconnect without release, occupied-slot swap, keyboard-only play, focus changes and checkpoint restore. With two Sleep Beacon guests, splitting LB/RB across players woke neither CPU. A fresh LB+RB on one seat woke only that GBA; a held reconnect did not wake the other.

The Windows menu, slot selection/swap and the keyboard fallback were also exercised in the actual frontend. **No physical controller was detected on the test PC**, so this is not a physical hot-plug, USB/Bluetooth or latency certification. There is no rumble, generic DirectInput/HID binding, per-button remapping or persistent physical-device identifier. Windows can assign a different XInput slot after a device change; use the menu to select it.

```powershell
.\HeadlessTest.exe --gamepad-status
.\HeadlessTest.exe --link-gamepads C:\GBA\link-tests
.\HeadlessTest.exe --link-gamepads C:\GBA\link-tests C:\GBA\my-bios.bin
```

The first command reports real, instantaneous Windows API/slot availability without a ROM. The others need the author's pinned [LinkCable_basic ROM](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkCable_basic.gba) in the directory, but no controller. [Native reader](../UI/WindowsGamepads.vb) · [Seat assignment](../UI/LocalPlayerInput.vb) · [Runner](../HeadlessTest/LinkGamepadChecks.cs) · [Microsoft's XInputGetState](https://learn.microsoft.com/en-us/windows/win32/api/xinput/nf-xinput-xinputgetstate).

## Normal serial link

**Choose the cable that the software expects.** The normal serial window (**File → Cavo seriale normale (8/32 bit)…**) models two local endpoints with crossed SO/SI and a shared clock. It is **not** the 16-bit multiplayer cable or an external hardware adapter. Either unit can select the internal clock; the other waits for external edges. While idle, the remote SO level can be read on SI for the guest's software handshake. Falling edges present the two transmit MSBs; rising edges sample both pins before either register changes. Each unit can raise its own serial IRQ on its last bit. At the emulated ARM clock, one bit takes 64 clocks on the slow setting or 8 on the fast one. These are logical transfer clocks; guest execution still advances at instruction/DMA boundaries.

![Original LinkSPI demo running twice in the normal serial window. The clock owner sends 577 and receives 408; the other unit sends 408 and receives 577.](images/vb-gba-normal-serial.png)

| Test | HLE and local 16 KiB BIOS |
| :--- | :--- |
| Two copies of the original demo, polling with the SI handshake, both word sizes and clock settings | **4/4**; on the previous build `d7f5216` neither game got past `Waiting...` (**0/4**). In 32-bit mode the guests exchanged 577 and 408; in 8-bit mode they received the low bytes, 65 and 152 respectively |
| Demo's own interrupt handler, including external-first and internal waiting for SI | **2/2**. Both games showed `<< 1`; restoring the waiting pair and repeating the inputs produced identical final pair files |
| Register and pin fixtures with halted CPUs | **160/160** clock edges; partial receive data, polarity, Busy, final bit and separately enabled IF checked. Four 8-bit master requests can clock one 32-bit external word. Cancelling, an unarmed peer and a sleeping peer were also checked |
| Checkpoint and replay | **4/4**: externally armed, clock low with a bit already driven, clock high after a partial word, and finished with IRQ pending. Both the immediately re-saved file and the continued result matched byte-for-byte |

**To reproduce:** use the unmodified [LinkSPI_demo v8.0.5](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkSPI_demo.gba) (37,680 bytes, SHA-256 `928697269d5783b3f6572f12ef57888adb66a94c02dc08bfcb3246b49c4a881f`). Its [source and controls](https://github.com/afska/gba-link-connection/blob/v8.0.5/examples/LinkSPI_demo/src/main.cpp) belong to Rodrigo Alfonso's gba-link-connection. The runner reads the text that each original guest actually wrote to its BG map. CI downloads the fingerprinted input; the release does not redistribute it.

```powershell
.\WinFormsApp1.exe --local-serial C:\GBA\LinkSPI_demo.gba C:\GBA\LinkSPI_demo.gba
.\HeadlessTest.exe --normal-serial C:\GBA\LinkSPI_demo.gba
.\HeadlessTest.exe --normal-serial C:\GBA\LinkSPI_demo.gba C:\GBA\my-bios.bin
```

In the default 32-bit polling example, use **O** on P2 (Select: external), then **X + Enter** on P1 (B + Start: internal slow clock with wait mode). The demo also offers Up at activation for 8 bits, Right instead of Start for the fast setting, and A at activation for async. F5/F9 save and reopen both guests, as in the other two-player windows. Normal-mode pair files are **VBGAPAIR v2** so that the clock owner, half-period, pending edge, both output levels and partial word counts survive a rewind. Multiplayer-mode pair files still use **v1**. Loading into the wrong cable type is rejected before either game changes. Solo slots are unchanged; older builds cannot load v2.

**Limits:** this models one internal clock owner and local digital edges, not electrical contention between two clock drivers, cable propagation, physical accessory protocols, hardware bridges or network play. One-way daisy chains using a physical multiplayer cable are a different topology. The fast setting is included as a digital fixture, not a claim of reliable 2 MHz between physical consoles. No physical cable or commercial title was tested. [GBATEK normal SIO](https://problemkaputt.de/gbatek-sio-normal-mode.htm) · [Core](../Core/GBACore.NormalSerial.vb) · [Checks](../HeadlessTest/NormalSerialChecks.cs).

## Local UART and Postcard

**File → Cavo UART locale…** connects two independent emulated UARTs. Neither guest owns the other's clock. The receiver detects a falling start edge and samples data at the centres of its own baud intervals. Each stream has a start bit, 7 or 8 data bits (least significant first), optional even/odd parity, and one stop bit. SO/SI and the active-low flow-control pins are crossed. The earlier normal serial cable and 16-bit multiplayer cable are separate choices.

![Actual Windows session: Postcard matched the exact reply and the unmodified receiver displays HELLO UART and GBA MAIL.](images/vb-gba-uart-postcard.png)

**Guest experiment.** Load the [original Postcard cartridge](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/download/vb-gba-uart-postcard-preview/VB-GBA-UART-Postcard.gba) on P1 and the author's [unmodified LinkUART_demo v8.0.5](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkUART_demo.gba) on P2 (35,616 bytes, SHA-256 `8ea65b450c8a1b0598395ea634413eab56856984cf8743f61a7563ceba7ed50a`). Tap **P** on P2 to start listening. P1's **Z** sends `HELLO UART`; **X** sends `GBA MAIL`. Each ends in a newline. Four additional empty lines are intentional: LinkUART reads one byte per interrupt, a partially filled RX FIFO does not time out, and the demo ignores empty lines. The demo displays the text and queues its own reply. Postcard reads and compares all seven bytes of `>> gba\n`; the host never writes an answer into guest memory. The sender and receiver can trade seats. Two copies of the listener on their own simply wait.

| What ran | Observed result with HLE and with a local BIOS |
| :--- | :--- |
| Four baud rates (9,600 / 38,400 / 57,600 / 115,200), two word lengths, three parity selections | **24/24** full-duplex configurations; pins, bit order, independent IRQ enables, sampling time and end-of-character time matched the register fixtures |
| Buffers and CTS | Four transmit FIFO bytes in addition to the active character, four receive slots. A full receiver stalls a CTS-aware sender; a blind overrun drops the incoming byte and retains the unread bytes in order |
| Receive errors and power | Parity, framing and a deliberately mismatched baud setting set the error flag. A status read clears it; debugger inspection does not. Switching mode cancels the partial transfer; UART traffic alone does not wake a stopped CPU |
| Real sender/receiver programs | **2/2 seat orders**. Both lines appeared on the published demo and both replies were `3E 3E 20 67 62 61 0A` |
| Checkpoint replay | **4/4 phases**: CTS-blocked send queue, both characters in flight, received stop bit before TX finishes, and unread FIFO data/pending IRQ. Re-saving immediately and after continuing gave byte-identical pair files |

The TX-full/RX-empty flags describe the hardware queues, not Windows buffers. In FIFO mode the TX interrupt signals a FIFO becoming empty and RX signals a full FIFO; in direct mode completion of a character causes the corresponding interrupt. Errors can also request an interrupt. There is no idle IRQ generator. Fractional baud deadlines are retained between bits. This is a logical local link, **not** a COM/USB bridge, electrical-level or physical hardware timing certification, or a commercial-title compatibility claim. CPU instructions and DMA remain indivisible. Specification references: AGB Programming Manual, “UART Communication Functions”, pp. 143–148, and [GBATEK UART](https://problemkaputt.de/gbatek-sio-uart-mode.htm).

```powershell
.\HeadlessTest.exe --write-uart-postcard C:\GBA\my-postcard.gba
.\WinFormsApp1.exe --local-uart C:\GBA\my-postcard.gba C:\GBA\LinkUART_demo.gba
.\HeadlessTest.exe --uart C:\GBA\LinkUART_demo.gba
.\HeadlessTest.exe --uart C:\GBA\LinkUART_demo.gba C:\GBA\my-bios.bin
```

The export requires a new filename. F5/F9 on this cable write/read **VBGAPAIR v3**, including both FIFO pairs, transmit bit, receive sample phase and fractional deadlines. Legacy 16-bit multiplayer still uses v1 and normal serial uses v2; a cable mismatch is rejected before either game changes. Solo slots are unchanged. The Windows ZIP contains neither ROM nor BIOS. Postcard is a separate original MIT-licensed demo; obtain the other test cartridge from its author. [UART implementation](../Core/GBACore.Uart.vb) · [Checkpoint codec](../Core/GBACore.UartState.vb) · [Original cartridge](../HeadlessTest/UartPostcardRom.cs) · [Runner](../HeadlessTest/UartChecks.cs).

## Local JoyBus host

Open **File → Host JoyBus locale…** and choose one GBA ROM. The window is the master; the unmodified guest enables JoyBus by selecting `RCNT[15:14] = 11`. Unlike the two-GBA cable modes, there is no second CPU and no implicit clocking or polling by the host. Commands are processed atomically between guest steps, on the same thread. They are not a simulation of the serial waveform. The window is silent and does not open the game's battery saves.

| Panel command | Request bytes | Reply bytes and guest event |
| :--- | :--- | :--- |
| **Stato** | `00` | `00 04` (GBA type) and status. No completion flag or serial IRQ |
| **Invia** | `15` and 4 bytes, least significant byte first | Latest word in `JOY_RECV`, status returned; receive-complete event |
| **Leggi** | `14` | 4 bytes from `JOY_TRANS` and the pre-consumption status; send-complete event |
| **Reset bus** | `FF` | GBA type and status; reset event/optional IRQ. The cartridge is not restarted |

For the mailbox flags this implementation follows the [mGBA GBA-side command handler](https://github.com/mgba-emu/mgba/blob/1eb130a28bd951b8e90ddc77a919f3aa84852d8b/src/gba/sio.c) and its [register definitions](https://github.com/mgba-emu/mgba/blob/1eb130a28bd951b8e90ddc77a919f3aa84852d8b/include/mgba/internal/gba/sio.h): `02h` is an unread host word, `08h` is a guest transmit word waiting to be read. Early descriptions differ on these bit assignments; we have not measured them on a physical GBA. The guest can write the two general-purpose status bits independently. Reading `JOY_RECV` acknowledges unread status, not the completion flag or IF; a debugger peek is non-consuming. The completion flags in `JOYCNT` are write-one-to-clear. Its IRQ-enable bit gates reset, receive and transmit requests; a status poll does not generate an interrupt.

![An actual Windows JoyBus panel: both host words appear on the GBA, and the host's third read returns 1025 after the guest staged its button-generated values.](images/vb-gba-joybus-host.png)

**External test:** [LinkCube_demo v8.0.5](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkCube_demo.gba) by Rodrigo Alfonso, 37,180 bytes, SHA-256 `e2717b49f3b886b6e5b3ef2d346e8ecd5d535c4378750c00feb05cc82057e815`. The checker reads the BG text produced by the original program. The program queues button-generated words in software: its send-complete ISR loads the *next* word only after the host has read the current latch. That is why a first, priming read returns zero. This is guest behaviour, not a special case keyed to the ROM.

| Verified on Windows, in HLE and again with a local BIOS | Result |
| :--- | :--- |
| All four host commands, exact bytes, GP bits, byte/halfword/word lanes, independent W1C and serial IF | **4/4** commands; latest RX replaces a previously unread word; repeated host reads retain the TX latch |
| Live LinkCube host writes | **4/4** guest-displayed values: `12345678h`, `89ABCDEFh`, zero and `FFFFFFFFh`, in order |
| Guest-origin words and reset | A followed by L queues `1` and `1025`; reads return `0`, `1`, `1025`. Reset shows the ROM's `!RESET!` notice, clears its counter/queue and does not erase the list on its screen. Its B button clears the list |
| Power and isolation | An enabled event releases HALT with IME clear. A stopped or wrong-mode endpoint doesn't answer; malformed known packets leave state unchanged. Attaching a competing cable is rejected |
| Single-core state replay | **3/3**: an unread host word before its IRQ handler, a staged guest word, and a host read before the guest's send-complete handler. Both the immediate and continued state files match independent, freshly booted instances byte-for-byte |

F5/F9 save and load a diagnostic `.gbajoy` file using the **existing single-core state format**. The extension keeps these manual saves distinct from the normal game slots. Pause with F8 to inspect an event before the guest services it. The external host log isn't part of cartridge state; successful restore clears it and never resends its commands. In the Windows UI check, the restored LCD matched the pre-reset display pixel-for-pixel. The 16-bit multiplayer, normal serial and UART pair formats remain untouched.

```powershell
.\WinFormsApp1.exe --joybus-host C:\GBA\LinkCube_demo.gba
.\HeadlessTest.exe --joybus C:\GBA\LinkCube_demo.gba
.\HeadlessTest.exe --joybus C:\GBA\LinkCube_demo.gba C:\GBA\my-bios.bin
```

The command-line panel also accepts a final path to a local 16 KiB BIOS. These are direct-entry, local mailbox tests. No GameCube game, BIOS or third-party ROM is distributed. No physical adapter, bit timing, console boot protocol, Dolphin network link or commercial-game compatibility is claimed. [GBATEK JoyBus commands](https://problemkaputt.de/gbatek-sio-joy-bus-mode.htm) · [Core](../Core/GBACore.JoyBus.vb) · [Panel](../UI/JoyBusForm.vb) · [Runner](../HeadlessTest/JoyBusChecks.cs).

## Three and four player multiplayer

Choose **File → Multiplayer locale (3 o 4 GBA)**, then three or four players. Each seat runs a real ROM, not a copy of another screen. The menu lets you choose the same cartridge repeatedly or different compatible cartridges. From PowerShell, after extracting the [Group Link preview](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-group-link-preview):

```powershell
.\WinFormsApp1.exe --local-group 4 C:\GBA\LinkCable_basic.gba
.\WinFormsApp1.exe --local-group 3 C:\GBA\one.gba C:\GBA\two.gba C:\GBA\three.gba --bios C:\GBA\my-bios.bin
.\HeadlessTest.exe --multiplayer-group C:\GBA\link-tests
```

A single ROM argument is shared only as a boot **filename**: each seat gets its own CPU, RAM, IO, cartridge backup memory, APU and framebuffer. Supply exactly three or four ROM arguments for independent cartridges. The runner accepts a final optional path to your own 16 KiB BIOS. No ROMs or BIOS are included. It uses the [original LinkCable_basic v8.0.5](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkCable_basic.gba) and the author's [LinkRawCable_demo attachment](https://github.com/mgba-emu/mgba/files/13896875/LinkRawCable_demo.zip), with the same verified digests as the two-player checks.

| Keyboard | Directions (up / left / down / right) | A / B | L / R | Start / Select |
| :--- | :--- | :--- | :--- | :--- |
| P1 | Arrow keys | Z / X | C / V | Enter / Backspace |
| P2 | W / A / S / D | J / K | U / I | P / O |
| P3 | T / F / G / H | Y / N | E / M | B / R |
| P4 | 8 / 4 / 2 / 6, number row | 1 / 3 | 7 / 9 | 0 / 5 |

The Controller menu can assign any of four XInput slots or just the keyboard to a seat. Choosing an occupied slot exchanges just those assignments; F7 rotates the pad assignments without moving a cartridge or its keyboard bindings. F6 cycles the stereo mix, each available seat at full gain, and mute. The mix divides the sum by the number of seats and preserves the left/right orientation of each GBA. F8 pauses all seats. These sessions remain temporary unless you explicitly choose the newer [cartridge archive](#linked-cartridge-progress); normal single-player battery files are never opened by the multiplayer window.

![Actual four-player Windows run of LinkCable_basic: local buttons 1, 2, 4 and 8. Each guest's self entry is zero in this demo's remote-input list.](images/vb-gba-four-player.png)

| Test | Observed with HLE and with a local BIOS |
| :--- | :--- |
| LinkCable_basic, idle, simultaneous buttons, independent chords and release | **12/12** three-player and **16/16** four-player guest screens matched count, ID, local keys and each remote key value |
| LinkRawCable_demo | With three and four cartridges, children armed first and waited. Polling and IRQ-driven modes each completed one packet. The three-seat ROMs displayed `[1,1,1,65535]`; all four-seat ROMs displayed `[1,1,1,1]` with distinct IDs |
| Register fixtures | **16/16** combinations of four rates and one to four consecutive active seats, no early IRQ, per-seat IRQ enables, latched sends and empty `FFFFh` slots. A gap is not skipped; a late join does not alter an in-flight packet |
| Rewind | **5/5** state phases, including P3 already past its deadline and a stopped P2. **18/18** four-screen frames of real guest replay matched PCs, clocks, LCD, PCM and all receive registers. The final group files were byte-identical |
| Input and sound | Four synthetic XInput slots, an occupied-slot swap, keyboard-only, disconnect and focus loss. All **11/11** three/four-player mix, solo and mute selections matched independent per-APU PCM streams |

**Group checkpoints:** F5/F9 use one `.gbagroup` file with all ROM/firmware identities in seat order, last-displayed LCDs, the shared cable's sampled send words, scheduler leads, outstanding deadlines and packet count. Every seat is validated before any live seat is updated. A wrong fourth ROM, wrong seat count, truncation or damaged data is rejected. Between guest steps, partial solo or two-seat saves of a live group are also rejected. The older solo and two-player files are not group checkpoints; the two-player v1 multiplayer, v2 normal serial and v3 UART codecs remain in place. In the actual Windows test, the four restored LCDs matched their respective pre-save captures pixel-for-pixel.

**Accuracy boundary:** local 16-bit packet mode only. Results are published together when all participating cores reach the deadline; this is not individual bit timing or physical cable/hot-plug validation. The scheduler advances the least-advanced seat, with indivisible CPU instructions and DMA. A stopped endpoint does not accumulate guest cycles. A parent start samples the consecutive ready prefix; if an active member leaves its mode, that transfer is cancelled, with no completion IRQ. The timing table is a [pinned mGBA reference](https://github.com/mgba-emu/mgba/blob/1eb130a28bd951b8e90ddc77a919f3aa84852d8b/src/gba/sio.c), not a new hardware measurement. GBA normal serial and UART still require two seats. No network, single-cart download, physical-controller latency or commercial-game certification. [Protocol](../Core/GBACore.LinkGroup.vb) · [Group state](../Core/GBACore.LinkGroupState.vb) · [Checks](../HeadlessTest/GroupLinkChecks.cs).

## Linked cartridge progress

In the [Link Ledger preview](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-link-ledger-preview), **File → Multiplayer con progressi di cartuccia** opens a two-, three- or four-seat 16-bit session with an explicitly selected archive. Pick the ROMs in seat order, then open an existing `.gbacarts` file or enter a new name in a writable directory. Reopening it **cold-boots** every cartridge. Each seat keeps its own in-game save, even for identical ROMs. A renamed but byte-identical ROM still matches. Different cartridge contents, seat counts or backup media are rejected before any seat is changed. Firmware and cable type are not part of a cartridge's battery identity. The previous menus and command lines without `--battery` remain volatile.

![A newly launched Windows process: four identical cartridges read counters 1, 4, 5 and 8 at cold boot and exchange them over the cable.](images/vb-gba-link-ledger.png)

**Cartridge save or checkpoint?** The archive contains the SRAM, Flash or EEPROM bytes and, when present, the cartridge clock configuration/offset. It does **not** store CPUs, keys, frames, cable state, a ROM, or a BIOS. The game must perform its own in-game save; F4 cannot save an unsaved position. Dirty media are checked every two seconds while the window runs, and on pause, normal close and immediately before applying an F9 rewind. F5/F9 still use the ordinary pair/group checkpoint formats. A rewind restores the emulated machines but never rolls the disk archive back by itself. If only one seat subsequently saves in-game, only that seat's changed components are replaced; other seats, and an unchanged RTC or raw memory in the same seat, retain their last committed values.

`VBGACART` v1 binds each record to its seat, ROM contents and media type. An undetected EEPROM remains empty until its game identifies the chip. The file is prepared in memory, written to a temporary file in the destination directory and replaced in one rename. A failed write keeps the previous archive and all dirty flags. On a write error the UI pauses: F4 retries; F5 can preserve a full checkpoint in a different, writable location. Closing without a successful write requires explicit confirmation. The adjacent `.lock` is a coordination file; the operating-system handle, **not** the existence of that filename, excludes a second cooperating session. The lock is released on close. An external file change already present at the time of a dirty flush is refused. Use a local writable folder, back up personal progress, and do not edit/move active archives. Sudden power loss and concurrent noncooperating editors are not certified.

| Check | Result with HLE and with a local BIOS |
| :--- | :--- |
| [Link Ledger](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/download/vb-gba-link-ledger-preview/VB-GBA-Link-Ledger.gba), the same ROM at every seat | All 2, 3 and 4 independent counters survived cold boot and the new cable session exchanged the restored values. A separate session without an archive started blank. In Windows, two different processes wrote/read `1, 4, 5, 8` |
| [Double Maze v1.2.0](https://github.com/griches/double-maze-gba/releases/tag/v1.2.0) (unmodified) | P1 solved the first level using guest inputs; P2 did not. After a cold boot, both complete SRAM images and both game screens matched ordinary, individually loaded raw-save reference runs. This checks per-seat progress, not multiplayer support in Double Maze |
| Backup media | Actual SRAM/Flash accesses (including both 1-Mbit banks), 512-byte and 8-KiB EEPROM via DMA3, unknown EEPROM geometry, and a running RTC-only cartridge across a leap day |
| Rewind, errors and ownership | RTC-only and memory-only updates after pair/group restores did not overwrite each other. Wrong last cartridge or count, damaged/truncated file, second writer, failed rename and external replacement were rejected; a retry after releasing the lock succeeded. Raw single-player save and RTC sentinels remained byte-identical |

```powershell
.\WinFormsApp1.exe --local-group 4 C:\GBA\Link-Ledger.gba --battery C:\GBA\family.gbacarts
.\WinFormsApp1.exe --local-multiplayer C:\GBA\p1.gba C:\GBA\p2.gba --battery C:\GBA\pair.gbacarts
.\HeadlessTest.exe --write-link-ledger C:\GBA\my-ledger.gba
.\HeadlessTest.exe --link-batteries C:\GBA\Double.Maze.gba
```

`--battery` also works with the two-seat normal serial and UART command lines. Use `--bios` for a group or the original optional final BIOS path for a pair. The headless check accepts a final 16 KiB BIOS path and verifies Double Maze SHA-256 `40d43935bde5732c92faf3055d97688012d9d3f8e86d4881491f72e5d76919ce`. Exporting the original Link Ledger ROM requires a new filename. Only Link Ledger is distributed separately with this preview. No third-party game or existing save is distributed. [Archive implementation](../Core/GBACore.LinkBatteryArchive.vb) · [Guest source](../HeadlessTest/LinkLedgerRom.cs) · [Runner](../HeadlessTest/LinkBatteryChecks.cs).

## Solo and multiplayer save exchange

**File → Scambio salvataggi di cartuccia…** works on a **closed**, existing Link Ledger archive. Open it, select P1–P4 and verify the ROM for that seat. The fingerprint is checked against the cartridge contents, not the filename. A raw solo save has no ROM identity: you must choose a save from the correct game. Neither the save nor the archive is injected into a running game.

- **Solo → seat:** select a raw `.sav` or an RTC sidecar and name a **new** `.gbacarts` archive. Only the selected seat’s requested data changes. Use **Apri copia creata** to inspect the new archive; use it on the next cold start with the same seats and cartridges.
- **Seat → solo:** choose a **new directory name**, not an existing folder. Its output files use the verified ROM’s basename. To play the export, **copy the ROM into that directory and launch the copy**. The exporter does not copy the cartridge or replace the files beside the original ROM.
- A neighbouring same-basename `.rtc` is validated and imported with a raw save. Without a sidecar, the target seat’s clock is preserved. Selecting only `.rtc` keeps its raw memory intact. An RTC-only seat exports just its sidecar. A different-ROM or malformed sidecar is rejected before publication.

Supported raw lengths are 32 KiB SRAM, 64 KiB Flash/Flash512, 128 KiB Flash1M, and 512 bytes or 8 KiB EEPROM. An unprobed EEPROM may adopt one of those two sizes. An established EEPROM geometry will not be silently changed. Padded/truncated images, save-state files, foreign RTC formats and empty raw data are not converted. Keep legacy/padded originals. An archive with no recorded bytes and no RTC for the chosen seat has nothing to export.

The importer uses a new-file-only rename. The exporter writes the output set to a sibling staging directory and publishes it together by a non-replacing rename. Even an existing **empty** destination directory is refused. Archive inspection and transfer use the multiplayer archive lease; a running game or a changed source archive requires closing/reopening it before proceeding. The editor may create the usual coordination `.lock` file; it never overwrites existing progress. This is local file interchange, not a guarantee about failing storage, network shares or arbitrary external writers. Archive v1, raw save formats, RTC sidecars and emulator checkpoint formats are unchanged.

![Cold start after importing to P3 in the Windows panel: the original values 1, 4, 5 and 8 became 1, 4, 8 and 8.](images/vb-gba-save-exchange.png)

| Test, in HLE and with a local 16 KiB BIOS | Verified result |
| :--- | :--- |
| Four copies of the original Link Ledger diagnostic | A separate solo game saved 9. Importing only into P3 gave **1, 4, 9, 8** on cold boot; an exported P3 game cold-booted solo with 9. The full source files were unchanged |
| Canonical memory layouts | **6/6** byte-identical import/export cycles, including both Flash1M banks and serial EEPROM reads from both geometries |
| RTC | Raw+RTC pair, missing sidecar, RTC-only update without changing raw, and a clock-only cartridge all matched the expected cold time |
| Safety | Wrong ROM, wrong known EEPROM geometry, invalid seat or sidecar, damaged archive, live or stale archive and existing destinations rejected without replacing the input data |
| Unmodified [Double Maze v1.2.0](https://github.com/griches/double-maze-gba/releases/tag/v1.2.0) | A solo guest cleared level one with normal inputs. Only P2 acquired that progress. Its re-exported 32 KiB SRAM and cold game screen matched the original solo run. This is a save test, not native multiplayer support in Double Maze |

```powershell
.\WinFormsApp1.exe --cartridge-exchange C:\GBA\family.gbacarts
.\HeadlessTest.exe --cartridge-list C:\GBA\family.gbacarts
.\HeadlessTest.exe --cartridge-import C:\GBA\family.gbacarts 3 C:\GBA\game.gba C:\GBA\solo\game.sav C:\GBA\family-new.gbacarts
.\HeadlessTest.exe --cartridge-export C:\GBA\family-new.gbacarts 3 C:\GBA\game.gba C:\GBA\new-solo-folder
.\HeadlessTest.exe --test-cartridge-exchange C:\GBA\Double.Maze.gba
```

The test accepts an optional final BIOS path; the transfer commands themselves need no BIOS. The existing Link Ledger diagnostic can still be generated with `--write-link-ledger`. No ROM, BIOS or personal save is distributed in the Windows ZIP. [Transfer code](../Core/GBACore.CartridgeExchange.vb) · [Windows panel](../UI/CartridgeExchangeForm.vb) · [Tests](../HeadlessTest/CartridgeExchangeChecks.cs).

## Composing a team from saved seats

**File → Componi squadra dai salvataggi…** builds a new, ordinary `VBGACART` v1 archive. Use closed `.gbacarts` archives as sources. Add any two to four distinct **archive + seat** selections; the list on the right gives the new P1–P4 order. You can move or remove entries and combine different ROMs, media types and seat counts. Other seats are not erased from their sources. No player identity is inferred from a filename, ROM or game data. Two seats with the same ROM remain independent.

![Team Builder roster detail: Beta P2, Alfa P1, Beta P1 and Alfa P2 become the four new seats.](images/vb-gba-team-builder.png)

**Creating vs. playing.** Composition needs no ROM or BIOS. Each chosen record carries the original ROM fingerprint, raw bytes, detected media geometry and RTC component together. The output must have a new name. **Avvia squadra…** asks for each distinct ROM and opens the normal local 16-bit multiplayer window in HLE. The linked session checks the ROMs in seat order and obtains the file lease before applying the inspected progress. A missing or changed published archive is rejected rather than replaced with a blank or different one. During play writes go to the new team's archive only. The existing local-link command lines can also launch the same archive with your own BIOS. This is a *cold boot*, not a migration of CPUs, cable state, keyboard assignments or a running multiplayer checkpoint. Combining cartridges does not make incompatible games multiplayer-compatible.

```powershell
.\WinFormsApp1.exe --team-builder C:\GBA\Alfa.gbacarts
.\HeadlessTest.exe --cartridge-team C:\GBA\new-four.gbacarts C:\GBA\Beta.gbacarts 2 C:\GBA\Alfa.gbacarts 1 C:\GBA\Beta.gbacarts 1 C:\GBA\Alfa.gbacarts 2
.\HeadlessTest.exe --cartridge-team C:\GBA\new-pair.gbacarts C:\GBA\new-four.gbacarts 4 C:\GBA\new-four.gbacarts 3
.\HeadlessTest.exe --test-cartridge-team C:\GBA\Double.Maze.gba
```

**Verified in HLE and separately with a local BIOS:** two pairs of Link Ledger guests saved `1,4` and `5,8`. Four freshly booted guests then reported `8,1,5,4`, with the matching cable IDs and live remote counters. After P3 added one, a three-seat selection cold-booted with `6,4,8`; a further two-seat selection cold-booted with `4,6`. Both original pairs still loaded their original values, and both original files matched byte-for-byte. In the Windows test, the roster was built with the actual buttons, reordered, saved, and started twice from the builder. Only the new P3 changed on the second boot.

![Actual Windows launch of the composed roster. Each fresh GBA read its own value from cartridge SRAM.](images/vb-gba-team-cold-boot.png)

The mixed-media check reordered SRAM with a running RTC, a clock-only record, both banks of 128 KiB Flash and an unprobed EEPROM. The blank EEPROM later selected 512 bytes through guest DMA; its geometry and data survived a second move. With the unmodified [Double Maze v1.2.0](https://github.com/griches/double-maze-gba/releases/tag/v1.2.0), P1 cleared the first level using normal buttons. In the new order that progress appeared at P4, and the untouched player at P2. Both cold screens and full SRAM images matched their respective solo controls. This is a progress-transfer test, not a claim that Double Maze uses link play.

All selected source snapshots are rechecked together under the cooperating file leases, including separate previews of a single path. Duplicate picks, active/changed archives, unsuitable counts and existing destinations are refused. A competing-creator test produced exactly one valid complete archive. Publication uses a new-file-only rename; an abandoned coordination `.lock` filename is not an active OS lock. Use a local writable folder, close the source games and keep backups. Sudden power loss, noncooperating external writers and network filesystems have not been qualified. [Composition engine](../Core/GBACore.CartridgeTeam.vb) · [Windows panel](../UI/CartridgeTeamForm.vb) · [Headless checks](../HeadlessTest/CartridgeTeamChecks.cs).

## Reopening a saved team

**File → Riapri squadra salvata…** opens an existing cartridge-progress archive. Select a local folder and press **Cerca ROM**. The table lists the required identity and the relative path found for each seat. Searching does not launch an emulator, update a library index, write paths into the archive or download anything. **Avvia squadra** becomes available only when all required ROMs match. The default firmware is HLE; you can supply your own 16 KiB BIOS. Two-seat teams can use the multiplayer, normal serial or UART cable. Three and four seats use 16-bit multiplayer.

![Seat-to-file matches in the Windows preview: one renamed ROM can supply four distinct player records.](images/vb-gba-team-rom-matches.png)

**What is searched:** local `.gba` files up to 32 MiB, using a full content digest rather than a name or header. Subfolders are included unless unchecked. The search skips hidden, system, offline and reparse-point entries; it does not open ZIPs, follow junctions, or scan an entire drive or network share. Each folder is considered before its children, with paths sorted in ordinal order. If several files are identical, the first matching copy suffices. Search stops once all distinct images are found. A pass is bounded to 50,000 directory entries and can be cancelled; use a narrower folder if necessary. The result is a one-session preview, not a permanent catalogue.

**What is launched:** ROMs are rechecked before startup. The link window checks the bytes it actually loaded against the seat identities and obtains the archive lease before applying progress or running guest instructions. Missing, substituted, busy or stale inputs cannot be silently replaced with another game or a blank archive. If the files have changed, open the current archive and/or repeat the search. No change to cartridge, archive or checkpoint formats is required. The usual in-game battery writes can update the archive **after** the team is running.

| Check | Observed with HLE and again with a local BIOS |
| :--- | :--- |
| Renamed images, identical duplicates and a same-name, same-size decoy | Correct seats matched by contents; top-only search reported the nested ROM missing; cancellation did not return a launch plan |
| Stale or unavailable inputs | Changed/deleted ROM, changed/deleted archive, archive in use and a substitution after path verification were rejected; no blank archive was created |
| Two distinct cartridges with multiple seats | Teams of two, three and four cold-booted from relocated files. A cleared Double Maze level stayed with its player, the other player's SRAM remained independent, and the two game screens matched their separate raw-save controls |
| Windows UI | A same-name decoy alone disabled launch; a renamed valid cartridge was found in a subfolder. Replacing it after discovery blocked play. A subsequent verified launch displayed four independent counters (`8, 1, 6, 4`). Cancelling and rescanning worked; the no-write session left the archive byte-identical |

![Actual cold boot of four independent saved players from the rediscovered ROM.](images/vb-gba-team-reopened.png)

```powershell
.\WinFormsApp1.exe --reopen-team C:\GBA\family.gbacarts C:\GBA\library
.\HeadlessTest.exe --team-roms C:\GBA\family.gbacarts C:\GBA\library
.\HeadlessTest.exe --team-roms C:\GBA\family.gbacarts C:\GBA\library --top-only
.\HeadlessTest.exe --test-team-reopen C:\GBA\Double.Maze.gba
```

The first command opens the preview, not an automatically running game. The listing command returns zero only for a complete match. Tests use the pinned [Double Maze v1.2.0](https://github.com/griches/double-maze-gba/releases/tag/v1.2.0) plus the original Link Ledger diagnostic. This does not imply link-play compatibility for Double Maze or any commercial title. [Resolver](../Core/GBACore.TeamRomSearch.vb) · [Panel](../UI/ReopenTeamForm.vb) · [Tests](../HeadlessTest/TeamRomSearchChecks.cs).

## Opening a multiplayer checkpoint directly

Choose **File → Apri checkpoint multiplayer…**, drop the checkpoint on the main window or use `--open-checkpoint` below. Unlike [reopening a saved team](#reopening-a-saved-team), this restores machines, not just their in-game saves. There is no need to start the games and race to F9.

1. Open the `.gbalink` or `.gbagroup` file. The panel reads the seat order, cable, transfer count and firmware. An active transfer is labelled **Trasferimento in corso**.
2. Choose a local folder and click **Cerca ROM**. The [same search limits](#reopening-a-saved-team) apply. One matching file can serve multiple machines. **Scegli BIOS…** is available only if the checkpoint requires a BIOS; supply the exact 16 KiB image. The panel cannot combine different firmware identities.
3. **Apri in pausa** becomes available only with a complete match. The saved displays appear before the first timer tick. **F8** starts the clocks, input and sound. The restored cartridge RAM stays in memory: no `.gbacarts`, `.sav` or `.rtc` file is attached. **F5** initially proposes a new name with `-ripresa`. The normal in-session **F9** command still preserves the prior run/pause choice.

![Four seats matched to a single relocated ROM, including the saved cable and a transfer in progress.](images/vb-gba-checkpoint-open.png)

The reader accepts existing pair v1 (multiplayer), v2 (normal serial) and v3 (UART) files, and group v1 files for three or four GBA systems. It uses the same bounded decoders as F9, including the nested checksums, variable-length UART queues, STOP frames and cable timing checks. A preview holds no emulator open. The file is checked again by contents, not timestamp or name. Restore verifies the ROM and firmware actually loaded for every seat before applying any state. No format changes or ROM/BIOS downloads are involved.

| Check | Result |
| :--- | :--- |
| Link Ledger, two through four seats, HLE and local BIOS | Captured during a guest-initiated transfer. Every saved framebuffer matched. Re-saving immediately and after continuing yielded the same bytes as the uninterrupted session. |
| Other pair states, both firmware modes | P2-clocked 8- and 32-bit normal transfers completed on the expected final clock. Five queued UART bytes arrived in order across both directions. A sleeping first GBA retained its screen and RTC, without misaligning the second seat. |
| Failure handling | Incomplete or cancelled searches, changed ROMs, another valid checkpoint of the same games, invalid nested state, bad FIFO count, wrong cable, wrong player count and firmware mismatches were rejected. The source archive and standalone save files stayed unchanged. |
| Windows UI, older HLE checkpoints | The two- and four-seat sessions reopened at **796** and **15,500** completed transfers, both mid-packet. Every displayed bitmap matched the corresponding saved frame. The whole file still matched after waiting in pause. F8 resumed both sessions. A same-name decoy and a ROM replaced after search did not start a game. |
| Windows UI, three seats with local BIOS | Missing or incorrect firmware kept the button disabled. With the original BIOS the session opened in pause at **155** completed transfers. All three displays and the re-saved group matched; F8 continued the transfer. |

![Older four-player checkpoint open in pause with the original guest displays, 15,500 transfers completed and one still in flight.](images/vb-gba-checkpoint-paused.png)

```powershell
.\WinFormsApp1.exe --open-checkpoint C:\GBA\friends.gbagroup C:\GBA\library
.\HeadlessTest.exe --checkpoint-roms C:\GBA\pair.gbalink
.\HeadlessTest.exe --checkpoint-roms C:\GBA\friends.gbagroup C:\GBA\library --top-only
.\HeadlessTest.exe --test-checkpoint-open
```

The first command opens the preview, not a running game. The second prints the required identities without searching. With a directory, the listing command also looks for ROMs and returns nonzero for missing images; it does not test the availability of a BIOS. Omit `--top-only` to search subfolders. The last command builds its own diagnostic ROMs and accepts an optional final path to a local BIOS. [Reader](../Core/GBACore.LinkCheckpoint.vb) · [Panel](../UI/ReopenTeamForm.vb) · [Paused window](../UI/LocalLinkForm.vb) · [Tests](../HeadlessTest/CheckpointOpenChecks.cs).

## Implementation references

- GBA BIOS Reference: [integer square root](https://retrointernals.github.io/gba-bios-reference/swi_08_sqrt/), [fixed-point ArcTan](https://retrointernals.github.io/gba-bios-reference/swi_09_arctan/) and [ArcTan2](https://retrointernals.github.io/gba-bios-reference/swi_0A_arctan2/). The HLE timing model combines per-service overhead, operand-dependent operations and emulated bus costs.
- [GBATEK](https://problemkaputt.de/gbatek.htm): ARM7TDMI cycle types, wait states, Game Pak prefetch and memory behavior.
- [NanoBoyAdvance timer notes](https://nba-emu.github.io/hw-docs/timers.html) and [DMA timing observations](https://github.com/DaveTCode/GBADotnet/blob/main/DmaTiming.md).
- [Solving the Mystery of ARM7TDMI Multiply Carry Flag](https://bmchtech.github.io/post/multiply/): Booth recoding and carry-save arithmetic.
