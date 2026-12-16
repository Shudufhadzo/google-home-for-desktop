; Build with New-Installer.ps1. Preserve AppId on all future releases.
[Setup]
AppId=Shudu.{#ProductId}.Windows
AppName={#ProductTitle}
AppVersion={#AppRelease}
AppPublisher=Shudufhadzo Nemulalate
AppPublisherURL=https://github.com/Shudufhadzo/{#Repository}
VersionInfoVersion={#AppRelease}.0
VersionInfoDescription={#ProductTitle} for Windows Setup
VersionInfoProductName={#ProductTitle}
DefaultDirName={localappdata}\Programs\Shudu\{#ProductId}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
WizardStyle=modern
SetupIconFile={#Payload}\App.ico
UninstallDisplayIcon={app}\{#ProductId}.exe
UninstallDisplayName={#ProductTitle}
OutputBaseFilename={#ProductId}-Setup-{#AppRelease}-x64
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
UsePreviousTasks=yes
ChangesAssociations=no

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#ProductTitle}"; Filename: "{app}\{#ProductId}.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\{#ProductTitle}"; Filename: "{app}\{#ProductId}.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#ProductId}.exe"; WorkingDir: "{app}"; Description: "Open {#ProductTitle}"; Flags: nowait postinstall skipifsilent

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  InstalledVersion, IncomingVersion: Int64;
begin
  Result := '';
  if GetPackedVersion(ExpandConstant('{app}\{#ProductId}.exe'), InstalledVersion) and
     StrToVersion('{#AppRelease}.0', IncomingVersion) and
     (ComparePackedVersion(InstalledVersion, IncomingVersion) > 0) then
    Result := 'A newer version of {#ProductTitle} is installed. Please use the latest installer.';
end;
