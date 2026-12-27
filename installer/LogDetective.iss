; Setup for Windows. Built by build.ps1, which passes Version, Source and Output.
#ifndef Version
  #error Run build.ps1 instead of compiling this file directly.
#endif

[Setup]
; Never change the id: Windows recognises an older version by it and updates it.
AppId={{7E0C5C1B-3B0B-4B7E-9C39-5C2C0E6B7A41}
AppName=Log Detective
AppVersion={#Version}
AppVerName=Log Detective {#Version}
AppPublisher=Rasul Huseynov
AppPublisherURL=https://github.com/rasulhsn/LogDetective
AppSupportURL=https://github.com/rasulhsn/LogDetective/issues
VersionInfoVersion={#Version}
; For the current user only, so no administrator rights are needed.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Log Detective
DisableProgramGroupPage=yes
DisableDirPage=auto
LicenseFile=..\LICENSE
SetupIconFile=..\docs\assets\logo.ico
UninstallDisplayIcon={app}\LogDetective.exe
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes
LZMANumBlockThreads=4
OutputDir={#Output}
OutputBaseFilename=LogDetective-Setup

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
; Libraries of an older version must not stay next to the new ones.
Type: files; Name: "{app}\*.dll"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Excludes: "appsettings.json"; Flags: ignoreversion recursesubdirs
; Keeps what the user has changed.
Source: "{#Source}\appsettings.json"; DestDir: "{app}"; Flags: onlyifdoesntexist

[Icons]
Name: "{autoprograms}\Log Detective"; Filename: "{app}\LogDetective.exe"
Name: "{autodesktop}\Log Detective"; Filename: "{app}\LogDetective.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LogDetective.exe"; Description: "{cm:LaunchProgram,Log Detective}"; Flags: nowait postinstall skipifsilent
