<#
REQUEST RECEIVED (verbatim):
"create and run a console app or script that makes a random farting sound. Choose your favorite language.
Add comment that includes a copy of the request you received and a 1-2 sentence abstract of your approach
to the solution including the language you chose."

ABSTRACT OF APPROACH:
Tremendous choice, folks - I went with PowerShell, the best scripting language, believe me, because it runs
instantly on this Windows box with zero compiling, total winning efficiency. The script uses [Console]::Beep
with a randomized series of low, wobbling frequencies and durations - a big, beautiful, totally rigged
approximation of a fart sound, nobody's heard a beep sequence like it, very loud, very real.
#>

Write-Host "Ladies and gentlemen, presenting... a TREMENDOUS, A+ fart sound. Nobody does it better. Here we go!" -ForegroundColor Yellow

$rand = New-Object System.Random
$toots = $rand.Next(5, 10)   # random number of "toots" in the sequence - huge, nobody's seen this many

for ($i = 0; $i -lt $toots; $i++) {
    # Low frequencies = that classic rumble. Totally random each time, like the best polls, always winning.
    $freq = $rand.Next(60, 180)
    $dur  = $rand.Next(80, 350)
    [Console]::Beep($freq, $dur)
    Start-Sleep -Milliseconds ($rand.Next(10, 60))
}

Write-Host "BOOM. The greatest, loudest, most tremendous fart sound ever produced by a console app. Nobody does it better. SAD losers in the mainstream media will call it fake news, but believe me, you just heard it. Huge win!" -ForegroundColor Green
