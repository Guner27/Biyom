param([ValidateSet('All','YtDlp','Ffmpeg')][string]$Tool = 'All', [switch]$Restore)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$root = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $root 'Uygulama\Araclar'
$cache = Join-Path $root ('work\youtube-tools-' + [Guid]::NewGuid().ToString('N'))
if ($Tool -ne 'Ffmpeg' -and !$Restore) {
 if (!(Get-Command node -ErrorAction SilentlyContinue)) { throw 'YouTube için Node.js 22 veya üstü gerekiyor.' }
 $version = & node -p 'process.versions.node'
 if ([int]($version.Split('.')[0]) -lt 22) { throw 'YouTube için Node.js 22 veya üstü gerekiyor.' }
}
function Set-ToolFiles([string]$group, [string[]]$files, [string]$source) {
 $backupRoot = Join-Path $tools ('Onceki-' + $group)
 $current = Join-Path $cache ('current-' + $group)
 New-Item -ItemType Directory -Force -Path $current,$backupRoot | Out-Null
 foreach ($name in $files) {
  $destination = Join-Path $tools $name
  if (!(Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) { throw "Paket dosyası eksik: $name" }
  if (Test-Path -LiteralPath $destination -PathType Leaf) {
   Copy-Item -LiteralPath $destination -Destination (Join-Path $current $name)
  }
 }
 $installed = @()
 try {
  foreach ($name in $files) {
   $destination = Join-Path $tools $name
   $incoming = Join-Path $cache ('next-' + $name)
   Copy-Item -LiteralPath (Join-Path $source $name) -Destination $incoming -Force
   if (Test-Path -LiteralPath $destination) { [IO.File]::Replace($incoming, $destination, [NullString]::Value) }
   else { [IO.File]::Move($incoming, $destination) }
   $installed += $name
  }
  if (@(Get-ChildItem -LiteralPath $current -File).Count -eq $files.Length) {
   foreach ($name in $files) { Copy-Item -LiteralPath (Join-Path $current $name) -Destination (Join-Path $backupRoot $name) -Force }
  }
 } catch {
  foreach ($name in $installed) {
   $previous = Join-Path $current $name
   $destination = Join-Path $tools $name
   if (Test-Path -LiteralPath $previous) { [IO.File]::Replace($previous, $destination, [NullString]::Value) }
   elseif (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination }
  }
  throw
 }
}
function Get-Verified([string]$baseUrl,[string]$name,[string]$sumName) {
 $download = Join-Path $cache $name
 Write-Host "İndiriliyor: $name"
 Invoke-WebRequest -UseBasicParsing -TimeoutSec 180 -Uri "$baseUrl/$name" -OutFile $download
 $sumFile = Join-Path $cache $sumName
 Invoke-WebRequest -UseBasicParsing -TimeoutSec 30 -Uri "$baseUrl/$sumName" -OutFile $sumFile
 $expected = $null
 foreach($line in (Get-Content -LiteralPath $sumFile)) {
  if($line -match ('^([a-fA-F0-9]{64})\s+\*?' + [Regex]::Escape($name) + '$')) { $expected=$Matches[1];break }
 }
 if(!$expected -or (Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $expected) {
  throw "Dosyanın SHA-256 doğrulaması başarısız: $name"
 }
 return $download
}
New-Item -ItemType Directory -Force -Path $tools,$cache | Out-Null
try {
 if ($Restore) {
  if ($Tool -eq 'All') { throw 'Geri yüklemek için tek bir araç seçin.' }
  $files = if ($Tool -eq 'YtDlp') { @('yt-dlp.exe') } else { @('ffmpeg.exe','ffprobe.exe') }
  Set-ToolFiles $Tool $files (Join-Path $tools ('Onceki-' + $Tool))
  Write-Host 'Önceki sürüm geri yüklendi.'
  return
 }
 if ($Tool -in @('All','YtDlp')) {
  $yt = Get-Verified 'https://github.com/yt-dlp/yt-dlp/releases/latest/download' 'yt-dlp.exe' 'SHA2-256SUMS'
  & $yt --version
  if ($LASTEXITCODE) { throw 'İndirilen yt-dlp çalıştırılamadı.' }
  Invoke-WebRequest -UseBasicParsing -TimeoutSec 30 -Uri 'https://raw.githubusercontent.com/yt-dlp/yt-dlp/master/LICENSE' -OutFile (Join-Path $tools 'yt-dlp-LICENSE.txt')
  Set-ToolFiles 'YtDlp' @('yt-dlp.exe') $cache
 }
 if ($Tool -in @('All','Ffmpeg')) {
  $zip = Get-Verified 'https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest' 'ffmpeg-master-latest-win64-gpl.zip' 'checksums.sha256'
  $expanded = Join-Path $cache 'ffmpeg'
  Expand-Archive -LiteralPath $zip -DestinationPath $expanded
  $binaries = Join-Path $cache 'ffmpeg-bin'
  New-Item -ItemType Directory -Path $binaries | Out-Null
  foreach ($name in @('ffmpeg.exe','ffprobe.exe')) {
   $file = Get-ChildItem -LiteralPath $expanded -Filter $name -Recurse -File | Select-Object -First 1
   if (!$file) { throw "FFmpeg paketi içinde $name bulunamadı." }
   & $file.FullName -version | Select-Object -First 1
   if ($LASTEXITCODE) { throw "İndirilen $name çalıştırılamadı." }
   Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $binaries $name)
  }
  Get-ChildItem -LiteralPath $expanded -Recurse -File | Where-Object {$_.Extension -notin @('.exe','.dll')} | ForEach-Object {
   $relative=$_.FullName.Substring($expanded.Length+1)
   $target=Join-Path (Join-Path $tools 'FFmpeg-Lisanslar') $relative
   New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
   Copy-Item -LiteralPath $_.FullName -Destination $target -Force
  }
  Set-ToolFiles 'Ffmpeg' @('ffmpeg.exe','ffprobe.exe') $binaries
 }
 Set-Content -LiteralPath (Join-Path $tools 'KAYNAKLAR.txt') -Encoding UTF8 -Value @(
  'yt-dlp: https://github.com/yt-dlp/yt-dlp',
  'FFmpeg build and corresponding sources: https://github.com/yt-dlp/FFmpeg-Builds',
  'FFmpeg: https://ffmpeg.org/',
  'Tools are downloaded from upstream; this Biyom package does not bundle them.'
 )
 Write-Host 'Medya araçları hazır.'
}
finally {
 $expectedParent = [IO.Path]::GetFullPath((Join-Path $root 'work'))
 $resolvedCache = (Resolve-Path -LiteralPath $cache -ErrorAction SilentlyContinue).ProviderPath
 if ($resolvedCache -and [IO.Path]::GetDirectoryName($resolvedCache) -eq $expectedParent -and
     [IO.Path]::GetFileName($resolvedCache) -match '^youtube-tools-[a-f0-9]{32}$') {
  $rootItem = Get-Item -LiteralPath $expectedParent -Force
  $cacheItem = Get-Item -LiteralPath $resolvedCache -Force
  if (!(($rootItem.Attributes -bor $cacheItem.Attributes) -band [IO.FileAttributes]::ReparsePoint) -and
      !(Get-ChildItem -LiteralPath $resolvedCache -Recurse -Force -Attributes ReparsePoint)) {
   Remove-Item -LiteralPath $resolvedCache -Recurse -Force
  }
 }
}
