#ifndef Publisher
  #error Publisher must be supplied by build script
#endif
[Setup]
AppId=Afterglow.Desktop.Independent
AppName=Afterglow
AppVersion=2.1.21
AppPublisher={#Publisher}
DefaultDirName={localappdata}\Programs\Afterglow
DefaultGroupName=Afterglow
PrivilegesRequired=lowest
MinVersion=10.0
OutputDir=..\release
OutputBaseFilename=Afterglow-Setup
SetupIconFile=..\App\Afterglow.ico
UninstallDisplayIcon={app}\Afterglow.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
LicenseFile=..\build-output\LICENSE.txt
CloseApplications=yes
RestartApplications=no
[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
[Files]
Source: "..\build-output\payload\Afterglow.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\build-output\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\USER-GUIDE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\Discord-Afterglow.png"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\Afterglow"; Filename: "{app}\Afterglow.exe"
Name: "{autodesktop}\Afterglow"; Filename: "{app}\Afterglow.exe"; Tasks: desktopicon
[Run]
Filename: "{app}\Afterglow.exe"; Description: "Launch Afterglow"; Flags: nowait postinstall skipifsilent
[Code]
function InitializeSetup(): Boolean;
var Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 528040);
  if not Result then MsgBox('Afterglow requires .NET Framework 4.8 or later. Install it through Microsoft or Windows Update.', mbError, MB_OK);
end;
