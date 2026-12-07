; AF Media Bar 安装脚本 / AF Media Bar installer script
;
; 构建入口：installer\build-installer.ps1（本地与 CI 共用）。
; 版本号必须由外部传入，避免出现"安装包版本与程序集版本不一致"的静默错误。
; Build entry point: installer\build-installer.ps1 (shared by local builds and CI).
; The version must be supplied from outside so an installer can never silently disagree with the assembly version.

#ifndef MyAppVersion
  #error MyAppVersion is required. Build through installer\build-installer.ps1, or pass /DMyAppVersion=<version>.
#endif
#ifndef MyAppDisplayVersion
  #error MyAppDisplayVersion is required. Build through installer\build-installer.ps1.
#endif

#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif

; 简体中文的语言文件由 build-installer.ps1 解析后通过 /DChineseMessagesFile 传入。
;
; 它**不能**写成 "compiler:Languages\ChineseSimplified.isl"：简体中文属于 Inno Setup 的"非官方语言包"，
; 官方安装程序、winget 与 choco 安装都不带这个文件，于是 CI 上必然报
; Couldn't open include file "...\Languages\ChineseSimplified.isl"（这个失败真实发生过）。
; 解析顺序是：仓库缓存 installer\languages\ChineseSimplified.isl → 本机 Inno 安装目录 → 从上游
; kira-96/Inno-Setup-Chinese-Simplified-Translation 下载到该缓存目录；脚本对每一份被采用的文件校验固定的 SHA-256。
; 仓库缓存随版本库分发，因此单独调用 ISCC 时下面的默认值直接可用，不需要先跑一次脚本。
; The Simplified Chinese messages file is resolved by build-installer.ps1 and passed in as /DChineseMessagesFile.
;
; It must **not** be written as "compiler:Languages\ChineseSimplified.isl": Simplified Chinese lives in Inno Setup's "unofficial
; languages" set, which neither the official installer nor winget nor choco ships, so CI inevitably fails with
; Couldn't open include file "...\Languages\ChineseSimplified.isl" (a failure that really happened).
; The order is: the repository cache installer\languages\ChineseSimplified.isl, then the local Inno installation, then a download
; from the upstream kira-96/Inno-Setup-Chinese-Simplified-Translation into that cache; the script checks every adopted file
; against a pinned SHA-256. The cache ships with the repository, so a bare ISCC invocation can use the default below as it is.
#ifndef ChineseMessagesFile
  #define ChineseMessagesFile "languages\ChineseSimplified.isl"
#endif

#define MyAppName "Melos"
#define MyAppExeName "AFMediaBar.exe"
#define MyAppPublisher "AmorFate"
; AppId 必须跨版本保持固定：它决定"升级同一份安装"还是"并存安装两份"，改动它会让自动更新变成重复安装。
; AppId must stay fixed across versions: it decides whether a new package upgrades the existing installation
; or installs a second copy beside it, so changing it would turn automatic updates into duplicate installs.
#define MyAppId "{{7C1B9E4C-5B2A-4E7E-9F1D-3A6C2E8B45D1}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppDisplayVersion}
AppVerName={#MyAppName} {#MyAppDisplayVersion}
VersionInfoVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoProductTextVersion={#MyAppDisplayVersion}
VersionInfoDescription={#MyAppName} Setup
VersionInfoCompany={#MyAppPublisher}
VersionInfoCopyright=Copyright (c) 2026 {#MyAppPublisher}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\AFMediaBar
DefaultGroupName={#MyAppName}
UsePreviousGroup=no
DisableDirPage=no
DisableProgramGroupPage=yes
AllowNoIcons=yes
; 默认按当前用户安装（不需要 UAC）；向导首屏允许改为"为所有用户安装"，那一档才会提权。
; The default is a per-user install that needs no UAC; the wizard's first page can switch to an all-users
; install, and only that choice elevates.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; GSMTC 自 Windows 10 1809 起可用，此处与应用的目标框架对齐。
; Match the application target and the Windows release that introduced GSMTC.
MinVersion=10.0.17763
OutputDir=..\artifacts
OutputBaseFilename=Melos-Setup-{#MyAppDisplayVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\AFMediaBar\Assets\icon_dark.ico
LicenseFile=..\COPYING
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
; 升级必须落回原目录，否则静默更新会把程序装到第二个位置。
; An upgrade must land in the existing directory, otherwise a silent update installs a second copy.
UsePreviousAppDir=yes
; 运行中的应用由 Restart Manager 关闭；Setup 自己不去重启它，"重启"由 AUTORELAUNCH 参数与程序侧决定。
; A running instance is closed through the Restart Manager; Setup never restarts it itself, because the
; relaunch contract belongs to the AUTORELAUNCH parameter and the application.
CloseApplications=yes
CloseApplicationsFilter={#MyAppExeName}
RestartApplications=no
SetupLogging=yes

[Languages]
; 简体中文与英文两种向导语言，交互式安装时由用户选择；静默安装（自动更新）不显示该对话框，
; 由 Inno 按系统语言匹配，匹配不到时用列表里的第一种。
; Simplified Chinese and English wizard languages, chosen by the user during an interactive install. A silent
; install (the automatic update) never shows that dialog: Inno matches the system language and otherwise falls back
; to the first entry in this list.
;
; 注意 MessagesFile 的对应关系：英文用编译器自带的 Default.isl，中文必须指向简体中文的语言文件（路径见文件开头的说明）。
; 早期版本把简体中文也指向 Default.isl，于是"中文"向导里的所有内建文案（按钮、页面标题、任务与图标说明）
; 全是英文。
; Note which MessagesFile each language uses: English uses the compiler's own Default.isl while Chinese must point
; at the Simplified Chinese messages file (see the note at the top of this file for its path). An earlier version pointed
; the Chinese entry at Default.isl as well, so every built-in string (buttons, page titles, task and icon descriptions)
; came out in English inside the "Chinese" wizard.
Name: "chinesesimplified"; MessagesFile: "{#ChineseMessagesFile}"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Setup]
; 交互式安装总是先问语言，"提供中英文选项"才是真的可选项；静默安装不受影响。
; An interactive install always asks for the language first, which is what turns "offering Chinese and English" into
; a real choice; silent installs are unaffected.
ShowLanguageDialog=yes

[Messages]
chinesesimplified.ErrorCloseApplications=仍有应用正在使用要更新的文件。请在通知区域右键单击仍在运行的 Melos 图标，选择“退出”，再点击“重试”。也可以取消安装，稍后再试。
english.ErrorCloseApplications=Files to be updated are still in use. Right-click each remaining Melos icon in the notification area, choose Exit, then try again. You can also cancel Setup and try later.

[CustomMessages]
chinesesimplified.UpdateWaitFailed=安装程序无法确认发起更新的 Melos 已退出。请在通知区域右键单击它的图标，选择“退出”，然后重新运行安装包。
english.UpdateWaitFailed=Setup could not confirm that the Melos instance that started the update has exited. Right-click its icon in the notification area, choose Exit, then run Setup again.
chinesesimplified.PrereqMemoHeader=运行环境检查：
english.PrereqMemoHeader=Runtime prerequisites:
chinesesimplified.PrereqAllReady=所有必需运行库均已就绪，无需额外下载
english.PrereqAllReady=All required runtimes are already installed
chinesesimplified.PrereqNeedVCRedist=将自动下载并安装 Microsoft Visual C++ 2015-2022 (x64) 运行库
english.PrereqNeedVCRedist=Will download and install Microsoft Visual C++ 2015-2022 (x64) Runtime
chinesesimplified.PrereqNeedWebView2=将自动下载并安装 Microsoft Edge WebView2 运行时（专注模式所需）
english.PrereqNeedWebView2=Will download and install Microsoft Edge WebView2 Runtime (for Focus Mode)
chinesesimplified.PrereqDownloadTitle=正在准备运行环境
english.PrereqDownloadTitle=Preparing Runtime Environment
chinesesimplified.PrereqDownloadDesc=正在从微软官方服务器下载缺失的系统运行库，请稍候…
english.PrereqDownloadDesc=Downloading missing Microsoft runtime components, please wait...
chinesesimplified.PrereqDownloadFailed=未能从微软官方服务器下载前置运行库（可能处于离线状态或网络超时）：%n%1%n%nMelos 将继续完成安装；如首次启动报错或专注模式不可用，联网后重新运行一次安装包即可自动补装。
english.PrereqDownloadFailed=Could not download prerequisite runtimes from Microsoft (offline or network timeout):%n%1%n%nMelos will continue installing. If launch or Focus Mode reports a missing runtime later, rerun Setup while online to install it automatically.
chinesesimplified.PrereqInstallingVC=正在安装 Microsoft Visual C++ 2015-2022 (x64) 运行库…
english.PrereqInstallingVC=Installing Microsoft Visual C++ 2015-2022 (x64) Runtime...
chinesesimplified.PrereqInstallingWV2=正在安装 Microsoft Edge WebView2 运行时…
english.PrereqInstallingWV2=Installing Microsoft Edge WebView2 Runtime...
chinesesimplified.PrereqVCIncomplete=Microsoft Visual C++ 2015-2022 (x64) 运行库未能自动完成安装（可能取消了权限确认）。若首次启动 Melos 时出现报错，请重新运行安装包并在提示时允许安装运行库。
english.PrereqVCIncomplete=Microsoft Visual C++ 2015-2022 (x64) Runtime did not finish installing (elevation may have been canceled). If Melos fails to start, rerun Setup and allow the runtime installer.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\Assets\Focus\*"; DestDir: "{app}\Assets\Focus"; Flags: ignoreversion recursesubdirs
Source: "{#PublishDir}\COPYING"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\THIRD-PARTY-NOTICES-GradFlow.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\Licenses\OFL-*.txt"; DestDir: "{app}\Licenses"; Flags: ignoreversion

[InstallDelete]
Type: files; Name: "{autoprograms}\AF Media Bar\AF Media Bar.lnk"
Type: dirifempty; Name: "{autoprograms}\AF Media Bar"
Type: files; Name: "{autodesktop}\AF Media Bar.lnk"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; 交互式安装完成页的"启动"勾选项；静默安装不显示完成页，因此显式跳过。
; The "launch" checkbox on the interactive finished page; a silent install has no finished page, so it is skipped explicitly.
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
; 自动更新路径：只有调用方明确要求重启时才重新启动程序。
; Automatic update path: the app is only restarted when the caller explicitly asked for it.
Filename: "{app}\{#MyAppExeName}"; Flags: nowait runasoriginaluser; Check: ShouldRelaunchAfterUpdate

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  VCRedistRegKey = 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64';
  WebView2RegKey = 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  VCRedistUrl = 'https://aka.ms/vs/17/release/vc_redist.x64.exe';
  WebView2Url = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703';
  VCRedistFileName = 'vc_redist.x64.exe';
  WebView2FileName = 'MicrosoftEdgeWebview2Setup.exe';

var
  DownloadPage: TDownloadWizardPage;
  NeedVCRedist: Boolean;
  NeedWebView2: Boolean;
  DownloadedVCRedist: Boolean;
  DownloadedWebView2: Boolean;

function OpenProcess(Access: DWORD; Inherit: Boolean; ProcessId: DWORD): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: DWORD): DWORD;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function IsVCRedistInstalled: Boolean;
var
  Installed, Major, Minor: Cardinal;
  HasReg: Boolean;
begin
  Result := False;
  HasReg :=
    (RegQueryDWordValue(HKLM64, VCRedistRegKey, 'Installed', Installed) and (Installed = 1) and
     RegQueryDWordValue(HKLM64, VCRedistRegKey, 'Major', Major) and
     RegQueryDWordValue(HKLM64, VCRedistRegKey, 'Minor', Minor)) or
    (RegQueryDWordValue(HKLM32, VCRedistRegKey, 'Installed', Installed) and (Installed = 1) and
     RegQueryDWordValue(HKLM32, VCRedistRegKey, 'Major', Major) and
     RegQueryDWordValue(HKLM32, VCRedistRegKey, 'Minor', Minor));

  if not HasReg then Exit;
  if (Major < 14) or ((Major = 14) and (Minor < 38)) then Exit;

  { Verify all four essential x64 CRT/UCRT DLLs actually exist on disk, catching stripped Win10/LTSC ghost images. }
  Result :=
    FileExists(ExpandConstant('{sys}\vcruntime140.dll')) and
    FileExists(ExpandConstant('{sys}\vcruntime140_1.dll')) and
    FileExists(ExpandConstant('{sys}\msvcp140.dll')) and
    FileExists(ExpandConstant('{sys}\ucrtbase.dll'));
end;

function IsWebView2Installed: Boolean;
var
  Version: String;
begin
  Result := False;
  if RegQueryStringValue(HKLM32, WebView2RegKey, 'pv', Version) and
     (Trim(Version) <> '') and (Trim(Version) <> '0.0.0.0') then begin
    Result := True;
    Exit;
  end;
  if RegQueryStringValue(HKCU, WebView2RegKey, 'pv', Version) and
     (Trim(Version) <> '') and (Trim(Version) <> '0.0.0.0') then begin
    Result := True;
    Exit;
  end;
end;

procedure RefreshPrerequisiteState;
begin
  NeedVCRedist := not IsVCRedistInstalled;
  NeedWebView2 := not IsWebView2Installed;
  Log(Format('Runtime prerequisite check: NeedVCRedist=%d, NeedWebView2=%d', [Ord(NeedVCRedist), Ord(NeedWebView2)]));
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  if Progress = ProgressMax then
    Log(Format('Successfully downloaded prerequisite %s', [FileName]));
  Result := True;
end;

procedure CleanDotNetExtractCache;
var
  LocalTempCache, EnvTemp, EnvTempCache: String;
begin
  { Clear stale .NET single-file self-extract cache so corrupted DLLs never trigger Unknown Hard Error. }
  LocalTempCache := ExpandConstant('{localappdata}\Temp\.net\AFMediaBar');
  if DirExists(LocalTempCache) then begin
    if DelTree(LocalTempCache, True, True, True) then
      Log('Cleared .NET extract cache: ' + LocalTempCache)
    else
      Log('Could not fully clear .NET extract cache: ' + LocalTempCache);
  end;

  EnvTemp := Trim(GetEnv('TEMP'));
  if EnvTemp <> '' then begin
    EnvTempCache := AddBackslash(EnvTemp) + '.net\AFMediaBar';
    if (CompareText(EnvTempCache, LocalTempCache) <> 0) and DirExists(EnvTempCache) then begin
      if DelTree(EnvTempCache, True, True, True) then
        Log('Cleared .NET extract cache: ' + EnvTempCache)
      else
        Log('Could not fully clear .NET extract cache: ' + EnvTempCache);
    end;
  end;
end;

procedure InitializeWizard;
begin
  RefreshPrerequisiteState;
  DownloadPage := CreateDownloadPage(
    CustomMessage('PrereqDownloadTitle'),
    CustomMessage('PrereqDownloadDesc'),
    @OnDownloadProgress);
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  S, PrereqLines: String;
begin
  S := '';
  if MemoUserInfoInfo <> '' then S := S + MemoUserInfoInfo + NewLine + NewLine;
  if MemoDirInfo <> '' then S := S + MemoDirInfo + NewLine + NewLine;
  if MemoTypeInfo <> '' then S := S + MemoTypeInfo + NewLine + NewLine;
  if MemoComponentsInfo <> '' then S := S + MemoComponentsInfo + NewLine + NewLine;
  if MemoGroupInfo <> '' then S := S + MemoGroupInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then S := S + MemoTasksInfo + NewLine + NewLine;

  RefreshPrerequisiteState;
  PrereqLines := '';
  if NeedVCRedist then
    PrereqLines := PrereqLines + Space + CustomMessage('PrereqNeedVCRedist') + NewLine;
  if NeedWebView2 then
    PrereqLines := PrereqLines + Space + CustomMessage('PrereqNeedWebView2') + NewLine;
  if PrereqLines = '' then
    PrereqLines := Space + CustomMessage('PrereqAllReady') + NewLine;

  S := S + CustomMessage('PrereqMemoHeader') + NewLine + PrereqLines;
  Result := S;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID <> wpReady) or WizardSilent then Exit;

  RefreshPrerequisiteState;
  DownloadedVCRedist := False;
  DownloadedWebView2 := False;
  if (not NeedVCRedist) and (not NeedWebView2) then Exit;

  DownloadPage.Clear;
  if NeedVCRedist then
    DownloadPage.Add(VCRedistUrl, VCRedistFileName, '');
  if NeedWebView2 then
    DownloadPage.Add(WebView2Url, WebView2FileName, '');

  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
      DownloadedVCRedist := NeedVCRedist and FileExists(ExpandConstant('{tmp}\' + VCRedistFileName));
      DownloadedWebView2 := NeedWebView2 and FileExists(ExpandConstant('{tmp}\' + WebView2FileName));
    except
      if DownloadPage.AbortedByUser then begin
        Log('Prerequisite download aborted by user.');
        Result := False;
      end else begin
        Log('Prerequisite download failed: ' + GetExceptionMessage);
        SuppressibleMsgBox(
          FmtMessage(CustomMessage('PrereqDownloadFailed'), [GetExceptionMessage]),
          mbInformation, MB_OK, IDOK);
        DownloadedVCRedist := NeedVCRedist and FileExists(ExpandConstant('{tmp}\' + VCRedistFileName));
        DownloadedWebView2 := NeedWebView2 and FileExists(ExpandConstant('{tmp}\' + WebView2FileName));
        Result := True;
      end;
    end;
  finally
    DownloadPage.Hide;
  end;
end;

procedure InstallPrerequisitesAfterExtract;
var
  VCPath, WV2Path: String;
  ErrorCode: Integer;
begin
  if WizardSilent then Exit;

  if DownloadedVCRedist then begin
    VCPath := ExpandConstant('{tmp}\' + VCRedistFileName);
    if FileExists(VCPath) then begin
      WizardForm.StatusLabel.Caption := CustomMessage('PrereqInstallingVC');
      Log('Launching VC++ Redistributable installer: ' + VCPath);
      if not ShellExec('', VCPath, '/install /passive /norestart', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ErrorCode) then begin
        Log(Format('VC++ installer launch failed or canceled (ErrorCode=%d).', [ErrorCode]));
        SuppressibleMsgBox(CustomMessage('PrereqVCIncomplete'), mbInformation, MB_OK, IDOK);
      end else if not IsVCRedistInstalled then begin
        Log('VC++ installer exited, but runtime verification still reports missing.');
        SuppressibleMsgBox(CustomMessage('PrereqVCIncomplete'), mbInformation, MB_OK, IDOK);
      end else begin
        Log('VC++ 2015-2022 (x64) Runtime installed and verified.');
      end;
    end;
  end;

  if DownloadedWebView2 then begin
    WV2Path := ExpandConstant('{tmp}\' + WebView2FileName);
    if FileExists(WV2Path) then begin
      WizardForm.StatusLabel.Caption := CustomMessage('PrereqInstallingWV2');
      Log('Launching WebView2 Evergreen Bootstrapper: ' + WV2Path);
      if Exec(WV2Path, '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, ErrorCode) then
        Log(Format('WebView2 bootstrapper finished (ExitCode=%d, Verified=%d).', [ErrorCode, Ord(IsWebView2Installed)]))
      else
        Log(Format('WebView2 bootstrapper failed to start (ErrorCode=%d).', [ErrorCode]));
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    CleanDotNetExtractCache
  else if CurStep = ssPostInstall then
    InstallPrerequisitesAfterExtract;
end;

function InitializeSetup: Boolean;
var
  ProcessId: Integer;
  Parent: THandle;
begin
  Result := True;
  ProcessId := StrToIntDef(ExpandConstant('{param:WAITFORPID|0}'), 0);
  if ProcessId <= 0 then Exit;

  { Windows holds the initiating process's image until it exits. }
  Parent := OpenProcess($100000, False, ProcessId); { SYNCHRONIZE }
  if Parent = 0 then
    Result := DLLGetLastError = 87 { ERROR_INVALID_PARAMETER: process has already exited }
  else begin
    try
      Result := WaitForSingleObject(Parent, 60000) = 0;
    finally
      CloseHandle(Parent);
    end;
  end;
  if not Result then begin
    Log('Update aborted: could not confirm that the previous Melos process exited.');
    SuppressibleMsgBox(CustomMessage('UpdateWaitFailed'), mbError, MB_OK, IDOK);
  end;
end;

{ Keep the uninstall guard. A setup-wide AppMutex would block the upgrade wizard
  before Restart Manager can offer to close the copies using the destination EXE. }
function InitializeUninstall: Boolean;
begin
  Result := True;
  while CheckForMutexes('AFMediaBar.InstallCoordinator') do
    if SuppressibleMsgBox(FmtMessage(SetupMessage(msgUninstallAppRunningError), ['{#MyAppName}']),
       mbError, MB_OKCANCEL, IDCANCEL) <> IDOK then begin
      Result := False;
      Exit;
    end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command, Expected: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  if not RegQueryStringValue(HKCU, RunKey, 'AFMediaBar', Command) then Exit;

  { StartupRegistrationPolicy writes this quoted command. A portable copy can
    take over the same Run value, so preserve it if it points elsewhere. }
  Expected := '"' + ExpandConstant('{app}\{#MyAppExeName}') + '" --startup';
  if CompareText(Trim(Command), Expected) = 0 then
    if not RegDeleteValue(HKCU, RunKey, 'AFMediaBar') then
      Log('Could not remove the startup entry for the uninstalled copy.');
end;

// 原位更新在用户点重启或下次启动时交接，传入 AUTORELAUNCH=1 以启动新版本。
// In-place updates request AUTORELAUNCH=1 after Restart and Install or when applying an update on the next launch.
function ShouldRelaunchAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:AUTORELAUNCH|0}') = '1';
end;
