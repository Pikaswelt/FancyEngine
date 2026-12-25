#ifndef AppVersion
  #define AppVersion "0.6.34"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif

#ifndef Arch
  #define Arch "x64"
#endif

[Setup]
AppId={{8E9E4C5A-9A7D-4B21-A4B8-7F2C1E3D5A90}}
AppName=FancyEngine
AppVersion={#AppVersion}
AppVerName=FancyEngine v{#AppVersion}
AppPublisher=FancyEngine
DefaultDirName={localappdata}\Programs\FancyEngine
DisableDirPage=yes
DisableProgramGroupPage=yes
DirExistsWarning=no
PrivilegesRequired=lowest
ArchitecturesAllowed={#Arch}
ArchitecturesInstallIn64BitMode={#Arch}
SetupIconFile=..\app.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=no
Uninstallable=no
OutputDir=..\setup-out
OutputBaseFilename=FancyEngine-Setup-{#AppVersion}

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Desktop-Verknüpfung erstellen"; GroupDescription: "Zusätzliche Optionen:"
Name: "autostart"; Description: "Mit Windows starten (Autostart)"; GroupDescription: "Zusätzliche Optionen:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\FancyEngine"; Filename: "{app}\FancyEngine.exe"; WorkingDir: "{app}"; IconFilename: "{app}\FancyEngine.exe"; Comment: "FancyEngine Desktop Experience"
Name: "{userdesktop}\FancyEngine"; Filename: "{app}\FancyEngine.exe"; WorkingDir: "{app}"; IconFilename: "{app}\FancyEngine.exe"; Comment: "FancyEngine Desktop Experience"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine"; ValueType: string; ValueName: "DisplayName"; ValueData: "FancyEngine"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine"; ValueType: string; ValueName: "DisplayIcon"; ValueData: "{app}\FancyEngine.exe"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine"; ValueType: string; ValueName: "DisplayVersion"; ValueData: "{#AppVersion}"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine"; ValueType: string; ValueName: "Publisher"; ValueData: "FancyEngine"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine"; ValueType: string; ValueName: "InstallLocation"; ValueData: "{app}"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine"; ValueType: string; ValueName: "UninstallString"; ValueData: """{app}\FancyEngine.exe"" --uninstall"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine"; ValueType: dword; ValueName: "NoModify"; ValueData: "1"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine"; ValueType: dword; ValueName: "NoRepair"; ValueData: "1"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "FancyEngine"; ValueData: """{app}\FancyEngine.exe"""; Tasks: autostart

[Run]
Filename: "{app}\FancyEngine.exe"; Description: "FancyEngine nach der Installation direkt starten"; Flags: nowait postinstall skipifsilent

[Code]
const
  EVENT_MODIFY_STATE = $0002;

function OpenEvent(dwDesiredAccess: LongWord; bInheritHandle: Integer; lpName: string): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(hEvent: THandle): Integer;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall';

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  hEvt: THandle;
  ResultCode: Integer;
  OldStarters: String;
begin
  Result := '';
  hEvt := OpenEvent(EVENT_MODIFY_STATE, 0, 'Local\FancyEngine.Quit');
  if hEvt <> 0 then
  begin
    SetEvent(hEvt);
    CloseHandle(hEvt);
    Sleep(1400);
  end;
  // Performance-Modus: erst sauber beenden, damit die Desktopsymbole zurückkommen
  if FileExists(ExpandConstant('{app}\Performance\FancyEngine2.exe')) then
  begin
    Exec(ExpandConstant('{app}\Performance\FancyEngine2.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(800);
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM FancyEngine2.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM FancyEngine.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(300);
  OldStarters := ExpandConstant('{app}\StarterWallpapers');
  if DirExists(OldStarters) then
    DelTree(OldStarters, True, True, True);
end;
