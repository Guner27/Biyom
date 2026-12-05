#define AppName "Biyom"
#define Repo "https://github.com/Guner27/Biyom"

[Setup]
AppId={{620C2CFA-B67C-46D6-A6A1-EFB1246CD33F}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Publisher}
AppPublisherURL={#Repo}
AppSupportURL={#Repo}/issues
AppUpdatesURL={#Repo}/releases
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany={#Publisher}
VersionInfoProductName={#AppName}
VersionInfoDescription=Biyom Windows Setup
DefaultDirName={autopf}\Biyom
DefaultGroupName={#AppName}
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\Biyom.exe
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
OutputDir={#OutputDirectory}
OutputBaseFilename=Biyom-Setup
SetupIconFile=..\Biyom\Assets\biyom.ico
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
SetupLogging=yes
DisableWelcomePage=no
DisableProgramGroupPage=yes
DisableDirPage=no
LanguageDetectionMethod=none
ShowLanguageDialog=yes
UsePreviousLanguage=no
CloseApplications=yes
RestartApplications=no
#ifdef SignedBuild
SignTool=Biyom
SignedUninstaller=yes
#endif

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
tr.MediaPreparing=Kurulum hazırlanıyor
en.MediaPreparing=Preparing Setup
tr.MediaPreparingDescription=Gerekli medya araçları indiriliyor ve doğrulanıyor. Bu işlem birkaç dakika sürebilir.
en.MediaPreparingDescription=Downloading and verifying the required media tools. This may take a few minutes.
tr.UpdateAppRunning=Biyom hâlâ açık. Kuruluma devam etmek için uygulamadan çıkın.
en.UpdateAppRunning=Biyom is still running. Close the application to continue Setup.
tr.MediaFailed=Medya araçları hazırlanamadı. Ayrıntılar kurulum günlüğünde.
en.MediaFailed=The media tools could not be prepared. See the setup log for details.
tr.BridgeFailed=Tarayıcı köprüsü kaydedilemedi. Biyom ayarlarından kurulumu onarabilirsiniz.
en.BridgeFailed=The browser bridge could not be registered. You can repair it from Biyom settings.
tr.ExtensionHelp=Tarayıcı eklentisi kurulum kılavuzunu aç
en.ExtensionHelp=Open the browser extension setup guide
tr.LaunchBiyom=Biyom’u aç
en.LaunchBiyom=Launch Biyom
tr.DesktopShortcut=Masaüstü kısayolu oluştur
en.DesktopShortcut=Create a desktop shortcut
tr.PackageInfo=Biyom, tarayıcı köprüsü ve medya araçları bu sihirbazla kurulur. İlk kurulumda yt-dlp, FFmpeg, Node.js ve CCExtractor için internet bağlantısı gerekir.
en.PackageInfo=This wizard sets up Biyom, the browser bridge and the media tools. First-time setup needs an internet connection for yt-dlp, FFmpeg, Node.js and CCExtractor.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopShortcut}"; Flags: unchecked

[Files]
Source: "YouTubeTools.ps1"; DestDir: "{app}\Kurulum"; Flags: ignoreversion
Source: "BrowserHost.ps1"; DestDir: "{app}\Kurulum"; Flags: ignoreversion
Source: "{#Payload}\tr.txt"; DestDir: "{app}"; DestName: "language.txt"; Languages: tr; Flags: onlyifdoesntexist uninsneveruninstall
Source: "{#Payload}\en.txt"; DestDir: "{app}"; DestName: "language.txt"; Languages: en; Flags: onlyifdoesntexist uninsneveruninstall
Source: "{#Payload}\App\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Payload}\Eklenti\*"; DestDir: "{app}\Eklenti"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "TarayiciEklentileri.html"; DestDir: "{app}\Eklenti"; Flags: ignoreversion
Source: "{tmp}\media\Araclar\*"; DestDir: "{app}\Araclar"; Flags: external ignoreversion recursesubdirs createallsubdirs; Check: InstallMedia
Source: "..\LICENSE"; DestDir: "{app}\Licenses"; DestName: "Biyom.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Biyom"; Filename: "{app}\Biyom.exe"
Name: "{autodesktop}\Biyom"; Filename: "{app}\Biyom.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Biyom.exe"; Flags: nowait runasoriginaluser; Check: IsBiyomUpdate
Filename: "{app}\Biyom.exe"; Description: "{cm:LaunchBiyom}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: not IsBiyomUpdate
Filename: "{app}\Eklenti\TarayiciEklentileri.html"; Description: "{cm:ExtensionHelp}"; Flags: nowait shellexec postinstall unchecked skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""{app}\Kurulum\BrowserHost.ps1"" -AppDirectory ""{app}"" -Unregister"; Flags: runhidden waituntilterminated; RunOnceId: "BiyomBrowserHost"

[UninstallDelete]
Type: files; Name: "{app}\language.txt"
Type: files; Name: "{app}\Kopru\biyom-native-host.json"
Type: files; Name: "{app}\Kopru\biyom-firefox-native-host.json"
Type: dirifempty; Name: "{app}\Kopru"
Type: files; Name: "{app}\Araclar\Onceki-YtDlp\yt-dlp.exe"
Type: files; Name: "{app}\Araclar\Onceki-Ffmpeg\ffmpeg.exe"
Type: files; Name: "{app}\Araclar\Onceki-Ffmpeg\ffprobe.exe"
Type: files; Name: "{app}\Araclar\Onceki-Node\node.exe"
Type: files; Name: "{app}\Araclar\Onceki-Node\node-LICENSE.txt"
Type: dirifempty; Name: "{app}\Araclar\Onceki-YtDlp"
Type: dirifempty; Name: "{app}\Araclar\Onceki-Ffmpeg"
Type: dirifempty; Name: "{app}\Araclar\Onceki-Node"
Type: dirifempty; Name: "{app}\Araclar"
Type: dirifempty; Name: "{app}"

[Code]
var
  CopyMedia: Boolean;
  MediaProgress: TOutputMarqueeProgressWizardPage;

function OpenProcess(Access: Cardinal; Inherit: Boolean; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';

function WaitForSingleObject(Handle: THandle; Timeout: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';

function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function IsBiyomUpdate(): Boolean;
begin
  Result := StrToIntDef(ExpandConstant('{param:BiyomUpdatePid|0}'), 0) > 0;
end;

function WaitForBiyomExit(): Boolean;
var
  ProcessId: Integer;
  Handle: THandle;
begin
  Result := True;
  ProcessId := StrToIntDef(ExpandConstant('{param:BiyomUpdatePid|0}'), 0);
  if ProcessId <= 0 then
    exit;

  Handle := OpenProcess($00100000, False, ProcessId);
  if Handle = 0 then
    exit;

  try
    Result := WaitForSingleObject(Handle, 10000) = 0;
  finally
    CloseHandle(Handle);
  end;
end;

function PowerShell(): String;
begin
  Result := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
end;

procedure InitializeWizard();
begin
  WizardForm.WelcomeLabel2.Caption := CustomMessage('PackageInfo');
  MediaProgress := CreateOutputMarqueeProgressPage(CustomMessage('MediaPreparing'),
    CustomMessage('MediaPreparingDescription'));
end;

function InstallMedia(): Boolean;
begin
  Result := CopyMedia;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
  ToolDir: String;
begin
  Result := '';
  if not WaitForBiyomExit() then
  begin
    Result := CustomMessage('UpdateAppRunning');
    exit;
  end;

  ToolDir := ExpandConstant('{app}\Araclar\');
  CopyMedia := not (FileExists(ToolDir + 'node.exe') and FileExists(ToolDir + 'yt-dlp.exe')
    and FileExists(ToolDir + 'ffmpeg.exe') and FileExists(ToolDir + 'ffprobe.exe')
    and FileExists(ToolDir + 'CCExtractor\ccextractorwinfull.exe'));
  if not CopyMedia then
    exit;

  if not WizardSilent then
  begin
    MediaProgress.Show();
    MediaProgress.Animate();
  end;
  try
    ExtractTemporaryFile('YouTubeTools.ps1');
    if not ExecAndLogOutput(PowerShell(), ExpandConstant('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{tmp}\YouTubeTools.ps1" -AppDirectory "{tmp}\media" -IncludeNode'),
      '', SW_HIDE, ewWaitUntilTerminated, ExitCode, nil) or (ExitCode <> 0) then
      Result := CustomMessage('MediaFailed') + #13#10 + ExpandConstant('{log}');
  finally
    if not WizardSilent then
      MediaProgress.Hide();
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ExitCode: Integer;
begin
  if CurStep <> ssPostInstall then
    exit;

  if not ExecAndLogOutput(PowerShell(), ExpandConstant('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{app}\Kurulum\BrowserHost.ps1" -AppDirectory "{app}" -PrepareOnly'),
    '', SW_HIDE, ewWaitUntilTerminated, ExitCode, nil) or (ExitCode <> 0) then
  begin
    SuppressibleMsgBox(CustomMessage('BridgeFailed'), mbError, MB_OK, IDOK);
    exit;
  end;

  if not ExecAsOriginalUser(PowerShell(), ExpandConstant('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{app}\Kurulum\BrowserHost.ps1" -AppDirectory "{app}"'),
    '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
    SuppressibleMsgBox(CustomMessage('BridgeFailed'), mbError, MB_OK, IDOK);
end;
