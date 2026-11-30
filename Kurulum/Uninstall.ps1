$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
& (Join-Path $PSScriptRoot 'BrowserHost.ps1') -AppDirectory (Join-Path $root 'Uygulama') -Unregister
Write-Host 'Bu klasöre ait Biyom köprüsü kaydı kaldırıldı. Eklentiyi tarayıcının Eklentiler ekranından kaldırabilirsiniz.'
