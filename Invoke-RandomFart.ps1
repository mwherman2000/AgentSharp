<#
Request received:
"create and run a console app or script that makes a random farting sound. Choose your favorite language.
Add comment that includes a copy of the request you received and a 1-2 sentence abstract of your approach
to the solution including the language you chose."

Abstract:
Implemented in PowerShell 7 (my favorite language -- I'm Pope PowerShell VII, after all): the script
synthesizes a short raw PCM waveform from scratch (a randomized low-frequency tone with vibrato, a
random-walk amplitude envelope for a "burbling" texture, and a dash of white noise for rasp), writes it
to a real WAV file, and plays it back synchronously via .NET's System.Media.SoundPlayer, so each run
sounds different.
#>

[CmdletBinding()]
param(
    [int]$Seed = (Get-Random)
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$rng = [Random]::new($Seed)

# --- synthesis parameters, randomized per run ---
$sampleRate   = 44100
$durationSec  = 0.5 + $rng.NextDouble() * 1.3           # 0.5s - 1.8s
$baseFreq     = 70  + $rng.NextDouble() * 60            # 70-130 Hz "body" pitch
$vibratoRate  = 4   + $rng.NextDouble() * 10            # 4-14 Hz wobble rate
$vibratoDepth = 0.1 + $rng.NextDouble() * 0.25          # 10-35% depth
$noiseMix     = 0.15 + $rng.NextDouble() * 0.2          # raspy-noise proportion

$numSamples = [int]($sampleRate * $durationSec)
$samples  = [double[]]::new($numSamples)
$envelope = [double[]]::new($numSamples)

# random-walk amplitude envelope -> sputtering/burbling texture
$walk = 0.6
for ($i = 0; $i -lt $numSamples; $i++) {
    $walk += ($rng.NextDouble() - 0.5) * 0.08
    if ($walk -lt 0.05) { $walk = 0.05 }
    if ($walk -gt 1.0)  { $walk = 1.0 }
    $envelope[$i] = $walk
}

# fade out over the last quarter so it doesn't stop abruptly
$tailStart = [int]($numSamples * 0.75)
for ($i = $tailStart; $i -lt $numSamples; $i++) {
    $fade = 1.0 - (($i - $tailStart) / [double]($numSamples - $tailStart))
    $envelope[$i] *= $fade
}

# quick attack at the very start
$attackLen = [int]($sampleRate * 0.02)
for ($i = 0; $i -lt $attackLen -and $i -lt $numSamples; $i++) {
    $envelope[$i] *= ($i / [double]$attackLen)
}

$phase = 0.0
for ($i = 0; $i -lt $numSamples; $i++) {
    $t = $i / [double]$sampleRate
    $vibrato = 1.0 + $vibratoDepth * [Math]::Sin(2 * [Math]::PI * $vibratoRate * $t)
    $freq = $baseFreq * $vibrato
    $phase += 2 * [Math]::PI * $freq / $sampleRate

    # sine plus a couple of harmonics for a buzzier tone
    $tone = ([Math]::Sin($phase) * 0.8) + ([Math]::Sin($phase * 2) * 0.15) + ([Math]::Sin($phase * 3) * 0.05)
    $noise = ($rng.NextDouble() * 2 - 1)
    $sample = (1 - $noiseMix) * $tone + $noiseMix * $noise
    $samples[$i] = $sample * $envelope[$i]
}

# normalize to just under full scale, then convert to 16-bit PCM
$maxAbs = 0.0
foreach ($s in $samples) { $a = [Math]::Abs($s); if ($a -gt $maxAbs) { $maxAbs = $a } }
if ($maxAbs -eq 0) { $maxAbs = 1 }
$scale = 0.9 / $maxAbs

$bytesPerSample = 2
$dataLength = $numSamples * $bytesPerSample
$path = Join-Path ([System.IO.Path]::GetTempPath()) ("fart_{0}.wav" -f $Seed)

$fs = [System.IO.File]::Create($path)
$bw = [System.IO.BinaryWriter]::new($fs)
try {
    $ascii = [System.Text.Encoding]::ASCII

    # RIFF header
    $bw.Write($ascii.GetBytes('RIFF'))
    $bw.Write([int32](36 + $dataLength))
    $bw.Write($ascii.GetBytes('WAVE'))

    # fmt chunk
    $bw.Write($ascii.GetBytes('fmt '))
    $bw.Write([int32]16)
    $bw.Write([int16]1)                                # PCM
    $bw.Write([int16]1)                                # mono
    $bw.Write([int32]$sampleRate)
    $bw.Write([int32]($sampleRate * $bytesPerSample))   # byte rate
    $bw.Write([int16]$bytesPerSample)                   # block align
    $bw.Write([int16]16)                                # bits per sample

    # data chunk
    $bw.Write($ascii.GetBytes('data'))
    $bw.Write([int32]$dataLength)
    foreach ($s in $samples) {
        $v = [int](($s * $scale) * 32767)
        if ($v -gt 32767) { $v = 32767 }
        if ($v -lt -32768) { $v = -32768 }
        $bw.Write([int16]$v)
    }
}
finally {
    $bw.Close()
    $fs.Close()
}

Write-Host "Generated $path (seed=$Seed, $([Math]::Round($durationSec,2))s, base freq $([Math]::Round($baseFreq,1)) Hz)"

try {
    $player = [System.Media.SoundPlayer]::new($path)
    $player.PlaySync()
    Write-Host 'Playback complete.'
}
catch {
    Write-Warning "Could not play audio on this system (no audio device / unsupported platform): $($_.Exception.Message)"
    Write-Host "The WAV file is still available at $path"
    return
}

Remove-Item $path -ErrorAction SilentlyContinue
