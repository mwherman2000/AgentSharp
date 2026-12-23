<#
.SYNOPSIS
    Farty.ps1 -- a procedurally synthesized flatulence simulator.
.DESCRIPTION
    Synthesizes a short, multi-toot "fart" sound entirely from math (no sample
    library, no internet call, no external binary) and writes it as a 16-bit
    PCM WAV file. By default it also plays the result through the default
    audio device using System.Media.SoundPlayer.

    Why PowerShell, and not C# or Python: it ships complete with .NET's
    numeric and audio stack, needs no project file, no package restore, no
    compile step -- one file, zero dependencies, runs the same on any box
    with PowerShell 5.1+ or 7+. That portability-by-design is the whole
    pitch, and it happens to be the same design bet PowerShell itself made.
.PARAMETER OutputPath
    Where to write the .wav file. Defaults to a file in the system temp folder.
.PARAMETER Seed
    Random seed, for a reproducible (if that's really the word you want) fart.
    Omit it for a fresh one each run.
.PARAMETER NoPlay
    Write the WAV file but don't play it -- useful for CI, headless boxes, or
    testing this script without annoying your open-plan office.
.EXAMPLE
    ./Farty.ps1
.EXAMPLE
    ./Farty.ps1 -Seed 42 -OutputPath C:\temp\brap.wav -NoPlay
#>
[CmdletBinding()]
param(
    [string]$OutputPath = (Join-Path $env:TEMP "farty_$([guid]::NewGuid().ToString('N').Substring(0,8)).wav"),
    [int]$Seed = -1,
    [switch]$NoPlay
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$sampleRate = 44100
$rand = if ($Seed -ge 0) { [Random]::new($Seed) } else { [Random]::new() }

function New-Toot {
    param(
        [double]$DurationSeconds,
        [double]$BaseFreq,
        [double]$FreqDrop,
        [double]$NoiseAmount,
        [double]$Amplitude,
        [Random]$Rand,
        [int]$SampleRate
    )
    $n = [int]($DurationSeconds * $SampleRate)
    $samples = New-Object double[] $n
    for ($i = 0; $i -lt $n; $i++) {
        $t = $i / [double]$SampleRate
        $frac = $i / [double]$n
        # pitch glides down across the toot, with a low wobble layered in (the "buzz")
        $freq = $BaseFreq - ($FreqDrop * $frac)
        $wobble = 6.0 * [Math]::Sin(2 * [Math]::PI * 35 * $t)
        $phase = 2 * [Math]::PI * ($freq + $wobble) * $t
        # sawtooth-ish core -- richer harmonics than a sine, sounds "brassier"
        $core = 2.0 * ((($phase / (2 * [Math]::PI)) % 1.0)) - 1.0
        $noise = (($Rand.NextDouble() * 2.0) - 1.0) * $NoiseAmount
        # envelope: quick attack, slower decay, tapered tail
        $env = [Math]::Min(1.0, $frac * 12.0) * [Math]::Pow(1.0 - $frac, 0.6)
        $samples[$i] = $Amplitude * $env * ($core * (1 - $NoiseAmount) + $noise)
    }
    return $samples
}

$allSamples = New-Object System.Collections.Generic.List[double]

$tootCount = $rand.Next(3, 7)
for ($k = 0; $k -lt $tootCount; $k++) {
    $dur = 0.15 + $rand.NextDouble() * 0.45
    $baseFreq = 70 + $rand.NextDouble() * 90
    $drop = 10 + $rand.NextDouble() * 40
    $noiseAmt = 0.15 + $rand.NextDouble() * 0.25
    $amp = 0.5 + $rand.NextDouble() * 0.4
    $toot = New-Toot -DurationSeconds $dur -BaseFreq $baseFreq -FreqDrop $drop `
        -NoiseAmount $noiseAmt -Amplitude $amp -Rand $rand -SampleRate $sampleRate
    $allSamples.AddRange([double[]]$toot)

    # silence gap between toots
    $gap = 0.03 + $rand.NextDouble() * 0.18
    $gapN = [int]($gap * $sampleRate)
    for ($g = 0; $g -lt $gapN; $g++) { $allSamples.Add(0.0) }
}

# convert to 16-bit PCM little-endian
$pcm = New-Object System.Collections.Generic.List[byte]
foreach ($s in $allSamples) {
    $clamped = [Math]::Max(-1.0, [Math]::Min(1.0, $s))
    $val = [int16]([Math]::Round($clamped * 32767))
    $bytes = [BitConverter]::GetBytes($val)
    $pcm.Add($bytes[0]); $pcm.Add($bytes[1])
}

$dataBytes = $pcm.ToArray()
$dataLength = $dataBytes.Length
$byteRate = $sampleRate * 2
$blockAlign = 2

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($ms)
$bw.Write([Text.Encoding]::ASCII.GetBytes("RIFF"))
$bw.Write([int32](36 + $dataLength))
$bw.Write([Text.Encoding]::ASCII.GetBytes("WAVE"))
$bw.Write([Text.Encoding]::ASCII.GetBytes("fmt "))
$bw.Write([int32]16)
$bw.Write([int16]1)        # PCM
$bw.Write([int16]1)        # mono
$bw.Write([int32]$sampleRate)
$bw.Write([int32]$byteRate)
$bw.Write([int16]$blockAlign)
$bw.Write([int16]16)       # bits per sample
$bw.Write([Text.Encoding]::ASCII.GetBytes("data"))
$bw.Write([int32]$dataLength)
$bw.Write($dataBytes)
$bw.Flush()

[System.IO.File]::WriteAllBytes($OutputPath, $ms.ToArray())
$bw.Close()
$ms.Close()

Write-Host "Wrote $($allSamples.Count) samples ($([Math]::Round($allSamples.Count / $sampleRate, 2))s, $tootCount toots) to $OutputPath"

if (-not $NoPlay) {
    try {
        $player = New-Object System.Media.SoundPlayer($OutputPath)
        $player.PlaySync()
    } catch {
        Write-Warning "Couldn't play audio directly ($($_.Exception.Message)); the WAV file is still on disk at $OutputPath."
    }
}
