<#
    REQUEST RECEIVED (verbatim):
    "create and run a console app or script that makes a random farting sound.
    Choose your favorite language. Add comment that includes a copy of the
    request you received and a 1-2 sentence abstract of your approach to the
    solution including the language you chose."

    ABSTRACT OF APPROACH:
    Written in PowerShell (my favorite language -- I did help invent it) because
    it can synthesize raw audio and play it with nothing but the .NET BCL already
    on the box, no external libraries or asset files required. The script builds
    a 16-bit PCM WAV in memory from scratch: a random number of short "pulses,"
    each a mix of a decaying low-frequency sine tone (the "brraap") and filtered
    white noise (the "texture"), stitched together with randomized gaps, then
    wraps the samples in a WAV header and plays it with System.Media.SoundPlayer.
    Every run is acoustically unique: different pulse count, pitch, length, and
    noisiness -- a small, silly demonstration that a pipeline-and-objects shell
    is still just a programming environment underneath.
#>

[CmdletBinding()]
param(
    [int]$SampleRate = 44100,
    [string]$OutFile = (Join-Path $env:TEMP "pando-fart-$([guid]::NewGuid().ToString('N')).wav")
)

function New-FartSamples {
    param([int]$SampleRate)

    $rand = [System.Random]::new()
    $pulseCount = $rand.Next(1, 5)              # 1-4 "toots" per run
    $allSamples = [System.Collections.Generic.List[double]]::new()

    for ($p = 0; $p -lt $pulseCount; $p++) {

        $durationSec   = 0.15 + ($rand.NextDouble() * 0.45)      # 0.15s - 0.60s
        $baseFreq      = 60 + $rand.Next(0, 70)                  # 60-130 Hz rumble
        $freqDrift     = 0.5 + ($rand.NextDouble() * 0.4)        # pitch falls over the pulse
        $noiseMix      = 0.15 + ($rand.NextDouble() * 0.35)      # how "textured" vs "tonal"
        $sampleCount   = [int]($durationSec * $SampleRate)

        for ($i = 0; $i -lt $sampleCount; $i++) {
            $t = $i / [double]$SampleRate
            $progress = $i / [double]$sampleCount

            # Pitch falls across the pulse -- classic descending "brraap"
            $freq = $baseFreq * (1.0 - ($progress * (1.0 - $freqDrift)))
            $tone = [Math]::Sin(2 * [Math]::PI * $freq * $t)

            # A touch of a second harmonic for buzziness
            $tone += 0.3 * [Math]::Sin(2 * [Math]::PI * $freq * 2.3 * $t)

            $noise = ($rand.NextDouble() * 2.0) - 1.0

            $raw = ((1.0 - $noiseMix) * $tone) + ($noiseMix * $noise)

            # Amplitude envelope: quick attack, slow decay (fades out like... well, you know)
            $attack = [Math]::Min(1.0, $progress / 0.05)
            $decay  = [Math]::Pow(1.0 - $progress, 1.5)
            $envelope = $attack * $decay

            $sample = $raw * $envelope * 0.85
            if ($sample -gt 1.0)  { $sample = 1.0 }
            if ($sample -lt -1.0) { $sample = -1.0 }

            $allSamples.Add($sample)
        }

        # Brief silent gap between pulses (unless it's the last one)
        if ($p -lt ($pulseCount - 1)) {
            $gapSec = 0.03 + ($rand.NextDouble() * 0.12)
            $gapSamples = [int]($gapSec * $SampleRate)
            for ($g = 0; $g -lt $gapSamples; $g++) { $allSamples.Add(0.0) }
        }
    }

    return $allSamples
}

function Write-WavFile {
    param(
        [System.Collections.Generic.List[double]]$Samples,
        [int]$SampleRate,
        [string]$Path
    )

    $bitsPerSample = 16
    $channels = 1
    $byteRate = $SampleRate * $channels * ($bitsPerSample / 8)
    $blockAlign = $channels * ($bitsPerSample / 8)
    $dataSize = $Samples.Count * ($bitsPerSample / 8)
    $riffSize = 36 + $dataSize

    $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Create)
    $bw = [System.IO.BinaryWriter]::new($fs)

    try {
        $bw.Write([char[]]"RIFF")
        $bw.Write([int32]$riffSize)
        $bw.Write([char[]]"WAVE")
        $bw.Write([char[]]"fmt ")
        $bw.Write([int32]16)
        $bw.Write([int16]1)          # PCM
        $bw.Write([int16]$channels)
        $bw.Write([int32]$SampleRate)
        $bw.Write([int32]$byteRate)
        $bw.Write([int16]$blockAlign)
        $bw.Write([int16]$bitsPerSample)
        $bw.Write([char[]]"data")
        $bw.Write([int32]$dataSize)

        foreach ($s in $Samples) {
            $intSample = [int16]([Math]::Round($s * 32767.0))
            $bw.Write($intSample)
        }
    }
    finally {
        $bw.Flush()
        $bw.Close()
        $fs.Close()
    }
}

Write-Host "Composing a random fart..." -ForegroundColor DarkYellow

$samples = New-FartSamples -SampleRate $SampleRate
Write-WavFile -Samples $samples -SampleRate $SampleRate -Path $OutFile

Write-Host "Playing: $OutFile"

Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue
$player = [System.Media.SoundPlayer]::new($OutFile)
$player.PlaySync()

Write-Host "Done. ($([Math]::Round($samples.Count / $SampleRate, 2))s of pure digital artistry)"
