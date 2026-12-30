; The Windslop setup program, built with Inno Setup (https://jrsoftware.org/isinfo.php).
; Do not compile this file by hand: scripts\package.ps1 builds the app and passes the values below.
;
;   AppVersion  the version from Directory.Build.props, for example 0.2.0
;   SourceDir   the folder "dotnet publish" filled
;   Arch        x64 or arm64
;   OutputDir   where the setup file goes

#ifndef AppVersion
  #error AppVersion is not set. Use scripts\package.ps1.
#endif
#ifndef SourceDir
  #error SourceDir is not set. Use scripts\package.ps1.
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "Windslop"
#define AppUrl "https://github.com/Hanna-Hinn/fix-windslop-tool"

[Setup]
; AppId ties an update to the copy that is already installed. Never change it.
AppId={{0485C70A-F5CD-49B6-8709-8859D128AB3B}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Windslop contributors
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
AppCopyright=Copyright (c) 2026 Hanna-Hinn and contributors. MIT License.
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} setup

; "For all users" puts the app in Program Files, where only an administrator can change its files. That matters
; because "Scan as administrator" starts a helper from this folder with full rights. People without administrator
; rights can still choose "for me only".
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
MinVersion=10.0

#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

OutputDir={#OutputDir}
OutputBaseFilename=Windslop-{#AppVersion}-win-{#Arch}-setup
SetupIconFile=..\src\Windslop.App\app.ico
UninstallDisplayIcon={app}\Windslop.exe
UninstallDisplayName={#AppName}
WizardStyle=modern dynamic
Compression=lzma2/max
SolidCompression=yes
ShowLanguageDialog=no

; An update replaces the app's files, so a running copy is closed first. The app starts itself again (see [Run]).
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel2=This installs [name/ver] on this PC.%n%nWindslop is a read-only health check. It looks at this PC and tells you in plain language what it found. A scan changes nothing.%n%nThe first start shows four short steps: what the app does, the terms of use, how to read a result, and what this PC needs. No scan runs before you accept the terms.
FinishedLabel=Windslop is installed. You can start it from the Start menu.

[Tasks]
Name: "desktopicon"; Description: "Create a shortcut on the desktop"; Flags: unchecked

[InstallDelete]
; Interface files that an older version had and this one does not must not stay behind.
Type: filesandordirs; Name: "{app}\wwwroot"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\Windslop.exe"; Comment: "Read-only health check for this PC"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\Windslop.exe"; Comment: "Read-only health check for this PC"; Tasks: desktopicon

[Run]
; The app always starts with the rights of the person who started setup, never as administrator.
Filename: "{app}\Windslop.exe"; Description: "Start Windslop"; Flags: nowait postinstall skipifsilent runasoriginaluser
; When the app itself started this setup to update, it asked to be started again afterwards.
Filename: "{app}\Windslop.exe"; Flags: nowait runasoriginaluser; Check: RelaunchAsked

[Code]
function RelaunchAsked: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;
