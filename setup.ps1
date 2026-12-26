# Gets Hookapp ready: builds the program and downloads the YouTube tool. Safe to run again to update.
$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
& powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\build.ps1"
if ($LASTEXITCODE -ne 0) { Write-Host "Hookapp could not be built."; exit 1 }
Write-Host "Built Hookapp.exe"

$tool = "$PSScriptRoot\yt-dlp.exe"
if (-not (Test-Path $tool)) {
  $part = "$PSScriptRoot\temp\yt-dlp.download"
  try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $from = 'https://github.com/yt-dlp/yt-dlp/releases/latest/download'
    Invoke-WebRequest "$from/yt-dlp.exe" -OutFile $part -UseBasicParsing
    # Only keep the download if it matches the fingerprint its makers publish.
    $sums = (New-Object Net.WebClient).DownloadString("$from/SHA2-256SUMS")
    $want = ($sums -split "`n" | Where-Object { $_ -match '^\w{64}\s+\*?yt-dlp\.exe\s*$' }) -replace '\s.*'
    if (-not $want -or (Get-FileHash $part -Algorithm SHA256).Hash -ne $want.Trim()) { throw "the download did not match its published fingerprint" }
    Move-Item $part $tool
    Write-Host "Downloaded the YouTube tool"
  } catch {
    Remove-Item $part -ErrorAction SilentlyContinue
    Write-Host "Couldn't get the YouTube tool ($($_.Exception.Message)). Everything except 'From YouTube' works without it; run setup.ps1 again to retry."
  }
}
Write-Host "Ready. Open Hookapp.exe and press Connect."
exit 0
