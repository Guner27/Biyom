param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
dotnet build (Join-Path $root 'Biyom.sln') -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Derleme başarısız.' }
if (!$SkipTests) {
 dotnet run --project (Join-Path $root 'Biyom.Tests\Biyom.Tests.csproj') -c Release
 if ($LASTEXITCODE -ne 0) { throw 'İndirme testleri başarısız.' }
 node (Join-Path $root 'Browser.Tests\extension-tests.cjs')
 if ($LASTEXITCODE -ne 0) { throw 'Eklenti testleri başarısız.' }
}
dotnet publish (Join-Path $root 'Biyom\Biyom.csproj') -c Release --no-self-contained -o (Join-Path $root 'Uygulama') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Uygulama paketlenemedi.' }
dotnet publish (Join-Path $root 'Biyom.NativeHost\Biyom.NativeHost.csproj') -c Release --no-self-contained -o (Join-Path $root 'Uygulama\Kopru') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Köprü paketlenemedi.' }
if (!$SkipTests) {
 dotnet run --project (Join-Path $root 'Biyom.Bridge.Tests\Biyom.Bridge.Tests.csproj') -c Release -- $root
 if ($LASTEXITCODE -ne 0) { throw 'Köprü testleri başarısız.' }
}
Write-Host 'Derleme tamamlandı. Tarayıcı köprüsü için EklentiyiKur.cmd dosyasını çalıştırın.'

