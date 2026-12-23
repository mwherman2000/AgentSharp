<#
REQUEST RECEIVED (verbatim):
"create and run a console app or script that makes a random farting sound. Choose your favorite
language. Add comment that includes a copy of the request you received and a 1-2 sentence abstract
of your approach to the solution including the language you chose."

ABSTRACT OF APPROACH:
Written in PowerShell (my favorite for a quick, dependency-free, cross-session Windows script -- it
ships on every box I run on and can synthesize and play audio with nothing but .NET's built-ins).
The script synthesizes a short 16-bit PCM WAV in memory from scratch: a random number (3-6) of noisy,
low-frequency "pulses," each with its own random pitch, duration, and exponential decay envelope plus
a crude low-pass filter to round off the harshness into something plausibly flatulent, then writes a
WAV header, saves it to a temp file, and plays it synchronously with System.Media.SoundPlayer.
#>

[CmdletBinding()]
param(
    [int]$Seed = -1
)

if ($Seed -ge 0) {
    $rng = New-Object System.Random($Seed)
} else {
    $rng = New-Object System.Random
}

function Get-RandDouble {
    param([double]$Min, [double]$Max)
    return $Min + ($rng.NextDouble() * ($Max - $Min))
}

$sampleRate = 44100

# --- Build the pulse train -------------------------------------------------
$pulseCount = $rng.Next(3, 7)   # 3..6 pulses
$allSamples = New-Object System.Collections.Generic.List[double]

for ($p = 0; $p -lt $pulseCount; $p++) {

    $durationSec   = Get-RandDouble -Min 0.09 -Max 0.42
    $baseFreq      = Get-RandDouble -Min 55   -Max 160      # low rumble register
    $freqDriftEnd  = Get-RandDouble -Min 0.5  -Max 1.3       # pitch glide multiplier
    $noiseMix      = Get-RandDouble -Min 0.35 -Max 0.75       # how "wet"/noisy vs tonal
    $amplitude     = Get-RandDouble -Min 0.55 -Max 1.0
    $decayShape    = Get-RandDouble -Min 2.5  -Max 7.0        # steeper = snappier cutoff

    $n = [int]($durationSec * $sampleRate)
    $phase = 0.0
    $lpState = 0.0   # one-pole low-pass filter state, for that rounded "brrrt" tone

    for ($i = 0; $i -lt $n; $i++) {
        $t = $i / [double]$n

        # envelope: fast-ish attack, exponential decay to (near) silence
        $env = [double]([Math]::Pow(1 - $t, $decayShape)) * (1 - [Math]::Exp(-$t * 40))

        # pitch glide across the pulse
        $freq = $baseFreq * (1 + ($freqDriftEnd - 1) * $t)
        $phase += 2 * [Math]::PI * $freq / $sampleRate
        $tone = [Math]::Sin($phase)

        $noise = ($rng.NextDouble() * 2 - 1)

        $raw = ($tone * (1 - $noiseMix)) + ($noise * $noiseMix)

        # one-pole low-pass to soften harsh noise into a rounder, bassier sound
        $lpState += ($raw - $lpState) * 0.18
        $sample = $lpState * $env * $amplitude

        $allSamples.Add($sample)
    }

    # tiny random gap of near-silence between pulses (except after the last one)
    if ($p -lt $pulseCount - 1) {
        $gapSec = Get-RandDouble -Min 0.01 -Max 0.08
        $gapN = [int]($gapSec * $sampleRate)
        for ($g = 0; $g -lt $gapN; $g++) { $allSamples.Add(0.0) }
    }
}

# --- Normalize and convert to 16-bit PCM -----------------------------------
$peak = 0.0001
foreach ($s in $allSamples) { if ([Math]::Abs($s) -gt $peak) { $peak = [Math]::Abs($s) } }
$scale = 0.9 / $peak

$pcm = New-Object System.Collections.Generic.List[byte]
foreach ($s in $allSamples) {
    $v = [int]([Math]::Round(($s * $scale) * 32767))
    if ($v -gt 32767) { $v = 32767 }
    if ($v -lt -32768) { $v = -32768 }
    $bytes = [BitConverter]::GetBytes([int16]$v)
    $pcm.Add($bytes[0]); $pcm.Add($bytes[1])
}

# --- Write a minimal 44-byte WAV header + data -----------------------------
$dataBytes = $pcm.ToArray()
$dataLen   = $dataBytes.Length
$byteRate  = $sampleRate * 2   # mono, 16-bit
$blockAlign = 2

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($ms)

$bw.Write([char[]]"RIFF")
$bw.Write([int32](36 + $dataLen))
$bw.Write([char[]]"WAVE")
$bw.Write([char[]]"fmt ")
$bw.Write([int32]16)          # PCM fmt chunk size
$bw.Write([int16]1)           # PCM format
$bw.Write([int16]1)           # mono
$bw.Write([int32]$sampleRate)
$bw.Write([int32]$byteRate)
$bw.Write([int16]$blockAlign)
$bw.Write([int16]16)          # bits per sample
$bw.Write([char[]]"data")
$bw.Write([int32]$dataLen)
$bw.Write($dataBytes)
$bw.Flush()

$wavPath = Join-Path $env:TEMP ("fart_{0}.wav" -f ([Guid]::NewGuid().ToString("N")))
[System.IO.File]::WriteAllBytes($wavPath, $ms.ToArray())

Write-Host ("Generated {0} pulses, {1} total samples ({2:N2}s) -> {3}" -f `
    $pulseCount, $allSamples.Count, ($allSamples.Count / [double]$sampleRate), $wavPath)

# --- Play it ----------------------------------------------------------------
Add-Type -AssemblyName System.Windows.Forms  # harmless if unused; keeps SoundPlayer deps happy
$player = New-Object System.Media.SoundPlayer($wavPath)
$player.PlaySync()

Write-Host "Done. If you want another random one, just run the script again (or pass -Seed N to reproduce)."
