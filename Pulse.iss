#define FileVersion GetVersionNumbersString("bin\Pulse.exe")
#if FileVersion == ""
  #error Build Pulse.exe first.
#endif
#define ReleaseVersion (Copy(FileVersion, Len(FileVersion)-1, 2) == ".0" ? RemoveFileExt(FileVersion) : FileVersion)

[Setup]
AppId=LolMaSTeRCoD.Pulse
AppName=Pulse
AppVersion={#ReleaseVersion}
AppPublisher=LolMaSTeRCoD
AppPublisherURL=https://github.com/LolMaSTeRCoD/Pulse
AppUpdatesURL=https://github.com/LolMaSTeRCoD/Pulse/releases/latest
AppSupportURL=https://github.com/LolMaSTeRCoD/Pulse/issues
VersionInfoVersion={#FileVersion}
VersionInfoDescription=Pulse Setup
MinVersion=10.0
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\MiniMonitor
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\Pulse.exe
SetupIconFile=bin\Pulse.ico
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
CloseApplicationsFilter=Pulse.exe
RestartApplications=no
OutputDir=bin
OutputBaseFilename=Pulse-Setup

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.DotNetRequired=Для Pulse требуется .NET Framework 4.8 или новее. Установите его и повторите запуск программы установки.
english.DotNetRequired=Pulse requires .NET Framework 4.8 or later. Install it and run Setup again.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "bin\Pulse.exe"; DestDir: "{app}"
Source: "bin\components\Pulse-CPU-Setup.exe"; DestDir: "{app}\components"; Flags: ignoreversion
Source: "bin\deps\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Pulse"; Filename: "{app}\Pulse.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\Пульс"; Filename: "{app}\Pulse.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Pulse.exe"; Description: "{cm:LaunchProgram,Pulse}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent unchecked

[Code]
function InitializeSetup(): Boolean;
begin
  Result := IsDotNetInstalled(net48, 0);
  if not Result then
    SuppressibleMsgBox(CustomMessage('DotNetRequired'), mbError, MB_OK, IDOK);
end;
