; Znatch installer. Built by build-installer.ps1 (needs Inno Setup 6).
#define AppVersion GetEnv("ZNATCH_VERSION")
#if AppVersion == ""
  #define AppVersion "0.1.0"
#endif

[Setup]
AppId={{B4E5B0E2-6C1F-4E7A-9F3D-2A7C0E9D1F11}
AppName=Znatch
AppVersion={#AppVersion}
AppVerName=Znatch {#AppVersion}
AppPublisher=Znatch
; per-user install, no admin prompt: %LOCALAPPDATA%\Programs\Znatch
DefaultDirName={autopf}\Znatch
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DisableProgramGroupPage=yes
; always the per-user Programs\Znatch folder: the clean-up below must never run on a folder the user picked
DisableDirPage=yes
OutputDir=..\dist
OutputBaseFilename=Znatch-Setup-{#AppVersion}
SetupIconFile=..\Assets\znatch.ico
UninstallDisplayIcon={app}\Znatch.exe
UninstallDisplayName=Znatch
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes

[Languages]
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\bin\publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
; the shortcut's icon under a new name each version: Windows caches icons by path, so a renamed file
; is always read fresh (the same path kept showing the old purple logo on the taskbar)
Source: "..\Assets\znatch.ico"; DestDir: "{app}"; DestName: "znatch-{#AppVersion}.ico"

[InstallDelete]
; drop files from older versions so nothing stale is left next to the new exe
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.exe"
Type: files; Name: "{app}\*.json"
Type: files; Name: "{app}\*.pdb"
Type: files; Name: "{app}\znatch-*.ico"
Type: filesandordirs; Name: "{app}\runtimes"
Type: files; Name: "{app}\*.xml"
Type: filesandordirs; Name: "{app}\cs"
Type: filesandordirs; Name: "{app}\de"
Type: filesandordirs; Name: "{app}\es"
Type: filesandordirs; Name: "{app}\fr"
Type: filesandordirs; Name: "{app}\it"
Type: filesandordirs; Name: "{app}\ja"
Type: filesandordirs; Name: "{app}\ko"
Type: filesandordirs; Name: "{app}\pl"
Type: filesandordirs; Name: "{app}\pt-BR"
Type: filesandordirs; Name: "{app}\ru"
Type: filesandordirs; Name: "{app}\tr"
Type: filesandordirs; Name: "{app}\zh-Hans"
Type: filesandordirs; Name: "{app}\zh-Hant"

[Icons]
; Start menu entry = Znatch shows up in Windows Search
; the app ID must match App.AppId: the taskbar groups the window under this shortcut and takes its icon
Name: "{autoprograms}\Znatch"; Filename: "{app}\Znatch.exe"; IconFilename: "{app}\znatch-{#AppVersion}.ico"; AppUserModelID: "Znatch.Browser"; Comment: "Mała, szybka, cicha przeglądarka"
Name: "{autodesktop}\Znatch"; Filename: "{app}\Znatch.exe"; IconFilename: "{app}\znatch-{#AppVersion}.ico"; AppUserModelID: "Znatch.Browser"; Tasks: desktopicon

[Run]
; Windows caches taskbar and Start icons: refresh them so an updated logo shows at once
Filename: "{sys}\ie4uinit.exe"; Parameters: "-show"; Flags: runhidden nowait
Filename: "{app}\Znatch.exe"; Description: "{cm:LaunchProgram,Znatch}"; Flags: nowait postinstall skipifsilent

; User data (%LOCALAPPDATA%\Znatch: session, history, settings, logins) is kept on uninstall on purpose.

[Code]
// Windows 11 ships the WebView2 runtime; older Windows 10 may not.
function WebView2Installed(): Boolean;
var v: String;
begin
  Result := RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v) and (v <> '') and (v <> '0.0.0.0')
    or RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v) and (v <> '') and (v <> '0.0.0.0');
end;

function InitializeSetup(): Boolean;
var code: Integer;
begin
  Result := True;
  if not WebView2Installed() then
    if MsgBox('Znatch potrzebuje Microsoft Edge WebView2 Runtime, którego nie ma na tym komputerze.' + #13#10 +
              'Otworzyć stronę pobierania Microsoftu?', mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://developer.microsoft.com/microsoft-edge/webview2/', '', '', SW_SHOWNORMAL, ewNoWait, code);
end;
