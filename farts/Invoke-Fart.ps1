<#
.SYNOPSIS
    Procedurally synthesizes and plays a fart sound. No samples, no NAudio,
    no downloaded assets -- just a WAV file built one sample at a time from
    a phase-accumulated sawtooth "lip buzz," a sub-octave rumble, filtered
    noise for wetness, and a slow tremolo/sputter envelope so each run sounds
    a little different, the way nature intended.

.PARAMETER Length
    Duration in seconds. Default 1.4.

.PARAMETER Pitch
    Starting frequency in Hz of the buzz (it always sweeps downward, because
    a fart that sweeps UP is a different, more alarming, phenomenon).
    Default 150.

.PARAMETER OutFile
    Where to write the WAV. Default: a temp file.

.PARAMETER Keep
    Keep the WAV file after playing instead of deleting it.

.PARAMETER NoPlay
    Synthesize and save but don't try to play it (useful on a machine with
    no audio device -- looking at you, build servers).

.EXAMPLE
    .\Invoke-Fart.ps1
    .\Invoke-Fart.ps1 -Length 2.5 -Pitch 90 -Keep -OutFile .\toot.wav
#>
param(
    [double]$Length   = 1.4,
    [double]$Pitch    = 150,
    [string]$OutFile  = (Join-Path $env:TEMP "jeff-pando-fart-$([guid]::NewGuid().ToString('N')).wav"),
    [switch]$Keep,
    [switch]$NoPlay
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function New-FartSamples {
    param(
        [double]$DurationSeconds,
        [double]$StartFreq,
        [int]$SampleRate = 44100
    )

    $n       = [int]($DurationSeconds * $SampleRate)
    $samples = New-Object double[] $n
    $rnd     = New-Object System.Random

    $endFreq      = $StartFreq * 0.42          # pitch sags as the "performance" runs out of air
    $tremFreq     = 14 + ($rnd.NextDouble() * 10)   # 14-24 Hz flutter = the "sputter"
    $tremFreq2    = 3.5 + ($rnd.NextDouble() * 3)    # a slower irregularity riding on top
    $tremPhase    = $rnd.NextDouble() * 2 * [math]::PI
    $noiseAlpha   = 0.12
    $noiseState   = 0.0
    $phase        = 0.0
    $subPhase     = 0.0

    for ($i = 0; $i -lt $n; $i++) {

        $t        = $i / $SampleRate
        $progress = $i / [double]$n

        # Descending frequency sweep (ease-out curve: fast drop then settle)
        $sweep = [math]::Pow(1 - $progress, 0.6)
        $freq  = $endFreq + ($StartFreq - $endFreq) * $sweep

        # Phase-accumulated sawtooth: avoids clicks from a time-varying frequency
        $phase += 2 * [math]::PI * $freq / $SampleRate
        if ($phase -gt 2 * [math]::PI) { $phase -= 2 * [math]::PI }
        $saw = ($phase / [math]::PI) - 1.0          # -1..1 ramp

        # Sub-harmonic rumble, one octave down, for body
        $subPhase += 2 * [math]::PI * ($freq * 0.5) / $SampleRate
        if ($subPhase -gt 2 * [math]::PI) { $subPhase -= 2 * [math]::PI }
        $sub = [math]::Sin($subPhase)

        # Low-passed noise for the "wet" texture
        $whiteNoise = ($rnd.NextDouble() * 2) - 1.0
        $noiseState = $noiseState + $noiseAlpha * ($whiteNoise - $noiseState)

        # Tremolo / sputter: product of two incommensurate low rates = irregular pulsing
        $trem = 0.55 + 0.45 * [math]::Sin(2 * [math]::PI * $tremFreq * $t + $tremPhase)
        $trem = $trem * (0.7 + 0.3 * [math]::Sin(2 * [math]::PI * $tremFreq2 * $t))

        # Overall envelope: quick attack, long decay, silence at the very end
        $attack = [math]::Min(1.0, $progress / 0.04)
        $decay  = [math]::Pow(1 - $progress, 0.8)
        $env    = $attack * $decay

        $mix = ($saw * 0.55) + ($sub * 0.30) + ($noiseState * 0.35)
        $value = $mix * $env * $trem

        if ($value -gt 1.0)  { $value = 1.0 }
        if ($value -lt -1.0) { $value = -1.0 }

        $samples[$i] = $value
    }

    return ,$samples
}

function ConvertTo-WavBytes {
    param(
        [double[]]$Samples,
        [int]$SampleRate = 44100
    )

    $bitsPerSample = 16
    $channels      = 1
    $byteRate      = $SampleRate * $channels * ($bitsPerSample / 8)
    $blockAlign    = $channels * ($bitsPerSample / 8)
    $dataSize      = $Samples.Count * 2
    $riffSize      = 36 + $dataSize

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)

    $bw.Write([char[]]"RIFF")
    $bw.Write([int32]$riffSize)
    $bw.Write([char[]]"WAVE")
    $bw.Write([char[]]"fmt ")
    $bw.Write([int32]16)                 # fmt chunk size
    $bw.Write([int16]1)                  # PCM
    $bw.Write([int16]$channels)
    $bw.Write([int32]$SampleRate)
    $bw.Write([int32]$byteRate)
    $bw.Write([int16]$blockAlign)
    $bw.Write([int16]$bitsPerSample)
    $bw.Write([char[]]"data")
    $bw.Write([int32]$dataSize)

    foreach ($s in $Samples) {
        $v = [int16]([math]::Round($s * 32767))
        $bw.Write($v)
    }

    $bw.Flush()
    return $ms.ToArray()
}

Write-Host "Composing a $Length-second fart in the key of $([math]::Round($Pitch))Hz..." -ForegroundColor DarkYellow

$samples = New-FartSamples -DurationSeconds $Length -StartFreq $Pitch
$bytes   = ConvertTo-WavBytes -Samples $samples
[System.IO.File]::WriteAllBytes($OutFile, $bytes)

Write-Host "Wrote $($bytes.Length) bytes to $OutFile"

if (-not $NoPlay) {
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue | Out-Null
        $player = New-Object System.Media.SoundPlayer
        $player.SoundLocation = $OutFile
        $player.Load()
        $player.PlaySync()
        Write-Host "Played it. You're welcome." -ForegroundColor Green
    }
    catch {
        Write-Warning "Couldn't play audio on this machine ($($_.Exception.Message)). The WAV is still at: $OutFile"
    }
}

if (-not $Keep -and -not $NoPlay) {
    try { Remove-Item $OutFile -ErrorAction SilentlyContinue } catch {}
} else {
    Write-Host "Saved at: $OutFile"
}
