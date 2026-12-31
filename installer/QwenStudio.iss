#define Ver "3.2.0 beta3"
#define FileVer "3.2.0-beta3"
#define NumVer "3.2.0.3"
#ifndef Payload
  #define Payload "..\..\build\QwenStudio-3.2.0-beta3-Windows-x64"
#endif
#ifndef Support
  #define Support "..\..\build\support"
#endif
[Setup]
AppId={{6F8BCA71-97A9-48A9-A3B1-2430E8294829}
AppName=千问画室
AppVerName=千问画室 V{#Ver} 无审查版
AppVersion={#Ver}
AppPublisher=Qwen Studio
VersionInfoVersion={#NumVer}
VersionInfoDescription=千问画室 · 本地安装程序
VersionInfoProductName=千问画室
DefaultDirName={code:DefaultHome}
UsePreviousAppDir=yes
UsePreviousTasks=yes
PrivilegesRequired=lowest
MinVersion=10.0
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
SetupIconFile=..\QwenDesk.ico
OutputBaseFilename=QwenStudio-{#FileVer}-Setup
OutputDir=..\..\dist
UninstallFilesDir={app}\Maintenance
UninstallDisplayName=千问画室 V{#Ver}
UninstallDisplayIcon={app}\Studio\QwenDesk.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dark
WizardImageFile={#Support}\cover.bmp
WizardImageStretch=yes
WizardSizePercent=115,110
DisableWelcomePage=no
DisableDirPage=auto
DisableProgramGroupPage=yes
DisableReadyPage=no
DirExistsWarning=no
AppendDefaultDirName=no
DisableFinishedPage=no
ShowLanguageDialog=no
AppMutex=Local\QwenStudio3.UI
SetupMutex=Local\QwenStudio3.Install
CloseApplications=no
RestartApplications=no
AllowNoIcons=no
UsePreviousPrivileges=no

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Default.isl,ChineseSimplified.isl"

[Messages]
WelcomeLabel1=欢迎安装千问画室
WelcomeLabel2=本地生图、图片编辑与可选 AI 视觉导演   ·   V{#Ver}  无审查版%n%n安装程序将为当前 Windows 用户安装画室，并保留已有的配置、自定义导演预设和作品。请先退出旧版画室。%n%n第一次使用时，请阅读并确认使用须知。仅限年满 18 周岁的用户。%n%n安装包不含模型、llama.cpp 或 ComfyUI。打开画室后将优先查找可复用的环境，只需下载缺少的文件。
SelectDirDesc=选择画室程序和数据的存放位置。
SelectDirLabel3=建议使用空间充足的非系统 SSD。可选择以前的千问画室数据目录来升级。请勿选原有 ComfyUI 文件夹。下方所需空间仅计算程序，全新配置建议另留 35 GB。
SelectTasksLabel2=选择常用的启动方式。后续可从 Windows 设置中卸载画室。
ReadyLabel1=千问画室已准备好安装。
FinishedHeadingLabel=千问画室已安装
FinishedLabel=点击“完成”启动画室。初次使用时会检测显卡与本机文件，已保存的兼容配置可直接使用；AI 视觉导演可按需启用，不配置也不影响生图。
ConfirmUninstall=确定卸载千问画室？%n%n接下来可以单独选择需要清理的数据。默认保留模型、作品、自定义导演预设和个人设置。外部 ComfyUI 与外部文字模型不会被删除。

[Tasks]
Name: "desktop"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式"
Name: "startmenu"; Description: "添加到开始菜单"; GroupDescription: "快捷方式"

[Files]
Source: "{#Support}\SetupSupport.exe"; DestDir: "{app}\Maintenance"; Flags: ignoreversion
Source: "{#Payload}\Scenes\snow.png"; DestDir: "{app}\Studio\Scenes"; Flags: ignoreversion
Source: "setup-mode.txt"; DestDir: "{app}\Maintenance"; DestName: ".setup-v31"; Flags: ignoreversion
Source: "setup-mode.txt"; DestDir: "{app}\Studio"; DestName: ".setup-v31"; Flags: ignoreversion
Source: "managed.txt"; DestDir: "{app}\Studio"; DestName: ".studio-v3"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "{#Payload}\QwenDesk.exe"; DestDir: "{app}\Studio"; Flags: ignoreversion
Source: "{#Payload}\QwenDesk.ico"; DestDir: "{app}\Studio"; Flags: ignoreversion
Source: "{#Payload}\*.txt"; DestDir: "{app}\Studio"; Flags: ignoreversion
Source: "{#Payload}\Scenes\*.png"; Excludes: "snow.png"; DestDir: "{app}\Studio\Scenes"; Flags: ignoreversion
Source: "{#Payload}\tools\7zr.exe"; DestDir: "{app}\Studio\tools"; Flags: ignoreversion
Source: "{#Payload}\tools\wheels\*.whl"; DestDir: "{app}\Studio\tools\wheels"; Flags: ignoreversion

[Icons]
Name: "{userdesktop}\千问画室"; Filename: "{app}\Studio\QwenDesk.exe"; WorkingDir: "{app}\Studio"; Tasks: desktop
Name: "{userprograms}\千问画室"; Filename: "{app}\Studio\QwenDesk.exe"; WorkingDir: "{app}\Studio"; Tasks: startmenu

[Run]
Filename: "{app}\Studio\QwenDesk.exe"; WorkingDir: "{app}\Studio"; Description: "立即启动千问画室"; Flags: nowait postinstall skipifsilent

[Code]
var
  Suggested, Helper: String;
  ProgressLine: TBitmapImage;

function FirstLine(FileName, Fallback: String): String;
var
  Lines: TArrayOfString;
begin
  Result := Fallback;
  if LoadStringsFromFile(FileName, Lines) then
    if GetArrayLength(Lines) > 0 then Result := Lines[0];
end;

function DefaultHome(Param: String): String;
begin
  Result := Suggested;
  if Result = '' then Result := ExpandConstant('{localappdata}\QwenStudioData');
end;

function Assist(Mode, Value: String): Boolean;
var
  Code: Integer;
  Params: String;
begin
  Params := Mode;
  if Value <> '' then Params := Params + ' "' + Value + '"';
  Result := Exec(Helper, Params, ExpandConstant('{tmp}'), SW_SHOWNORMAL, ewWaitUntilTerminated, Code);
  if Result then Result := Code = 0;
end;

function InitializeSetup(): Boolean;
begin
  Result := False;
  if not IsDotNetInstalled(net48, 0) then begin
    MsgBox('请先安装 Microsoft .NET Framework 4.8 或更高版本。', mbError, MB_OK);
    exit;
  end;
  ExtractTemporaryFile('SetupSupport.exe');
  ExtractTemporaryFile('snow.png');
  ForceDirectories(ExpandConstant('{tmp}\Scenes'));
  CopyFile(ExpandConstant('{tmp}\snow.png'), ExpandConstant('{tmp}\Scenes\snow.png'), False);
  Helper := ExpandConstant('{tmp}\SetupSupport.exe');
  if Assist('suggest','') then
    Suggested := FirstLine(ExpandConstant('{tmp}\default-path.txt'), '');
  Result := True;
end;

procedure InitializeWizard();
begin
  WizardForm.WelcomeLabel1.Font.Color := $00CFEF86;
  WizardForm.FinishedHeadingLabel.Font.Color := $00CFEF86;
  ProgressLine := TBitmapImage.Create(WizardForm);
  ProgressLine.Parent := WizardForm.InstallingPage;
  ProgressLine.Left := WizardForm.ProgressGauge.Left;
  ProgressLine.Top := WizardForm.ProgressGauge.Top;
  ProgressLine.Width := WizardForm.ProgressGauge.Width;
  ProgressLine.Height := ScaleY(7);
  ProgressLine.Stretch := True;
  ProgressLine.Bitmap.Width := 1;
  ProgressLine.Bitmap.Height := 1;
  ProgressLine.Bitmap.Canvas.Pixels[0,0] := $00CFEF86;
  ProgressLine.Visible := False;
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  if MaxProgress > 0 then begin
    ProgressLine.Left := WizardForm.ProgressGauge.Left;
    ProgressLine.Top := WizardForm.ProgressGauge.Top + WizardForm.ProgressGauge.Height + ScaleY(1);
    ProgressLine.Width := Round(WizardForm.ProgressGauge.Width * (CurProgress / MaxProgress));
    ProgressLine.Visible := CurProgress > 0;
  end;
end;

function ValidPlace(Home: String): Boolean;
begin
  Result := Assist('validate', Home);
  if not Result then
    SuppressibleMsgBox(FirstLine(ExpandConstant('{tmp}\path-error.txt'), '无法确认目录归属，请另选空目录。'), mbError, MB_OK, IDOK);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if WizardSilent then exit;
  if CurPageID = wpWelcome then
    Result := Assist('notice', RemoveBackslashUnlessRoot(WizardDirValue))
  else if CurPageID = wpSelectDir then begin
    Result := ValidPlace(RemoveBackslashUnlessRoot(WizardDirValue));
    if Result then Result := Assist('notice', RemoveBackslashUnlessRoot(WizardDirValue));
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Home: String;
begin
  Result := '';
  Home := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if CheckForMutexes('Local\QwenStudio3.UI') then
    Result := '请先退出画室再继续。'
  else if not ValidPlace(Home) then
    Result := '请检查安装位置后重试。'
  else if not Assist('silent-notice', Home) then
    Result := '请通过交互式安装确认使用须知。';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    if FileExists(ExpandConstant('{tmp}\Studio.notice')) then
      if not CopyFile(ExpandConstant('{tmp}\Studio.notice'),ExpandConstant('{app}\Studio\Studio.notice'),False) then
        Log('Consent will be requested again by the launcher.');
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := not CheckForMutexes('Local\QwenStudio3.UI');
  if not Result then SuppressibleMsgBox('请先关闭画室再卸载。', mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
begin
  if (CurUninstallStep = usUninstall) and not UninstallSilent then
    if not Exec(ExpandConstant('{app}\Maintenance\SetupSupport.exe'), 'remove-options',
       ExpandConstant('{app}\Maintenance'), SW_SHOWNORMAL, ewWaitUntilTerminated, Code) then
      SuppressibleMsgBox('无法打开数据选项。仅卸载应用程序，保留用户数据。', mbInformation, MB_OK, IDOK);
end;
