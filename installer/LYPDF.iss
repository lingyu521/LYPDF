#ifndef PayloadDir
  #error PayloadDir is required
#endif
#ifndef StartupProbeDir
  #error StartupProbeDir is required
#endif
#ifndef LicenseNoticeDir
  #error LicenseNoticeDir is required
#endif
#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef FileVersion
  #error FileVersion is required
#endif
#ifndef ReleaseLabel
  #error ReleaseLabel is required
#endif
#ifndef LicenseNoticeId
  #error LicenseNoticeId is required
#endif
#define AppExe "LYPDF.WinUI.exe"

[Setup]
AppId={{811F588A-1E61-54F1-B361-DBE3D81ED4FF}
AppName=LYPDF
AppVersion={#AppVersion}
#if Defined(ReleaseChannel) && ReleaseChannel == "internal-beta"
AppVerName={cm:BetaProductName}
#else
AppVerName=LYPDF {#AppVersion} {#ReleaseLabel}
#endif
AppPublisher=王凌宇
VersionInfoVersion={#FileVersion}
VersionInfoProductVersion={#FileVersion}
VersionInfoTextVersion={#AppVersion} {#ReleaseLabel}
VersionInfoCompany=王凌宇
VersionInfoDescription=LYPDF GPLv3 Desktop Internal Test Installer
VersionInfoProductName=LYPDF
DefaultDirName={autopf}\LYPDF
DefaultGroupName=LYPDF
DisableDirPage=no
UsePreviousAppDir=yes
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile={#PayloadDir}\app.ico
OutputBaseFilename=LYPDF-{#AppVersion}-{#ReleaseLabel}-win-x64-gplv3-internal-setup
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
SetupArchitecture=x64
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
Compression=lzma2/ultra64
SolidCompression=yes
MergeDuplicateFiles=yes
WizardStyle=modern
ChangesAssociations=yes
AppMutex=Local\LYPDF.SetupGuard
SetupMutex=Local\LYPDF.SetupMutex
CloseApplications=no
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "chinese"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"; InfoBeforeFile: "{#LicenseNoticeDir}\notice.zh.rtf"
Name: "english"; MessagesFile: "compiler:Default.isl"; InfoBeforeFile: "{#LicenseNoticeDir}\notice.en.rtf"

[Messages]
chinese.WizardInfoBefore=许可与第三方声明
english.WizardInfoBefore=License and third-party notices

[CustomMessages]
chinese.BetaProductName=LYPDF {#AppVersion} · 测试发布版
english.BetaProductName=LYPDF {#AppVersion} · Beta Test Release
chinese.SaveLicense=保存许可证副本…
english.SaveLicense=Save license copy...
chinese.LicenseFilter=文本文档 (*.txt)|*.txt
english.LicenseFilter=Text documents (*.txt)|*.txt
chinese.SaveLicenseError=无法保存许可证副本。请确认文件夹可写，或选择其他位置。
english.SaveLicenseError=Could not save the license copy. Check access to the folder or choose another location.
chinese.DesktopTask=创建桌面快捷方式
english.DesktopTask=Create a desktop shortcut
chinese.AssocTask=将 LYPDF 加入 PDF 的「打开方式」
english.AssocTask=Add LYPDF to Open with for PDF files
chinese.LaunchTask=启动 LYPDF
english.LaunchTask=Launch LYPDF
chinese.UninstallTask=卸载 LYPDF
english.UninstallTask=Uninstall LYPDF
chinese.AppDescription=PDF 阅读、批注与图纸对比
english.AppDescription=PDF reader, annotations and drawing comparison
chinese.DirMigration=升级请使用原安装目录。若要更换目录，请先卸载旧版。%n%n原安装目录：%1
english.DirMigration=Use the existing installation directory when upgrading. To choose a new directory, first uninstall the previous version.%n%nExisting directory: %1
chinese.RuntimeFailure=无法准备 %1。退出码 %2。请查看安装日志。
english.RuntimeFailure=Could not prepare %1. Exit code %2. See the setup log.
chinese.VcNeedsAdmin=当前系统缺少所需的 Microsoft Visual C++ 运行库。请以管理员模式运行安装程序。
english.VcNeedsAdmin=The required Microsoft Visual C++ Runtime is missing. Run Setup in administrative mode.
chinese.RuntimeDownloadTitle=正在获取 Microsoft 运行库
english.RuntimeDownloadTitle=Downloading Microsoft runtimes
chinese.RuntimeDownloadText=安装程序正在从微软下载本机缺少的组件。
english.RuntimeDownloadText=Setup is downloading the missing prerequisites from Microsoft.
chinese.RuntimeDownloadError=无法从微软下载并验证 %1。请检查网络后重试。详细信息见安装日志。
english.RuntimeDownloadError=Could not download and verify %1 from Microsoft. Check the network and retry. See the setup log for details.
chinese.RuntimeDownloadCancelled=已取消 %1 下载。重新点击安装可重试。
english.RuntimeDownloadCancelled=Download of %1 was cancelled. Click Install to retry.
chinese.RuntimePreparing=正在检查或安装 %1…
english.RuntimePreparing=Checking or installing %1...
chinese.RuntimeStillInstalling=%1 安装超时。请等待微软安装程序退出，再重新运行 LYPDF 安装程序。
english.RuntimeStillInstalling=%1 setup is taking longer than expected. Wait for the Microsoft installer to finish, then run LYPDF Setup again.
chinese.RuntimeUpgradeConflict=现有安装目录里有旧版的本地运行库文件，无法确认其版本。请先卸载旧版 LYPDF，再运行此安装程序。
english.RuntimeUpgradeConflict=The existing directory contains app-local runtime files that Setup could not identify. Uninstall the previous LYPDF version, then run this installer again.
chinese.WindowsCETUpdate=当前 Windows 更新级别无法启动 LYPDF。请在「设置 → 更新和安全 → Windows 更新」中完成适用于这台电脑的系统更新并重启，然后重新运行安装程序。%n%n详细原因见安装日志。
english.WindowsCETUpdate=This Windows installation needs updates to start LYPDF. Install the available updates in Windows Update, restart, and run Setup again.%n%nSee the setup log for details.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopTask}"; Flags: unchecked
Name: "assoc"; Description: "{cm:AssocTask}"; Flags: checkedonce

[Files]
Source: "{#LicenseNoticeDir}\LYPDF-GPL-3.0.txt"; Flags: dontcopy
#ifdef ReaderLauncherDir
Source: "{#ReaderLauncherDir}\LYPDF.LaunchReader.exe"; Flags: dontcopy solidbreak
#endif
; Microsoft's installers are downloaded only when the installed versions are insufficient.
Source: "{#PayloadDir}\redist\install-vcredist.ps1"; Flags: dontcopy solidbreak
Source: "{#PayloadDir}\redist\vcredist-common.ps1"; Flags: dontcopy
Source: "{#PayloadDir}\redist\vcredist-manifest.json"; Flags: dontcopy
Source: "{#PayloadDir}\redist\install-windows-app-runtime.ps1"; Flags: dontcopy
Source: "{#PayloadDir}\redist\windows-app-runtime-manifest.json"; Flags: dontcopy
Source: "{#StartupProbeDir}\check-lypdf-startup.ps1"; Flags: dontcopy solidbreak
Source: "{#StartupProbeDir}\LYPDF.StartupProbe.exe"; Flags: dontcopy
Source: "{#StartupProbeDir}\LYPDF.StartupProbe.dll"; Flags: dontcopy
Source: "{#StartupProbeDir}\LYPDF.StartupProbe.runtimeconfig.json"; Flags: dontcopy
Source: "{#StartupProbeDir}\LYPDF.StartupProbe.deps.json"; Flags: dontcopy
Source: "{#PayloadDir}\coreclr.dll"; Flags: dontcopy
Source: "{#PayloadDir}\clrjit.dll"; Flags: dontcopy
Source: "{#PayloadDir}\hostfxr.dll"; Flags: dontcopy
Source: "{#PayloadDir}\hostpolicy.dll"; Flags: dontcopy
Source: "{#PayloadDir}\System.Private.CoreLib.dll"; Flags: dontcopy
Source: "{#PayloadDir}\System.Runtime.dll"; Flags: dontcopy
#ifdef PayloadFileList
  #include PayloadFileList
#else
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs solidbreak
#endif

[InstallDelete]
#include RetiredFrameworkDelete
; Obsolete binaries owned by a previous LYPDF installation at this path.
Type: files; Name: "{app}\pdfium.dll"; Check: IsUpgradeInPlace
Type: files; Name: "{app}\Automation\worker\pdfium.dll"; Check: IsUpgradeInPlace
Type: files; Name: "{app}\Automation\cad-worker\pdfium.dll"; Check: IsUpgradeInPlace

Type: files; Name: "{app}\OcrPacks\ppocrv6-small.lyocr"; Check: IsRetiredBundledOcrPack('OcrPacks\ppocrv6-small.lyocr', True)
Type: files; Name: "{app}\OcrPacks\ppocrv6-tiny.lyocr"; Check: IsRetiredBundledOcrPack('OcrPacks\ppocrv6-tiny.lyocr', False)
Type: files; Name: "{app}\Automation\worker\OcrPacks\ppocrv6-small.lyocr"; Check: IsRetiredBundledOcrPack('Automation\worker\OcrPacks\ppocrv6-small.lyocr', True)
Type: files; Name: "{app}\Automation\worker\OcrPacks\ppocrv6-tiny.lyocr"; Check: IsRetiredBundledOcrPack('Automation\worker\OcrPacks\ppocrv6-tiny.lyocr', False)
Type: files; Name: "{app}\Automation\worker\OcrPacks\ppocrv6-shx-small.lyocr"; Check: IsRetiredBundledFile('Automation\worker\OcrPacks\ppocrv6-shx-small.lyocr', '43679ba0f8a9bff805e15824725ad673fd7be0fdcc3dc490e6935b4fb059850f', '0a8ea9e10635cb16bd5775bb70299bd969ffa917018761b707c906a4620db178')
Type: files; Name: "{app}\Automation\worker\Resources\Ocr\trusted-models.json"; Check: IsRetiredBundledFile('Automation\worker\Resources\Ocr\trusted-models.json', '8cacc34ff6755457f3a11cfe82c3d6b93744334cf0390b967f1e7af63e29b618', 'df311f2eeb239242472d052a369d1f6764c6a7e7796b8ec200e04ca8192a40ad')
Type: files; Name: "{app}\Resources\Fonts\maple-font-package.json"; Check: IsRetiredBundledFile('Resources\Fonts\maple-font-package.json', '121b47f624537f24b4fb6abee4bdb09fd8e80a2908a48883439e92020ee53177', '')
Type: files; Name: "{app}\Resources\Fonts\MapleMono-CN-Bold.ttf"; Check: IsRetiredBundledFile('Resources\Fonts\MapleMono-CN-Bold.ttf', '99254c34b3fe3214fd4b5d39ceb7bdf9f2be5d4f99efc75bf3a9705f8f8b318e', '')
Type: files; Name: "{app}\Resources\Fonts\MapleMono-CN-Regular.ttf"; Check: IsRetiredBundledFile('Resources\Fonts\MapleMono-CN-Regular.ttf', 'e6338c3dca9a3bed3fb81f43c8bb8feca3b6ad54829f5a3229527d030a321dbd', '')
Type: files; Name: "{app}\Resources\Fonts\MapleMonoCN.ttc"; Check: IsRetiredBundledFile('Resources\Fonts\MapleMonoCN.ttc', '338182e48d854a6d69f055e49a94a69922d638b8ecd50314ca2b1d9a51a8c65d', '')
Type: files; Name: "{app}\licenses\texts\Maple-Mono-SC-OFL-1.1.txt"; Check: IsRetiredBundledFile('licenses\texts\Maple-Mono-SC-OFL-1.1.txt', 'eb2d28d2e565a0757e3d64e34ebb452e75a0cad87c0ab3faf4e08ba7596de902', '')
Type: files; Name: "{app}\licenses\texts\Maple-Mono-SC-Resource-Han-Rounded-NOTICE.txt"; Check: IsRetiredBundledFile('licenses\texts\Maple-Mono-SC-Resource-Han-Rounded-NOTICE.txt', '826ce32afdadc640a6210231598e3428deb784ccd2cb484064d79a0ea1dd7968', '')
Type: files; Name: "{app}\licenses\texts\Maple-Mono-SC-Resource-Han-Rounded-OFL.txt"; Check: IsRetiredBundledFile('licenses\texts\Maple-Mono-SC-Resource-Han-Rounded-OFL.txt', '586a072c53a12f6e4389f0eb6034f9780afcb9f0a49558e9ed299664ab1107d8', '')

[Icons]
Name: "{group}\LYPDF"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{group}\{cm:UninstallTask}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\LYPDF"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Classes\LYPDF.Document"; ValueType: string; ValueName: ""; ValueData: "PDF 文档"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\LYPDF.Document\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\pdf.ico"",0"; Check: RegisterDocumentAssociationValues
Root: HKCU; Subkey: "Software\Classes\LYPDF.Document\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\pdf.ico"",0"; Check: RefreshOwnedUserDocumentValues
Root: HKA; Subkey: "Software\Classes\LYPDF.Document\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Check: RegisterDocumentAssociationValues
Root: HKCU; Subkey: "Software\Classes\LYPDF.Document\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Check: RefreshOwnedUserDocumentValues
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "LYPDF"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Check: RegisterApplicationOpenCommand
Root: HKCU; Subkey: "Software\Classes\Applications\{#AppExe}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Check: RefreshOwnedUserApplicationOpenCommand
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "LYPDF.Document"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "LYPDF"; ValueData: "Software\LYPDF\Capabilities"; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\LYPDF\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "LYPDF"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\LYPDF\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "{cm:AppDescription}"; Tasks: assoc
Root: HKA; Subkey: "Software\LYPDF\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: """{app}\app.ico"",0"; Tasks: assoc
Root: HKA; Subkey: "Software\LYPDF\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "LYPDF.Document"; Tasks: assoc

[Run]
#ifdef ReaderLauncherDir
Filename: "{tmp}\LYPDF.LaunchReader.exe"; Parameters: """{app}\{#AppExe}"""; Description: "{cm:LaunchTask}"; WorkingDir: "{app}"; Flags: waituntilterminated postinstall skipifsilent; BeforeInstall: ExtractReaderLauncher
#else
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchTask}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
#endif

[Code]
var
  RuntimeDownloadPage: TDownloadWizardPage;
  RuntimeProgressPage: TOutputProgressWizardPage;

const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{811F588A-1E61-54F1-B361-DBE3D81ED4FF}_is1';
  LicenseFileName = 'LYPDF-GPL-3.0.txt';

#ifdef ReaderLauncherDir
procedure ExtractReaderLauncher();
begin
  ExtractTemporaryFile('LYPDF.LaunchReader.exe');
end;
#endif

procedure SaveLicenseCopy(Sender: TObject);
var
  OutputName, SourcePath: String;
begin
  OutputName := LicenseFileName;
  if not GetSaveFileName(CustomMessage('SaveLicense'), OutputName,
    ExpandConstant('{userdocs}'), CustomMessage('LicenseFilter'), 'txt') then Exit;
  try
    SourcePath := ExpandConstant('{tmp}\') + LicenseFileName;
    if not FileExists(SourcePath) then ExtractTemporaryFile(LicenseFileName);
    if CopyFile(SourcePath, OutputName, False) then Exit;
  except
    Log('Could not extract the GPLv3 license copy.');
  end;
  MsgBox(CustomMessage('SaveLicenseError'), mbError, MB_OK);
end;

procedure InitializeWizard();
var
  SaveButton: TNewButton;
begin
  RuntimeDownloadPage := CreateDownloadPage(CustomMessage('RuntimeDownloadTitle'), CustomMessage('RuntimeDownloadText'), nil);
  RuntimeProgressPage := CreateOutputProgressPage(CustomMessage('RuntimeDownloadTitle'), '');
  if WizardSilent then Exit;
  SaveButton := TNewButton.Create(WizardForm);
  SaveButton.Parent := WizardForm.InfoBeforePage;
  SaveButton.Caption := CustomMessage('SaveLicense');
  SaveButton.Width := ScaleX(144);
  SaveButton.Height := WizardForm.NextButton.Height;
  SaveButton.Left := WizardForm.InfoBeforeMemo.Left + WizardForm.InfoBeforeMemo.Width - SaveButton.Width;
  SaveButton.Top := WizardForm.InfoBeforeMemo.Top + WizardForm.InfoBeforeMemo.Height - SaveButton.Height;
  WizardForm.InfoBeforeMemo.Height := SaveButton.Top - WizardForm.InfoBeforeMemo.Top - ScaleY(7);
  SaveButton.Anchors := [akRight, akBottom];
  SaveButton.OnClick := @SaveLicenseCopy;
end;

function OriginalDirectory(): String;
var
  RootKey: Integer;
begin
  Result := '';
  if IsAdminInstallMode then RootKey := HKLM64
  else RootKey := HKCU;
  RegQueryStringValue(RootKey, UninstallKey, 'InstallLocation', Result);
end;

function SameDirectory(const Left, Right: String): Boolean;
begin
  Result := CompareText(RemoveBackslashUnlessRoot(ExpandFileName(Left)),
    RemoveBackslashUnlessRoot(ExpandFileName(Right))) = 0;
end;

function IsUpgradeInPlace(): Boolean;
var
  OldDir: String;
begin
  OldDir := OriginalDirectory();
  Result := (OldDir <> '') and SameDirectory(OldDir, ExpandConstant('{app}'));
end;

function OwnsOpenCommand(RootKey: Integer; const CommandKey: String): Boolean;
var
  OpenCommand, QuotedExe: String;
begin
  Result := False;
  if not RegQueryStringValue(RootKey, CommandKey, '', OpenCommand) then Exit;
  QuotedExe := '"' + ExpandConstant('{app}\{#AppExe}') + '"';
  Result := (CompareText(OpenCommand, QuotedExe + ' --new-window "%1"') = 0) or
    (CompareText(OpenCommand, QuotedExe + ' "%1"') = 0);
end;

function RegisterOpenCommand(const CommandKey: String): Boolean;
begin
  Result := WizardIsTaskSelected('assoc');
  if Result then Exit;
  if IsAdminInstallMode then Result := OwnsOpenCommand(HKLM64, CommandKey)
  else Result := OwnsOpenCommand(HKCU, CommandKey);
end;

function RegisterDocumentAssociationValues(): Boolean;
begin
  Result := RegisterOpenCommand('Software\Classes\LYPDF.Document\shell\open\command');
end;

function RegisterApplicationOpenCommand(): Boolean;
begin
  Result := RegisterOpenCommand('Software\Classes\Applications\{#AppExe}\shell\open\command');
end;

function RefreshOwnedUserDocumentValues(): Boolean;
begin
  { A per-user registration for this installation overrides its machine registration. }
  Result := IsAdminInstallMode and OwnsOpenCommand(HKCU, 'Software\Classes\LYPDF.Document\shell\open\command');
end;

function RefreshOwnedUserApplicationOpenCommand(): Boolean;
begin
  Result := IsAdminInstallMode and OwnsOpenCommand(HKCU, 'Software\Classes\Applications\{#AppExe}\shell\open\command');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DocumentClass, Owner: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  DocumentClass := 'Software\Classes\LYPDF.Document';
  if RegQueryStringValue(HKCU, DocumentClass, 'LYPDFIconOverride', Owner) and
    (CompareText(Owner, '"' + ExpandConstant('{app}\{#AppExe}') + '" "%1"') = 0) and
    OwnsOpenCommand(HKCU, DocumentClass + '\shell\open\command') then
    RegDeleteKeyIncludingSubkeys(HKCU, DocumentClass);
end;

function GetPathAttributes(const FileName: String): Cardinal;
external 'GetFileAttributesW@kernel32.dll stdcall';

function IsRetiredBundledFile(const RelativePath, ExpectedHash, AlternateHash: String): Boolean;
var
  AppDir, FilePath, Entry, Parent, FileHash: String;
begin
  Result := False;
  if not IsUpgradeInPlace() then Exit;

  AppDir := ExpandConstant('{app}');
  FilePath := AddBackslash(AppDir) + RelativePath;
  if not FileExists(FilePath) then Exit;

  { Only retire known files from this installation, with no redirected path component. }
  Entry := FilePath;
  while True do
  begin
    if (GetPathAttributes(Entry) and $400) <> 0 then Exit;
    if SameDirectory(Entry, AppDir) then Break;
    Parent := ExtractFileDir(Entry);
    if (Parent = '') or (Parent = Entry) then Exit;
    Entry := Parent;
  end;

  try
    FileHash := GetSHA256OfFile(FilePath);
    Result := (CompareText(FileHash, ExpectedHash) = 0) or
      ((AlternateHash <> '') and (CompareText(FileHash, AlternateHash) = 0));
  except
    Log('Could not verify retired bundled file: ' + RelativePath);
  end;
end;

function IsRetiredBundledOcrPack(const RelativePath: String; Small: Boolean): Boolean;
begin
  if Small then
    Result := IsRetiredBundledFile(RelativePath, 'fed8b4e6131cac7e612a100d062135b312eb025956f440089840a136dd7d1654',
      '687a81eaa4820776fbe17cfbf23520839758833460d4a683670d653d7803080c')
  else
    Result := IsRetiredBundledFile(RelativePath, 'c244415850f27baff918abd7669b6289e5116449a6159fb5a084274f85111f2a',
      '6c5a34dd7f750a9a93d42376f2969003b406f9d430292d428c9808ecbcadddcf');
end;

#include RetiredFrameworkCheck

function DirectoryProblem(): String;
var
  OldDir: String;
begin
  OldDir := OriginalDirectory();
  Result := '';
  if (OldDir <> '') and not SameDirectory(OldDir, WizardDirValue()) then
    Result := FmtMessage(CustomMessage('DirMigration'), [OldDir]);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Problem: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    Problem := DirectoryProblem();
    Result := Problem = '';
    if not Result then SuppressibleMsgBox(Problem, mbError, MB_OK, IDOK);
  end;
end;

function RunPrerequisite(const ScriptName, Options: String): Integer;
var
  Code: Integer;
  ScriptPath, Arguments: String;
begin
  ScriptPath := ExpandConstant('{tmp}\') + ScriptName;
  Arguments := '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ScriptPath + '" ' + Options;
  if ExecAndLogOutput(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
          Arguments, ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code, nil) then
    Result := Code
  else
    Result := -1;
  Log(ScriptName + ' ' + Options + ' exit=' + IntToStr(Result));
end;

function RuntimeProblem(const RuntimeName: String; Code: Integer): String;
begin
  if Code = 5 then
    Result := FmtMessage(CustomMessage('RuntimeStillInstalling'), [RuntimeName])
  else
    Result := FmtMessage(CustomMessage('RuntimeFailure'), [RuntimeName, IntToStr(Code)]);
end;

function DownloadRuntime(const RuntimeName, DownloadUrl, FileName, Sha256: String): String;
begin
  Result := '';
  RuntimeDownloadPage.Clear;
  RuntimeDownloadPage.Add(DownloadUrl, FileName, Sha256);
  Log('LYPDF runtime download ' + RuntimeName + ' from ' + DownloadUrl);
  if not WizardSilent then RuntimeDownloadPage.Show;
  try
    try
      RuntimeDownloadPage.Download;
      Log('LYPDF runtime download verified ' + RuntimeName + ' SHA-256 ' + Sha256);
    except
      Log('LYPDF runtime download failed ' + RuntimeName + ': ' + GetExceptionMessage);
      if RuntimeDownloadPage.AbortedByUser then
        Result := FmtMessage(CustomMessage('RuntimeDownloadCancelled'), [RuntimeName])
      else
        Result := FmtMessage(CustomMessage('RuntimeDownloadError'), [RuntimeName]);
    end;
  finally
    if not WizardSilent then RuntimeDownloadPage.Hide;
  end;
end;

function PrepareRuntime(const RuntimeName, ScriptName, DownloadUrl, FileName, Sha256: String;
  AdministratorRequired: Boolean; var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  Code := RunPrerequisite(ScriptName, '-CheckOnly');
  if Code = 10 then
  begin
    if AdministratorRequired and not IsAdminInstallMode then
    begin
      Result := CustomMessage('VcNeedsAdmin');
      Exit;
    end;
    Result := DownloadRuntime(RuntimeName, DownloadUrl, FileName, Sha256);
    if Result <> '' then Exit;
    if not WizardSilent then
    begin
      RuntimeProgressPage.SetText(FmtMessage(CustomMessage('RuntimePreparing'), [RuntimeName]), '');
      RuntimeProgressPage.Show;
    end;
    try
      Code := RunPrerequisite(ScriptName, '');
    finally
      if not WizardSilent then RuntimeProgressPage.Hide;
    end;
  end;
  if Code <> 0 then
  begin
    NeedsRestart := Code = 3010;
    Result := RuntimeProblem(RuntimeName, Code);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := DirectoryProblem();
  if Result <> '' then Exit;
  if HasUnrecognizedOldFramework() then
  begin
    Result := CustomMessage('RuntimeUpgradeConflict');
    Exit;
  end;

  Log('LYPDF GPL-3.0-only license notice {#LicenseNoticeId} (' + ActiveLanguage() + ')');
  ExtractTemporaryFile('install-vcredist.ps1');
  ExtractTemporaryFile('vcredist-common.ps1');
  ExtractTemporaryFile('vcredist-manifest.json');
  ExtractTemporaryFile('install-windows-app-runtime.ps1');
  ExtractTemporaryFile('windows-app-runtime-manifest.json');
  Result := PrepareRuntime('Microsoft Visual C++ Runtime x64', 'install-vcredist.ps1',
    '{#VcDownloadUrl}', 'VC_redist.x64.exe', '{#VcSha256}', True, NeedsRestart);
  if Result <> '' then Exit;
  Result := PrepareRuntime('Windows App Runtime 1.8 x64', 'install-windows-app-runtime.ps1',
    '{#AppRuntimeDownloadUrl}', 'WindowsAppRuntimeInstall-x64.exe', '{#AppRuntimeSha256}', False, NeedsRestart);
  if Result <> '' then Exit;

  ExtractTemporaryFile('check-lypdf-startup.ps1');
  ExtractTemporaryFile('LYPDF.StartupProbe.exe');
  ExtractTemporaryFile('LYPDF.StartupProbe.dll');
  ExtractTemporaryFile('LYPDF.StartupProbe.runtimeconfig.json');
  ExtractTemporaryFile('LYPDF.StartupProbe.deps.json');
  ExtractTemporaryFile('coreclr.dll');
  ExtractTemporaryFile('clrjit.dll');
  ExtractTemporaryFile('hostfxr.dll');
  ExtractTemporaryFile('hostpolicy.dll');
  ExtractTemporaryFile('System.Private.CoreLib.dll');
  ExtractTemporaryFile('System.Runtime.dll');
  Code := RunPrerequisite('check-lypdf-startup.ps1', '');
  if Code <> 0 then
  begin
    if Code = 20 then Result := CustomMessage('WindowsCETUpdate')
    else Result := RuntimeProblem('LYPDF .NET startup', Code);
    Exit;
  end;
end;
