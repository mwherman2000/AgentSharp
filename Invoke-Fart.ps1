<#
.SYNOPSIS
    Invoke-Fart: a procedurally synthesized flatulence sound.

.DESCRIPTION
    Synthesizes a short burst of low-frequency, noise-modulated PCM audio -- the acoustic
    signature of a fart being a wobbling fundamental around 80-150 Hz, turbulent noise
    riding on top of it, and a fast-attack / slow, uneven-decay amplitude envelope -- writes
    it out as a standard 16-bit mono WAV file, and plays it. No sample library, no external
    dependencies: it's math, a WAV header, and a bit of undignified enthusiasm.

.PARAMETER OutputPath
    Where to write the generated WAV file. Defaults to fart.wav next to this script.

.PARAMETER DurationSeconds
    How long the event lasts. Default 1.1 seconds.

.PARAMETER Seed
    Random seed, for reproducible flatulence. Omit for a fresh one every time.

.EXAMPLE
    ./Invoke-Fart.ps1
    Generates and plays fart.wav.

.EXAMPLE
    ./Invoke-Fart.ps1 -DurationSeconds 2.5 -Seed 42 -OutputPath C:\temp\evidence.wav
    Generates a longer, reproducible, specifically-located fart.
#>
param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'fart.wav'),
    [double]$DurationSeconds = 1.1,
    [int]$Seed = -1
)

$sampleRate = 44100
$numSamples = [int]($sampleRate * $DurationSeconds)
$rng = if ($Seed -ge 0) { [Random]::new($Seed) } else { [Random]::new() }

# 16-bit signed mono PCM buffer
$bytesPerSample = 2
$data = New-Object byte[] ($numSamples * $bytesPerSample)

$baseFreq = 95.0
$noiseState = 0.0

for ($i = 0; $i -lt $numSamples; $i++) {

    $t = $i / $sampleRate

    # Slow pitch wobble -- the wavering character of the fundamental tone
    $wobble = [Math]::Sin(2 * [Math]::PI * 4.0 * $t) * 25.0 + [Math]::Sin(2 * [Math]::PI * 11.0 * $t) * 10.0
    $freq = $baseFreq + $wobble

    # Tone component (fundamental plus two harmonics for a "brassier" edge)
    $phaseArg = 2 * [Math]::PI * $freq * $t
    $tone = [Math]::Sin($phaseArg) + 0.5 * [Math]::Sin(2 * $phaseArg) + 0.3 * [Math]::Sin(3 * $phaseArg)

    # Turbulence: filtered random noise (leaky integrator so it isn't pure static)
    $raw = ($rng.NextDouble() * 2.0) - 1.0
    $noiseState = $noiseState * 0.85 + $raw * 0.15
    $noise = $noiseState

    # Amplitude envelope: fast attack, uneven decay with a secondary "pulse"
    $attack = 1 - [Math]::Exp(-$t * 80)
    $decay = [Math]::Exp(-$t * 2.6)
    $pulse = 1 + 0.35 * [Math]::Sin(2 * [Math]::PI * 7.0 * $t) * [Math]::Exp(-$t * 1.5)
    $envelope = $attack * $decay * $pulse

    $sample = ($tone * 0.55 + $noise * 0.65) * $envelope

    if ($sample -gt 1.0) { $sample = 1.0 }
    if ($sample -lt -1.0) { $sample = -1.0 }
    $intSample = [int16]([Math]::Round($sample * 32000))

    $offset = $i * 2
    $bytes = [BitConverter]::GetBytes($intSample)
    $data[$offset] = $bytes[0]
    $data[$offset + 1] = $bytes[1]
}

# ---- Assemble a standard RIFF/WAVE/PCM file ----
$byteRate = $sampleRate * $bytesPerSample
$blockAlign = $bytesPerSample
$dataSize = $data.Length
$riffSize = 36 + $dataSize

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($ms)

$bw.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
$bw.Write([int]$riffSize)
$bw.Write([Text.Encoding]::ASCII.GetBytes('WAVE'))
$bw.Write([Text.Encoding]::ASCII.GetBytes('fmt '))
$bw.Write([int]16)          # fmt chunk size
$bw.Write([int16]1)         # PCM format tag
$bw.Write([int16]1)         # mono
$bw.Write([int]$sampleRate)
$bw.Write([int]$byteRate)
$bw.Write([int16]$blockAlign)
$bw.Write([int16]16)        # bits per sample
$bw.Write([Text.Encoding]::ASCII.GetBytes('data'))
$bw.Write([int]$dataSize)
$bw.Write($data)
$bw.Flush()

[System.IO.File]::WriteAllBytes($OutputPath, $ms.ToArray())
$bw.Close(); $ms.Close()

Write-Host "Generated $([Math]::Round($DurationSeconds,2))s of synthetic flatulence -> $OutputPath"

try {
    $player = New-Object System.Media.SoundPlayer($OutputPath)
    $player.PlaySync()
}
catch {
    Write-Warning "Couldn't play audio on this system ($($_.Exception.Message)); the WAV file is still at $OutputPath"
}
