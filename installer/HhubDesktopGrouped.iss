#ifndef PayloadDir
  #error PayloadDir is required
#endif
#ifndef InstallerOutputDir
  #error InstallerOutputDir is required
#endif
#ifndef HhubVersion
  #error HhubVersion is required
#endif

[Setup]
AppId={{7A154C79-D4F2-4F6F-A991-A1575EE2CDD8}
AppName=HHub
AppVersion={#HhubVersion}
AppPublisher=HHub
DefaultDirName={localappdata}\Programs\HHub
DefaultGroupName=HHub
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
OutputDir={#InstallerOutputDir}
OutputBaseFilename=HHub-{#HhubVersion}-Setup-x64
SetupIconFile=..\src\Hhub.App\Assets\Hhub.ico
UninstallDisplayIcon={app}\Hhub.ico
WizardStyle=modern light windows11 hidebevels
WizardBackColor=#E8F5FC
WizardBackImageFile={#PayloadDir}\hhub-wizard-background.png
WizardImageFile=
WizardSmallImageFile=
WizardSizePercent=112,102
DisableWelcomePage=no
DisableReadyPage=yes
DisableDirPage=yes
ShowLanguageDialog=no
DisableProgramGroupPage=yes
UsePreviousTasks=no
Compression=lzma2/max
SolidCompression=yes
CloseApplications=no
RestartApplications=no
SetupMutex=Hhub.Desktop.Install

[Languages]
Name: "chinesesimp"; MessagesFile: "ChineseSimplified.isl"

[Messages]
WelcomeLabel1=安装 HHub {#HhubVersion}
WelcomeLabel2=安装程序会安装 HHub、系统监测和设备发现。更新时保留插件设置和个人数据。

[Tasks]
Name: "pawnio"; Description: "安装 PawnIO 硬件传感器驱动"
Name: "mouse"; Description: "安装雷柏 VT3S MAX 鼠标插件"; Flags: unchecked
Name: "desktopicon"; Description: "创建桌面快捷方式"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; Flags: dontcopy
Source: "..\src\Hhub.App\Assets\Hhub.ico"; DestName: "HHubInstallerIcon.ico"; Flags: dontcopy
Source: "{#PayloadDir}\HHubLaunch.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "PawnIO-NOTICE.txt"; DestDir: "{app}"; Flags: ignoreversion; Tasks: pawnio
Source: "..\src\Hhub.App\Assets\Hhub.ico"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autodesktop}\HHub"; Filename: "{app}\HHubLaunch.exe"; Parameters: "{code:AppIdentity}"; IconFilename: "{app}\Hhub.ico"; Tasks: desktopicon

[Code]
var PendingRestart: Boolean;

#include "HhubInstallerUi.iss"

function AppIdentity(Param: String): String;
var
  Identity: AnsiString;
begin
  if not LoadStringFromFile(ExpandConstant('{tmp}\hhub-appid.txt'), Identity) then
    RaiseException('无法读取 Windows 应用标识。');
  Result := Trim(String(Identity));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
  Args: String;
  Details: AnsiString;
begin
  Result := '';
  ApplyInstallOptions;
  ShowInstallProgress;
  try
    try
      ExtractTemporaryFiles('*');
      Args := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
        ExpandConstant('{tmp}\Install-GroupedDesktop.ps1') + '"';
      if WizardIsTaskSelected('pawnio') then Args := Args + ' -InstallPawnIO';
      if WizardIsTaskSelected('mouse') then Args := Args + ' -InstallMouse';
      if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
        Args, ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, ExitCode) then
        Result := '无法启动 HHub 组件安装程序。'
      else if ExitCode = 3010 then
        PendingRestart := True
      else if ExitCode <> 0 then
      begin
        Result := '安装 HHub 组件失败。';
        if LoadStringFromFile(ExpandConstant('{tmp}\hhub-install-error.txt'), Details) then
          Result := Result + #13#10 + UTF8Decode(Details);
      end;
    except
      Result := GetExceptionMessage;
    end;
  finally
    HideInstallProgress;
  end;
end;

function NeedRestart: Boolean;
begin
  Result := PendingRestart;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ExitCode: Integer;
begin
  if (CurStep <> ssDone) or WizardSilent or PendingRestart then Exit;
  if not Exec(ExpandConstant('{app}\HHubLaunch.exe'), AppIdentity(''),
    ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ExitCode) then
    Log('Could not launch HHub: ' + IntToStr(ExitCode));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ExitCode: Integer;
  Entry, Prefix: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "$ErrorActionPreference=''Stop''; Get-AppxPackage -Name HHub.Desktop | Remove-AppxPackage"',
    '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
    RaiseException('无法移除 HHub 应用包。请关闭 HHub 后重试。');
  Prefix := '"' + ExpandConstant('{app}\HHubLaunch.exe') + '" ';
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Hhub.Rebuild', Entry)
    and (CompareText(Copy(Entry, 1, Length(Prefix)), Prefix) = 0) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Hhub.Rebuild');
end;
