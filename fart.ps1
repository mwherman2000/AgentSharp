# fart.ps1 -- a synthesized digital flatulence, rendered as raw 16-bit PCM
# and played back through System.Media.SoundPlayer.
#
# Because even dignity deserves a well-architected implementation: this isn't
# [console]::beep() noise -- it's a real WAV file, built sample-by-sample from
# a drooping fundamental tone, a sub-harmonic for body, broadband noise for
# "texture", and an irregular burst envelope so it sputters instead of hums.
#
# Usage:  pwsh -File .\fart.ps1 [-DurationSeconds 1.3] [-SampleRate 44100] [-Seed 42] [-OutFile path]

param(
    [double]$DurationSeconds = 1.3,
    [int]$SampleRate = 44100,
    [int]$Seed = 42,
    [string]$OutFile
)

function New-FartWav {
    param(
        [double]$DurationSeconds,
        [int]$SampleRate,
        [int]$Seed
    )

    $rng = [System.Random]::new($Seed)
    $totalSamples = [int]($DurationSeconds * $SampleRate)
    $samples = New-Object 'int16[]' $totalSamples

    $phase = 0.0
    for ($i = 0; $i -lt $totalSamples; $i++) {
        $t = $i / $SampleRate
        $progress = $t / $DurationSeconds

        # Fundamental pitch droops over time -- the signature "brraaap" decay,
        # with a slow wobble riding on top so it isn't a clean glide.
        $freq = 170 - (120 * $progress) + (15 * [Math]::Sin(2 * [Math]::PI * 3.0 * $t))

        $phase += 2 * [Math]::PI * $freq / $SampleRate
        $tone = [Math]::Sin($phase)

        # A second, lower harmonic for body/resonance.
        $subTone = [Math]::Sin($phase * 0.5)

        # Sputtering amplitude envelope: irregular bursts, not a smooth tone.
        $burstFreq = 7.0 + 4.0 * [Math]::Sin(2 * [Math]::PI * 1.3 * $t)
        $burstEnv = [Math]::Pow([Math]::Abs([Math]::Sin([Math]::PI * $burstFreq * $t)), 0.6)

        # Broadband noise for the "wet" texture.
        $noise = ($rng.NextDouble() * 2.0 - 1.0)

        # Overall fade in/out so playback doesn't click at the edges.
        $fade = [Math]::Min(1.0, [Math]::Min($t / 0.05, (($DurationSeconds - $t) / 0.15)))
        $fade = [Math]::Max(0.0, $fade)

        $mixed = ($tone * 0.55 + $subTone * 0.25 + $noise * 0.3) * $burstEnv * $fade

        $value = [int]([Math]::Round($mixed * 32000))
        if ($value -gt 32767) { $value = 32767 }
        if ($value -lt -32768) { $value = -32768 }
        $samples[$i] = [int16]$value
    }

    $byteCount = $totalSamples * 2
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $ascii = [System.Text.Encoding]::ASCII

    # RIFF header
    $bw.Write($ascii.GetBytes("RIFF"))
    $bw.Write([int32](36 + $byteCount))
    $bw.Write($ascii.GetBytes("WAVE"))

    # fmt subchunk
    $bw.Write($ascii.GetBytes("fmt "))
    $bw.Write([int32]16)                      # subchunk size
    $bw.Write([int16]1)                       # PCM
    $bw.Write([int16]1)                       # mono
    $bw.Write([int32]$SampleRate)
    $bw.Write([int32]($SampleRate * 2))       # byte rate (mono, 16-bit)
    $bw.Write([int16]2)                       # block align
    $bw.Write([int16]16)                      # bits per sample

    # data subchunk
    $bw.Write($ascii.GetBytes("data"))
    $bw.Write([int32]$byteCount)
    foreach ($s in $samples) { $bw.Write([int16]$s) }

    $bw.Flush()
    $bytes = $ms.ToArray()
    $bw.Dispose()
    $ms.Dispose()
    return $bytes
}

$wavBytes = New-FartWav -DurationSeconds $DurationSeconds -SampleRate $SampleRate -Seed $Seed

if (-not $OutFile) {
    $OutFile = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), "jeff-pando-fart.wav")
}
[System.IO.File]::WriteAllBytes($OutFile, $wavBytes)

Write-Host "Rendered $($wavBytes.Length) bytes of pure digital flatulence to $OutFile"

try {
    $player = New-Object System.Media.SoundPlayer($OutFile)
    $player.PlaySync()
}
catch {
    Write-Warning "Couldn't play audio in this environment ($($_.Exception.Message)); the WAV file is still on disk and valid."
}
