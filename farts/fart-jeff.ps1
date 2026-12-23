<#
.SYNOPSIS
    Synthesizes and plays a fart. PowerShell, because PowerShell is my favorite language --
    it treats sound, like everything else, as just another object you can construct, pipe,
    and reason about, instead of a file format you have to go beg a library for.

.DESCRIPTION
    No sample file, no NuGet package, no "audio engine." Just math: a wobbling low-frequency
    sawtooth (the buzz), blended with noise (the rasp), under an attack/decay envelope (the
    shape), written out as raw 16-bit PCM into a WAV container built byte-by-byte. Three
    "notes" of different length, pitch and noisiness are concatenated so it reads as one
    irregular event rather than a single dumb tone -- a fart has phrasing.

    This is the same principle PowerShell itself is built on: don't call out to an opaque
    black box, build the thing from first-class, inspectable parts. A WAV file is just a
    header plus a stream of numbers. Once you see that, you don't need a library to make one.

.PARAMETER OutputPath
    Where to write the .wav file. Defaults to fart-jeff.wav next to this script.

.PARAMETER NoPlay
    Write the file but don't play it. Use this on a headless box with no audio device --
    the synthesis still runs and the WAV is still produced; only playback is skipped.

.EXAMPLE
    pwsh -File ./fart-jeff.ps1
    pwsh -File ./fart-jeff.ps1 -OutputPath C:\temp\brap.wav -NoPlay
#>
param(
    [string]$OutputPath,
    [switch]$NoPlay
)

# Computed here rather than as a param default: in Windows PowerShell 5.1, $PSScriptRoot
# is empty inside a param-block default when the script carries [CmdletBinding()].
if (-not $OutputPath) { $OutputPath = Join-Path $PSScriptRoot 'fart-jeff.wav' }

$sampleRate = 44100
$rng = [System.Random]::new()

function New-FartNote {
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
    $samples = [double[]]::new($n)
    $phase = 0.0

    for ($i = 0; $i -lt $n; $i++) {
        $t = $i / $sampleRate

        # Fast attack, exponential decay, a little sputter riding on top near the tail --
        # an envelope is just the policy that decides how loud "now" is allowed to be.
        $attack  = [Math]::Min(1.0, $t / 0.012)
        $decay   = [Math]::Exp(-$t * (2.4 / $DurationSeconds))
        $sputter = 1.0 + 0.18 * [Math]::Sin(2 * [Math]::PI * 27 * $t)
        $env = $attack * $decay * $sputter

        # The fundamental wobbles instead of holding steady -- that's the "brrrt."
        $freq = $BaseFreq + $WobbleDepth * [Math]::Sin(2 * [Math]::PI * $WobbleFreq * $t)
        $phase += 2 * [Math]::PI * $freq / $sampleRate

        $normPhase = ($phase % (2 * [Math]::PI)) / (2 * [Math]::PI)
        $saw = 2.0 * $normPhase - 1.0            # buzzy carrier
        $noise = ($rand.NextDouble() * 2.0 - 1.0) # raspiness

        $signal = (1 - $NoiseMix) * $saw + $NoiseMix * $noise
        $samples[$i] = [Math]::Max(-1.0, [Math]::Min(1.0, $env * $signal))
    }
    return $samples
}

function New-Silence([double]$DurationSeconds) {
    return [double[]]::new([int]($DurationSeconds * $sampleRate))
}

# Three notes: a long low opener, a short high punctuation, a longer rattling closer.
# Randomized just enough that no two runs sound identical -- a fart, like a good demo,
# should never be perfectly reproducible.
$notes = @(
    (New-FartNote -DurationSeconds (0.55 + $rng.NextDouble()*0.3) -BaseFreq (80 + $rng.Next(0,20))  -WobbleFreq 6  -WobbleDepth 30 -NoiseMix 0.25 -Seed 101),
    (New-Silence 0.08),
    (New-FartNote -DurationSeconds 0.22                            -BaseFreq (150 + $rng.Next(0,40)) -WobbleFreq 14 -WobbleDepth 60 -NoiseMix 0.4  -Seed 202),
    (New-Silence 0.1),
    (New-FartNote -DurationSeconds (0.6 + $rng.NextDouble()*0.4)   -BaseFreq (60 + $rng.Next(0,15))  -WobbleFreq 9  -WobbleDepth 25 -NoiseMix 0.33 -Seed 303)
)

$all = [System.Collections.Generic.List[double]]::new()
foreach ($seg in $notes) { $all.AddRange([double[]]$seg) }

# --- Encode as a 16-bit PCM mono WAV. This is the entire "format": a 44-byte header
# describing rate/width/channels, followed by signed 16-bit samples, nothing more. ---
$bitsPerSample = 16
$channels = 1
$byteRate = $sampleRate * $channels * ($bitsPerSample / 8)
$blockAlign = $channels * ($bitsPerSample / 8)
$dataLength = $all.Count * 2
$chunkSize = 36 + $dataLength

$ms = [System.IO.MemoryStream]::new()
$bw = [System.IO.BinaryWriter]::new($ms)

$bw.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
$bw.Write([int32]$chunkSize)
$bw.Write([Text.Encoding]::ASCII.GetBytes('WAVE'))
$bw.Write([Text.Encoding]::ASCII.GetBytes('fmt '))
$bw.Write([int32]16)
$bw.Write([int16]1)          # PCM, not compressed -- no codec, no black box
$bw.Write([int16]$channels)
$bw.Write([int32]$sampleRate)
$bw.Write([int32]$byteRate)
$bw.Write([int16]$blockAlign)
$bw.Write([int16]$bitsPerSample)
$bw.Write([Text.Encoding]::ASCII.GetBytes('data'))
$bw.Write([int32]$dataLength)

foreach ($s in $all) {
    $bw.Write([int16]([Math]::Round($s * 32767)))
}
$bw.Flush()

[System.IO.File]::WriteAllBytes($OutputPath, $ms.ToArray())
$bw.Dispose(); $ms.Dispose()

Write-Host ("Synthesized {0:N2}s of fart ({1} samples) -> {2}" -f ($all.Count / $sampleRate), $all.Count, $OutputPath) -ForegroundColor Yellow

if (-not $NoPlay) {
    try {
        $player = [System.Media.SoundPlayer]::new($OutputPath)
        $player.PlaySync()
        Write-Host "Played. No library was consulted in the making of this sound." -ForegroundColor Green
    } catch {
        Write-Warning "No audio device to play through: $($_.Exception.Message)"
        Write-Host "The .wav is still on disk at $OutputPath -- the architecture doesn't need a speaker to be correct." -ForegroundColor DarkGray
    }
}
