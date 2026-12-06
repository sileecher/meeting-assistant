; Meeting Assistant — Windows x64 Installer (Inno Setup 6)
; Per-user x64 installation preserving user data (%LOCALAPPDATA%\MeetingAssistant) on upgrade/uninstall.

#define AppName "Meeting Assistant"
#define AppVersion "1.0.0"
#define AppPublisher "Meeting Assistant"
#define AppExeName "MeetingAssistant.Wpf.exe"
#define PublishDir "..\artifacts\sprint-6e\publish"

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
OutputDir=..\artifacts\sprint-6e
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
turkish.MissingVcRedist=Visual C++ 2015-2022 Yeniden Dağıtılabilir (x64) sistemde tespit edilemedi. Yerel transkripsiyon için kurulması gerekir. Yine de devam edilsin mi?
english.MissingVcRedist=Visual C++ 2015-2022 Redistributable (x64) was not detected. It is required for local transcription. Continue anyway?
turkish.MissingDotNet10=.NET 10 Desktop Runtime (x64) sistemde tespit edilemedi. Uygulamayı çalıştırmak için .NET 10 Desktop Runtime (x64) gereklidir. Yine de devam edilsin mi?
english.MissingDotNet10=.NET 10 Desktop Runtime (x64) was not detected on this system. It is required to run Meeting Assistant. Continue anyway?
turkish.Win10Note=Not: Windows 10 (Derleme < 20348) sistemlerinde uygulama bazlı ses yakalama desteklenmez; mikrofon kaydı ve dosya içe aktarma tam olarak desteklenir.
english.Win10Note=Note: On Windows 10 (Build < 20348), per-application loopback capture is unavailable; microphone capture and audio file import are fully supported.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: ".env,*.db,*.db-wal,*.db-shm,*.dpapi"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function HasVcRedistX64(): Boolean;
var
  Installed: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed) and (Installed = 1);
  if not Result then
    Result := RegQueryDWordValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed) and (Installed = 1);
end;

function HasDotNet10DesktopX64(): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(HKLM, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos('10.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not WizardSilent then
  begin
    if not HasVcRedistX64() then
    begin
      if MsgBox(CustomMessage('MissingVcRedist'), mbConfirmation, MB_YESNO) = IDNO then
      begin
        Result := False;
        Exit;
      end;
    end;
    if not HasDotNet10DesktopX64() then
    begin
      if MsgBox(CustomMessage('MissingDotNet10'), mbConfirmation, MB_YESNO) = IDNO then
      begin
        Result := False;
        Exit;
      end;
    end;
  end;
end;
