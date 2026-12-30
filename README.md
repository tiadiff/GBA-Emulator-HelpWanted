# VB-GBA — Game Boy Advance emulator in VB.NET

[![Windows HLE checks](https://github.com/tiadiff/GBA-Emulator-HelpWanted/actions/workflows/windows-hle.yml/badge.svg?branch=main)](https://github.com/tiadiff/GBA-Emulator-HelpWanted/actions/workflows/windows-hle.yml)
[![Hardware diagnostics: 19 of 19](https://img.shields.io/badge/hardware_ROMs-19%2F19-0b8060)](docs/test-results.md#additional-hardware-roms)
[![mGBA suite v0-r83: 6914 of 6914](https://img.shields.io/badge/mGBA_v0--r83-6914%2F6914-0b8060)](docs/test-results.md)
[![Windows x64 release](https://img.shields.io/badge/Windows_x64-download-2369ba)](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/latest)
![VB.NET on .NET 8](https://img.shields.io/badge/VB.NET-.NET%208-512BD4)
[![Contributors welcome](https://img.shields.io/badge/contributors-welcome-7851ac)](CONTRIBUTING.md)
[![MIT license](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

[![VB-GBA running in HLE mode without a BIOS: 6,914 mGBA checks, 19 hardware ROMs and five video comparisons passed.](docs/images/vb-gba-hle.png)](docs/test-results.md)

**VB-GBA** is a Game Boy Advance emulator and debugger for Windows. The ARM7TDMI CPU, memory bus, graphics and audio are implemented in Visual Basic .NET. There is no external emulation core. Step through an ARM or Thumb instruction, inspect a tilemap, or see what happens to a timer while DMA owns the bus.

[Download for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/latest) · [Build from source](#run-it) · [Reproduce the tests](docs/test-results.md) · [Contribute](CONTRIBUTING.md)

## The same test scores with or without a BIOS file

The built-in BIOS emulation (HLE) passes **6,914 of 6,914** automated mGBA checks, up from 6,115. We fixed integer math and its cycle costs, unaligned memory transfers, interrupt waits and LZ77 decompression. The HLE run needs no firmware file. We repeated the tests with an original GBA BIOS and obtained the same scores.

Get the [HLE and cartridge-clock release for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-hle-rtc). It includes the same headless runner used for the scores below. The [Windows CI log](https://github.com/tiadiff/GBA-Emulator-HelpWanted/actions/workflows/windows-hle.yml) shows the checks that run without a BIOS on each change to `main`.

| What we ran | Result |
| :--- | ---: |
| [Julian Smolka's GBA Tests](https://github.com/jsmolka/gba-tests) · self-checking ROMs | **8 / 8** |
| [NanoBoyAdvance hardware tests](https://github.com/nba-emu/hw-test) · self-checking ROMs | **11 / 11** |
| [mGBA test suite v0-r83](https://github.com/mgba-emu/suite) · automated checks | **6,914 / 6,914** |
| mGBA video comparisons · zero differing pixels | **5 / 5** |
| [Audio and video checks](docs/test-results.md#audio-and-video-checks) · measurements on three homebrew ROMs | **20 / 20** |

The new `--av` checks caught silent PSG channels and black test patterns that the previous tests missed. The same runner measured 8/20 with the previous HLE core and 20/20 after these fixes. The 20 checks measure PCM and pixels; they are **not** 20 more ROMs.

Both runs used a fresh instance per ROM or test group. Nine more visual or measurement ROMs have no automatic verdict and are not in the score. These are test results, **not a claim of 100% game compatibility**.

[Reproduce the results](docs/test-results.md) · [See all 11 mGBA score rows](docs/images/vb-gba-mgba-r83.png) · [Report a reproducible issue](https://github.com/tiadiff/GBA-Emulator-HelpWanted/issues/new)

## Can I resume a game?

[Four homebrew sessions](docs/test-results.md#homebrew-sessions) ran for 38,300 frames in HLE mode. Double Maze completed all 40 levels using only controller inputs. A fresh boot showed all 40 checkmarks. Bento Block restored the board, Paws Off! its high score, and Dustline the saved position.

The same tests caught a save-state bug that a screenshot would miss: after a reload, the picture matched but the sound did not. Replaying 300 frames per game now matches **all 1,200 frames** for audio, pixels, clock and program counter. These checks use the included `--sessions` runner and are separate from the hardware scores.

## Cartridge clock and EEPROM

Two additional [cartridge diagnostics](docs/test-results.md#cartridge-clock-and-eeprom) now pass with HLE and with a local BIOS. The RTC ROM detects the clock and passes its **17 serial-interface tests**. The save detector correctly reports **512 bytes** and **8 KiB** on the two EEPROM configurations; both raw saves also match the data the ROM wrote. These checks are separate from the 19 hardware ROMs above.

## Exchange words with a JoyBus peripheral

The [JoyBus Host preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-joybus-host-preview) runs **one GBA cartridge and a local host panel**. Choose **File → Host JoyBus locale…** and open [Rodrigo Alfonso's original LinkCube_demo](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkCube_demo.gba). Type `12345678` and click **Invia (15)**: the game displays `305419896`. For the reverse direction click **GBA A**, then **GBA L**, and issue **Leggi (14)** three times, letting the ROM run between clicks. Its first reply is zero; the next two are `1` and `1025`. **Reset bus (FF)** notifies the running game without rebooting it.

The panel shows the bytes sent and returned. There is no GameCube emulator, network connection or physical cable in this mode. [Protocol, state compatibility and test results](docs/test-results.md#local-joybus-host).

## Open a multiplayer checkpoint directly

In this source build, choose **File → Apri checkpoint multiplayer…** or drop a `.gbalink` or `.gbagroup` file on the main window. Pick the ROM folder and click **Cerca ROM**. The checkpoint determines the seats, cable and firmware. For a BIOS session, select the same 16 KiB BIOS; HLE sessions need no file.

**Apri in pausa** restores the saved screens and any transfer in progress. Press **F8** to continue. This is not a cold boot: no cartridge-progress archive is attached. Use **F5** to keep a new checkpoint. [Supported formats, examples and replay tests](docs/test-results.md#opening-a-multiplayer-checkpoint-directly).

## Keep each local player's cartridge progress

With the [Link Ledger preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-link-ledger-preview), choose **File → Multiplayer con progressi di cartuccia → 2, 3 or 4 giocatori…**. Pick the cartridges in seat order, then open or name one `.gbacarts` archive. Use that same archive and ROM order next time: the games start from power-on, each with its own in-game save, even if all seats use the same ROM. The ordinary multiplayer menu is still temporary, and neither path touches single-player battery files.

Try the [original Link Ledger cartridge](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/download/vb-gba-link-ledger-preview/VB-GBA-Link-Ledger.gba) in all seats. In each game, A adds one and B adds four. The **COLD BOOT** row shows the value actually read from SRAM when the cartridge started, while **CABLE** shows the live counters received from the other seats. **F4** writes pending cartridge changes now; **F5/F9** are separate full-machine checkpoints. [Cold starts, failure handling and file compatibility](docs/test-results.md#linked-cartridge-progress).

### Reopen a saved team after moving the ROMs

The [Reopen Team preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-reopen-team-preview) adds **File → Riapri squadra salvata…**. Open a closed cartridge-progress archive, choose your local ROM folder and click **Cerca ROM**. The panel identifies the cartridges by their contents, not their filenames, and lists the matched file for each seat. Click **Avvia squadra** only when every seat is ready. Identical cartridges can share a ROM file without sharing their progress. This is a cold boot from the in-game saves, not a full-machine checkpoint. [Search scope, examples and tests](docs/test-results.md#reopening-a-saved-team).

### Build a new team from saved players

In the [Team Builder preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-team-builder-preview), choose **File → Componi squadra dai salvataggi…**. Open a closed cartridge archive and add the seats you want. You can open another archive without clearing the list. Move players up or down, then **Crea nuovo archivio…** to create a separate two-, three- or four-seat team. The first entry becomes P1. **Avvia squadra…** verifies the ROMs, asks only once for identical cartridges, and cold-boots the new team. No source archive or old checkpoint is overwritten. [Examples and tests](docs/test-results.md#composing-a-team-from-saved-seats).

### Move an in-game save between solo and multiplayer

The [Save Exchange preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-save-exchange-preview) adds **File → Scambio salvataggi di cartuccia…**. Close the linked session, open its cartridge archive, select the seat and verify that seat’s ROM. Importing a solo save creates a **new archive**: it does not edit the original archive or another player’s record. Exporting writes a **new folder** with the selected seat’s raw save and, when applicable, its RTC sidecar. To play it solo without touching your existing game, copy the matching ROM into the new folder and launch that copy. [Formats, commands and verification](docs/test-results.md#solo-and-multiplayer-save-exchange).

## Three or four players on one PC

The [Group Link preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-group-link-preview) runs three or four separate GBA cartridges over **one local 16-bit multiplayer cable**. Choose **File → Multiplayer locale (3 o 4 GBA) → 3 giocatori… / 4 giocatori…** and select the cartridges in seat order. Each game has its own screen, keyboard bindings and XInput assignment. P1 starts transfers; P2–P4 cannot clock each other. To try the [original LinkCable_basic demo](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkCable_basic.gba), choose the same ROM at each prompt.

[![Four simultaneous guest screens, IDs 0–3, each displaying the three other players' inputs.](docs/images/vb-gba-four-player.png)](docs/test-results.md#three-and-four-player-multiplayer)

**F5/F9** save and restore the whole group, **F8** pauses it, **F6** selects mixed or individual audio and **F7** rotates the pad assignments without changing guest IDs. The earlier two-player window and its save format still work. [Controls, original test inputs and limits](docs/test-results.md#three-and-four-player-multiplayer).

## Two players on one PC

The [Local Link preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-local-link-preview) runs two cartridges side by side. Choose **File → Multiplayer locale (2 GBA)…**, select P1's ROM, then P2's (it can be the same file). Each has its own controls: arrows and **Z/X** for P1; **WASD** and **J/K** for P2. The games exchange 16-bit words over the emulated GBA multiplayer port, not through mirrored keyboard events.

[![Two guest screens: P1 holds A and receives B; P2 holds B and receives A.](docs/images/vb-gba-local-multiplayer.png)](docs/test-results.md#two-player-local-multiplayer)

Two unmodified homebrew diagnostics pass with HLE and with a local BIOS, including a child starting first and waiting for the parent. The original Local Link preview is silent. Paired sessions do not touch the cartridges’ on-disk battery saves. That original preview is limited to **two players**; the separate group preview above extends local multiplayer to four. No netplay or commercial compatibility claim. [Controls, test results and timing limits](docs/test-results.md#two-player-local-multiplayer). The [stable download](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/latest) is unchanged.

### Send text over a local UART cable

The [UART Postcard preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-uart-postcard-preview) adds a third cable type. Choose **File → Cavo UART locale…**, load [UART Postcard](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/download/vb-gba-uart-postcard-preview/VB-GBA-UART-Postcard.gba) on P1 and Rodrigo Alfonso's original [LinkUART_demo v8.0.5](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkUART_demo.gba) on P2. Press **P** (P2 Start) to listen, then **Z** or **X** on P1 to send a line. The other cartridge displays the message and Postcard checks the exact reply. Nothing is sent to a PC serial port. [Tests, framing and checkpoint compatibility](docs/test-results.md#local-uart-and-postcard).

### Normal serial: exchange 8 or 32 bits

Use the [Normal Serial preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-normal-serial-preview) and choose **File → Cavo seriale normale (8/32 bit)…**. This is a different two-endpoint cable from **Multiplayer locale (2 GBA)**: each guest selects its word size, and either one can supply the clock. The normal cable shifts both directions at once, most significant bit first.

To try it, select Rodrigo Alfonso's original [LinkSPI_demo v8.0.5](https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkSPI_demo.gba) for both cartridges. Let P2 select the external clock first (**O**, its GBA Select), then start P1 with **X + Enter** (B + Start, polling with the ready-line handshake). Hold Z on P1 and K on P2: each guest shows its own input after `>` and the other's after `<`. [Screens, checkpoint compatibility and limits](docs/test-results.md#normal-serial-link).

### Play with two controllers

In the [Link Gamepads preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-link-gamepads-preview), open **Controller** in the two-player window. P1 starts on **Pad 1** and P2 on **Pad 2**. Choose any of the four Windows XInput slots or **Solo tastiera** for either player; **F7** swaps the pads, not the cartridges or keyboard controls. The menu shows which slots Windows currently detects. After plugging in, swapping or returning to the window, release the buttons and centre the left stick once.

The D-pad or left stick moves the player; A maps to A, B or X to B, Back/Start to Select/Start and LB/RB to L/R. The separate P1 and P2 keys remain available on the same keyboard, even if no controller is connected. [Guest-screen tests, device status and limits](docs/test-results.md#two-controllers-in-local-multiplayer).

### Listen to either player or both

The [Link Duet Windows preview](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-link-audio-preview) adds stereo to the two-player window. Choose **Audio** or press **F6** for both games, P1 alone, P2 alone or mute. The mix keeps each game's own left/right channels; a sleeping GBA doesn't silence the one still playing. Pausing or loading a checkpoint also resets the Windows playback queue.

[Download the original Link Duet test cartridge](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/download/vb-gba-link-audio-preview/VB-GBA-Link-Duet.gba) and open it on **both** seats to try it. P1 plays 256 Hz on the left and P2 plays 512 Hz on the right. Hold **A** on either GBA for the next octave, or **B** for a rest. [Listen to the captured stereo WAV](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/download/vb-gba-link-audio-preview/VB-GBA-Link-Duet-stereo.wav) · [PCM checks and implementation limits](docs/test-results.md#local-stereo-and-link-duet).

### Resume a linked session

The [Link Checkpoints preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-link-states-preview) can save both games **and the cable** to one file. Press **F5** in the two-player window to save, **F9** to reopen, and **F8** to pause or resume both screens. Reopen the same two cartridges in the same order and firmware mode. Neither a single-player slot nor a battery save is overwritten. The earlier Local Link package does not read these files. [Replay results and file compatibility](docs/test-results.md#two-player-checkpoints).

## Link-port GPIO and serial wake

On `main`, the four **link-port** signals can be read as inputs or driven as outputs in RCNT general-purpose mode. The Windows diagnostic switch `--test-gpio-loopback` connects SO back to SI; two headless cores can instead share a local GPIO harness. Rodrigo Alfonso's original LinkGPIO demo now reads the pins, counts falling edges, and can wake a second sleeping core. [Tests, controls and limitations](docs/test-results.md#link-port-gpio-and-si-wake). GPIO is independent of the two-player packet mode above. The Sleep Beacon download predates both.

## STOP: sleep without advancing the machine

The [Sleep Beacon Windows preview](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-sleep-preview) distinguishes HALT from STOP. In STOP the guest clock, timers, LCD, audio production and DMA do not advance just because Windows is still polling its controls. The optional [Sleep Beacon diagnostic](docs/test-results.md#stop-and-keypad-wake) enters through ARM or Thumb and waits for **L + R**. The Windows UI remains responsive and shows the last completed frame. The stable download has not changed.

## Keypad interrupts and input timing

On `main`, a button press can raise the GBA keypad interrupt and wake a waiting game; it is no longer restricted to a single point in the LCD frame. The [Telling LYs? test and input protocol](docs/test-results.md#keypad-interrupts-and-sub-frame-input) check both a real *Pass* screen and the expected *Incorrect behavior* screen when all inputs are deliberately sent on one scanline. These changes are newer than the Palette Raster download.

## Palette colours can change during scanout

The [Palette Raster preview](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-palette-preview) tracks PRAM writes without repainting pixels that have already used the old colour. The top layer and an alpha partner can sample the same palette entry at different times in one pixel. In [Palette Gems](docs/test-results.md#mid-line-palette-ram), the three crystals use just two changing inks. All four captures match an independent emulator in raw RGB; the previous live frame differed at 8,150 pixels. This preview also includes the mid-line colour effects below.

## Colour effects can change partway across a scanline

On `main`, a game can stream alpha or brightness coefficients with DMA and change the remaining pixels without repainting the start of the line. The [Prism Bands diagnostic and results](docs/test-results.md#mid-line-colour-effects) cover 20 timed register fixtures, sparse save-state replay and an original guest ROM. The core keeps its existing 5-bit colour arithmetic; a separate emulator check distinguishes register timing from rounding. The Raster Window download predates this change.

## Raster windows: edges can move while a line is being drawn

The [Raster Window preview for Windows](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/tag/vb-gba-raster-preview) adds clocked WIN0/WIN1 edges and live layer/effect masks. In the original **Window Loom** demo, a real guest store widens the open window before the beam reaches its old right edge. All three capture checkpoints match an independent pixel sampler and NanoBoyAdvance 1.8.3, up from one match on the previous VB-GBA build. [Test protocol, save-state compatibility and limits](docs/test-results.md#mid-scanline-window-edges).

[![Window Loom in the Windows emulator before and after raster-window support](docs/images/vb-gba-window-loom.png)](docs/test-results.md#mid-scanline-window-edges)

## Sprite cutoffs on a busy scanline

The source build now draws the part of the last sprite for which the GBA could fetch pixels, instead of dropping the whole object and allowing a smaller one to jump the queue. In [GValiente's Max Sprites test and the scanline report](docs/test-results.md#sprite-fetch-limit), the reserved-slot frame matches the published comparison and releasing the 92 slots changes the image as intended. The original 18-workload probe also checks regular, affine, doubled and window sprites in both HBlank configurations. These are separate from mGBA's scored groups.

## Object-window priorities

In the source build after the Affine Atlas preview, transparent mask texels retain the visible sprite's colour while updating its priority. This fixes the four black holes in the red square in [Vulcalien's hardware comparison](https://github.com/mgba-emu/mgba/issues/2809). The [window report](docs/test-results.md#object-windows-and-sprite-priority) includes the before/after frame, **64/64 priority settings**, both brightness orders and **20/20 separate analytical scenes**. These are not additional checks in the 6,914 mGBA score.

## Rotating backgrounds and sprites without a BIOS

The HLE core now handles `BgAffineSet` and `ObjAffineSet` using the GBA's fixed-point rules. [Affine Atlas and its test protocol](docs/test-results.md#affine-backgrounds-and-sprites) check all 256 angular steps in four layouts. Six complete rendered poses match a separately calculated image pixel for pixel, including reflected and independently scaled sprites. These checks are separate from the mGBA suite.

[![Affine Atlas before and after fixing the HLE transforms](docs/images/vb-gba-affine-atlas.png)](docs/test-results.md#affine-backgrounds-and-sprites)

## BIOS data decoding

The source build now decodes 4- and 8-bit Huffman assets and applies all three GBA differential filters without a BIOS file. Our [original diagnostic cartridge](docs/test-results.md#bios-data-decoding) checks the decoded memory and the untouched bytes on either side. The same 40 cases pass under HLE and with a local BIOS; the earlier HLE/RTC release passed none of them without a BIOS. These are separate from the mGBA score. You can generate the diagnostic and run it in another emulator.

## What works

- **Processor:** ARM7TDMI, ARM and Thumb instructions, pipeline refills and operand-dependent multiply timing.
- **Bus and interrupts:** Game Pak wait states and prefetch, DMA stalls, timer cascades, HALT wake-up and IRQ latency.
- **Graphics:** tiled, affine and bitmap backgrounds, sprites, windows, alpha blending and brightness.
- **Sound:** two pulse channels, wave RAM, noise, DirectSound FIFOs, stereo routing and selectable PWM resolution. Each channel can be muted.
- **BIOS:** optional. Without a BIOS file its functions are emulated.
- **Saves:** raw SRAM, Flash and serial EEPROM (512 bytes or 8 KiB). Nine slots restore audio, video, timing and pending cartridge reads.
- **Clock:** cartridges carrying the `SIIRTC_V` signature expose a running calendar via GPIO. Game-set clock settings persist separately from backup memory.
- **Comfort:** drag and drop, recent games, window from 1x to 4x, fast-forward, configurable keys.
- **Debugging:** disassembler, memory, I/O registers, tiles, tilemaps, sprites, blending, sound channels and an oscilloscope, each in its own window.

![VB-GBA with a game running and its debug windows open: disassembler, memory, I/O registers, palettes, tiles and sprites](docs/images/gba-emulator-debugger-vbnet.png)

## What is missing

| Area | What to do |
| :--- | :--- |
| Timing | More hardware comparisons for bus contention, prefetch and interrupts |
| DMA | Validate overlapping transfers, sound FIFOs and edge cases outside v0-r83 |
| Graphics | Mid-fetch OAM/VRAM updates, data-dependent PRAM bus contention, and physical measurements of colour rounding and the short OBJ cutoff |
| Cartridge peripherals | RTC alarm, cartridge IRQ output and detection for clocks without the SDK signature; solar and motion sensors |
| Input | Physical-controller latency measurements, broader device support and configurable gamepad bindings |
| Tests | Check more ROMs, newer suite revisions, untested BIOS services and continuous-session behavior |

You do not need to know the GBA already. The [open issues](https://github.com/tiadiff/GBA-Emulator-HelpWanted/issues) and [contribution guide](CONTRIBUTING.md) explain how to begin.

## Run it

**Windows x64:** install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0), extract the [release ZIP](https://github.com/tiadiff/GBA-Emulator-HelpWanted/releases/latest) and launch `WinFormsApp1.exe`.

**From source:** use Windows and the .NET 8 SDK or Visual Studio 2022.

```powershell
git clone https://github.com/tiadiff/GBA-Emulator-HelpWanted.git
cd GBA-Emulator-HelpWanted
dotnet run --project WinFormsApp1.vbproj -c Release
```

Then drop a `.gba` file on the window, or use *File > Load ROM...*. No games and no BIOS are included.

| Game Boy Advance | Key |
| :--- | :--- |
| D-pad | Arrows |
| A, B, L, R | `A`, `B`, `L`, `R` |
| Start, Select | `Enter`, `Space` |
| Fast-forward | `Tab` |

*Options > Settings* changes them. An Xbox controller works too: A for A, B or X for B, LB and RB for L and R, the D-pad or the left stick to move.

### Saving and upgrading

Use a writable folder for the game. In-game saves use a `.sav` file; emulator slots use `.st1` through `.st9`. Keep a backup when changing versions. The Raster Window preview writes **v3**. The palette preview writes v3 when a single palette and one set of colour registers per saved line suffice, v4 for mid-line mixer changes only, and **v5** when a row needs its palette-write history. Sleep Beacon writes **v6 only when saved during STOP**; ordinary HALT/running games still use the least demanding v3/v4/v5 representation. The new reader accepts v1–v6 and previously supported legacy slots. The Raster Window preview cannot open v4/v5, and builds predating palette history cannot open v5. Back up old slots or use an unused slot when switching versions. Raw battery saves and RTC sidecars are unchanged. Some older formats lack sound phase or cartridge identity, and v1/v2 lack sub-scanline window history. New slots check the cartridge contents, BIOS mode and file integrity before replacing the live state.

Loading a slot preserves the paused/running state. It does not overwrite the on-disk battery save just because you went back in time. The next in-game save can still change it. If an autosave fails, the emulator keeps the pending data for another attempt. The diagnostic modes do not use your normal saves.

## Code map

| Folder | Contents |
| :--- | :--- |
| `Core/CPU` | ARM and Thumb instructions, BIOS functions |
| `Core/Memory` | Memory map, reads and writes, DMA |
| `Core/Graphics` | Backgrounds, sprites, windows and blending |
| `Core/APU` | Sound channels and mixing |
| `Core` | Main loop, interrupts, timers, loading, save states |
| `HeadlessTest` | mGBA, hardware, audio/video and homebrew session runners, plus ROM-free checks |
| `UI` | The window of the game and the debug windows |
| `Config` | Settings, kept in `config.json` |

Useful references: [GBATEK](https://problemkaputt.de/gbatek.htm), the hardware documentation by Martin Korth, and the [mGBA test suite](https://github.com/mgba-emu/suite).

## Related projects

- [GBZ](https://github.com/tiadiff/GameBoy-Emulator), a Game Boy emulator for Windows in C#.
- [DSZ](https://github.com/tiadiff/Nintendo-DS-Emulator), a Nintendo DS emulator for Windows with the melonDS core.

## License

[MIT](LICENSE). Game Boy Advance is a trademark of Nintendo. This project is not affiliated with Nintendo.
