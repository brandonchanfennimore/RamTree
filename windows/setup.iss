; Makes RAMTree-Setup.exe. Run through build.ps1 -Setup, which sets Version and Out.
#define IconName "RAMTree-2.ico"

[Setup]
AppId={{6C1F1D0B-9B0E-4C55-9C52-7D0B1B7A2E41}
AppName=RAMTree
AppVersion={#Version}
AppPublisherURL=https://github.com/brandonchanfennimore/RamTree
VersionInfoVersion={#Version}
; For this user only, so no administrator rights are needed.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\RAMTree
DisableProgramGroupPage=yes
; Windows 10 version 1903, the first with .NET Framework 4.8 built in.
MinVersion=10.0.18362
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Setup and uninstall ask to close RAMTree when it is running.
AppMutex=RAMTree.Running
CloseApplications=yes
RestartApplications=no
SetupIconFile=AppIcon.ico
UninstallDisplayIcon={app}\{#IconName}
; Tells Windows to reload icons. Otherwise it can keep showing the old one after an update.
ChangesAssociations=yes
WizardStyle=modern
OutputDir={#Out}
OutputBaseFilename=RAMTree-Setup

[Files]
Source: "{#Out}\RAMTree.exe"; DestDir: "{app}"; Flags: ignoreversion
; Windows remembers icons by file name, so give this a new name whenever the icon changes.
Source: "AppIcon.ico"; DestDir: "{app}"; DestName: "{#IconName}"; Flags: ignoreversion

[Tasks]
Name: desktop; Description: "Add a shortcut to the desktop"; Flags: unchecked

[Icons]
Name: "{userprograms}\RAMTree"; Filename: "{app}\RAMTree.exe"; IconFilename: "{app}\{#IconName}"
Name: "{userdesktop}\RAMTree"; Filename: "{app}\RAMTree.exe"; IconFilename: "{app}\{#IconName}"; Tasks: desktop

[Registry]
Root: HKCU; Subkey: "Software\RAMTree"; Flags: dontcreatekey uninsdeletekey

[Run]
Filename: "{app}\RAMTree.exe"; Description: "Open RAMTree"; Flags: nowait postinstall skipifsilent
; After an update from inside the app, or install.ps1. /OPEN=0 turns it off.
Filename: "{app}\RAMTree.exe"; Flags: nowait; Check: OpenAfterSilent

[Code]
function OpenAfterSilent: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:OPEN|1}') = '1');
end;
