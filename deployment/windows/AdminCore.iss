#ifndef Payload
#error Set Payload to the self-contained Windows x64 publish directory.
#endif
#ifndef BuildVersion
#define BuildVersion "2.1.0"
#endif
#ifndef Output
#define Output "..\..\artifacts\final"
#endif

[Setup]
AppId=AdminCore.Desktop
AppName=AdminCore Desktop
AppVersion={#BuildVersion}
AppPublisher=AdminCore
VersionInfoVersion={#BuildVersion}.0
VersionInfoProductVersion={#BuildVersion}.0
VersionInfoProductTextVersion={#BuildVersion}
VersionInfoDescription=AdminCore Desktop Setup
DefaultDirName={localappdata}\Programs\AdminCore Desktop
DefaultGroupName=AdminCore
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile=..\..\src\AdminCore.Desktop\Assets\AdminCore.ico
UninstallDisplayIcon={app}\AdminCore.Desktop.exe
OutputDir={#Output}
OutputBaseFilename=AdminCore-Desktop-{#BuildVersion}-win-x64-Setup
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ukrainian.ServerTitle=Підключення до AdminCore
ukrainian.ServerDescription=Оберіть початкову адресу сервера
ukrainian.ServerPrompt=Вкажіть адресу вашої інсталяції або залиште поле порожнім, щоб ввести її під час входу. Сервер можна змінити в застосунку.
ukrainian.ServerLabel=Адреса сервера
ukrainian.InvalidOrigin=Введіть базову HTTPS-адресу без шляху, параметрів та облікових даних. Для локальної інсталяції дозволено HTTP на localhost.
english.ServerTitle=Connect to AdminCore
english.ServerDescription=Choose the initial server address
english.ServerPrompt=Enter your installation address, or leave it blank to choose a server when signing in. You can change the address in the application.
english.ServerLabel=Server address
english.InvalidOrigin=Enter an HTTPS server origin without a path, query or credentials. Local installations can use HTTP on localhost.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#Payload}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\AdminCore.Desktop.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\createdump.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\AdminCore.Desktop.deps.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\AdminCore.Desktop.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\AdminCore\AdminCore Desktop"; Filename: "{app}\AdminCore.Desktop.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\AdminCore Desktop"; Filename: "{app}\AdminCore.Desktop.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Code]
var
  ServerPage: TInputQueryWizardPage;

function LoginFile: String;
begin
  Result := ExpandConstant('{localappdata}\AdminCore\Desktop\login.json');
end;

procedure InitializeWizard;
begin
  ServerPage := CreateInputQueryPage(wpSelectDir, CustomMessage('ServerTitle'),
    CustomMessage('ServerDescription'), CustomMessage('ServerPrompt'));
  ServerPage.Add(CustomMessage('ServerLabel'), False);
  ServerPage.Values[0] := ExpandConstant('{param:SERVER|}');
end;

function ShouldSkipPage(PageId: Integer): Boolean;
begin
  Result := (PageId = ServerPage.ID) and FileExists(LoginFile);
end;

function UrlGetPart(Url, Buffer: String; var Size: Cardinal; Part, Flags: Cardinal): Integer;
  external 'UrlGetPartW@shlwapi.dll stdcall';

function ValidOrigin: Boolean;
var
  Origin, Authority, Host: String;
  Size: Cardinal;
  I, SchemeEnd: Integer;
begin
  Origin := Trim(ServerPage.Values[0]);
  Result := True;
  if (Origin = '') or FileExists(LoginFile) then Exit;
  Result := False;
  if Length(Origin) > 2048 then Exit;
  SchemeEnd := Pos('://', Origin);
  if SchemeEnd < 2 then Exit;
  Authority := Copy(Origin, SchemeEnd + 3, Length(Origin));
  if Copy(Authority, Length(Authority), 1) = '/' then Delete(Authority, Length(Authority), 1);
  if Authority = '' then Exit;
  for I := 1 to Length(Authority) do
    if Pos(Authority[I], 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789.:-[]') = 0 then Exit;
  Size := 2048;
  SetLength(Host, Size);
  if UrlGetPart(Origin, Host, Size, 2, 0) <> 0 then Exit;
  SetLength(Host, Size);
  if Host = '' then Exit;
  Result := (CompareText(Copy(Origin, 1, SchemeEnd-1), 'https') = 0) or
    ((CompareText(Copy(Origin, 1, SchemeEnd-1), 'http') = 0) and
     ((CompareText(Host, 'localhost') = 0) or (Host = '127.0.0.1') or (Host = '[::1]')));
end;

function NextButtonClick(CurPageId: Integer): Boolean;
begin
  Result := (CurPageId <> ServerPage.ID) or ValidOrigin;
  if not Result then MsgBox(CustomMessage('InvalidOrigin'), mbError, MB_OK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not ValidOrigin then Result := CustomMessage('InvalidOrigin');
end;

function MakeTempFile(DirectoryName, Prefix: String; Unique: Cardinal; FileName: String): Cardinal;
  external 'GetTempFileNameW@kernel32.dll stdcall';

procedure CurStepChanged(CurStep: TSetupStep);
var
  Origin, Destination, Temp: String;
begin
  if CurStep <> ssPostInstall then Exit;
  Origin := Trim(ServerPage.Values[0]);
  Destination := LoginFile;
  if (Origin = '') or FileExists(Destination) then Exit;
  if not ForceDirectories(ExtractFileDir(Destination)) then RaiseException('Cannot create the Desktop profile directory.');
  SetLength(Temp, 260);
  if MakeTempFile(ExtractFileDir(Destination), 'ACD', 0, Temp) = 0 then RaiseException('Cannot create a temporary connection preference.');
  SetLength(Temp, Pos(#0, Temp)-1);
  try
    if not SaveStringToFile(Temp, '{"Server":"' + Origin + '","Username":""}', False) then
      RaiseException('Cannot write the Desktop connection preference.');
    if not RenameFile(Temp, Destination) and not FileExists(Destination) then
      RaiseException('Cannot initialize the Desktop connection preference.');
  finally
    DeleteFile(Temp);
  end;
end;
