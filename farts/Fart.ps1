<#
.SYNOPSIS
    Synthesizes and plays an audible farting sound. No external audio files required.

.DESCRIPTION
    Builds a 16-bit mono PCM WAV in memory by layering:
      - filtered white noise (the "raspy" texture)
      - a low-frequency wobble (makes it buzz like a lip-trill)
      - a descending sub-bass tone (gives it body/resonance)
      - an overall attack/decay envelope (so it starts loud and trails off)
    then writes it to a temp .wav file and plays it synchronously.

.PARAMETER DurationSeconds
    Roughly how long the sound should last. Default: random 0.9 - 1.6s.

.PARAMETER Times
    How many times to fart in a row. Default: 1.

.EXAMPLE
    .\Fart.ps1
    .\Fart.ps1 -Times 3
#>

param(
    [double]$DurationSeconds = 0,
    [int]$Times = 1
)

Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue | Out-Null

function New-FartWav {
    param(
        [string]$Path,
        [double]$Duration
    )

    $sampleRate = 44100
    $rnd = [System.Random]::new()

    if ($Duration -le 0) {
        $Duration = 0.9 + $rnd.NextDouble() * 0.7
    }

    $sampleCount = [int]($sampleRate * $Duration)
    $samples = New-Object double[] $sampleCount

    # Random character for this particular toot
    $wobbleHz   = 9 + $rnd.NextDouble() * 10      # buzz/trill rate
    $baseFreq   = 90 + $rnd.NextDouble() * 60      # starting sub-bass pitch
    $endFreq    = $baseFreq * (0.35 + $rnd.NextDouble() * 0.25) # pitch drops off
    $noiseMix   = 0.55 + $rnd.NextDouble() * 0.2

    # One-pole low-pass filter state (to "muffle" the raw white noise)
    $lpState = 0.0
    $lpAlpha = 0.12  # smaller = more muffled

    for ($i = 0; $i -lt $sampleCount; $i++) {
        $t = $i / $sampleRate
        $progress = $i / $sampleCount   # 0..1 across the whole sound

        # --- raw white noise, low-pass filtered for a muffled rasp ---
        $white = ($rnd.NextDouble() * 2.0) - 1.0
        $lpState = $lpState + $lpAlpha * ($white - $lpState)
        $noise = $lpState

        # --- wobble: squared sine makes a buzzy pulsing texture ---
        $wobblePhase = 2 * [Math]::PI * $wobbleHz * $t
        $wobble = [Math]::Pow([Math]::Sin($wobblePhase), 2)

        # --- descending sub-bass tone for body/resonance ---
        $freqNow = $baseFreq + ($endFreq - $baseFreq) * $progress
        $bassPhaseIncrement = 2 * [Math]::PI * $freqNow / $sampleRate
        # accumulate phase properly (simple running sum)
        if ($i -eq 0) { $script:bassPhase = 0.0 }
        $script:bassPhase += $bassPhaseIncrement
        $bass = [Math]::Sin($script:bassPhase)

        # --- overall envelope: quick attack, long decay ---
        $attack = [Math]::Min(1.0, $progress / 0.04)
        $decay  = [Math]::Pow(1.0 - $progress, 1.6)
        $envelope = $attack * $decay

        # --- combine layers ---
        $raw = ($noise * $noiseMix * $wobble) + ($bass * (1.0 - $noiseMix) * 0.9)
        $samples[$i] = $raw * $envelope
    }

    # Normalize to avoid clipping
    $maxAbs = 0.0001
    foreach ($s in $samples) { if ([Math]::Abs($s) -gt $maxAbs) { $maxAbs = [Math]::Abs($s) } }
    $gain = 0.9 / $maxAbs

    # Build 16-bit PCM WAV
    $bytesPerSample = 2
    $dataLength = $sampleCount * $bytesPerSample
    $fs = [System.IO.File]::Create($Path)
    try {
        $bw = New-Object System.IO.BinaryWriter($fs)

        # RIFF header
        $bw.Write([char[]]"RIFF")
        $bw.Write([int32](36 + $dataLength))
        $bw.Write([char[]]"WAVE")

        # fmt chunk
        $bw.Write([char[]]"fmt ")
        $bw.Write([int32]16)
        $bw.Write([int16]1)                 # PCM
        $bw.Write([int16]1)                 # mono
        $bw.Write([int32]$sampleRate)
        $bw.Write([int32]($sampleRate * $bytesPerSample))
        $bw.Write([int16]$bytesPerSample)
        $bw.Write([int16]16)                # bits per sample

        # data chunk
        $bw.Write([char[]]"data")
        $bw.Write([int32]$dataLength)

        foreach ($s in $samples) {
            $v = $s * $gain
            if ($v -gt 1.0) { $v = 1.0 }
            if ($v -lt -1.0) { $v = -1.0 }
            $intSample = [int16]([Math]::Round($v * 32767))
            $bw.Write($intSample)
        }
        $bw.Flush()
    }
    finally {
        $fs.Dispose()
    }
}

for ($n = 0; $n -lt $Times; $n++) {
    $tmpPath = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), "fart_$([Guid]::NewGuid()).wav")
    New-FartWav -Path $tmpPath -Duration $DurationSeconds

    $player = New-Object System.Media.SoundPlayer($tmpPath)
    $player.PlaySync()
    $player.Dispose()

    Remove-Item $tmpPath -ErrorAction SilentlyContinue

    if ($n -lt ($Times - 1)) {
        Start-Sleep -Milliseconds (300 + (Get-Random -Minimum 0 -Maximum 500))
    }
}
