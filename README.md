# VB-GBA: a Game Boy Advance emulator written in VB.NET

![Help wanted](https://img.shields.io/badge/help-wanted-159818)
![VB.NET on .NET 8](https://img.shields.io/badge/VB.NET-.NET%208-512BD4)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6)

VB-GBA is a Game Boy Advance emulator written from scratch in Visual Basic .NET. The processor, the graphics and the sound are all in this repository, in readable code: there is no emulation library underneath. It already runs commercial games such as *GTA Advance*. What is missing is accuracy, and that is where **you can help**.

![VB-GBA with a game running and its debug windows open: disassembler, memory, I/O registers, palettes, tiles and sprites](docs/images/gba-emulator-debugger-vbnet.png)

[Run it](#run-it) · [What is missing](#what-is-missing) · [Code map](#code-map) · [Open tasks](https://github.com/tiadiff/GBA-Emulator-HelpWanted/issues?q=is%3Aissue+is%3Aopen+label%3A%22help+wanted%22)

## What works

- **Processor:** ARM7TDMI, with the ARM and Thumb instruction sets.
- **Graphics:** tiled, affine and bitmap backgrounds, sprites, windows, alpha blending and brightness.
- **Sound:** the four channels of the Game Boy and the two DirectSound channels. Each one can be muted.
- **BIOS:** optional. Without a BIOS file its functions are emulated.
- **Saves:** EEPROM, SRAM and Flash in `.sav` files, and nine save states.
- **Comfort:** drag and drop, recent games, window from 1x to 4x, fast-forward, configurable keys.
- **Debugging:** disassembler, memory, I/O registers, tiles, tilemaps, sprites, blending, sound channels and an oscilloscope, each in its own window.

## What is missing

| Area | What to do |
| :--- | :--- |
| Timing | Wait states of the memory and the prefetch buffer of the processor |
| DMA | Stop the processor during a transfer, instead of doing it in no time |
| Graphics | Borders of the object window and some blending cases |
| Clock | The real-time clock of the cartridges, used by games such as Pokémon Ruby and Sapphire |
| Input | Game controllers |
| Tests | Run the public test ROMs and write down what fails |

You do not need to know the GBA already. The debug windows show what the machine is doing at every moment, and [CONTRIBUTING.md](CONTRIBUTING.md) explains how to begin.

## Run it

You need Windows and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), or Visual Studio 2022.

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

*Options > Settings* changes them.

## Code map

| Folder | Contents |
| :--- | :--- |
| `Core/CPU` | ARM and Thumb instructions, BIOS functions |
| `Core/Memory` | Memory map, reads and writes, DMA |
| `Core/Graphics` | Backgrounds, sprites, windows and blending |
| `Core/APU` | Sound channels and mixing |
| `Core` | Main loop, interrupts, timers, loading, save states |
| `UI` | The window of the game and the debug windows |
| `Config` | Settings, kept in `config.json` |

Useful references: [GBATEK](https://problemkaputt.de/gbatek.htm), the hardware documentation by Martin Korth, and the [mGBA test suite](https://github.com/mgba-emu/suite).

## Related projects

- [GBZ](https://github.com/tiadiff/GameBoy-Emulator), a Game Boy emulator for Windows in C#.
- [DSZ](https://github.com/tiadiff/Nintendo-DS-Emulator), a Nintendo DS emulator for Windows with the melonDS core.

Game Boy Advance is a trademark of Nintendo. This project is not affiliated with Nintendo.
