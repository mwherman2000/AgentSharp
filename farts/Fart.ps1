<#
.SYNOPSIS
    Synthesizes and plays a farting sound. Pure PowerShell, no external assets.

.DESCRIPTION
    Builds a 16-bit PCM mono WAV in memory from scratch -- a low-frequency
    sawtooth carrier with a wobbling pitch (for the "brrrt" quality), shaped
    by an attack/decay envelope, blended with a bit of noise for raspiness.
    Two "toots" of different length and pitch are concatenated so it doesn't
    sound like a single clean tone. Writes the WAV to disk and (by default)
    plays it with System.Media.SoundPlayer.

.PARAMETER OutputPath
    Where to write the .wav file. Defaults to fart.wav next to this script.

.PARAMETER NoPlay
    Write the .wav file but do not play it. Without it the sound is played after it is generated.
    Use -NoPlay in headless/CI environments with no audio device (a switch, so it works with powershell -File too).

.EXAMPLE
    ./Fart.ps1
    ./Fart.ps1 -OutputPath C:\temp\brap.wav -NoPlay
#>
param(
    [string]$OutputPath,
    [switch]$NoPlay
)

# The default is worked out here, not in the param block: in Windows PowerShell 5.1 $PSScriptRoot is empty inside a param default
# when the script has [CmdletBinding()], and Join-Path then fails on the empty string.
if (-not $OutputPath) { $OutputPath = Join-Path $PSScriptRoot 'fart.wav' }

$sampleRate = 44100

function New-FartSegment {
    param(
        [double]$DurationSeconds,
        [double]$BaseFreq,
        [double]$WobbleFreq,
        [double]$WobbleDepth,
        [double]$NoiseMix,
        [int]$Seed
    )

    $n = [int]($DurationSeconds * $sampleRate)
    $rand = [System.Random]::new($Seed)
    $samples = New-Object double[] $n

    $phase = 0.0
    for ($i = 0; $i -lt $n; $i++) {
        $t = $i / $sampleRate

        # Envelope: fast attack, long decay, slight sputter near the tail.
        $attack  = [Math]::Min(1.0, $t / 0.015)
        $decay   = [Math]::Exp(-$t * (2.2 / $DurationSeconds))
        $sputter = 1.0 + 0.15 * [Math]::Sin(2 * [Math]::PI * 23 * $t)
        $env = $attack * $decay * $sputter

        # Wobbling fundamental frequency -> the "brrrt" character.
        $freq = $BaseFreq + $WobbleDepth * [Math]::Sin(2 * [Math]::PI * $WobbleFreq * $t)
        $phase += 2 * [Math]::PI * $freq / $sampleRate

        # Sawtooth carrier (buzzier than a plain sine).
        $normPhase = ($phase % (2 * [Math]::PI)) / (2 * [Math]::PI)
        $saw = 2.0 * $normPhase - 1.0

        # Raspy noise component.
        $noise = ($rand.NextDouble() * 2.0 - 1.0)

        $signal = (1 - $NoiseMix) * $saw + $NoiseMix * $noise
        $samples[$i] = [Math]::Max(-1.0, [Math]::Min(1.0, $env * $signal))
    }
    return $samples
}

# Two toots: a longer low one, then a shorter higher "punctuation" one.
$seg1 = New-FartSegment -DurationSeconds 0.9  -BaseFreq 95  -WobbleFreq 7  -WobbleDepth 35 -NoiseMix 0.28 -Seed 1
$gap  = New-Object double[] ([int](0.12 * $sampleRate))   # brief silence
$seg2 = New-FartSegment -DurationSeconds 0.45 -BaseFreq 140 -WobbleFreq 10 -WobbleDepth 50 -NoiseMix 0.35 -Seed 2

$all = New-Object System.Collections.Generic.List[double]
$all.AddRange([double[]]$seg1)
$all.AddRange([double[]]$gap)
$all.AddRange([double[]]$seg2)

# --- Encode as 16-bit PCM WAV ---
$bitsPerSample = 16
$channels = 1
$byteRate = $sampleRate * $channels * ($bitsPerSample / 8)
$blockAlign = $channels * ($bitsPerSample / 8)
$dataLength = $all.Count * 2
$chunkSize = 36 + $dataLength

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($ms)

$bw.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
$bw.Write([int32]$chunkSize)
$bw.Write([Text.Encoding]::ASCII.GetBytes('WAVE'))
$bw.Write([Text.Encoding]::ASCII.GetBytes('fmt '))
$bw.Write([int32]16)
$bw.Write([int16]1)                 # PCM
$bw.Write([int16]$channels)
$bw.Write([int32]$sampleRate)
$bw.Write([int32]$byteRate)
$bw.Write([int16]$blockAlign)
$bw.Write([int16]$bitsPerSample)
$bw.Write([Text.Encoding]::ASCII.GetBytes('data'))
$bw.Write([int32]$dataLength)

foreach ($s in $all) {
    $val = [int16]([Math]::Round($s * 32767))
    $bw.Write($val)
}
$bw.Flush()

[System.IO.File]::WriteAllBytes($OutputPath, $ms.ToArray())
$bw.Dispose(); $ms.Dispose()

Write-Host "Wrote $($all.Count) samples ($([Math]::Round($all.Count / $sampleRate, 2))s) to $OutputPath"

if (-not $NoPlay) {
    try {
        $player = New-Object System.Media.SoundPlayer($OutputPath)
        $player.PlaySync()
    } catch {
        Write-Warning "Couldn't play audio (no audio device in this environment?): $($_.Exception.Message)"
        Write-Host "The .wav file was still generated at $OutputPath -- play it manually."
    }
}
