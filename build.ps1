# Rebuilds "Hookapp.exe" using the compiler that comes with Windows.
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$gac = "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL"
$md = "$env:WINDIR\System32\WinMetadata"
$src = "$PSScriptRoot\src"
$res = Get-ChildItem "$src\*.xaml" | ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }
$sys = 'System.Runtime', 'System.Threading.Tasks', 'System.Runtime.InteropServices.WindowsRuntime' |
  ForEach-Object { "/r:" + (Get-ChildItem "$gac\$_\*\$_.dll" | Select-Object -First 1).FullName }
# Build beside the current program first, so a mistake in the code never breaks a working Hookapp.
$temp = "$PSScriptRoot\temp"; $new = "$temp\Hookapp.exe"; $app = "$PSScriptRoot\Hookapp.exe"
New-Item -ItemType Directory -Force $temp | Out-Null
& "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ "/out:$new" "/win32icon:$src\icon.ico" $res $sys `
  "/r:$fw\WPF\PresentationFramework.dll" "/r:$fw\WPF\PresentationCore.dll" "/r:$fw\WPF\WindowsBase.dll" `
  /r:System.Xaml.dll /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
  "/r:$md\Windows.Foundation.winmd" "/r:$md\Windows.Storage.winmd" "/r:$md\Windows.Media.winmd" "$src\*.cs"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# A Hookapp that is open can't be overwritten, but it can be moved aside.
Remove-Item "$temp\Hookapp-old-*.exe" -ErrorAction SilentlyContinue
if (Test-Path $app) { Move-Item $app "$temp\Hookapp-old-$([DateTime]::Now.Ticks).exe" -ErrorAction Stop }
Move-Item $new $app -ErrorAction Stop
exit 0
