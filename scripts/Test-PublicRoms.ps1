# Run from any directory on Windows with the .NET 8 SDK. With -Runner, validate
# an extracted release instead of building. No BIOS or real game saves are used.
[CmdletBinding()]
param([string]$Runner, [switch]$IncludeCodecRom, [switch]$IncludeAffineRom)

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

    # Exact, author-published inputs. Never use a moving "latest" ROM.
    Get-VerifiedInput 'https://s3.amazonaws.com/mgba/tests/suite-v0-r83.zip' `
        'mgba-r83.zip' '0ecb1c65d0c3b3aba92e996e05a1523458aea3b171afca35bdcf7569e89110dd'
    Get-VerifiedInput 'https://github.com/CasualPokePlayer/gba-rtc-test/releases/download/r2/RtcTestROM.gba' `
        'RtcTestROM.gba' '0b0d6cb0567cb951933a3a40576cbaaf08185e105d7ddda52cce519a1824df94'
    Get-VerifiedInput 'https://github.com/laqieer/libsavgba/releases/download/v3.3.0/detect-save-type.gba' `
        'detect-save-type.gba' 'd579cecae5b7ce85a54b44dfe467256b963e87852a873e13f531f5a2a852d5f2'

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $suite = Join-Path $scratch 'suite.gba'
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $scratch 'mgba-r83.zip'))
    try {
        $member = $archive.GetEntry('suite.gba')
        if (-not $member -or $member.Length -ne 524288) { throw 'Unexpected suite archive layout.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($member, $suite)
    } finally {
        $archive.Dispose()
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
    }
} finally {
    Pop-Location
    Remove-Item -LiteralPath $scratch -Force -Recurse
}
