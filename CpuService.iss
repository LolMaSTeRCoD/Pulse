#define FileVersion GetVersionNumbersString("bin\PulseCpu.exe")
#if FileVersion == ""
  #error Build PulseCpu.exe first.
#endif
#define CpuDir "{commonpf64}\Pulse CPU"

[Setup]
AppId=LolMaSTeRCoD.Pulse.CpuSensor
AppName=Pulse CPU
AppVersion={#FileVersion}
AppPublisher=LolMaSTeRCoD
AppPublisherURL=https://github.com/LolMaSTeRCoD/Pulse
VersionInfoVersion={#FileVersion}
VersionInfoDescription=Pulse CPU
MinVersion=10.0
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
PrivilegesRequired=admin
DefaultDirName={#CpuDir}
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
UninstallFilesDir={#CpuDir}
UninstallDisplayIcon={#CpuDir}\PulseCpu.exe
UninstallDisplayName=Pulse CPU
SetupIconFile=bin\Pulse.ico
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=no
RestartApplications=no
OutputDir=bin
OutputBaseFilename=Pulse-CPU-Setup

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.DotNetRequired=Для Pulse CPU требуется .NET Framework 4.8 или новее.
english.DotNetRequired=Pulse CPU requires .NET Framework 4.8 or later.
russian.Conflict=Установка возможна только в новую папку Pulse CPU в Program Files. Если служба уже установлена, удалите Pulse CPU в параметрах Windows.
english.Conflict=Setup requires a new Pulse CPU folder in Program Files. If already installed, uninstall Pulse CPU in Windows Settings first.
russian.Failed=Ошибка настройки службы Pulse CPU
english.Failed=Pulse CPU service configuration failed

[Files]
Source: "bin\deps\THIRD-PARTY-NOTICES.txt"; DestDir: "{#CpuDir}"
Source: "bin\PulseCpu.exe"; DestDir: "{#CpuDir}"; AfterInstall: RegisterCpu

[Code]
const
  Sensor = 'PulseCpuSensor';
  SensorKey = 'SYSTEM\CurrentControlSet\Services\PulseCpuSensor';
  ServiceAccess = $F01FF;
  DemandStart = 3;
  Disabled = 4;
  Stopped = 1;
  Running = 4;
  // SYSTEM and admins have full control. Interactive users can only
  // query config/status and start. No stop, configuration or ACL changes.
  SensorAcl = 'D:(A;;0xf01ff;;;SY)(A;;0xf01ff;;;BA)(A;;0x15;;;IU)';

type
  TStatus = record
    Kind, State, Controls, ErrorCode, Specific, CheckPoint, WaitHint: LongWord;
  end;

function OpenSCManager(Machine, Database, Access: LongWord): THandle;
  external 'OpenSCManagerW@advapi32.dll stdcall';
function CreateService(Manager: THandle; Name, DisplayName: String;
  Access, Kind, StartMode, ErrorMode: LongWord; Image: String;
  Group, Tag, Dependencies, Account, Password: LongWord): THandle;
  external 'CreateServiceW@advapi32.dll stdcall';
function OpenService(Manager: THandle; Name: String; Access: LongWord): THandle;
  external 'OpenServiceW@advapi32.dll stdcall';
function CloseServiceHandle(H: THandle): Boolean;
  external 'CloseServiceHandle@advapi32.dll stdcall';
function DeleteService(H: THandle): Boolean;
  external 'DeleteService@advapi32.dll stdcall';
function QueryServiceStatus(H: THandle; var Status: TStatus): Boolean;
  external 'QueryServiceStatus@advapi32.dll stdcall';
function ControlService(H: THandle; Code: LongWord; var Status: TStatus): Boolean;
  external 'ControlService@advapi32.dll stdcall';
function ChangeServiceConfig(H: THandle; Kind, Mode, ErrorMode, Image, Group, Tag,
  Dependencies, Account, Password, DisplayName: LongWord): Boolean;
  external 'ChangeServiceConfigW@advapi32.dll stdcall';
function ConvertSecurity(Sddl: String; Revision: LongWord; var Descriptor: THandle; Size: LongWord): Boolean;
  external 'ConvertStringSecurityDescriptorToSecurityDescriptorW@advapi32.dll stdcall';
function SetServiceObjectSecurity(H: THandle; Info: LongWord; Descriptor: THandle): Boolean;
  external 'SetServiceObjectSecurity@advapi32.dll stdcall';
function LocalFree(H: THandle): THandle;
  external 'LocalFree@kernel32.dll stdcall';
function Attributes(Path: String): Integer;
  external 'GetFileAttributesW@kernel32.dll stdcall';

var
  Created: THandle;
  Registered: Boolean;

function ImagePath(): String;
begin
  Result := ExpandConstant('"{#CpuDir}\PulseCpu.exe"');
end;

procedure Fail(Code: LongWord);
begin
  RaiseException(CustomMessage('Failed') + ' (' + IntToStr(Code) + '). ' + SysErrorMessage(Code));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Path: String;
  Attr, Code: Integer;
begin
  Result := CustomMessage('DotNetRequired');
  if not IsDotNetInstalled(net48, 0) then Exit;
  Result := CustomMessage('Conflict');
  // Never accept a caller-selected service path, junction or existing directory.
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{#CpuDir}')) <> 0 then Exit;
  if RegKeyExists(HKLM64, SensorKey) then Exit;
  Path := ExpandConstant('{commonpf64}');
  while Length(Path) > 3 do begin
    if (Attributes(Path) and $400) <> 0 then Exit;
    Path := ExtractFileDir(Path);
  end;
  Attr := Attributes(ExpandConstant('{#CpuDir}'));
  Code := DLLGetLastError;
  if (Attr = -1) and (Code = 2) then Result := '';
end;

procedure RegisterCpu();
var
  Manager, Descriptor: THandle;
begin
  if not ConvertSecurity(SensorAcl, 1, Descriptor, 0) then Fail(DLLGetLastError);
  try
    Manager := OpenSCManager(0, 0, 3);
    if Manager = 0 then Fail(DLLGetLastError);
    try
      // SERVICE_WIN32_OWN_PROCESS, LocalSystem, no arguments or auto-start.
      Created := CreateService(Manager, Sensor, 'Pulse CPU', ServiceAccess,
        $10, DemandStart, 1, ImagePath(), 0, 0, 0, 0, 0);
      if Created = 0 then Fail(DLLGetLastError);
      if not SetServiceObjectSecurity(Created, 4, Descriptor) then Fail(DLLGetLastError);
      Registered := True;
    finally
      CloseServiceHandle(Manager);
    end;
  finally
    LocalFree(Descriptor);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and Registered then begin
    CloseServiceHandle(Created);
    Created := 0;
  end;
end;

function GetCustomSetupExitCode(): Integer;
begin
  if Registered then Result := 0 else Result := 1;
end;

procedure DeinitializeSetup();
begin
  // Roll back only the service object this particular install created.
  if Created <> 0 then begin
    DeleteService(Created);
    CloseServiceHandle(Created);
  end;
end;

procedure StopAndDelete(H: THandle);
var
  Status: TStatus;
  I, Code: LongWord;
  Sent: Boolean;
begin
  // Block new clients while the sensor releases its driver.
  if not ChangeServiceConfig(H, $FFFFFFFF, Disabled, $FFFFFFFF, 0, 0, 0, 0, 0, 0, 0) then
    Fail(DLLGetLastError);
  try
    Sent := False;
    for I := 0 to 650 do begin
      if not QueryServiceStatus(H, Status) then Fail(DLLGetLastError);
      if Status.State = Stopped then begin
        if not DeleteService(H) then Fail(DLLGetLastError);
        Exit;
      end;
      if (Status.State = Running) and not Sent then begin
        Sent := ControlService(H, 1, Status);
        if not Sent then begin
          Code := DLLGetLastError;
          if (Code <> 1061) and (Code <> 1062) then Fail(Code);
        end;
      end;
      Sleep(100);
    end;
    Fail(1460);
  except
    ChangeServiceConfig(H, $FFFFFFFF, DemandStart, $FFFFFFFF, 0, 0, 0, 0, 0, 0, 0);
    RaiseException(GetExceptionMessage);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Manager, H: THandle;
  Image: String;
  Code: LongWord;
begin
  if CurUninstallStep <> usUninstall then Exit;
  Manager := OpenSCManager(0, 0, 1);
  if Manager = 0 then Fail(DLLGetLastError);
  try
    H := OpenService(Manager, Sensor, ServiceAccess);
    if H = 0 then begin
      Code := DLLGetLastError;
      if Code <> 1060 then Fail(Code);
      Exit;
    end;
    try
      if not RegQueryStringValue(HKLM64, SensorKey, 'ImagePath', Image) or
        (CompareText(Image, ImagePath()) <> 0) then Fail(13);
      StopAndDelete(H);
    finally
      CloseServiceHandle(H);
    end;
  finally
    CloseServiceHandle(Manager);
  end;
end;
