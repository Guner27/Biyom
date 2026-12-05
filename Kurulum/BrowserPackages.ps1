param(
    [Parameter(Mandatory)][string]$Destination,
    [switch]$Archives
)

$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'Eklenti'
$chromium = Join-Path $Destination 'Chromium'
$firefox = Join-Path $Destination 'Firefox'
foreach ($folder in @($chromium, $firefox)) {
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    Get-ChildItem -LiteralPath $source | Copy-Item -Destination $folder -Recurse -Force
}

$manifestPath = Join-Path $firefox 'manifest.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$manifest.PSObject.Properties.Remove('key')
$manifest.PSObject.Properties.Remove('minimum_chrome_version')
$manifest.incognito = 'spanning'
$manifest.background = @{ scripts = @('media.js', 'hls.js', 'quality-cache.js', 'background.js', 'subtitles.js', 'files.js') }
Add-Member -InputObject $manifest -NotePropertyName browser_specific_settings -NotePropertyValue @{
    gecko = @{
        id = 'biyom@guner27.github.io'
        strict_min_version = '142.0'
        data_collection_permissions = @{ required = @('browsingActivity', 'websiteContent', 'websiteActivity'); optional = @('authenticationInfo') }
    }
}
$utf8 = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 12), $utf8)

# Firefox runs background scripts as a document and uses its Promise-based WebExtensions API.
foreach ($file in Get-ChildItem -LiteralPath $firefox -Filter '*.js' -File) {
    $text = [IO.File]::ReadAllText($file.FullName) -creplace '\bchrome\.', 'browser.'
    if ($file.Name -eq 'background.js') {
        $text = $text -replace "(?m)^importScripts\('[^']+'\);\r?\n", ''
    }
    if ($file.Name -eq 'files.js') {
        # Firefox uses onCreated/onChanged and does not implement onDeterminingFilename.
        $chromiumListener = '(?ms)^browser\.downloads\?\.onDeterminingFilename\?\.addListener\(\(item,suggest\) => \{\r?\n.*?^\}\);\r?\n'
        $text = $text -replace $chromiumListener, ''
    }
    [IO.File]::WriteAllText($file.FullName, $text, $utf8)
}

if ($Archives) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    function Write-ExtensionZip([string]$Folder, [string]$Archive) {
        $base = (Resolve-Path -LiteralPath $Folder).ProviderPath
        $temporary = $Archive + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
        try {
            $zip = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
            try {
                foreach ($file in Get-ChildItem -LiteralPath $base -Recurse -File) {
                    $entry = $file.FullName.Substring($base.Length + 1).Replace('\', '/')
                    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entry) | Out-Null
                }
            } finally { $zip.Dispose() }
            Move-Item -LiteralPath $temporary -Destination $Archive -Force
        } finally {
            if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
        }
    }

    Write-ExtensionZip $chromium (Join-Path $Destination 'Biyom-Chromium.zip')
    Write-ExtensionZip $firefox (Join-Path $Destination 'Biyom-Firefox.zip')
}
