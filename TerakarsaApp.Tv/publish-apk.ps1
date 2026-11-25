<#
  Prompt 99: rilis APK app Android TV "Terakarsa CCTV" (id.terakarsa.tv).

  - Ditolak kalau signing.local.json tidak ada (TerakarsaApp.Tv\ atau TerakarsaApp.Mobile\).
  - dotnet publish -c Release -f net10.0-android -p:AndroidPackageFormat=apk
    output ke <repo_root>\publish\TerakarsaApp.Tv
  - APK bertanda tangan disalin dengan nama terakarsa-tv-<versionCode>-<versionName>.apk
    ke -Folder (default: folder publish itu sendiri).

  Contoh:
    powershell -ExecutionPolicy Bypass -File TerakarsaApp.Tv\publish-apk.ps1
    powershell -ExecutionPolicy Bypass -File TerakarsaApp.Tv\publish-apk.ps1 -Folder D:\Rilis
#>
param(
    [string]$Folder
)

$ErrorActionPreference = 'Stop'

$proyek = $PSScriptRoot
$repo = Split-Path $proyek -Parent
$csproj = Join-Path $proyek 'TerakarsaApp.Tv.csproj'
$out = Join-Path $repo 'publish\TerakarsaApp.Tv'

$signingTv = Join-Path $proyek 'signing.local.json'
$signingMobile = Join-Path $repo 'TerakarsaApp.Mobile\signing.local.json'
if (-not (Test-Path $signingTv) -and -not (Test-Path $signingMobile)) {
    Write-Host "DITOLAK: signing.local.json tidak ditemukan." -ForegroundColor Red
    Write-Host "Salin TerakarsaApp.Tv\signing.example.json menjadi signing.local.json lalu isi path keystore + password,"
    Write-Host "atau pakai TerakarsaApp.Mobile\signing.local.json yang sudah ada. Lihat TerakarsaApp.Tv\README.md."
    exit 1
}

[xml]$xml = Get-Content $csproj
$versionCode = ($xml.Project.PropertyGroup | ForEach-Object { $_.ApplicationVersion } | Where-Object { $_ } | Select-Object -First 1)
$versionName = ($xml.Project.PropertyGroup | ForEach-Object { $_.ApplicationDisplayVersion } | Where-Object { $_ } | Select-Object -First 1)
if (-not $versionCode -or -not $versionName) {
    Write-Host "Versi app tidak terbaca dari $csproj" -ForegroundColor Red
    exit 1
}

Write-Host "Publish Terakarsa CCTV $versionName (versionCode $versionCode) -> $out"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }

& dotnet publish $csproj -c Release -f net10.0-android -p:AndroidPackageFormat=apk -o $out
if ($LASTEXITCODE -ne 0) {
    Write-Host "dotnet publish gagal (exit $LASTEXITCODE)." -ForegroundColor Red
    exit $LASTEXITCODE
}

$apk = Get-ChildItem $out -Filter '*-Signed.apk' | Select-Object -First 1
if (-not $apk) {
    Write-Host "APK bertanda tangan (*-Signed.apk) tidak ditemukan di $out" -ForegroundColor Red
    exit 1
}

if (-not $Folder) { $Folder = $out }
New-Item -ItemType Directory -Force $Folder | Out-Null
$tujuan = Join-Path $Folder ("terakarsa-tv-{0}-{1}.apk" -f $versionCode, $versionName)
Copy-Item $apk.FullName $tujuan -Force

Write-Host "Selesai: $tujuan" -ForegroundColor Green
