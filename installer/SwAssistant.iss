; SwAssistant installer (Inno Setup 6). Build with tools/release.sh, or:
;   ISCC.exe /DAppVersion=0.1.0-beta.1 installer\SwAssistant.iss
; Installs for the current user only (no admin), into %LOCALAPPDATA%\Programs\SwAssistant.
; The optional "inside SolidWorks" task registers the add-in, which asks Windows for admin once.

#ifndef AppVersion
  #define AppVersion "0.0.0-dev"
#endif
#define AppName "SwAssistant"
#define AppExe "SwAssistant.exe"
#define Repo "https://github.com/bigPowder1/swassistant"
#define AddInClsid "{{6E0C1F7A-4B5D-4C8E-9A2F-3D7B1E5A9C42}"

[Setup]
AppId={{B6C1E7D2-5A3F-4E8B-9C21-7F4D2A9E6B13}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=SwAssistant contributors
AppPublisherURL={#Repo}
AppSupportURL={#Repo}/issues
AppUpdatesURL={#Repo}/releases
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
DefaultGroupName={#AppName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=SwAssistant-{#AppVersion}-win-x64-setup
SetupIconFile=..\src\SwAssistantTray\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "startup"; Description: "Start SwAssistant when I sign in to Windows (it waits quietly in the notification area)"
Name: "addin"; Description: "Show SwAssistant inside SolidWorks as a task pane (Windows asks for admin rights once)"; Flags: unchecked
Name: "desktopicon"; Description: "Add a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\out\app\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "AI assistant for SolidWorks"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\{#AppExe}"" --background"; Tasks: startup; Check: not IsAutoUpdate; Flags: uninsdeletevalue
; SolidWorks loads the add-in at start-up for this user (the machine-wide key is written by --register-addin).
Root: HKCU; Subkey: "Software\SolidWorks\AddInsStartup\{#AddInClsid}"; ValueType: dword; ValueName: ""; ValueData: 1; Tasks: addin; Check: not IsAutoUpdate; Flags: uninsdeletekey

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start SwAssistant now"; Flags: postinstall nowait skipifsilent
; An automatic update ("Restart to update" in SwAssistant) runs silently and starts SwAssistant again.
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: RelaunchAfterUpdate

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--quit"; Flags: runhidden waituntilterminated; RunOnceId: "QuitApp"

[Code]
const
  WebView2Key = 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  AddInKey = 'SOFTWARE\SolidWorks\Addins\{6E0C1F7A-4B5D-4C8E-9A2F-3D7B1E5A9C42}';

// SwAssistant updating itself: SwAssistant-...-setup.exe /VERYSILENT ... /autoupdate=1 /relaunch=1 (or 0).
// An update keeps the user's current settings: it doesn't re-apply the first install's choices (start with
// Windows, the SolidWorks task pane), which they may have changed since in SwAssistant's settings.
function IsAutoUpdate: Boolean;
begin
  Result := ExpandConstant('{param:autoupdate|0}') = '1';
end;

function RelaunchAfterUpdate: Boolean;
begin
  Result := IsAutoUpdate and (ExpandConstant('{param:relaunch|0}') = '1');
end;

function HasDotNet48: Boolean;
var
  release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', release) and (release >= 528040);
end;

function HasWebView2: Boolean;
var
  pv: String;
begin
  Result := (RegQueryStringValue(HKLM, WebView2Key, 'pv', pv) and (pv <> '') and (pv <> '0.0.0.0'))
    or (RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', pv) and (pv <> '') and (pv <> '0.0.0.0'));
end;

procedure OpenUrl(url: String);
var
  code: Integer;
begin
  ShellExec('open', url, '', '', SW_SHOWNORMAL, ewNoWait, code);
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if not HasDotNet48 then
  begin
    if MsgBox('SwAssistant needs Microsoft .NET Framework 4.8, which this PC doesn''t have.' + #13#10#13#10 +
              'Open Microsoft''s download page now? Install it, then run this setup again.', mbError, MB_YESNO) = IDYES then
      OpenUrl('https://dotnet.microsoft.com/download/dotnet-framework/net48');
    Result := False;
  end;
end;

// An earlier copy may be running (tray + server): stop it before its files are replaced.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  code: Integer;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\{#AppExe}')) then
    Exec(ExpandConstant('{app}\{#AppExe}'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, code);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectTasks) and WizardIsTaskSelected('addin') and not HasWebView2 then
  begin
    if MsgBox('The SolidWorks task pane needs the Microsoft Edge WebView2 Runtime, which this PC doesn''t have.' + #13#10#13#10 +
              'Open Microsoft''s download page? You can install it now and keep going; the pane works once it''s installed.', mbConfirmation, MB_YESNO) = IDYES then
      OpenUrl('https://developer.microsoft.com/microsoft-edge/webview2/#download');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  code: Integer;
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addin') and not IsAutoUpdate then
  begin
    // Registers the add-in for SolidWorks (COM + its HKLM key). Windows shows its admin prompt here.
    if not ShellExec('runas', ExpandConstant('{app}\{#AppExe}'), '--register-addin', '', SW_HIDE, ewWaitUntilTerminated, code) or (code <> 0) then
      MsgBox('The SolidWorks task pane wasn''t set up (no admin rights, or registration failed).' + #13#10 +
             'SwAssistant works without it. You can try again later in SwAssistant: the gear, then "Show inside SolidWorks".',
             mbInformation, MB_OK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  code: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    // The add-in's machine-wide registration needs admin to remove.
    if RegKeyExists(HKLM64, AddInKey) and FileExists(ExpandConstant('{app}\{#AppExe}')) then
      ShellExec('runas', ExpandConstant('{app}\{#AppExe}'), '--unregister-addin', '', SW_HIDE, ewWaitUntilTerminated, code);
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\SolidWorks\AddInsStartup\{6E0C1F7A-4B5D-4C8E-9A2F-3D7B1E5A9C42}');
  end;
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
  begin
    if MsgBox('Also delete your SwAssistant settings, parameter sheets, AI sign-in and logs?' + #13#10 +
              '(' + ExpandConstant('{localappdata}\SwAssistant') + ')' + #13#10#13#10 +
              'Choose No to keep them for a later install.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{localappdata}\SwAssistant'), True, True, True);
  end;
end;
