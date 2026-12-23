<#
    REQUEST RECEIVED:
    "create and run a console app or script that makes a random farting sound.
    Choose your favorite language. Add comment that includes a copy of the
    request you received and a 1-2 sentence abstract of your approach to the
    solution including the language you chose."

    ABSTRACT:
    Written in PowerShell 7 (pwsh), my favorite language, since it's a single
    cross-platform script with no external packages required. On Windows it
    synthesizes the "fart" by chaining a random number of short, randomly
    pitched low-frequency tones through the .NET [Console]::Beep API, which
    produces a crude but genuinely audible sputtering/razzing noise; on
    Linux/macOS, where Console.Beep is a no-op, it falls back to printing a
    comic-text rendition instead so the script still "runs" everywhere.
#>

[CmdletBinding()]
param(
    # How many "pulses" make up the fart. Random if not supplied.
    [int]$PulseCount = (Get-Random -Minimum 6 -Maximum 18)
)

function Invoke-Fart {
    [CmdletBinding()]
    param([int]$PulseCount)

    $isWindowsPlatform = $PSVersionTable.Platform -eq 'Win32NT' -or $IsWindows

    if (-not $isWindowsPlatform) {
        # Console.Beep only produces real sound on Windows; PS7 on Linux/macOS
        # silently ignores it, so give a text fallback instead of nothing.
        $syllables = 'pfft','brrt','fwap','thrrp','pop','squeak'
        $line = (1..$PulseCount | ForEach-Object { Get-Random -InputObject $syllables }) -join '-'
        Write-Host "(no speaker beep on this platform) $line" -ForegroundColor Yellow
        return
    }

    Write-Host "Bracing for impact..." -ForegroundColor Yellow
    for ($i = 0; $i -lt $PulseCount; $i++) {
        # Low, randomized frequency/duration per pulse = sputtering "fart" effect.
        $freq = Get-Random -Minimum 40 -Maximum 220
        $dur  = Get-Random -Minimum 60 -Maximum 220
        [Console]::Beep($freq, $dur)
        Start-Sleep -Milliseconds (Get-Random -Minimum 0 -Maximum 40)
    }
    Write-Host "...and relief. ($PulseCount pulses)" -ForegroundColor Green
}

Invoke-Fart -PulseCount $PulseCount
