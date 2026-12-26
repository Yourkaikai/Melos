; Melos 安装脚本 / Melos installer script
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
#define MyAppPublisher "Yourkaikai"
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
AppPublisherURL=https://yourkaikai.github.io/Melos/
AppSupportURL=https://github.com/Yourkaikai/Melos/issues
AppUpdatesURL=https://github.com/Yourkaikai/Melos/releases/latest
DefaultDirName={autopf}\AFMediaBar
DefaultGroupName={#MyAppName}
UsePreviousGroup=no
DisableDirPage=no
DisableProgramGroupPage=yes
AllowNoIcons=yes
; Melos 默认仅为当前用户安装。为所有用户安装需要提权，微软的 Visual C++ 安装程序也可能单独请求权限。
; Melos defaults to a per-user install. Installing for all users requires elevation.
; Microsoft's Visual C++ installer may request elevation separately.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
#if VER >= 0x07000000
; VerifyMicrosoftComponent.iss uses the 32-bit WinTrust layouts. The installed app remains x64.
SetupArchitecture=x86
#endif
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
; 仅交互向导登记目标主程序。静默安装不能替用户同意关闭仍有未保存设置的进程。
; Exclude automatic registration. Only an interactive wizard registers the target executable below.
CloseApplications=yes
CloseApplicationsFilterExcludes=*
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
chinesesimplified.ApplicationsFound=以下应用正在使用要更新的文件。自动关闭可能丢失未保存的设置。如有更改尚未保存，请取消安装，保存后再试。
english.ApplicationsFound=These apps are using files that need updating. Closing them automatically can discard unsaved settings. If you have unsaved changes, cancel Setup, save them, then try again.
chinesesimplified.ErrorCloseApplications=仍有应用正在使用要更新的文件。请在通知区域右键单击仍在运行的 Melos 图标，选择“退出”，再点击“重试”。也可以取消安装，稍后再试。
english.ErrorCloseApplications=Files to be updated are still in use. Right-click each remaining Melos icon in the notification area, choose Exit, then try again. You can also cancel Setup and try later.

[CustomMessages]
chinesesimplified.UpdateTargetBusy=暂时无法更新 Melos。请先保存更改，右键单击通知区域的 Melos 图标并选择“退出”，然后重试。
english.UpdateTargetBusy=Melos cannot be updated right now. Save your changes, right-click its notification area icon, choose Exit, then try again.
chinesesimplified.UpdateWaitFailed=安装程序无法确认发起更新的 Melos 已退出。请在通知区域右键单击它的图标，选择“退出”，然后重新运行安装包。
english.UpdateWaitFailed=Setup could not confirm that the Melos instance that started the update has exited. Right-click its icon in the notification area, choose Exit, then run Setup again.
chinesesimplified.PrereqMemoHeader=其他组件：
english.PrereqMemoHeader=Additional components:
chinesesimplified.PrereqAllReady=无需另外下载组件。
english.PrereqAllReady=No additional downloads are planned.
chinesesimplified.PrereqNeedVCRedist=缺少 Microsoft Visual C++ 组件。微软安装程序可能单独请求管理员权限。
english.PrereqNeedVCRedist=Microsoft Visual C++ is missing. Its installer may ask separately for administrator permission.
chinesesimplified.PrereqNeedWebView2=缺少浏览器组件，仅专注模式需要它。
english.PrereqNeedWebView2=The browser component for Focus Mode is missing.
chinesesimplified.PrereqInclude=同时下载并安装缺少的微软组件（离线时可取消勾选）
english.PrereqInclude=Get missing Microsoft components (uncheck for offline setup)
chinesesimplified.PrereqDownloadTitle=正在准备其他组件
english.PrereqDownloadTitle=Preparing additional components
chinesesimplified.PrereqDownloadDesc=正在从微软下载组件，请稍候…
english.PrereqDownloadDesc=Downloading components from Microsoft. Please wait...
chinesesimplified.PrereqInstallingVC=正在安装 Microsoft Visual C++ 组件…
english.PrereqInstallingVC=Installing Microsoft Visual C++...
chinesesimplified.PrereqInstallingWV2=正在安装专注模式需要的浏览器组件…
english.PrereqInstallingWV2=Installing the browser component for Focus Mode...
chinesesimplified.PrereqVCIncomplete=未能确认 Visual C++ 组件是否已安装。若 Melos 无法启动，请联网后重新运行安装向导。
english.PrereqVCIncomplete=Setup couldn't verify Visual C++. If Melos won't start, rerun Setup online.
chinesesimplified.PrereqWebView2Incomplete=未能确认浏览器组件是否已安装。仅专注模式需要它，可联网后打开专注模式，按提示补装。
english.PrereqWebView2Incomplete=Setup couldn't verify the browser component. Only Focus Mode needs it. Open Focus Mode while online for help.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\Assets\Focus\*"; DestDir: "{app}\Assets\Focus"; Flags: ignoreversion recursesubdirs
Source: "{#PublishDir}\Assets\Melos-Shortcut.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion
Source: "{#PublishDir}\COPYING"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\THIRD-PARTY-NOTICES-GradFlow.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\Licenses\WebView2-*.txt"; DestDir: "{app}\Licenses"; Flags: ignoreversion
Source: "{#PublishDir}\Licenses\OFL-*.txt"; DestDir: "{app}\Licenses"; Flags: ignoreversion

[InstallDelete]
Type: files; Name: "{autoprograms}\AF Media Bar\AF Media Bar.lnk"
Type: dirifempty; Name: "{autoprograms}\AF Media Bar"
Type: files; Name: "{autodesktop}\AF Media Bar.lnk"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\Melos-Shortcut.ico"; Tasks: desktopicon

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
  IncludeComponents: TNewCheckBox;
  NeedVCRedist: Boolean;
  NeedWebView2: Boolean;
  DownloadedVCRedist: Boolean;
  DownloadedWebView2: Boolean;

#include "VerifyMicrosoftComponent.iss"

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
  if IsAdminInstallMode then Exit;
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
  { An over-the-shoulder elevation can switch users. Do not touch that profile. }
  if IsAdminInstallMode then Exit;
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
  WizardForm.ReadyMemo.ScrollBars := ssVertical;
  WizardForm.ReadyMemo.WordWrap := True;
  RefreshPrerequisiteState;
  IncludeComponents := TNewCheckBox.Create(WizardForm);
  IncludeComponents.Parent := WizardForm.ReadyPage;
  IncludeComponents.Caption := CustomMessage('PrereqInclude');
  IncludeComponents.Checked := True;
  IncludeComponents.Visible := (NeedVCRedist or NeedWebView2) and not WizardSilent;
  if IncludeComponents.Visible then begin
    IncludeComponents.Left := WizardForm.ReadyMemo.Left;
    IncludeComponents.Width := WizardForm.ReadyMemo.Width;
    IncludeComponents.Height := ScaleY(23);
    IncludeComponents.Top := WizardForm.ReadyMemo.Top + WizardForm.ReadyMemo.Height - IncludeComponents.Height;
    WizardForm.ReadyMemo.Height := WizardForm.ReadyMemo.Height - IncludeComponents.Height - ScaleY(5);
  end;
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
var
  ComponentIndex: Integer;
  Target: String;
begin
  Result := True;
  if (CurPageID <> wpReady) or WizardSilent then Exit;

  RefreshPrerequisiteState;
  DownloadedVCRedist := False;
  DownloadedWebView2 := False;
  if not IncludeComponents.Checked or not IncludeComponents.Visible then Exit;
  if (not NeedVCRedist) and (not NeedWebView2) then Exit;

  DownloadPage.Show;
  try
    { A failed VC++ transfer must neither authorize a partial file nor block Focus. }
    for ComponentIndex := 1 to 2 do begin
      DownloadPage.Clear;
      if ComponentIndex = 1 then begin
        if not NeedVCRedist then Continue;
        Target := VCRedistFileName;
        DownloadPage.Add(VCRedistUrl, Target, '');
      end else begin
        if not NeedWebView2 then Continue;
        Target := WebView2FileName;
        DownloadPage.Add(WebView2Url, Target, '');
      end;
      try
        DownloadPage.Download;
        if ComponentIndex = 1 then DownloadedVCRedist := True
        else DownloadedWebView2 := True;
      except
        DeleteFile(ExpandConstant('{tmp}\') + Target);
        if DownloadPage.AbortedByUser then begin
          Log('Prerequisite download aborted by user.');
          IncludeComponents.Checked := False;
          Result := False;
          Exit;
        end else begin
          Log('Prerequisite download failed: ' + GetExceptionMessage);
          Result := True;
        end;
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
  Verified: TFileStream;
begin
  if WizardSilent then Exit;

  if DownloadedVCRedist then begin
    VCPath := ExpandConstant('{tmp}\' + VCRedistFileName);
    Verified := OpenVerifiedComponent(VCPath);
    if Verified <> nil then try
      WizardForm.StatusLabel.Caption := CustomMessage('PrereqInstallingVC');
      Log('Launching VC++ Redistributable installer: ' + VCPath);
      if not ShellExec('', VCPath, '/install /passive /norestart', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ErrorCode) then begin
        Log(Format('VC++ installer launch failed or canceled (ErrorCode=%d).', [ErrorCode]));
      end else if not IsVCRedistInstalled then begin
        Log('VC++ installer exited, but runtime verification still reports missing.');
      end else begin
        NeedVCRedist := False;
        Log('VC++ 2015-2022 (x64) Runtime installed and verified.');
      end;
    finally
      Verified.Free;
    end;
  end;

  if DownloadedWebView2 then begin
    WV2Path := ExpandConstant('{tmp}\' + WebView2FileName);
    Verified := OpenVerifiedComponent(WV2Path);
    if Verified <> nil then try
      WizardForm.StatusLabel.Caption := CustomMessage('PrereqInstallingWV2');
      Log('Launching WebView2 Evergreen Bootstrapper: ' + WV2Path);
      if Exec(WV2Path, '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, ErrorCode) then begin
        NeedWebView2 := not IsWebView2Installed;
        Log(Format('WebView2 bootstrapper finished (ExitCode=%d, Verified=%d).', [ErrorCode, Ord(not NeedWebView2)]));
      end else
        Log(Format('WebView2 bootstrapper failed to start (ErrorCode=%d).', [ErrorCode]));
    finally
      Verified.Free;
    end;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Notes: String;
  PreviousHeight, ExtraHeight: Integer;
begin
  if (CurPageID <> wpFinished) or WizardSilent then Exit;

  { Only a successful verification clears each note, including after a partial download. }
  Notes := '';
  if NeedVCRedist then
    Notes := Notes + #13#10 + CustomMessage('PrereqVCIncomplete');
  if NeedWebView2 then
    Notes := Notes + #13#10 + CustomMessage('PrereqWebView2Incomplete');
  if Notes = '' then Exit;

  with WizardForm do begin
    PreviousHeight := FinishedLabel.Height;
    FinishedLabel.Caption := FinishedLabel.Caption + Notes;
    FinishedLabel.AdjustHeight;
    ExtraHeight := FinishedLabel.Height - PreviousHeight + ScaleY(8);
    if RunList.Height - ExtraHeight >= NextButton.Height then
      IncTopDecHeight(RunList, ExtraHeight)
    else
      RunList.Top := RunList.Top + ExtraHeight;
    YesRadio.Top := YesRadio.Top + ExtraHeight;
    NoRadio.Top := NoRadio.Top + ExtraHeight;
  end;
end;

{ BUG-554. Match only the component shipped with Melos V1.4–V1.4.2. }
procedure RetireLegacyMicaRuntime;
var
  LegacyFile: String;
begin
  LegacyFile := ExpandConstant('{app}\MicaWPFRuntimeComponent.dll');
  if not FileExists(LegacyFile) then Exit;
  try
    if CompareText(GetSHA256OfFile(LegacyFile), 'E254C3AE0AAF363732EB792069345B290A6425E444CFC20B6F48970D21D1E143') = 0 then
      if not DeleteFile(LegacyFile) then Log('Could not retire the old Melos runtime.');
  except
    Log('Skipped old Melos runtime cleanup: ' + GetExceptionMessage);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    CleanDotNetExtractCache
  else if CurStep = ssPostInstall then
    InstallPrerequisitesAfterExtract
  else if CurStep = ssDone then
    RetireLegacyMicaRuntime;
end;

function OpenExistingTarget(Path: String; Access, Sharing: DWORD; Security: THandle;
  Disposition, Flags: DWORD; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Target: THandle;
  Reason: DWORD;
begin
  Result := '';
  if not WizardSilent then Exit;

  { Probe the selected installation, not every copy in this Windows session.
    FILE_WRITE_DATA, full sharing, OPEN_EXISTING. Never create or modify the file. }
  Target := OpenExistingTarget(ExpandConstant('{app}\{#MyAppExeName}'), 2, 7, 0, 3, 0, 0);
  if Target <> THandle(-1) then begin
    CloseHandle(Target);
    Exit;
  end;
  Reason := DLLGetLastError;
  if (Reason = 2) or (Reason = 3) then Exit; { First install, no target yet. }
  Log(Format('Silent update stopped before file replacement (Windows error %d).', [Reason]));
  Result := CustomMessage('UpdateTargetBusy');
end;

procedure RegisterExtraCloseApplicationsResources;
begin
  { A copy started after the probe must not be silently shut down either. }
  if not WizardSilent then
    RegisterExtraCloseApplicationsResource(
#if VER < 0x07000000
      True, { Inno 6 takes DisableFsRedir for this 64-bit install. }
#endif
      ExpandConstant('{app}\{#MyAppExeName}'));
end;

function InitializeSetup: Boolean;
var
  ProcessId: Integer;
  Parent: THandle;
  Attempts, LastError: Integer;
begin
  Result := True;
  ProcessId := StrToIntDef(ExpandConstant('{param:WAITFORPID|0}'), 0);
  if ProcessId <= 0 then Exit;

  { Windows holds the initiating process's image until it exits. }
  Parent := OpenProcess($100000, False, ProcessId); { SYNCHRONIZE }
  LastError := DLLGetLastError;
  Attempts := 0;
  { Another user's process may refuse SYNCHRONIZE. Wait for confirmed exit.
    Access denied is never treated as a successful hand-off. }
  while (Parent = 0) and (LastError = 5) and (Attempts < 240) do begin
    Sleep(250);
    Attempts := Attempts + 1;
    Parent := OpenProcess($100000, False, ProcessId);
    LastError := DLLGetLastError;
  end;
  if Parent = 0 then
    Result := LastError = 87 { ERROR_INVALID_PARAMETER: process has already exited }
  else begin
    try
      Result := WaitForSingleObject(Parent, 60000 - Attempts * 250) = 0;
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
  while CheckForMutexes('AFMediaBar.InstallCoordinator') or
        (IsAdminInstallMode and CheckForMutexes('Global\AFMediaBar.InstallCoordinator')) do
    if SuppressibleMsgBox(FmtMessage(SetupMessage(msgUninstallAppRunningError), ['{#MyAppName}']),
       mbError, MB_OKCANCEL, IDCANCEL) <> IDOK then begin
      Result := False;
      Exit;
    end;
end;

function StartupTargetsInstall(Command, Expected: String): Boolean;
var
  Target, Tail: String;
begin
  Result := False;
  Command := Trim(Command);
  if (Command = '') or (Expected = '') then Exit;

  { Preserve exact legacy entries. Never infer ownership from an unquoted
    path with spaces followed by arbitrary arguments. }
  if (CompareText(Command, Expected) = 0) or
     (CompareText(Command, Expected + ' --startup') = 0) then begin
    Result := True;
    Exit;
  end;
  if Command[1] = '"' then
    Target := '"' + Expected + '"'
  else begin
    if (Pos(' ', Expected) <> 0) or (Pos(#9, Expected) <> 0) then Exit;
    Target := Expected;
  end;
  if CompareText(Copy(Command, 1, Length(Target)), Target) <> 0 then Exit;
  Tail := Copy(Command, Length(Target) + 1, 1);
  Result := (Tail = '') or (Tail = ' ') or (Tail = #9);
end;

procedure RemoveMatchingStartup(Root: Integer; Key: String);
var
  Command, Current: String;
begin
  if not RegQueryStringValue(Root, Key, 'AFMediaBar', Command) then Exit;
  if not StartupTargetsInstall(Command, ExpandConstant('{app}\{#MyAppExeName}')) then Exit;
  { Another copy may have taken over the shared value during uninstall. }
  if not RegQueryStringValue(Root, Key, 'AFMediaBar', Current) then Exit;
  if Current <> Command then Exit;
  if not RegDeleteValue(Root, Key, 'AFMediaBar') then
    Log('Could not remove the startup entry for the uninstalled copy.');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Profiles: TArrayOfString;
  I: Integer;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  if not IsAdminInstallMode then begin
    RemoveMatchingStartup(HKCU, RunKey);
    Exit;
  end;
  { Machine-wide copy only. Never mount a hive or touch a different install. }
  if RegGetSubkeyNames(HKU, '', Profiles) then
    for I := 0 to GetArrayLength(Profiles) - 1 do
      if (Pos('S-1-5-21-', Profiles[I]) = 1) or (Pos('S-1-12-1-', Profiles[I]) = 1) then
        if Pos('_', Profiles[I]) = 0 then
          RemoveMatchingStartup(HKU, Profiles[I] + '\' + RunKey);
end;

// 原位更新在用户点重启或下次启动时交接，传入 AUTORELAUNCH=1 以启动新版本。
// In-place updates request AUTORELAUNCH=1 after Restart and Install or when applying an update on the next launch.
function ShouldRelaunchAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:AUTORELAUNCH|0}') = '1';
end;
