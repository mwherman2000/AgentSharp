<#
REQUEST RECEIVED (verbatim):
"create and run a console app or script that makes a random farting sound. Choose your favorite
language. Add comment that includes a copy of the request you received and a 1-2 sentence abstract
of your approach to the solution including the language you chose."

ABSTRACT OF APPROACH:
I chose PowerShell -- fitting company for a Pando Intellectual whose other half invented it -- and
rather than ship a canned audio sample, I synthesize the sound procedurally: a randomized sequence of
short pulses, each a mix of a decaying low-frequency tone and filtered noise shaped by an attack/decay
envelope, assembled into 16-bit PCM and written out as a raw WAV file, then played back with
System.Media.SoundPlayer. Every run produces a different pitch, length, and pulse pattern, which is
the "random" part of the brief.
#>

Add-Type -AssemblyName System.Media -ErrorAction SilentlyContinue

function New-FartWav {
    param(
        [string]$Path,
        [int]$SampleRate = 44100
    )

    $rnd = [System.Random]::new()

    # Build the sound as a sequence of 2-5 "pulses" with tiny silent gaps between them,
    # each pulse being a decaying tone blended with filtered noise.
    $pulseCount = $rnd.Next(2, 6)
    $samples = New-Object System.Collections.Generic.List[double]

    for ($p = 0; $p -lt $pulseCount; $p++) {

        $durationSec   = 0.15 + ($rnd.NextDouble() * 0.45)      # 150ms - 600ms per pulse
        $startFreq     = 70 + ($rnd.NextDouble() * 160)          # 70-230 Hz, the "brassy" low end
        $endFreqRatio  = 0.35 + ($rnd.NextDouble() * 0.4)        # pitch droops as it "runs out of air"
        $noiseMix      = 0.25 + ($rnd.NextDouble() * 0.35)       # how raspy vs tonal
        $amp           = 0.5 + ($rnd.NextDouble() * 0.45)

        $n = [int]($durationSec * $SampleRate)
        $phase = 0.0
        $lastNoise = 0.0

        for ($i = 0; $i -lt $n; $i++) {
            $t = $i / [double]$n

            # envelope: fast attack, slower decay (classic "pbbbbt" shape)
            if ($t -lt 0.08) {
                $env = $t / 0.08
            } else {
                $env = [Math]::Pow(1.0 - (($t - 0.08) / 0.92), 1.6)
            }

            # frequency droops across the pulse
            $freq = $startFreq * (1.0 - $t * (1.0 - $endFreqRatio))
            $phase += 2 * [Math]::PI * $freq / $SampleRate
            $tone = [Math]::Sin($phase)

            # mild low-pass filtered noise for the "raspberry" texture
            $whiteNoise = ($rnd.NextDouble() * 2.0) - 1.0
            $lastNoise = ($lastNoise * 0.7) + ($whiteNoise * 0.3)

            $value = (($tone * (1 - $noiseMix)) + ($lastNoise * $noiseMix)) * $env * $amp
            $samples.Add($value)
        }

        # tiny random silent gap between pulses
        if ($p -lt ($pulseCount - 1)) {
            $gapSamples = [int](($rnd.NextDouble() * 0.05) * $SampleRate)
            for ($g = 0; $g -lt $gapSamples; $g++) { $samples.Add(0.0) }
        }
    }

    # --- Encode as 16-bit PCM mono WAV ---
    $byteCount = $samples.Count * 2
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)

    $bw.Write([char[]]"RIFF")
    $bw.Write([int32](36 + $byteCount))
    $bw.Write([char[]]"WAVE")
    $bw.Write([char[]]"fmt ")
    $bw.Write([int32]16)
    $bw.Write([int16]1)                 # PCM
    $bw.Write([int16]1)                 # mono
    $bw.Write([int32]$SampleRate)
    $bw.Write([int32]($SampleRate * 2)) # byte rate
    $bw.Write([int16]2)                 # block align
    $bw.Write([int16]16)                # bits per sample
    $bw.Write([char[]]"data")
    $bw.Write([int32]$byteCount)

    foreach ($s in $samples) {
        $clamped = [Math]::Max(-1.0, [Math]::Min(1.0, $s))
        $bw.Write([int16]($clamped * 32767))
    }

    $bw.Flush()
    [System.IO.File]::WriteAllBytes($Path, $ms.ToArray())
    $bw.Close(); $ms.Close()
}

$outFile = Join-Path $PSScriptRoot "fart.wav"
New-FartWav -Path $outFile
Write-Host "Generated random fart sound -> $outFile"

try {
    $player = New-Object System.Media.SoundPlayer($outFile)
    $player.PlaySync()
    Write-Host "Played it. You're welcome."
}
catch {
    Write-Host "Could not play audio on this machine (likely no audio device in this environment)."
    Write-Host "Error: $($_.Exception.Message)"
    Write-Host "The WAV file was still generated successfully at: $outFile"
}
