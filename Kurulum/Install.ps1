$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$extension = Join-Path $root 'Eklenti'
$hostExe = Join-Path $root 'Uygulama\Kopru\Biyom.NativeHost.exe'
$appExe = Join-Path $root 'Uygulama\Biyom.exe'
if (!(Test-Path -LiteralPath $hostExe) -or !(Test-Path -LiteralPath $appExe)) { throw 'Önce uygulamayı Derle.cmd ile derleyin.' }
$extensionManifest = Get-Content -Raw -LiteralPath (Join-Path $extension 'manifest.json') | ConvertFrom-Json
$key = [Convert]::FromBase64String($extensionManifest.key)
$sha = [Security.Cryptography.SHA256]::Create()
try { $digest = $sha.ComputeHash($key) } finally { $sha.Dispose() }
$id = ''
foreach ($b in $digest[0..15]) { $id += [char](97 + ($b -shr 4)); $id += [char](97 + ($b -band 15)) }
$identity = Get-Content -Raw -LiteralPath (Join-Path $root 'Biyom.Bridge\ExtensionIdentity.cs')
$currentId = [regex]::Match($identity, '\bId\s*=\s*"([a-p]{32})"').Groups[1].Value
$legacyId = [regex]::Match($identity, '\bLegacyId\s*=\s*"([a-p]{32})"').Groups[1].Value
if ($id -cne $currentId -or !$legacyId) { throw 'Eklenti kimliği köprü ile eşleşmiyor. manifest.json içindeki key alanını değiştirmeyin.' }
& (Join-Path $PSScriptRoot 'BrowserHost.ps1') -AppDirectory (Join-Path $root 'Uygulama')
Write-Host ''
Write-Host 'Biyom köprüsü Chrome, Edge, Opera ve Firefox için kuruldu.'
$packages = Join-Path $root 'work\TarayiciPaketleri'
& (Join-Path $PSScriptRoot 'BrowserPackages.ps1') -Destination $packages -Archives
Write-Host "Eklenti klasörü: $extension"
Write-Host "Beklenen eklenti kimliği: $id"
Write-Host ''
Write-Host 'Chrome: chrome://extensions   Edge: edge://extensions'
Write-Host 'Geliştirici modunu açın > Paketlenmemiş öğe yükle > yukarıdaki Eklenti klasörünü seçin.'
Write-Host 'Eski kimlik görünüyorsa eski uzantıyı devre dışı bırakıp Eklenti klasörünü tekrar açılmış olarak yükleyin.'
Write-Host 'Yeni kimlik zaten yüklüyse Yeniden Yükle düğmesine basın. Açık sayfaları yenileyin.'
Write-Host "Firefox: about:debugging#/runtime/this-firefox > Geçici eklenti yükle > $(Join-Path $packages 'Firefox\manifest.json')"
Write-Host 'Firefox kalıcı kurulumda Mozilla imzalı XPI kullanır.'
Write-Host 'Proje klasörünü daha sonra taşırsanız bu kurulumu yeniden çalıştırın.'

