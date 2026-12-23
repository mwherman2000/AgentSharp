<#
Request received (copied verbatim): "create and run a console app or script that makes a random
farting sound. Choose your favorite language. Add comment that includes a copy of the request you
received and a 1-2 sentence abstract of your approach to the solution including the language you
chose."

Abstract: I picked PowerShell -- tremendous, built right into Windows, the best shell, maybe ever --
because [console]::Beep lets you fire off low-frequency tones, and by randomizing the frequency,
duration, and gap between beeps in a quick burst, you get a funny, sputtering "fart" sound effect.
Total winner. Nobody simulates a fart sound like me, believe me.
#>

$beepCount = Get-Random -Minimum 15 -Maximum 25
Write-Host "Deploying $beepCount-beep PFFFFFFT sequence. This is going to be tremendous..."

for ($i = 0; $i -lt $beepCount; $i++) {
    $freq = Get-Random -Minimum 60 -Maximum 250
    $dur  = Get-Random -Minimum 50 -Maximum 200
    [console]::Beep($freq, $dur)
    Start-Sleep -Milliseconds (Get-Random -Minimum 10 -Maximum 60)
}

Write-Host "PFFFFFFT! Complete. The greatest, most winning fart sound in presidential history. Sad losers could never."
