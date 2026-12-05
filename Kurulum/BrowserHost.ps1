param(
    [Parameter(Mandatory)][string]$AppDirectory,
    [switch]$Unregister,
    [switch]$PrepareOnly,
    [switch]$FirefoxOnly
)

$ErrorActionPreference = 'Stop'
$app = [IO.Path]::GetFullPath($AppDirectory)
$bridge = Join-Path $app 'Kopru'
$hostExe = Join-Path $bridge 'Biyom.NativeHost.exe'
$name = 'com.akis.download'
$chromiumManifest = Join-Path $bridge 'biyom-native-host.json'
$firefoxManifest = Join-Path $bridge 'biyom-firefox-native-host.json'
$registrations = [ordered]@{
    'Google\Chrome' = $chromiumManifest
    'Microsoft\Edge' = $chromiumManifest
    'Opera Software' = $chromiumManifest
    'Mozilla' = $firefoxManifest
}
if ($FirefoxOnly) { $registrations = [ordered]@{ 'Mozilla' = $firefoxManifest } }

function Write-HostManifest([string]$Path, [hashtable]$Expected) {
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        try {
            $existing = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
            $same = @($existing.PSObject.Properties).Count -eq $Expected.Count
            foreach ($key in $Expected.Keys) {
                if ((ConvertTo-Json -InputObject $existing.$key -Compress) -cne
                    (ConvertTo-Json -InputObject $Expected[$key] -Compress)) {
                    $same = $false
                    break
                }
            }
            if ($same) { return }
        } catch {
            # Setup or a writable portable install can replace a broken manifest.
        }
    }
    [IO.File]::WriteAllText($Path, ($Expected | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
}

if ($PrepareOnly -and $Unregister) { throw 'Choose either preparation or unregistration.' }

if (!$Unregister) {
    if (!(Test-Path -LiteralPath $hostExe -PathType Leaf) -or
        !(Test-Path -LiteralPath (Join-Path $app 'Biyom.exe') -PathType Leaf)) {
        throw 'Biyom or the native messaging host is missing.'
    }
    $manifest = @{ name = $name; description = 'Biyom Native Messaging Host'; path = $hostExe; type = 'stdio' }
    $chromium = $manifest + @{
        allowed_origins = @(
            'chrome-extension://jbeoilaocnlgefhakfbiomhgckdekhnl/',
            'chrome-extension://ekjioljcknbhoadkkjegcnmladfhnnma/'
        )
    }
    $firefox = $manifest + @{ allowed_extensions = @('biyom@guner27.github.io') }
    if (!$FirefoxOnly) { Write-HostManifest $chromiumManifest $chromium }
    Write-HostManifest $firefoxManifest $firefox
    if ($PrepareOnly) { return }
}

foreach ($view in @([Microsoft.Win32.RegistryView]::Registry32, [Microsoft.Win32.RegistryView]::Registry64)) {
    $user = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, $view)
    try {
        foreach ($browser in $registrations.Keys) {
            $path = "Software\$browser\NativeMessagingHosts\$name"
            $key = if ($Unregister) { $user.OpenSubKey($path) } else { $user.CreateSubKey($path) }
            if ($null -eq $key) { continue }
            try {
                if ($Unregister) { $owned = $key.GetValue('') -eq $registrations[$browser] }
                else { $key.SetValue('', $registrations[$browser], [Microsoft.Win32.RegistryValueKind]::String) }
            }
            finally { $key.Dispose() }
            if ($Unregister -and $owned) { $user.DeleteSubKey($path, $false) }
        }
    }
    finally { $user.Dispose() }
}
