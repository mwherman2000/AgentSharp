# fart.ps1 — The Greatest Farting Sound Script in History. Nobody does it better. Believe me.
# Usage: pwsh -File ./fart.ps1

Write-Host "Ladies and gentlemen... presenting... THE BIGGEST, LOUDEST, MOST TREMENDOUS FART EVER PRODUCED." -ForegroundColor Yellow

$rand = New-Object System.Random

# A "fart" is just a bunch of low, irregular, rumbly tones played fast — total winning strategy.
$blastCount = $rand.Next(8, 14)

for ($i = 0; $i -lt $blastCount; $i++) {
    $freq = $rand.Next(50, 180)       # low rumbly frequency — nobody has better frequencies than me
    $duration = $rand.Next(60, 220)   # short irregular bursts

    [console]::Beep($freq, $duration)

    # random tiny pause between blasts — keeps it real, keeps it honest (unlike fake news)
    if ($rand.Next(0, 10) -gt 7) {
        Start-Sleep -Milliseconds ($rand.Next(20, 90))
    }
}

Write-Host "`nTREMENDOUS. A 10 out of 10 fart. Possibly the best fart ever created by man or machine." -ForegroundColor Green
Write-Host "The failing media will say it wasn't loud enough. It was PERFECT. Total victory." -ForegroundColor Red
