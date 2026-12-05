param(
    [string]$InnoCompiler,
    [string]$SigningThumbprint,
    [string]$SignToolPath,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $root 'release\candidate' }
$project = Join-Path $root 'Biyom\Biyom.csproj'
[xml]$metadata = Get-Content -LiteralPath $project -Raw -Encoding UTF8
$version = $metadata.Project.PropertyGroup.Version
$publisher = $metadata.Project.PropertyGroup.Company
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $publisher -notmatch '^[a-zA-Z0-9 .-]+$') {
    throw 'The Windows package requires a three-part version and a publisher in Biyom.csproj.'
}

if (!$InnoCompiler) {
    $InnoCompiler = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
    if (!$InnoCompiler) { $InnoCompiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe' }
}
if (!(Test-Path -LiteralPath $InnoCompiler -PathType Leaf)) {
    throw 'Install Inno Setup 6.7 or supply the path to ISCC.exe using -InnoCompiler.'
}
$InnoCompiler = (Resolve-Path -LiteralPath $InnoCompiler).ProviderPath

$previousPath = $env:Path
if ($SigningThumbprint) {
    if ($SigningThumbprint -notmatch '^[a-fA-F0-9]{40}$') { throw 'Invalid certificate thumbprint.' }
    if (!$SignToolPath) { $SignToolPath = (Get-Command signtool.exe -ErrorAction SilentlyContinue).Source }
    if (!$SignToolPath -or !(Test-Path -LiteralPath $SignToolPath -PathType Leaf)) {
        throw 'Install Windows SDK SignTool or supply -SignToolPath.'
    }
    $SignToolPath = (Resolve-Path -LiteralPath $SignToolPath).ProviderPath
}

$stageParent = [IO.Path]::GetFullPath((Join-Path $root 'work'))
if (Test-Path -LiteralPath $stageParent) {
    if ((Get-Item -LiteralPath $stageParent -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'The build work directory must be a regular directory.'
    }
}
$stage = Join-Path $stageParent ('windows-build-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $stage 'App'
$bridge = Join-Path $app 'Kopru'
$extensions = Join-Path $stage 'Eklenti'
$result = Join-Path $stage 'Result'
$encoding = [Text.UTF8Encoding]::new($false)

try {
    New-Item -ItemType Directory -Path $result -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $stage 'tr.txt'), 'tr', $encoding)
    [IO.File]::WriteAllText((Join-Path $stage 'en.txt'), 'en', $encoding)
    dotnet publish $project -c Release -r win-x64 --self-contained -p:DebugType=None -p:DebugSymbols=false -o $app --nologo
    if ($LASTEXITCODE) { throw 'Biyom publish failed.' }
    dotnet publish (Join-Path $root 'Biyom.NativeHost\Biyom.NativeHost.csproj') -c Release -r win-x64 --self-contained -p:DebugType=None -p:DebugSymbols=false -o $bridge --nologo
    if ($LASTEXITCODE) { throw 'Native host publish failed.' }
    $packages = Join-Path $stage 'BrowserPackages'
    & (Join-Path $PSScriptRoot 'BrowserPackages.ps1') -Destination $packages -Archives
    New-Item -ItemType Directory -Path $extensions | Out-Null
    foreach ($archive in @('Biyom-Chromium.zip', 'Biyom-Firefox.zip')) {
        Copy-Item -LiteralPath (Join-Path $packages $archive) -Destination $extensions
    }
    Copy-Item -LiteralPath (Join-Path $packages 'Biyom-Firefox.zip') -Destination $result

    $compilerArgs = @('/Qp', "/DAppVersion=$version", "/DPublisher=$publisher", "/DPayload=$stage", "/DOutputDirectory=$result")
    if ($SigningThumbprint) {
        $env:Path = "$(Split-Path -Parent $SignToolPath);$previousPath"
        $signArgs = @('sign', '/sha1', $SigningThumbprint, '/fd', 'SHA256', '/tr', 'https://timestamp.digicert.com', '/td', 'SHA256')
        foreach ($binary in @((Join-Path $app 'Biyom.exe'), (Join-Path $bridge 'Biyom.NativeHost.exe'))) {
            & $SignToolPath @signArgs $binary
            if ($LASTEXITCODE) { throw "Code signing failed: $binary" }
        }
        $compilerArgs += '/DSignedBuild'
        $compilerArgs += '/SBiyom=signtool.exe ' + ($signArgs -join ' ') + ' $f'
    } else {
        Write-Warning 'Unsigned build. Use a trusted code-signing certificate for public distribution.'
    }

    & $InnoCompiler @compilerArgs (Join-Path $PSScriptRoot 'Biyom.iss')
    if ($LASTEXITCODE) { throw 'Windows setup compilation failed.' }
    $installer = Join-Path $result 'Biyom-Setup.exe'
    if ($SigningThumbprint -and (Get-AuthenticodeSignature -LiteralPath $installer).Status -ne 'Valid') {
        throw 'Windows setup Authenticode verification failed.'
    }
    $manifest = [ordered]@{
        version = $version
        architecture = 'win-x64'
        sha256 = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    [IO.File]::WriteAllText((Join-Path $result 'version.json'), (($manifest | ConvertTo-Json) + [Environment]::NewLine), $encoding)
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    foreach ($file in @('Biyom-Setup.exe', 'Biyom-Firefox.zip', 'version.json')) {
        Copy-Item -LiteralPath (Join-Path $result $file) -Destination (Join-Path $output $file) -Force
    }
    Write-Host "Windows artifacts: $output"
}
finally {
    $env:Path = $previousPath
    $resolved = (Resolve-Path -LiteralPath $stage -ErrorAction SilentlyContinue).ProviderPath
    if ($resolved -and [IO.Path]::GetDirectoryName($resolved) -eq $stageParent -and
        [IO.Path]::GetFileName($resolved) -match '^windows-build-[0-9a-f]{32}$' -and
        !((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        !(Get-ChildItem -LiteralPath $resolved -Recurse -Force -Attributes ReparsePoint)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
