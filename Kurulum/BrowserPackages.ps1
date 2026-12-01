param([Parameter(Mandatory)][string]$Destination)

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
$manifest.incognito = 'not_allowed'
$manifest.background = @{ scripts = @('media.js', 'hls.js', 'quality-cache.js', 'background.js', 'files.js') }
Add-Member -InputObject $manifest -NotePropertyName browser_specific_settings -NotePropertyValue @{
    gecko = @{
        id = 'biyom@guner27.github.io'
        strict_min_version = '140.0'
        data_collection_permissions = @{ required = @('none') }
    }
}
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
$worker = Join-Path $firefox 'background.js'
$sourceText = [IO.File]::ReadAllText($worker) -replace "(?m)^importScripts\('(?:media|hls|quality-cache|files)\.js'\);\r?\n", ''
[IO.File]::WriteAllText($worker, $sourceText, [Text.UTF8Encoding]::new($false))
