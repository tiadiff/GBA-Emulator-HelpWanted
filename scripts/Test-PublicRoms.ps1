# Run from any directory on Windows with the .NET 8 SDK. With -Runner, validate
# an extracted release instead of building. No BIOS or real game saves are used.
[CmdletBinding()]
param([string]$Runner, [switch]$IncludeCodecRom, [switch]$IncludeAffineRom, [switch]$IncludeWindowRoms, [switch]$IncludeSpriteFetch, [switch]$IncludeRasterWindows,
      [switch]$IncludeRasterEffects, [switch]$IncludeRasterPalette, [switch]$IncludeKeypad, [switch]$IncludeStop, [switch]$IncludeLinkGpio,
      [switch]$IncludeMultiplayer, [switch]$IncludeMultiplayerState, [switch]$IncludeLinkAudio, [switch]$IncludeGamepads, [switch]$IncludeNormalSerial, [switch]$IncludeUart, [switch]$IncludeJoyBus, [switch]$IncludeGroupLink, [switch]$IncludeLinkBatteries, [switch]$IncludeCartridgeExchange, [switch]$IncludeCartridgeTeam, [switch]$IncludeTeamReopen, [switch]$IncludeCheckpointOpen, [switch]$AllCurrent)

if ($AllCurrent) {
    $IncludeCodecRom = $true
    $IncludeAffineRom = $true
    $IncludeWindowRoms = $true
    $IncludeSpriteFetch = $true
    $IncludeRasterWindows = $true
    $IncludeRasterEffects = $true
    $IncludeRasterPalette = $true
    $IncludeKeypad = $true
    $IncludeStop = $true
    $IncludeLinkGpio = $true
    $IncludeMultiplayer = $true
    $IncludeMultiplayerState = $true
    $IncludeLinkAudio = $true
    $IncludeGamepads = $true
    $IncludeNormalSerial = $true
    $IncludeUart = $true
    $IncludeJoyBus = $true
    $IncludeGroupLink = $true
    $IncludeLinkBatteries = $true
    $IncludeCartridgeExchange = $true
    $IncludeCartridgeTeam = $true
    $IncludeTeamReopen = $true
    $IncludeCheckpointOpen = $true
}
if ($IncludeMultiplayerState -or $IncludeGroupLink) { $IncludeMultiplayer = $true }
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
if ($Runner) { $Runner = (Resolve-Path -LiteralPath $Runner).Path }
$scratch = Join-Path $root ('TestResults/public-roms-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $scratch -Force

function Get-VerifiedInput([string]$Url, [string]$Name, [string]$Digest) {
    $destination = Join-Path $scratch $Name
    Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $destination -TimeoutSec 60
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $destination).Hash -ne $Digest) {
        throw "Unexpected SHA-256 for $Name. The pinned input was not executed."
    }
    Write-Host "Verified $Name ($Digest)"
}

# Read exactly one known member. In particular, never unpack bundled sources,
# example saves, host executables or paths chosen by an upstream archive.
function Expand-Rom([string]$Zip, [string]$Entry, [string]$OutputName, [int]$Size) {
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $scratch $Zip))
    try {
        $member = $archive.GetEntry($Entry)
        if (-not $member -or $member.Length -ne $Size) { throw "Unexpected layout in $Zip" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($member, (Join-Path $scratch $OutputName))
    } finally {
        $archive.Dispose()
    }
}

function Invoke-Check([string[]]$Arguments, [string[]]$RequiredLines = @()) {
    & $Runner @Arguments | Tee-Object -Variable output | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "Headless runner failed with exit code $LASTEXITCODE."
    }
    foreach ($line in $RequiredLines) {
        if ($output -cnotcontains $line) { throw "Missing verdict: $line" }
    }
}

Push-Location $root
try {
    if (-not $Runner) {
        $out = Join-Path $scratch 'build'
        dotnet build HeadlessTest/HeadlessTest.csproj -c Release --nologo "-p:OutDir=$out/"
        if ($LASTEXITCODE -ne 0) { throw 'Windows build failed.' }
        $Runner = Join-Path $out 'HeadlessTest.exe'
    }
    Invoke-Check -Arguments @('--self-test')
    if ($IncludeCheckpointOpen) {
        # Generated local fixtures only. Compare the saved boundary and the continued timeline.
        Invoke-Check -Arguments @('--test-checkpoint-open') -RequiredLines @(
            'Checkpoint open: 2/3/4 GBA in flight; every saved screen and both immediate and continued files matched',
            'Checkpoint cables: normal 8/32-bit shifts, full-duplex UART with queued bytes, STOP and RTC PASS',
            'Checkpoint guards: incomplete, cancelled, corrupt, stale and mismatched inputs refused; no archive or solo save changed'
        )
    }
    if ($IncludeLinkAudio) {
        # Original direct-entry cartridge generated in memory; no device or upstream download.
        Invoke-Check -Arguments @('--link-audio') -RequiredLines @(
            'Link audio routing: 4/4 modes, individual stereo PCM and volume matched',
            'Link audio queues: underrun, bounded overrun, route change, pause and reconnect PASS',
            'Link audio rewind: discarded future silent; irregular-step PCM byte-identical',
            'Link audio clocks: STOP, external wake and disabled APU leave the other voice running',
            'Link Duet guest: two cable roles, reciprocal words, both octaves and rests PASS'
        )
    }
    if ($IncludeCodecRom) {
        # This diagnostic is built by the runner; no external ROM or BIOS is needed.
        Invoke-Check -Arguments @('--bios-codecs') -RequiredLines @('BIOS codec fixtures: 40/40 (HLE; guarded output)')
    }

    if ($IncludeAffineRom) {
        Invoke-Check -Arguments @('--bios-affine') -RequiredLines @(
            'Affine matrices: 1024/1024 (HLE)',
            'Affine scenes: 6/6 (HLE; complete frames)'
        )
    }

    if ($IncludeRasterWindows) {
        Invoke-Check -Arguments @('--raster-windows') -RequiredLines @(
            'Raster window bus fixtures: 21/21',
            'Between-phase slot: reference row PASS, frame and state identical',
            'Window Loom frames: 3/3 (HLE; two distinct poses)'
        )
    }

    if ($IncludeRasterEffects) {
        Invoke-Check -Arguments @('--raster-effects') -RequiredLines @(
            'Raster colour bus fixtures: 20/20',
            'Slot paths: uniform v3 PASS, split v4 PASS, replay identical, return to v3 PASS',
            'Dense 239-boundary row and restore: PASS',
            'Prism Bands frames: 5/5 (HLE; four distinct inputs)'
        )
    }

    if ($IncludeRasterPalette) {
        Invoke-Check -Arguments @('--raster-palette') -RequiredLines @(
            'Palette bus fixtures: 22/22',
            'Palette slots: uniform v3 PASS, effects v4 PASS, palette v5 PASS, replay identical, old histories cleared',
            'All 480 sample phases, restored: PASS',
            'Palette Gems frames: 4/4 (HLE; three distinct poses)'
        )
    }

    if ($IncludeStop) {
        Invoke-Check -Arguments @('--stop') -RequiredLines @(
            'Sleep Beacon: 4/4 guest paths (HLE)',
            'STOP device checks PASS (HLE; clocks, LCD, PCM, DMA, IE/IF, input, v6 slot, v3 fallback)',
            'STOP display and IRQ handler PASS (HLE)'
        )
    }

    # Exact, author-published inputs. Never use a moving "latest" ROM.
    Get-VerifiedInput 'https://s3.amazonaws.com/mgba/tests/suite-v0-r83.zip' `
        'mgba-r83.zip' '0ecb1c65d0c3b3aba92e996e05a1523458aea3b171afca35bdcf7569e89110dd'
    Get-VerifiedInput 'https://github.com/CasualPokePlayer/gba-rtc-test/releases/download/r2/RtcTestROM.gba' `
        'RtcTestROM.gba' '0b0d6cb0567cb951933a3a40576cbaaf08185e105d7ddda52cce519a1824df94'
    Get-VerifiedInput 'https://github.com/laqieer/libsavgba/releases/download/v3.3.0/detect-save-type.gba' `
        'detect-save-type.gba' 'd579cecae5b7ce85a54b44dfe467256b963e87852a873e13f531f5a2a852d5f2'

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if ($IncludeKeypad) {
        Get-VerifiedInput 'https://github.com/mgba-emu/mgba/files/8403149/tellinglys-gba-0.01.zip' `
            'tellinglys.zip' 'dda62304b7f299a24e78c0d407af3f194bfb2275c43e512190f4e094bccac810'
        Expand-Rom 'tellinglys.zip' 'tellinglys.gba' 'tellinglys.gba' 13328
        Invoke-Check -Arguments @('--keypad') -RequiredLines @('Keypad bus, HALT, slot and host-timeline checks: 35/35')
        Invoke-Check -Arguments @('--keypad-rom', (Join-Path $scratch 'tellinglys.gba')) `
            -RequiredLines @('Telling LYs: spread and fixed-line verdicts PASS (HLE)')
    }
    if ($IncludeLinkGpio) {
        Get-VerifiedInput 'https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkGPIO_demo.gba' `
            'LinkGPIO_demo.gba' '4b6db51c35968d3258a252d8d30011472fe16cfccd19dc8fce4b8d8ffefecdf6'
        Invoke-Check -Arguments @('--link-gpio', (Join-Path $scratch 'LinkGPIO_demo.gba')) -RequiredLines @(
            'GPIO pin and access checks: 27 passed',
            'GPIO standalone: 12/12 guest screens',
            'GPIO loopback: PASS (high, fall, second fall, guest counter reset)',
            'GPIO paired ROMs: 11/11 observations; restored endpoints identical',
            'STOP via peer SO to SI: 4/4 guest paths'
        )
    }
    if ($IncludeLinkBatteries -or $IncludeCartridgeExchange -or $IncludeCartridgeTeam -or $IncludeTeamReopen) {
        Get-VerifiedInput 'https://github.com/griches/double-maze-gba/releases/download/v1.2.0/Double.Maze.gba' `
            'Double.Maze.gba' '40d43935bde5732c92faf3055d97688012d9d3f8e86d4881491f72e5d76919ce'
    }
    if ($IncludeLinkBatteries) {
        Invoke-Check -Arguments @('--link-batteries', (Join-Path $scratch 'Double.Maze.gba')) -RequiredLines @(
            'Link Ledger: 2/2 independent guest counters survived cold boot; temporary session blank',
            'Link Ledger: 3/3 independent guest counters survived cold boot; temporary session blank',
            'Link Ledger: 4/4 independent guest counters survived cold boot; temporary session blank',
            'Linked media: SRAM, both Flash sizes and banks, EEPROM 512/8192 plus unknown geometry, RTC-only cold clock PASS',
            'Battery vs checkpoint (2 seats): pending writes preserved; only newly written seat/components changed after rewind',
            'Battery vs checkpoint (4 seats): pending writes preserved; only newly written seat/components changed after rewind',
            'Linked battery guards: wrong P4/count, damage, no mid-game import, competing writer, locked retry, external change and solo isolation PASS',
            'Double Maze v1.2.0: P1 cleared a level; P2 did not; two cold game screens and complete SRAM matched raw-save controls'
        )
    }
    if ($IncludeCartridgeExchange) {
        Invoke-Check -Arguments @('--test-cartridge-exchange', (Join-Path $scratch 'Double.Maze.gba')) -RequiredLines @(
            'Save exchange seats: solo 9 into P3; 1/4/9/8 visible on all four cold guests; exported solo 9; originals identical',
            'Save exchange media: 6/6 canonical raw layouts round-trip byte-identically and cold-boot on the cartridge bus',
            'Save exchange RTC: paired files, missing sidecar, clock-only update and RTC-only cartridge cold boot PASS',
            'Save exchange guards: ROM/geometry/RTC mismatch, stale or busy source, invalid seat, damaged bank and existing destinations refused without overwrite',
            'Double Maze exchange: actual solo level imported only into P2; exported solo cold screen and all 32768 save bytes matched'
        )
    }
    if ($IncludeCartridgeTeam) {
        Invoke-Check -Arguments @('--test-cartridge-team', (Join-Path $scratch 'Double.Maze.gba')) -RequiredLines @(
            'Team Ledger: two pairs to 4, then 3 and 2; cold counters 8/1/5/4, 6/4/8 and 4/6 with correct cable IDs',
            'Team media: complete SRAM/RTC and clock-only records, both Flash banks and unknown/known EEPROM cold access PASS',
            'Team guards: duplicate, count, stale/busy inputs, damaged archive and occupied output rejected; concurrent creators produced one complete team',
            'Double Maze team: cleared level followed P1 to P4, untouched player to P2; both cold screens and full SRAM matched solo controls',
            'Team sources: both original archives remained byte-identical after composition and playing the new roster'
        )
    }
    if ($IncludeTeamReopen) {
        Invoke-Check -Arguments @('--test-team-reopen', (Join-Path $scratch 'Double.Maze.gba')) -RequiredLines @(
            'Team ROM lookup: renamed ROMs, duplicate copies, same-name decoy, missing seats, bounded files, folder scope and cancellation PASS',
            'Team reopen guards: changed/missing ROM, changed/missing archive, active lease and late cartridge substitution refused without booting',
            'Team reopen cold boots: 2/2, 3/3 and 4/4 seats from relocated cartridges; both Double Maze screens matched solo controls'
        )
    }
    if ($IncludeJoyBus) {
        Get-VerifiedInput 'https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkCube_demo.gba' `
            'LinkCube_demo.gba' 'e2717b49f3b886b6e5b3ef2d346e8ecd5d535c4378750c00feb05cc82057e815'
        Invoke-Check -Arguments @('--joybus', (Join-Path $scratch 'LinkCube_demo.gba')) -RequiredLines @(
            'JoyBus registers: 4/4 commands, wire byte order, mailbox lanes, W1C and independent IF PASS',
            'JoyBus guards: invalid packets unchanged, exclusive plug, mode gate, HALT and STOP PASS',
            'LinkCube guest: 4/4 written words displayed; priming read, 1, 1025, reset and clear PASS',
            'JoyBus solo-slot replay: 3/3 mailbox/IRQ boundaries, fresh core and final files byte-identical'
        )
    }
    if ($IncludeUart) {
        Get-VerifiedInput 'https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkUART_demo.gba' `
            'LinkUART_demo.gba' '8ea65b450c8a1b0598395ea634413eab56856984cf8743f61a7563ceba7ed50a'
        Invoke-Check -Arguments @('--uart', (Join-Path $scratch 'LinkUART_demo.gba')) -RequiredLines @(
            'UART framing: 24/24 full-duplex formats, LSB-first pins, RX and TX deadlines',
            'UART flow: four-byte FIFOs plus shifter, CTS backpressure, threshold IRQs and overrun PASS',
            'UART receive: parity, framing, rate mismatch, error readback, cancellation and STOP PASS',
            'UART checkpoints: 4/4 phases byte-identical; v1/v2 cable mismatch rejected without mutation',
            'UART Postcard: 2/2 seat orders, both guest lines and exact replies'
        )
    }
    if ($IncludeNormalSerial) {
        Get-VerifiedInput 'https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkSPI_demo.gba' `
            'LinkSPI_demo.gba' '928697269d5783b3f6572f12ef57888adb66a94c02dc08bfcb3246b49c4a881f'
        Invoke-Check -Arguments @('--normal-serial', (Join-Path $scratch 'LinkSPI_demo.gba')) -RequiredLines @(
            'Normal serial shifts: 160/160 clock edges, live data, pins and independent IRQs',
            'Normal serial boundaries: mixed widths, cancellation, idle pins and STOP PASS',
            'Normal serial checkpoints: 4/4 phases replay byte-identically; wrong cable rejected both ways',
            'LinkSPI polling: 4/4 paired guest exchanges',
            'LinkSPI async: 2/2 guest IRQ replies and checkpoint replays'
        )
    }
    if ($IncludeMultiplayer -or $IncludeGamepads) {
        Get-VerifiedInput 'https://github.com/afska/gba-link-connection/releases/download/v8.0.5/LinkCable_basic.gba' `
            'LinkCable_basic.gba' '5bf4d103898ac37105787973aaea4e2b5a62973875bcd0edba4658785cd5525b'
    }
    if ($IncludeGamepads) {
        Invoke-Check -Arguments @('--link-gamepads', $scratch) -RequiredLines @(
            'Gamepad decoding: 65536/65536 button masks; 81/81 stick positions',
            'Gamepad seats: exclusive slots, reconnect retry, neutral gate, keyboard merge and focus PASS',
            'Gamepad link ROM: 15/15 paired guest screens; host assignments survive checkpoint',
            'Gamepad STOP: split shoulders do not wake; each fresh same-seat chord wakes only its GBA'
        )
    }
    if ($IncludeMultiplayer) {
        Get-VerifiedInput 'https://github.com/mgba-emu/mgba/files/13896875/LinkRawCable_demo.zip' `
            'raw-link.zip' '3a81aae52102a76f2dbad5a0738a10d0f418972de10f598088ec670d190312cf'
        Expand-Rom 'raw-link.zip' 'LinkRawCable_demo.gba' 'LinkRawCable_demo.gba' 57064
        Invoke-Check -Arguments @('--multiplayer', $scratch) -RequiredLines @(
            'Multiplayer timing: 4/4 rates, latched words, read-only receive and independent IRQs',
            'Multiplayer lifecycle: unready peer, cancellation, reconnect and pair guards PASS',
            'Multiplayer basic: 4/4 paired guest screens',
            'Multiplayer raw: 2/2 child-first guest transfers'
        )
        if ($IncludeGroupLink) {
            Invoke-Check -Arguments @('--multiplayer-group', $scratch) -RequiredLines @(
                'Group packet timing: 16/16 rate/participant combinations; no skipped seats, independent IRQs and clean restart',
                'Group checkpoints: 5/5 phases byte-identical, including split deadlines and a stopped middle seat',
                'Group input: four independent slots, held swap, keyboard-only and unplug PASS (synthetic samples)',
                'Group stereo: 11/11 routes, independent PCM references and silent stale readers',
                'Group Basic (3 players): 12/12 guest screens, player IDs and peer inputs',
                'Group Raw (3 players, polling): 3/3 guest replies; children waited for P1',
                'Group Raw (3 players, IRQ): 3/3 guest replies; children waited for P1',
                'Group Basic (4 players): 16/16 guest screens, player IDs and peer inputs',
                'Group Raw (4 players, polling): 4/4 guest replies; children waited for P1',
                'Group Raw (4 players, IRQ): 4/4 guest replies; children waited for P1',
                'Group guest replay: 18/18 four-screen frames, clocks, registers, PCM and final group file identical',
                'Group state guards: damaged data, wrong count, wrong P4 ROM, duplicate ports and partial saves rejected'
            )
        }
        if ($IncludeMultiplayerState) {
            Invoke-Check -Arguments @('--multiplayer-state', $scratch) -RequiredLines @(
                'Pair state timing: 5/5 phases; both endpoint states, retained frames and cable identical',
                'Pair state guest replay: 97/97 paired frames; registers, clocks, LCD, PCM and final files identical',
                'Pair state guards: damaged/truncated, solo formats, P2 ROM/BIOS and locked replacement PASS'
            )
        }
    }
    $suite = Join-Path $scratch 'suite.gba'
    Expand-Rom 'mgba-r83.zip' 'suite.gba' 'suite.gba' 524288
    if ($IncludeWindowRoms) {
        Get-VerifiedInput 'https://github.com/mgba-emu/mgba/files/10573825/test.zip' `
            'priority.zip' 'b61f1256e467733db64863d7b725023131827cdc1326a0b42d8572297801d13b'
        Get-VerifiedInput 'https://github.com/user-attachments/files/20661726/test.zip' `
            'brightness.zip' 'bd63ee4d57728892003060cfc89bad1ac29c67b69f345aaad94700f3789720c0'
        Expand-Rom 'priority.zip' 'test.gba' 'Vulcalien-OBJ-Priority.gba' 3408
        Expand-Rom 'brightness.zip' 'test.gba' 'Vulcalien-OBJ-Brightness.gba' 1276
        Invoke-Check -Arguments @('--obj-windows', $scratch) -RequiredLines @(
            'OBJ-window priority: 64/64 settings (20x20 target and border)',
            'OBJ-window brightness: 2/2 full frames'
        )
        Invoke-Check -Arguments @('--window-scenes') -RequiredLines @('Window compositor scenes: 20/20 (full analytical frames)')
    }
    if ($IncludeSpriteFetch) {
        Get-VerifiedInput 'https://github.com/mgba-emu/mgba/files/13465106/max_sprites.zip' `
            'max-sprites.zip' 'e52019ca640b8e9f6d7843b6d095f2b16b9df35a5429c65fb9dfa472af9e01e6'
        Expand-Rom 'max-sprites.zip' 'max_sprites.gba' 'max-sprites.gba' 99472
        Invoke-Check -Arguments @('--max-sprites', (Join-Path $scratch 'max-sprites.gba')) `
            -RequiredLines @('Max Sprites: reference frame and OAM toggle PASS')
        Invoke-Check -Arguments @('--sprite-fetch') -RequiredLines @(
            'OBJ fetch workloads: 18/18; unlimited controls: 18/18',
            'Interval latch: 12/0/12 red pixels; restored frame identical; PASS'
        )
    }
    Invoke-Check -Arguments @($suite, 'all') -RequiredLines @('Automated checks: 6914/6914 (HLE)')
    Invoke-Check -Arguments @($suite, 'video') -RequiredLines @('Video comparisons: 5/5 (not part of ROM score)')
    Invoke-Check -Arguments @('--cartridge-roms', $scratch) -RequiredLines @(
        'RTC presence + 17/17 explicit state-machine tests: PASS',
        'EEPROM 512 bytes: ROM screen, length and contents PASS',
        'EEPROM 8192 bytes: ROM screen, length and contents PASS'
    )
    if ($env:GITHUB_STEP_SUMMARY) {
        @'
### Windows validation · HLE, no BIOS

| Test | Verified result |
| --- | --- |
| Core/bus self-test | Passed |
| mGBA v0-r83 | 6,914 / 6,914 automated checks; fresh boot per group |
| mGBA video | 5 / 5 scenes, zero differing pixels |
| GBA RTC Test r2 | Clock detected; 17 / 17 named serial-interface tests |
| libsavgba v3.3.0 detector | 512-byte and 8-KiB EEPROM: screen and entire raw save matched |

No commercial games, BIOS, battery files or downloaded test ROMs are uploaded by this job.
'@ | Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        if ($IncludeCodecRom) {
            'Original BIOS data ROM: **40/40** guarded Huffman and differential-filter fixtures (HLE).' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeAffineRom) {
            'Affine BIOS: **1,024/1,024** matrix records and **6/6** complete reference frames (HLE).' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeWindowRoms) {
            'Vulcalien OBJ windows: **64/64** priority settings, **2/2** brightness frames. Separate analytical scenes: **20/20**.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeSpriteFetch) {
            'Max Sprites: published frame matched and OAM toggle passed. OBJ fetch: **18/18** limited and **18/18** unlimited workload controls; scanline/slot replay passed.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeRasterWindows) {
            'Raster windows: **21/21** timed bus fixtures; mid-dot slot replay and all **3/3** Window Loom captures passed.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeRasterEffects) {
            'Colour raster: **20/20** timed bus fixtures; sparse-slot, dense-row and Prism Bands checks passed. DMA position and colour rounding are reported separately.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeRasterPalette) {
            'Palette RAM: **22/22** timed bus fixtures, split CPU/DMA word writes, dense and mid-dot restores, and all **4/4** full-frame Palette Gems checkpoints passed.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeKeypad) {
            'Input: **35/35** keypad checks. The original Telling LYs? ROM displays **Pass** for spread input and **Incorrect behavior** for the deliberately fixed-line control.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeStop) {
            'STOP: **4/4** guest paths, frozen peripherals, external input wake, guest IRQ handler and sleeping slot replay passed (HLE).' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeCheckpointOpen) {
            'Direct checkpoint open: exact paused frames and continued timelines for 2-4 GBA, normal serial and UART; stale or mismatched files rejected.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeTeamReopen) {
            'Reopen saved team: renamed cartridges resolved for 2, 3 and 4 seats; missing, changed and cancelled selections did not start a game.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeCartridgeTeam) {
            'Team Builder: two pairs merged, four seats reduced to three and two; source files unchanged, mixed media and Double Maze cold boots verified.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeCartridgeExchange) {
            'Save exchange: one seat changed, **6/6** canonical memory layouts, independent RTC handling and a Double Maze solo-to-link-to-solo cold restart passed.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeLinkBatteries) {
            'Linked cartridge progress: independent cold starts at 2, 3 and 4 seats; Double Maze cold screens and SRAM matched; rewind and locked-file retry passed.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeJoyBus) {
            'JoyBus: **4/4** host commands, **4/4** words on the original guest screen, IRQ-driven send/reset and **3/3** single-state replay boundaries.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeUart) {
            'UART: **24/24** duplex formats, crossed CTS, FIFO/IRQ/error checks, **4/4** checkpoint phases and two Postcard/LinkUART guest seat orders.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeNormalSerial) {
            'Normal 8/32-bit serial: **160/160** clock edges, **4/4** LinkSPI polling exchanges, **2/2** async replies and **4/4** checkpoint phases.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeGamepads) {
            'Two XInput seats: **15/15** guest-screen checks with synthetic pad samples, all digital masks, stick boundaries, and independent STOP wake.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeLinkAudio) {
            'Link audio: **4/4** stereo routes, silent stale readers, STOP/wake and sample-identical rewind; Link Duet tones checked from PCM.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeGroupLink) {
            'Three/four-player cable: **28/28** Basic guest screens, polling and IRQ on every Raw seat, **16/16** rate/count cases, group replay and **11/11** stereo routes.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeMultiplayerState) {
            'Pair checkpoints: **5/5** cable phases and **97/97** paired replay frames; rejection leaves both live endpoints unchanged.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeMultiplayer) {
            'Local multiplayer: **4/4** two-screen input cases, **2/2** child-first transfers and all **4** reference baud deadlines passed.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
        if ($IncludeLinkGpio) {
            'Link GPIO: **12/12** standalone screens, **11/11** paired observations, loopback and **4/4** peer-driven STOP wakes passed.' |
                Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Append
        }
    }
} finally {
    Pop-Location
    Remove-Item -LiteralPath $scratch -Force -Recurse
}
