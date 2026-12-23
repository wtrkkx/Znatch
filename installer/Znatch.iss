; The part of the installer nobody sees: files, shortcuts, registry. Its window is installer\ui (Znatch's own), which
; carries this inside and runs it silently. Built by build-installer.ps1 (needs Inno Setup 6).
#define AppVersion GetEnv("ZNATCH_VERSION")
#if AppVersion == ""
  #define AppVersion "0.1.0"
#endif

; a test install stands beside the real Znatch: its own name and folder, no browser registration
#if GetEnv("ZNATCH_INSTALLER_TEST") == "1"
  #define Test
  #define Name "ZnatchTest"
  #define Id "B4E5B0E2-6C1F-4E7A-9F3D-2A7C0E9D1FEE"
#else
  #define Name "Znatch"
  #define Id "B4E5B0E2-6C1F-4E7A-9F3D-2A7C0E9D1F11"
#endif

[Setup]
AppId={{{#Id}}
AppName={#Name}
AppVersion={#AppVersion}
AppVerName={#Name} {#AppVersion}
AppPublisher=Znatch
; per-user install, no admin prompt: %LOCALAPPDATA%\Programs\Znatch
DefaultDirName={autopf}\{#Name}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DisableProgramGroupPage=yes
; always the per-user Programs\Znatch folder: the clean-up below must never run on a folder the user picked
DisableDirPage=yes
OutputDir=..\bin\setup
OutputBaseFilename=Znatch-core
SetupIconFile=..\Assets\znatch.ico
UninstallDisplayIcon={app}\Znatch.exe
UninstallDisplayName={#Name}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
; tells Windows the browser registration changed, so Settings → Default apps lists Znatch at once
ChangesAssociations=yes

[Languages]
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\bin\publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\bin\setup\Odinstaluj.exe"; DestDir: "{app}"; Flags: ignoreversion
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
Name: "{autoprograms}\{#Name}"; Filename: "{app}\Znatch.exe"; IconFilename: "{app}\znatch-{#AppVersion}.ico"; AppUserModelID: "{#Name}.Browser"; Comment: "Mała, szybka, cicha przeglądarka"
Name: "{autodesktop}\{#Name}"; Filename: "{app}\Znatch.exe"; IconFilename: "{app}\znatch-{#AppVersion}.ico"; AppUserModelID: "{#Name}.Browser"; Tasks: desktopicon

#ifndef Test
[Registry]
; Znatch as a browser Windows can make the default (Settings, Apps, Default apps, Znatch)
Root: HKA; Subkey: "Software\Classes\ZnatchURL"; ValueType: string; ValueData: "Znatch URL"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\ZnatchURL"; ValueName: "URL Protocol"; ValueType: string; ValueData: ""
Root: HKA; Subkey: "Software\Classes\ZnatchURL\DefaultIcon"; ValueType: string; ValueData: "{app}\Znatch.exe,0"
Root: HKA; Subkey: "Software\Classes\ZnatchURL\shell\open\command"; ValueType: string; ValueData: """{app}\Znatch.exe"" ""%1"""
Root: HKA; Subkey: "Software\Classes\ZnatchHTML"; ValueType: string; ValueData: "Dokument Znatch"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\ZnatchHTML\DefaultIcon"; ValueType: string; ValueData: "{app}\Znatch.exe,0"
Root: HKA; Subkey: "Software\Classes\ZnatchHTML\shell\open\command"; ValueType: string; ValueData: """{app}\Znatch.exe"" ""%1"""
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch"; ValueType: string; ValueData: "Znatch"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\DefaultIcon"; ValueType: string; ValueData: "{app}\Znatch.exe,0"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\shell\open\command"; ValueType: string; ValueData: """{app}\Znatch.exe"""
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities"; ValueName: "ApplicationName"; ValueType: string; ValueData: "Znatch"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities"; ValueName: "ApplicationDescription"; ValueType: string; ValueData: "Mała, szybka, cicha przeglądarka"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities"; ValueName: "ApplicationIcon"; ValueType: string; ValueData: "{app}\Znatch.exe,0"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities\StartMenu"; ValueName: "StartMenuInternet"; ValueType: string; ValueData: "Znatch"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities\URLAssociations"; ValueName: "http"; ValueType: string; ValueData: "ZnatchURL"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities\URLAssociations"; ValueName: "https"; ValueType: string; ValueData: "ZnatchURL"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities\FileAssociations"; ValueName: ".htm"; ValueType: string; ValueData: "ZnatchHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities\FileAssociations"; ValueName: ".html"; ValueType: string; ValueData: "ZnatchHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities\FileAssociations"; ValueName: ".xhtml"; ValueType: string; ValueData: "ZnatchHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities\FileAssociations"; ValueName: ".shtml"; ValueType: string; ValueData: "ZnatchHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities\FileAssociations"; ValueName: ".pdf"; ValueType: string; ValueData: "ZnatchHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\Znatch\Capabilities\FileAssociations"; ValueName: ".svg"; ValueType: string; ValueData: "ZnatchHTML"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueName: "Znatch"; ValueType: string; ValueData: "Software\Clients\StartMenuInternet\Znatch\Capabilities"; Flags: uninsdeletevalue
; what Chrome's per-user install also writes: Default apps may leave the app out of its list without them
; (the ProgIds tie back to the app by the same AppUserModelID as the Start shortcut)
Root: HKA; Subkey: "Software\Classes\ZnatchURL"; ValueName: "FriendlyTypeName"; ValueType: string; ValueData: "Znatch URL"
Root: HKA; Subkey: "Software\Classes\ZnatchHTML"; ValueName: "FriendlyTypeName"; ValueType: string; ValueData: "Dokument Znatch"
Root: HKA; Subkey: "Software\Classes\ZnatchURL\Application"; ValueName: "ApplicationName"; ValueType: string; ValueData: "Znatch"
Root: HKA; Subkey: "Software\Classes\ZnatchURL\Application"; ValueName: "ApplicationIcon"; ValueType: string; ValueData: "{app}\Znatch.exe,0"
Root: HKA; Subkey: "Software\Classes\ZnatchURL\Application"; ValueName: "ApplicationDescription"; ValueType: string; ValueData: "Mała, szybka, cicha przeglądarka"
Root: HKA; Subkey: "Software\Classes\ZnatchURL\Application"; ValueName: "ApplicationCompany"; ValueType: string; ValueData: "Znatch"
Root: HKA; Subkey: "Software\Classes\ZnatchURL\Application"; ValueName: "AppUserModelId"; ValueType: string; ValueData: "Znatch.Browser"
Root: HKA; Subkey: "Software\Classes\ZnatchHTML\Application"; ValueName: "ApplicationName"; ValueType: string; ValueData: "Znatch"
Root: HKA; Subkey: "Software\Classes\ZnatchHTML\Application"; ValueName: "ApplicationIcon"; ValueType: string; ValueData: "{app}\Znatch.exe,0"
Root: HKA; Subkey: "Software\Classes\ZnatchHTML\Application"; ValueName: "ApplicationDescription"; ValueType: string; ValueData: "Mała, szybka, cicha przeglądarka"
Root: HKA; Subkey: "Software\Classes\ZnatchHTML\Application"; ValueName: "ApplicationCompany"; ValueType: string; ValueData: "Znatch"
Root: HKA; Subkey: "Software\Classes\ZnatchHTML\Application"; ValueName: "AppUserModelId"; ValueType: string; ValueData: "Znatch.Browser"
Root: HKA; Subkey: "Software\Classes\.htm\OpenWithProgids"; ValueName: "ZnatchHTML"; ValueType: none; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.html\OpenWithProgids"; ValueName: "ZnatchHTML"; ValueType: none; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\Znatch.exe"; ValueType: string; ValueData: "{app}\Znatch.exe"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\Znatch.exe"; ValueName: "Path"; ValueType: string; ValueData: "{app}"
#endif

[Run]
; Windows caches taskbar and Start icons: refresh them so an updated logo shows at once
Filename: "{sys}\ie4uinit.exe"; Parameters: "-show"; Flags: runhidden nowait
Filename: "{app}\Znatch.exe"; Description: "{cm:LaunchProgram,Znatch}"; Flags: nowait postinstall skipifsilent
; an update started from Znatch's own Settings: the new version opens by itself
Filename: "{app}\Znatch.exe"; Flags: nowait runasoriginaluser; Check: FromZnatch

; User data (%LOCALAPPDATA%\Znatch: session, history, settings, logins) is kept on uninstall on purpose.

[Code]
// "/ZNATCHPID=n": started by a running Znatch (Updates.cs) that is just closing. Wait for it to save and end, up to 20 s.
function OpenProcess(access: LongWord; inherit: Boolean; pid: LongWord): LongWord; external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(h: LongWord; ms: LongWord): LongWord; external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(h: LongWord): Boolean; external 'CloseHandle@kernel32.dll stdcall';

function FromZnatch(): Boolean;
begin
  Result := StrToIntDef(ExpandConstant('{param:ZNATCHPID|0}'), 0) > 0;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var h: LongWord;
begin
  Result := '';
  if not FromZnatch() then Exit;
  h := OpenProcess($00100000 { SYNCHRONIZE }, False, StrToIntDef(ExpandConstant('{param:ZNATCHPID|0}'), 0));
  if h <> 0 then
  begin
    WaitForSingleObject(h, 20000);
    CloseHandle(h);
  end;
end;

// Znatch's own window (installer\ui) draws the progress: tell it how far the files are
function RegisterWindowMessage(name: String): LongWord; external 'RegisterWindowMessageW@user32.dll stdcall';
function PostMessageW(h: LongWord; msg: LongWord; w, l: Longint): Boolean; external 'PostMessageW@user32.dll stdcall';

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
var h: LongWord;
begin
  h := StrToIntDef(ExpandConstant('{param:ZNATCHWND|0}'), 0);
  if h <> 0 then PostMessageW(h, RegisterWindowMessage('ZnatchSetupProgress'), CurProgress, MaxProgress);
end;

// Windows 11 ships the WebView2 runtime; older Windows 10 may not.
function WebView2Installed(): Boolean;
var v: String;
begin
  Result := RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v) and (v <> '') and (v <> '0.0.0.0')
    or RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v) and (v <> '') and (v <> '0.0.0.0');
end;

// Pinning Znatch to the taskbar copies the Start shortcut, icon path included. That path names the old version's
// icon file, which [InstallDelete] removes: the taskbar then shows a blank page. Point the copy at this version's.
// (WScript.Shell keeps the shortcut's AppUserModelID, so the window still groups under it.)
procedure CurStepChanged(CurStep: TSetupStep);
var shell, lnk: Variant; path: String;
begin
  if CurStep <> ssPostInstall then Exit;
  // "Uninstall" in Windows' settings opens Znatch's own window (it runs unins000.exe itself)
  RegWriteStringValue(HKA, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#Id}}_is1', 'UninstallString', ExpandConstant('"{app}\Odinstaluj.exe"'));
  path := ExpandConstant('{userappdata}\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Znatch.lnk');
  if not FileExists(path) then Exit;
  try
    shell := CreateOleObject('WScript.Shell');
    lnk := shell.CreateShortcut(path);
    if CompareText(lnk.TargetPath, ExpandConstant('{app}\Znatch.exe')) = 0 then
    begin
      lnk.IconLocation := ExpandConstant('{app}\znatch-{#AppVersion}.ico,0');
      lnk.Save;
    end;
  except
    // a shortcut we can't rewrite keeps its old icon; never fail the install for it
  end;
end;

function InitializeSetup(): Boolean;
var code: Integer;
begin
  Result := True;
  if not WizardSilent() and not WebView2Installed() then // Znatch's own window says it itself
    if MsgBox('Znatch potrzebuje Microsoft Edge WebView2 Runtime, którego nie ma na tym komputerze.' + #13#10 +
              'Otworzyć stronę pobierania Microsoftu?', mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://developer.microsoft.com/microsoft-edge/webview2/', '', '', SW_SHOWNORMAL, ewNoWait, code);
end;
