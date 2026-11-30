$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$manifest = Join-Path $root 'Uygulama\Kopru\biyom-native-host.json'
foreach ($browser in @('Google\Chrome','Microsoft\Edge')) {
 $path = "Software\$browser\NativeMessagingHosts\com.akis.download"
 $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($path)
 if ($null -ne $key) {
  try { $owned = $key.GetValue('') -eq $manifest } finally { $key.Dispose() }
  if ($owned) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($path, $false) }
 }
}
Write-Host 'Bu klasöre ait Biyom köprüsü kaydı kaldırıldı. Eklentiyi tarayıcının Eklentiler ekranından kaldırabilirsiniz.'
