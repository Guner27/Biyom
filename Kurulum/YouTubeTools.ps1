param(
 [ValidateSet('All','YtDlp','Ffmpeg','Captions')][string]$Tool = 'All',
 [switch]$Restore,
 [string]$AppDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'Uygulama'),
 [switch]$IncludeNode
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$app = [IO.Path]::GetFullPath($AppDirectory)
$tools = Join-Path $app 'Araclar'
$cache = Join-Path $app ('youtube-tools-' + [Guid]::NewGuid().ToString('N'))
$portableNode = Join-Path $tools 'node.exe'
if ($Tool -in @('All','YtDlp') -and !$Restore -and !$IncludeNode) {
 $node = if (Test-Path -LiteralPath $portableNode -PathType Leaf) { $portableNode } else { (Get-Command node -ErrorAction SilentlyContinue).Source }
 if (!$node) { throw 'YouTube için Node.js 22 veya üstü gerekiyor.' }
 $version = & $node -p 'process.versions.node'
 if ([int]($version.Split('.')[0]) -lt 22) { throw 'YouTube için Node.js 22 veya üstü gerekiyor.' }
}
function Set-ToolFiles([string]$group, [string[]]$files, [string]$source, [string]$destinationFolder = $tools) {
 $backupRoot = Join-Path $tools ('Onceki-' + $group)
 $current = Join-Path $cache ('current-' + $group)
 New-Item -ItemType Directory -Force -Path $current,$backupRoot | Out-Null
 foreach ($name in $files) {
  $destination = Join-Path $destinationFolder $name
  if (!(Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) { throw "Paket dosyası eksik: $name" }
  if (Test-Path -LiteralPath $destination -PathType Leaf) {
   Copy-Item -LiteralPath $destination -Destination (Join-Path $current $name)
  }
 }
 $installed = @()
 try {
  foreach ($name in $files) {
   $destination = Join-Path $destinationFolder $name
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
   $destination = Join-Path $destinationFolder $name
   if (Test-Path -LiteralPath $previous) { [IO.File]::Replace($previous, $destination, [NullString]::Value) }
   elseif (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination }
  }
  throw
 }
}
function Get-Sha256([string]$Path) {
 $inputFile = [IO.File]::OpenRead($Path)
 try {
  $sha256 = [Security.Cryptography.SHA256]::Create()
  try { return [BitConverter]::ToString($sha256.ComputeHash($inputFile)).Replace('-', '') }
  finally { $sha256.Dispose() }
 } finally { $inputFile.Dispose() }
}
function Get-Verified([string]$baseUrl,[string]$name,[string]$sumName) {
 $download = Join-Path $cache $name
 Write-Host "İndiriliyor: $name"
 $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
 & $curl --fail --location --proto '=https' --proto-redir '=https' --retry 2 --connect-timeout 20 --max-time 600 --silent --show-error --output $download "$baseUrl/$name"
 if ($LASTEXITCODE) { throw "Dosya indirilemedi: $name" }
 $sumFile = Join-Path $cache $sumName
 Invoke-WebRequest -UseBasicParsing -TimeoutSec 30 -Uri "$baseUrl/$sumName" -OutFile $sumFile
 $expected = $null
 foreach($line in (Get-Content -LiteralPath $sumFile)) {
  if($line -match ('^([a-fA-F0-9]{64})\s+\*?' + [Regex]::Escape($name) + '$')) { $expected=$Matches[1];break }
 }
 if(!$expected -or (Get-Sha256 $download) -ne $expected) {
  throw "Dosyanın SHA-256 doğrulaması başarısız: $name"
 }
 return $download
}
New-Item -ItemType Directory -Force -Path $tools,$cache | Out-Null
try {
 if ($IncludeNode) {
  $nodeUrl = 'https://nodejs.org/dist/latest-v22.x'
  $checksums = (Invoke-WebRequest -UseBasicParsing -TimeoutSec 30 -Uri "$nodeUrl/SHASUMS256.txt").Content
  $archive = [regex]::Match($checksums, 'node-v22\.\d+\.\d+-win-x64\.zip').Value
  if (!$archive) { throw 'Could not identify the Node.js Windows package.' }
  $versionName = $archive -replace '^node-(v22\.\d+\.\d+)-win-x64\.zip$', '$1'
  $zip = Get-Verified "https://nodejs.org/dist/$versionName" $archive 'SHASUMS256.txt'
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $nodeDir = Join-Path $cache 'node'
  New-Item -ItemType Directory -Path $nodeDir | Out-Null
  $nodeFolder = [IO.Path]::GetFileNameWithoutExtension($archive)
  $nodeZip = [IO.Compression.ZipFile]::OpenRead($zip)
  try {
   foreach ($file in @('node.exe', 'LICENSE')) {
    $entry = $nodeZip.GetEntry("$nodeFolder/$file")
    if (!$entry) { throw "Node.js package is missing $file." }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $nodeDir $file))
   }
  } finally { $nodeZip.Dispose() }
  & (Join-Path $nodeDir 'node.exe') --version
  if ($LASTEXITCODE) { throw 'Could not start the downloaded Node.js runtime.' }
  Copy-Item -LiteralPath (Join-Path $nodeDir 'LICENSE') -Destination (Join-Path $nodeDir 'node-LICENSE.txt')
  Set-ToolFiles 'Node' @('node.exe', 'node-LICENSE.txt') $nodeDir
 }
 if ($Restore) {
  if ($Tool -notin @('YtDlp','Ffmpeg')) { throw 'Geri yüklemek için yt-dlp veya FFmpeg seçin.' }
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
   $versionOutput = & $file.FullName -version
   if ($LASTEXITCODE) { throw "İndirilen $name çalıştırılamadı." }
   $versionOutput | Select-Object -First 1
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
 if ($Tool -in @('All','Captions')) {
  $zip = Join-Path $cache 'CCExtractor.0.96.6_win_portable.zip'
  $release = 'https://github.com/CCExtractor/ccextractor/releases/download/v0.96.6/CCExtractor.0.96.6_win_portable.zip'
  $sum = 'c9b14cd356c7ada66b294426ba25c52d7654396a31b8b115b789e4d5e73f62bc'
  $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
  & $curl --fail --location --proto '=https' --proto-redir '=https' --retry 2 --connect-timeout 20 --max-time 300 --silent --show-error --output $zip $release
  if ($LASTEXITCODE -or (Get-Sha256 $zip) -ne $sum) {
   throw 'CCExtractor paketi indirilemedi veya SHA-256 doğrulaması başarısız.'
  }
  $unpacked = Join-Path $cache 'cc-bin'
  New-Item -ItemType Directory -Path $unpacked | Out-Null
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $archive = [IO.Compression.ZipFile]::OpenRead($zip)
  try {
   $files = @($archive.Entries | Where-Object {
    $_.FullName -match '^(ccextractorwinfull\.exe|(?:av(?:codec|device|filter|format|util)-\d+|postproc-\d+|sw(?:scale|resample)-\d+|libcryptoMD|libsslMD|libgpac|msvcp140|OpenSVCDecoder|vcruntime140(?:_1)?)\.dll)$'
   })
   foreach ($entry in $files) {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $unpacked $entry.Name))
   }
  } finally { $archive.Dispose() }
  $binary = Join-Path $unpacked 'ccextractorwinfull.exe'
  if (!(Test-Path -LiteralPath $binary -PathType Leaf)) { throw 'CCExtractor komut satırı aracı pakette bulunamadı.' }
  # Windows PowerShell can stop the native process when Select-Object closes the pipeline early.
  $versionOutput = & $binary --version
  if ($LASTEXITCODE) { throw 'CCExtractor çalıştırılamadı.' }
  $versionOutput | Select-Object -First 3
  $destination = Join-Path $tools 'CCExtractor'
  New-Item -ItemType Directory -Force -Path $destination | Out-Null
  Set-ToolFiles 'CCExtractor' @($files | ForEach-Object { $_.Name }) $unpacked $destination
 }
 Set-Content -LiteralPath (Join-Path $tools 'KAYNAKLAR.txt') -Encoding UTF8 -Value @(
  'Node.js: https://nodejs.org/',
  'yt-dlp: https://github.com/yt-dlp/yt-dlp',
  'FFmpeg build and corresponding sources: https://github.com/yt-dlp/FFmpeg-Builds',
  'FFmpeg: https://ffmpeg.org/',
  'CCExtractor and corresponding sources: https://github.com/CCExtractor/ccextractor/releases/tag/v0.96.6',
  'Tools are downloaded from upstream; this Biyom package does not bundle them.'
 )
 Write-Host 'Medya araçları hazır.'
}
finally {
 $expectedParent = [IO.Path]::GetDirectoryName($cache)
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
