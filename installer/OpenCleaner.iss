; Inno Setup script. Run installer\build.ps1 rather than compiling this directly: it publishes the app first.

#ifndef AppVersion
  #error Pass the version with /DAppVersion=x.y.z (build.ps1 does this)
#endif

[Setup]
; Identifies the app for upgrades and uninstall: never change it
AppId={{6F0B0E7B-6C0A-4D53-9C0E-2B7C1F5A83D4}
AppName=OpenCleaner
AppVersion={#AppVersion}
AppPublisher=jibinshaju10
AppPublisherURL=https://github.com/jibinshaju10/OpenCleaner
DefaultDirName={autopf}\OpenCleaner
DisableProgramGroupPage=yes
; Installs for the current user without administrator rights, or for everyone if chosen
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
LicenseFile=..\LICENSE
SetupIconFile=..\OpenCleaner\OpenCleaner\Assets\OpenCleaner.ico
UninstallDisplayIcon={app}\OpenCleaner.exe
OutputDir=..\artifacts
OutputBaseFilename=OpenCleaner-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
; Clears out files that a newer version no longer ships
Type: files; Name: "{app}\*.dll"

[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\OpenCleaner"; Filename: "{app}\OpenCleaner.exe"
Name: "{autodesktop}\OpenCleaner"; Filename: "{app}\OpenCleaner.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\OpenCleaner.exe"; Description: "{cm:LaunchProgram,OpenCleaner}"; Flags: nowait postinstall skipifsilent
