# StatForge sürüm paketi: self-contained publish + Inno Setup kurulumu + taşınabilir zip.
# Kullanım:  .\build\build-installer.ps1 [-Version 0.10.0]
# Gereksinim: .NET 10 SDK ve Inno Setup 6 (winget install JRSoftware.InnoSetup)
param([string]$Version = "0.10.0")
$ErrorActionPreference = "Stop"

$root = Split-Path $PSScriptRoot -Parent
$publish = Join-Path $root "artifacts\publish\win-x64"
$outDir = Join-Path $root "artifacts\installer"

$iscc = @(
    (Get-Command iscc -ErrorAction SilentlyContinue).Source,
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 bulunamadı. Kurmak için: winget install JRSoftware.InnoSetup" }

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish (Join-Path $root "src\StatForge.App") -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:Version=$Version -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish başarısız" }

& $iscc "/DAppVersion=$Version" "/DPublishDir=$publish" (Join-Path $root "installer\StatForge.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup derlemesi başarısız" }

$zip = Join-Path $outDir "StatForge-$Version-win-x64-portable.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $publish "*") -DestinationPath $zip -CompressionLevel Optimal

# Uygulama içi güncelleyici kurulum dosyasını bu listeyle doğrular.
$sums = Join-Path $outDir "SHA256SUMS.txt"
Get-ChildItem $outDir -File | Where-Object { $_.Name -like "StatForge-*$Version*" } |
    ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name } |
    Set-Content $sums -Encoding ascii

Get-ChildItem $outDir | ForEach-Object { "{0}  {1:N1} MB" -f $_.Name, ($_.Length / 1MB) }
