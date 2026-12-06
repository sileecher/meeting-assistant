; Meeting Assistant — Zero-Manual-Runtime Windows x64 Installer (Inno Setup 6)
; Bundles self-contained .NET 10 Desktop Runtime (win-x64) + official Microsoft VC++ 2015-2022 Redistributable (x64).
; Preserves user data (%LOCALAPPDATA%\MeetingAssistant) on upgrade and uninstall.

#define AppName "Meeting Assistant"
#define AppVersion "1.0.0"
#define AppPublisher "Meeting Assistant"
#define AppExeName "MeetingAssistant.exe"
#define PublishDir "..\artifacts\release-v1.0.0-sc\publish"
#define VcRedistPath "..\.tmp\redist\vc_redist.x64.exe"

[Setup]
AppId={{8C9C3E52-6F1C-4F55-B6D1-2F9B0A4C8E71}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\MeetingAssistant
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
PrivilegesRequired=lowest
OutputDir=..\artifacts\release-v1.0.0-sc
OutputBaseFilename=MeetingAssistant-Setup-{#AppVersion}-win-x64
SetupIconFile=..\src\MeetingAssistant.Wpf\Assets\Branding\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
turkish.InstallingVcRedist=Visual C++ 2015-2022 Yeniden Dağıtılabilir (x64) kuruluyor...
english.InstallingVcRedist=Installing Visual C++ 2015-2022 Redistributable (x64)...
turkish.VcRedistFailed=Visual C++ 2015-2022 Yeniden Dağıtılabilir (x64) kurulumu tamamlanamadı (hata kodu: %1). Yerel transkripsiyon için bu bileşen gereklidir.
english.VcRedistFailed=Visual C++ 2015-2022 Redistributable (x64) installation failed (exit code: %1). It is required for local transcription.
turkish.Win10Note=Not: Windows 10 (Derleme < 20348) sistemlerinde uygulama bazlı ses yakalama desteklenmez; mikrofon kaydı ve dosya içe aktarma tam olarak desteklenir.
english.Win10Note=Note: On Windows 10 (Build < 20348), per-application loopback capture is unavailable; microphone capture and audio file import are fully supported.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: ".env,*.db,*.db-wal,*.db-shm,*.dpapi"
Source: "{#VcRedistPath}"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsVcRedistX64

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
var
  VcRedistNeedsReboot: Boolean;

function HasVcRedistX64(): Boolean;
var
  Installed: Cardinal;
  Major, Minor: Cardinal;
begin
  Result := False;
  if RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed) and (Installed = 1) then
  begin
    if RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Major', Major) and
       RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Minor', Minor) then
      Result := (Major > 14) or ((Major = 14) and (Minor >= 30))
    else
      Result := True;
  end;
  if (not Result) and RegQueryDWordValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed) and (Installed = 1) then
    Result := True;
end;

function NeedsVcRedistX64(): Boolean;
begin
  Result := not HasVcRedistX64();
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ErrorCode: Integer;
  Params: String;
  VcExe: String;
begin
  if (CurStep = ssPostInstall) and NeedsVcRedistX64() then
  begin
    VcExe := ExpandConstant('{tmp}\vc_redist.x64.exe');
    if FileExists(VcExe) then
    begin
      WizardForm.StatusLabel.Caption := CustomMessage('InstallingVcRedist');
      if WizardSilent then
        Params := '/install /quiet /norestart'
      else
        Params := '/install /passive /norestart';

      // ShellExec with 'runas' requests UAC elevation only when VC++ Redistributable is missing.
      if not ShellExec('runas', VcExe, Params, '', SW_SHOWNORMAL, ewWaitUntilTerminated, ErrorCode) then
      begin
        if not WizardSilent then
          MsgBox(FmtMessage(CustomMessage('VcRedistFailed'), [IntToStr(ErrorCode)]), mbError, MB_OK);
      end
      else if ErrorCode = 3010 then
      begin
        VcRedistNeedsReboot := True;
      end
      else if (ErrorCode <> 0) and (ErrorCode <> 1638) then
      begin
        if not WizardSilent then
          MsgBox(FmtMessage(CustomMessage('VcRedistFailed'), [IntToStr(ErrorCode)]), mbError, MB_OK);
      end;
    end;
  end;
end;

function NeedRestart(): Boolean;
begin
  Result := VcRedistNeedsReboot;
end;
