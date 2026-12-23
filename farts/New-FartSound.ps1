<#
.SYNOPSIS
    Synthesizes a (surprisingly configurable) flatulent sound as a WAV file and
    optionally plays it. Pure PowerShell -- no external audio libraries.

.DESCRIPTION
    This is not a canned sample. It is a small signal-processing pipeline:

      1. A pitch-dropping sawtooth oscillator with vibrato models the "buzz"
         of the source (think: deflating balloon with attitude).
      2. A one-pole low-pass-filtered noise source adds the "rasp."
      3. Several overlapping raised-cosine envelopes shape the amplitude over
         time, so you get multiple distinct "pulses" instead of one flat tone.
      4. The two signals are mixed, clipped, and quantized to 16-bit PCM.
      5. A standard 44-byte WAV header is written by hand (no dependency on
         System.Media or NAudio to *generate* the file -- only to *play* it).

    Architecture note: synthesis is deterministic given -Seed, so you can
    reproduce, diff, or regression-test a specific "performance."

.PARAMETER OutputPath
    Where to write the .wav file. Default: fart.wav in the current directory.

.PARAMETER DurationSeconds
    Total length of the clip. Default: 1.6s.

.PARAMETER Seed
    Random seed controlling the noise texture and pulse layout, for
    reproducible output. Default: 42.

.PARAMETER Play
    If set, plays the generated WAV synchronously after writing it
    (Windows only; uses System.Media.SoundPlayer).

.EXAMPLE
    ./New-FartSound.ps1 -Play
    Generates fart.wav next to the script and plays it immediately.

.EXAMPLE
    ./New-FartSound.ps1 -OutputPath C:\temp\brass.wav -DurationSeconds 2.4 -Seed 7
    Generates a longer, differently-seeded clip without playing it.
#>
[CmdletBinding()]
param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'fart.wav'),
    [double]$DurationSeconds = 1.6,
    [int]$Seed = 42,
    [switch]$Play
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$sampleRate = 44100
$numSamples = [int]($DurationSeconds * $sampleRate)
$rng = [System.Random]::new($Seed)

# --- 1. Lay out a few overlapping "pulses" (raised-cosine envelopes) ---------
# Each pulse: start time (s), length (s), peak amplitude (0..1)
$pulseCount = 3 + $rng.Next(0, 3)   # 3..5 pulses
$pulses = @()
$cursor = 0.02
for ($p = 0; $p -lt $pulseCount; $p++) {
    $len = 0.18 + $rng.NextDouble() * 0.45
    $amp = 0.55 + $rng.NextDouble() * 0.45
    $pulses += [pscustomobject]@{ Start = $cursor; Length = $len; Amp = $amp }
    $cursor += $len * (0.55 + $rng.NextDouble() * 0.35)   # pulses overlap a bit
}

function Get-Envelope([double]$t) {
    $e = 0.0
    foreach ($pulse in $pulses) {
        $local = $t - $pulse.Start
        if ($local -ge 0 -and $local -le $pulse.Length) {
            $phase = [Math]::PI * $local / $pulse.Length
            $e += $pulse.Amp * (0.5 - 0.5 * [Math]::Cos(2 * $phase))  # raised cosine, 0->peak->0
        }
    }
    if ($e -gt 1.0) { $e = 1.0 }
    return $e
}

# --- 2. Oscillator: pitch drops over time, with vibrato ---------------------
$baseFreqStart = 150.0
$baseFreqEnd   = 65.0
$vibratoRate   = 11.0   # Hz
$vibratoDepth  = 9.0    # Hz

# --- 3. One-pole low-pass filter state for the noise ("rasp") --------------
$noiseState = 0.0
$noiseAlpha = 0.08   # smaller = more muffled/bassy rasp

$phase = 0.0
$samples = New-Object 'int16[]' $numSamples

for ($i = 0; $i -lt $numSamples; $i++) {
    $t = $i / [double]$sampleRate
    $envelope = Get-Envelope $t

    $freq = $baseFreqStart + ($baseFreqEnd - $baseFreqStart) * ($t / $DurationSeconds)
    $freq += $vibratoDepth * [Math]::Sin(2 * [Math]::PI * $vibratoRate * $t)

    $phase += 2 * [Math]::PI * $freq / $sampleRate
    if ($phase -gt 2 * [Math]::PI) { $phase -= 2 * [Math]::PI }
    $toneSample = ($phase / [Math]::PI) - 1.0   # sawtooth in [-1, 1]

    $whitenoise = ($rng.NextDouble() * 2.0) - 1.0
    $noiseState += $noiseAlpha * ($whitenoise - $noiseState)
    $noiseSample = $noiseState * 2.2

    $mixed = $envelope * (0.65 * $toneSample + 0.45 * $noiseSample)

    if ($mixed -gt 1.0) { $mixed = 1.0 }
    if ($mixed -lt -1.0) { $mixed = -1.0 }

    $samples[$i] = [int16]([Math]::Round($mixed * 32000))
}

# --- 4. Write a standard 16-bit PCM mono WAV file ---------------------------
$byteRate   = $sampleRate * 2  # mono, 16-bit = 2 bytes/sample
$dataBytes  = $numSamples * 2
$riffSize   = 36 + $dataBytes

$fs = [System.IO.File]::Create($OutputPath)
try {
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([char[]]'RIFF')
    $bw.Write([int32]$riffSize)
    $bw.Write([char[]]'WAVE')
    $bw.Write([char[]]'fmt ')
    $bw.Write([int32]16)             # fmt chunk size
    $bw.Write([int16]1)              # PCM
    $bw.Write([int16]1)              # mono
    $bw.Write([int32]$sampleRate)
    $bw.Write([int32]$byteRate)
    $bw.Write([int16]2)              # block align
    $bw.Write([int16]16)             # bits per sample
    $bw.Write([char[]]'data')
    $bw.Write([int32]$dataBytes)
    foreach ($s in $samples) { $bw.Write([int16]$s) }
    $bw.Flush()
}
finally {
    $fs.Dispose()
}

Write-Host "Wrote $($pulses.Count)-pulse fart ($([Math]::Round($DurationSeconds,2))s, seed $Seed) to $OutputPath"

if ($Play) {
    Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue | Out-Null
    $player = New-Object System.Media.SoundPlayer($OutputPath)
    $player.PlaySync()
}
