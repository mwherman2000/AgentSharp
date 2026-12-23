<#
.SYNOPSIS
    Synthesizes and plays a farting sound. No external assets, no internet --
    just raw PCM math written into a WAV file in memory, then played back.

.DESCRIPTION
    The "fart" is built from three layered components over ~0.6s at 44.1kHz/16-bit mono:
      1. A low-frequency buzzy tone (sum of a couple of harmonics) that sweeps down in
         pitch, giving the characteristic "brrrrp" register drop.
      2. Filtered noise (simple one-pole low-pass on white noise) for the breathy/wet texture.
      3. A slow tremolo/amplitude wobble so it doesn't sound like a constant drone.
    An envelope (fast attack, slow decay) shapes the whole thing so it starts strong and
    trails off.

.EXAMPLE
    pwsh ./Fart-Sound.ps1
#>

[CmdletBinding()]
param(
    [double]$DurationSeconds = 0.6,
    [int]$SampleRate = 44100
)

function New-FartWav {
    param(
        [double]$DurationSeconds,
        [int]$SampleRate
    )

    $sampleCount = [int]($DurationSeconds * $SampleRate)
    $samples = New-Object double[] $sampleCount

    $rand = New-Object System.Random(42)
    $noiseLpState = 0.0

    for ($i = 0; $i -lt $sampleCount; $i++) {
        $t = $i / [double]$SampleRate
        $progress = $i / [double]$sampleCount   # 0..1 over the whole fart

        # 1) Pitch sweep: starts around 130Hz, drops to ~55Hz -- the "brrrp" register drop
        $freq = 130.0 - (75.0 * $progress)
        $tone = [Math]::Sin(2 * [Math]::PI * $freq * $t) * 0.6
        $tone += [Math]::Sin(2 * [Math]::PI * ($freq * 1.8) * $t) * 0.25   # a rattly harmonic

        # 2) Filtered white noise for breathiness
        $whiteNoise = ($rand.NextDouble() * 2.0) - 1.0
        $noiseLpState = $noiseLpState + 0.25 * ($whiteNoise - $noiseLpState)
        $noise = $noiseLpState * 0.5

        # 3) Slow wobble (tremolo), ~14Hz, so amplitude flutters like a real raspberry
        $wobble = 0.7 + 0.3 * [Math]::Sin(2 * [Math]::PI * 14 * $t)

        # Envelope: quick attack, long decay to silence
        $attack = [Math]::Min(1.0, $i / ($SampleRate * 0.02))
        $decay = [Math]::Pow(1.0 - $progress, 1.4)
        $envelope = $attack * $decay

        $sample = ($tone + $noise) * $wobble * $envelope
        $samples[$i] = $sample
    }

    # Normalize to avoid clipping
    $max = ($samples | Measure-Object -Maximum).Maximum
    $min = ($samples | Measure-Object -Minimum).Minimum
    $peak = [Math]::Max([Math]::Abs($max), [Math]::Abs($min))
    if ($peak -eq 0) { $peak = 1 }
    $scale = 0.9 / $peak

    $bytesPerSample = 2
    $dataSize = $sampleCount * $bytesPerSample
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)

    # RIFF header
    $bw.Write([char[]]"RIFF")
    $bw.Write([int32](36 + $dataSize))
    $bw.Write([char[]]"WAVE")

    # fmt chunk
    $bw.Write([char[]]"fmt ")
    $bw.Write([int32]16)               # chunk size
    $bw.Write([int16]1)                # PCM
    $bw.Write([int16]1)                # mono
    $bw.Write([int32]$SampleRate)
    $bw.Write([int32]($SampleRate * $bytesPerSample))  # byte rate
    $bw.Write([int16]$bytesPerSample)  # block align
    $bw.Write([int16]16)               # bits per sample

    # data chunk
    $bw.Write([char[]]"data")
    $bw.Write([int32]$dataSize)

    foreach ($s in $samples) {
        $clamped = [Math]::Max(-1.0, [Math]::Min(1.0, $s * $scale))
        $pcm = [int16]([Math]::Round($clamped * 32767))
        $bw.Write($pcm)
    }

    $bw.Flush()
    return ,$ms.ToArray()
}

$wavBytes = New-FartWav -DurationSeconds $DurationSeconds -SampleRate $SampleRate
$tempFile = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), "fart-$(Get-Random).wav")
[System.IO.File]::WriteAllBytes($tempFile, $wavBytes)

Write-Host "Generated $($wavBytes.Length) bytes of pure, artisanal fart -> $tempFile"

if ($IsWindows -or ($null -eq $IsWindows)) {
    Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue | Out-Null
    $player = New-Object System.Media.SoundPlayer($tempFile)
    $player.PlaySync()
}
elseif ($IsMacOS) {
    afplay $tempFile
}
else {
    # Linux: try paplay, then aplay
    if (Get-Command paplay -ErrorAction SilentlyContinue) {
        paplay $tempFile
    } elseif (Get-Command aplay -ErrorAction SilentlyContinue) {
        aplay $tempFile
    } else {
        Write-Warning "No audio player found (tried paplay/aplay). WAV is at $tempFile"
    }
}

Write-Host "Done. File left at $tempFile if you want to replay it."
