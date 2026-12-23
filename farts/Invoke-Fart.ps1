<#
.SYNOPSIS
    Invoke-Fart — a synthesized flatulent sound, built from first principles.

.DESCRIPTION
    No sound files, no internet, no external assets. We synthesize a 16-bit
    mono PCM waveform sample-by-sample (pitch sweep + lip-buzz tremolo +
    filtered noise for rasp), wrap it in a hand-built WAV header in memory,
    and hand it to System.Media.SoundPlayer. Windows-only, because
    SoundPlayer is Windows-only; that's a Windows problem, not mine.

.PARAMETER Count
    How many toots in the sequence. Default 1.

.PARAMETER Duration
    Approximate length of each toot, in seconds. Default 0.9.

.PARAMETER Seed
    Random seed, for reproducible flatulence. Default: time-based.

.EXAMPLE
    .\Invoke-Fart.ps1
.EXAMPLE
    .\Invoke-Fart.ps1 -Count 5 -Duration 0.5
#>
[CmdletBinding()]
param(
    [int]$Count = 1,
    [double]$Duration = 0.9,
    [int]$Seed = -1
)

function New-FartWav {
    param(
        [double]$DurationSeconds = 0.9,
        [double]$BaseFrequency   = 130,
        [System.Random]$Rng
    )

    $sampleRate    = 44100
    $numSamples    = [int]($sampleRate * $DurationSeconds)
    $bitsPerSample = 16
    $channels      = 1

    # DSP parameters -- tuned by ear, which is to say: by trial, error,
    # and a willingness to annoy everyone within earshot of this machine.
    $pitchDropFraction = 0.55
    $buzzRateHz        = 42 + ($Rng.NextDouble() * 20)
    $buzzDepth         = 0.55
    $noiseAmount       = 0.12

    $samples = New-Object 'double[]' $numSamples
    $noiseState = 0.0

    for ($i = 0; $i -lt $numSamples; $i++) {
        $t = $i / [double]$sampleRate
        $progress = $t / $DurationSeconds

        $envelope = [math]::Pow([math]::Sin([math]::PI * [math]::Min(1.0,$progress)), 0.4) * (1.0 - 0.15*$progress)
        if ($progress -gt 0.92) { $envelope *= (1 - (($progress-0.92)/0.08)) }

        $freq = $BaseFrequency * (1.0 - $pitchDropFraction * $progress)

        $tremolo = 1.0 - $buzzDepth + $buzzDepth * (0.5 + 0.5*[math]::Sin(2*[math]::PI*$buzzRateHz*$t))

        $phase = 2*[math]::PI*$freq*$t
        $carrier = [math]::Sin($phase) + 0.45*[math]::Sin(2*$phase) + 0.2*[math]::Sin(3*$phase)
        $sign = if ($carrier -lt 0) { -1 } else { 1 }
        $carrier = $sign * [math]::Pow([math]::Abs($carrier), 0.7)   # soft clip -> rasp

        $whiteNoise = ($Rng.NextDouble()*2 - 1)
        $noiseState = $noiseState * 0.85 + $whiteNoise * 0.15

        $samples[$i] = $envelope * ( (1-$noiseAmount)*$tremolo*$carrier + $noiseAmount*$noiseState*3 )
    }

    $maxAbs = 0.0001
    foreach ($s in $samples) { if ([math]::Abs($s) -gt $maxAbs) { $maxAbs = [math]::Abs($s) } }
    $scale = 0.9 / $maxAbs

    $dataBytes = New-Object byte[] ($numSamples * 2)
    for ($i = 0; $i -lt $numSamples; $i++) {
        $v = [int]([math]::Round($samples[$i] * $scale * 32767))
        if ($v -gt 32767) { $v = 32767 }
        if ($v -lt -32768) { $v = -32768 }
        $b = [BitConverter]::GetBytes([int16]$v)
        $dataBytes[$i*2]     = $b[0]
        $dataBytes[$i*2 + 1] = $b[1]
    }

    $byteRate   = $sampleRate * $channels * ($bitsPerSample/8)
    $blockAlign = $channels * ($bitsPerSample/8)
    $dataSize   = $dataBytes.Length
    $riffSize   = 36 + $dataSize

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)

    $bw.Write([char[]]"RIFF")
    $bw.Write([int32]$riffSize)
    $bw.Write([char[]]"WAVE")
    $bw.Write([char[]]"fmt ")
    $bw.Write([int32]16)
    $bw.Write([int16]1)              # PCM
    $bw.Write([int16]$channels)
    $bw.Write([int32]$sampleRate)
    $bw.Write([int32]$byteRate)
    $bw.Write([int16]$blockAlign)
    $bw.Write([int16]$bitsPerSample)
    $bw.Write([char[]]"data")
    $bw.Write([int32]$dataSize)
    $bw.Write($dataBytes)
    $bw.Flush()

    return $ms
}

$rng = if ($Seed -ge 0) { [System.Random]::new($Seed) } else { [System.Random]::new() }

Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue | Out-Null

for ($n = 0; $n -lt $Count; $n++) {
    $pitch = 95 + $rng.NextDouble()*70         # 95-165 Hz base, i.e. "baritone" to "soprano"
    $dur   = $Duration * (0.8 + $rng.NextDouble()*0.4)

    $ms = New-FartWav -DurationSeconds $dur -BaseFrequency $pitch -Rng $rng
    $ms.Position = 0

    $player = New-Object System.Media.SoundPlayer($ms)
    $player.PlaySync()
    $ms.Dispose()

    if ($Count -gt 1 -and $n -lt $Count - 1) {
        Start-Sleep -Milliseconds (150 + $rng.Next(400))
    }
}

Write-Host "Done. $Count toot(s) delivered. You're welcome, or I'm sorry -- pick one." -ForegroundColor DarkYellow
