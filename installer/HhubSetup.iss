#ifndef PayloadDir
  #error PayloadDir must point to the HHub 0.7.4 host package.
#endif
#ifndef InstallerOutputDir
  #define InstallerOutputDir "..\artifacts\installer"
#endif
#ifndef HhubVersion
  #define HhubVersion "0.7.4"
#endif
#define PluginPackageProgId "HHub.PluginPackage"
#ifndef ArtworkDir
  #define ArtworkDir "..\artifacts\installer-artwork"
#endif
#ifndef AccentLinkBgr
  #define AccentLinkBgr 13924352
#endif
#ifndef AccentLinkDarkBgr
  #define AccentLinkDarkBgr 15118699
#endif
#ifndef SetupMutexName
  #define SetupMutexName "Hhub.Desktop.Install"
#endif
#ifndef PlateBgr
  #define PlateBgr 3221019
#endif
#ifndef PlateLightBgr
  #define PlateLightBgr 16316406
#endif
#ifndef BorderBgr
  #define BorderBgr 6900266
#endif
#ifndef BorderLightBgr
  #define BorderLightBgr 15259846
#endif
#ifndef PageTopBgr
  #define PageTopBgr 3614483
#endif
#ifndef PageTopLightBgr
  #define PageTopLightBgr 16511718
#endif

[Setup]
AppId={{7A154C79-D4F2-4F6F-A991-A1575EE2CDD8}
AppName=HHub
AppVersion={#HhubVersion}
AppVerName=HHub {#HhubVersion}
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
UninstallDisplayIcon={app}\Assets\Hhub.ico
UninstallDisplayName=HHub {#HhubVersion}
WizardStyle=modern light hidebevels
WizardSizePercent=100
DisableWelcomePage=no
DisableDirPage=yes
DisableReadyPage=yes
DisableProgramGroupPage=yes
ShowLanguageDialog=no
Compression=lzma2/max
SolidCompression=no
CloseApplications=no
RestartApplications=no
ChangesAssociations=yes
SetupMutex={#SetupMutexName}

[Languages]
Name: "chinesesimp"; MessagesFile: "ChineseSimplified.isl"

[Messages]
WelcomeLabel1=安装 HHub {#HhubVersion}
WelcomeLabel2=安装程序会安装 HHub 主体。已有插件和个人设置会保留。

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"
Name: "startmenuicon"; Description: "创建开始菜单快捷方式"
Name: "autostart"; Description: "开机自动启动"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifdef StarterPackagesDir
Source: "{#StarterPackagesDir}\hhub.system-monitor.hhub"; DestDir: "{app}\starter-plugins"; Flags: ignoreversion deleteafterinstall
Source: "{#StarterPackagesDir}\hhub.device-discovery.hhub"; DestDir: "{app}\starter-plugins"; Flags: ignoreversion deleteafterinstall
Source: "{#StarterPackagesDir}\hhub.phone-remote.hhub"; DestDir: "{app}\starter-plugins"; Flags: ignoreversion deleteafterinstall
#endif
Source: "{#ArtworkDir}\light-*.bmp"; Flags: dontcopy
Source: "{#ArtworkDir}\dark-*.bmp"; Flags: dontcopy

[Icons]
; 快捷方式改由 [Code] 在安装完成后创建：可先清理旧链接、失败重试，
; 且失败时只记录日志，不再弹出 IPersistFile::Save 错误框。

[InstallDelete]
Type: files; Name: "{app}\Hhub.Tray.Native.dll"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Hhub.Rebuild"; ValueData: """{app}\Hhub.exe"" --startup --startup-delay 0 --tray --startup-profile"; Flags: uninsdeletevalue; Tasks: autostart
Root: HKCU; Subkey: "Software\Classes\.hhub"; ValueType: string; ValueData: "{#PluginPackageProgId}"; Check: CanSetPluginPackageDefault
Root: HKCU; Subkey: "Software\Classes\.hhub\OpenWithProgids"; ValueType: string; ValueName: "{#PluginPackageProgId}"; ValueData: ""; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKCU; Subkey: "Software\Classes\{#PluginPackageProgId}"; ValueType: string; ValueData: "H HUB 插件包"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\{#PluginPackageProgId}"; ValueType: string; ValueName: "FriendlyTypeName"; ValueData: "H HUB 插件包"
Root: HKCU; Subkey: "Software\Classes\{#PluginPackageProgId}\DefaultIcon"; ValueType: string; ValueData: """{app}\Hhub.exe"",0"
Root: HKCU; Subkey: "Software\Classes\{#PluginPackageProgId}\shell"; ValueType: string; ValueData: "open"
Root: HKCU; Subkey: "Software\Classes\{#PluginPackageProgId}\shell\open"; ValueType: string; ValueData: "用 H HUB 打开"
Root: HKCU; Subkey: "Software\Classes\{#PluginPackageProgId}\shell\open\command"; ValueType: string; ValueData: """{app}\Hhub.exe"" --open-plugin ""%1"""

[UninstallDelete]
Type: files; Name: "{app}\hhub-installed.marker"
Type: files; Name: "{app}\hhub-components.txt"
Type: files; Name: "{userdesktop}\HHub.lnk"
Type: files; Name: "{userprograms}\HHub.lnk"

[Code]
const
  PageWidth = 800;
  CompactHeight = 500;
  ExpandedHeight = 560;

var
  DarkMode: Boolean;
  AreaColor, PageTopColor, TextColor, LinkColor, HintColor, PlateColor: LongWord;
  WelcomeBack, FinishedBack, ProgressBack: TBitmapImage;
  InstallButton, FinishButton, ChevronImage, BrowseImage, CloseImage: TBitmapButton;
  MonitorCheckImage, DiscoveryCheckImage, RemoteCheckImage: TBitmapButton;
  DesktopCheckImage, StartMenuCheckImage, AutoStartCheckImage: TBitmapButton;
  OptionsToggle: TNewStaticText;
  MonitorLabel, DiscoveryLabel, RemoteLabel: TNewStaticText;
  DesktopLabel, StartMenuLabel, AutoStartLabel: TNewStaticText;
  PathEdit: TNewEdit;
  PreparingCancel: TNewButton;
  PhaseLabel, PercentLabel: TNewStaticText;
  OptionsExpanded: Boolean;
  WantMonitor, WantDiscovery, WantRemote: Boolean;
  WantDesktop, WantStartMenu, WantAutoStart: Boolean;
  SlideIndex, SlideTicks, ProgressPercent: Integer;
  ProgressTimer: LongWord;

function SetTimer(hWnd, nIDEvent, uElapse, lpTimerFunc: LongWord): LongWord;
  external 'SetTimer@user32.dll stdcall';
function KillTimer(hWnd, uIDEvent: LongWord): BOOL;
  external 'KillTimer@user32.dll stdcall';
function PostMessage(hWnd: HWND; Msg: LongWord; wParam, lParam: LongWord): BOOL;
  external 'PostMessageW@user32.dll stdcall';
function DwmSetWindowAttribute(hWnd: HWND; Attribute: LongWord; var Value: LongWord; Size: LongWord): Integer;
  external 'DwmSetWindowAttribute@dwmapi.dll stdcall';
procedure ExitProcess(uExitCode: Cardinal);
  external 'ExitProcess@kernel32.dll stdcall';
function SetFileAttributes(FileName: String; Attributes: LongWord): BOOL;
  external 'SetFileAttributesW@kernel32.dll stdcall';

function Pic(const Name: String): String;
begin
  if DarkMode then Result := 'dark-' + Name
  else Result := 'light-' + Name;
end;

function GetHhubMutex: String;
begin
  Result := 'Local\Hhub-' + Uppercase(GetSHA256OfString(UTF8Encode(
    Uppercase(ExpandConstant('{localappdata}\Hhub-Rebuild')))));
end;

function AppThemeIsDark: Boolean;
var
  ThemeText: AnsiString;
  Value: Cardinal;
begin
  Result := False;
  if LoadStringFromFile(ExpandConstant('{localappdata}\Hhub-Rebuild\theme.txt'), ThemeText) then
  begin
    if CompareText(Trim(String(ThemeText)), 'Dark') = 0 then
    begin
      Result := True;
      Exit;
    end;
    if CompareText(Trim(String(ThemeText)), 'Light') = 0 then
    begin
      Result := False;
      Exit;
    end;
  end;
  if RegQueryDWordValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Themes\Personalize',
    'AppsUseLightTheme', Value) then
    Result := Value = 0;
end;

#include "HhubShutdown.iss"

function ThemedLabel(Parent: TWinControl; const Caption: String; Top, Height, FontSize: Integer;
  Color: LongWord): TNewStaticText;
begin
  Result := TNewStaticText.Create(WizardForm);
  Result.Parent := Parent;
  Result.AutoSize := False;
  Result.Caption := Caption;
  Result.Font.Name := 'Microsoft YaHei UI';
  Result.Font.Size := FontSize;
  Result.Font.Color := Color;
  Result.Color := PlateColor;
  Result.SetBounds(0, ScaleY(Top), Parent.ClientWidth, ScaleY(Height));
end;

procedure SizeWindow(Height: Integer);
begin
  WizardForm.ClientWidth := ScaleX(PageWidth);
  WizardForm.ClientHeight := ScaleY(Height);
  WizardForm.OuterNotebook.Top := 0;
  WizardForm.OuterNotebook.Width := WizardForm.ClientWidth;
  WizardForm.OuterNotebook.Height := WizardForm.ClientHeight;
  WizardForm.InnerPage.Width := WizardForm.OuterNotebook.ClientWidth;
  WizardForm.InnerPage.Height := WizardForm.OuterNotebook.ClientHeight;
  { modern 样式会把 InnerNotebook 内缩到 (40,72) 给页头留位置，这里归零，
    否则内页（安装进度页）的整页背景会被右下裁掉 }
  WizardForm.InnerNotebook.Left := 0;
  WizardForm.InnerNotebook.Top := 0;
  WizardForm.InnerNotebook.Width := WizardForm.InnerPage.ClientWidth;
  WizardForm.InnerNotebook.Height := WizardForm.InnerPage.ClientHeight;
end;

procedure LoadPicture(Image: TBitmapImage; const FileName: String);
begin
  Image.Bitmap.LoadFromFile(ExpandConstant('{tmp}\') + FileName);
end;

procedure LoadButtonPicture(Image: TBitmapButton; const FileName: String);
begin
  Image.Bitmap.LoadFromFile(ExpandConstant('{tmp}\') + FileName);
end;

procedure SetPalette;
begin
  if DarkMode then
  begin
    AreaColor := $00120B04;
    PageTopColor := {#PageTopBgr};
    TextColor := $00FFFFFF;
    LinkColor := {#AccentLinkDarkBgr};
    HintColor := $00F2F5F8;
    PlateColor := {#PlateBgr};
  end
  else
  begin
    AreaColor := $00FFFFFF;
    PageTopColor := {#PageTopLightBgr};
    TextColor := $00141210;
    LinkColor := {#AccentLinkBgr};
    HintColor := $007A6B5F;
    PlateColor := {#PlateLightBgr};
  end;
end;

procedure ApplyWindowChrome;
var
  Value, CornerResult, BorderResult: LongWord;
begin
  { 圆角 + 1px 描边，让窗口边界清晰、呈现浮起而不是凹陷 }
  Value := 2;
  CornerResult := DwmSetWindowAttribute(WizardForm.Handle, 33, Value, 4);
  if DarkMode then Value := {#BorderBgr} else Value := {#BorderLightBgr};
  BorderResult := DwmSetWindowAttribute(WizardForm.Handle, 34, Value, 4);
  Log('DWM chrome: corner=' + IntToStr(CornerResult) + ', border=' + IntToStr(BorderResult));
end;

procedure UpdateChecks;
begin
  if WantMonitor then LoadButtonPicture(MonitorCheckImage, Pic('check-on.bmp'))
  else LoadButtonPicture(MonitorCheckImage, Pic('check-off.bmp'));
  if WantDiscovery then LoadButtonPicture(DiscoveryCheckImage, Pic('check-on.bmp'))
  else LoadButtonPicture(DiscoveryCheckImage, Pic('check-off.bmp'));
  if WantRemote then LoadButtonPicture(RemoteCheckImage, Pic('check-on.bmp'))
  else LoadButtonPicture(RemoteCheckImage, Pic('check-off.bmp'));
  if WantDesktop then LoadButtonPicture(DesktopCheckImage, Pic('check-on.bmp'))
  else LoadButtonPicture(DesktopCheckImage, Pic('check-off.bmp'));
  if WantStartMenu then LoadButtonPicture(StartMenuCheckImage, Pic('check-on.bmp'))
  else LoadButtonPicture(StartMenuCheckImage, Pic('check-off.bmp'));
  if WantAutoStart then LoadButtonPicture(AutoStartCheckImage, Pic('check-on.bmp'))
  else LoadButtonPicture(AutoStartCheckImage, Pic('check-off.bmp'));
end;

procedure ShowInstallOptions(Show: Boolean);
begin
  PathEdit.Visible := Show;
  BrowseImage.Visible := Show;
  MonitorCheckImage.Visible := Show;
  MonitorLabel.Visible := Show;
  DiscoveryCheckImage.Visible := Show;
  DiscoveryLabel.Visible := Show;
  RemoteCheckImage.Visible := Show;
  RemoteLabel.Visible := Show;
  DesktopCheckImage.Visible := Show;
  DesktopLabel.Visible := Show;
  StartMenuCheckImage.Visible := Show;
  StartMenuLabel.Visible := Show;
  AutoStartCheckImage.Visible := Show;
  AutoStartLabel.Visible := Show;
end;

procedure LayoutWelcome;
var
  Width, Height, BottomTop: Integer;
begin
  Width := WizardForm.WelcomePage.ClientWidth;
  Height := WizardForm.WelcomePage.ClientHeight;
  WelcomeBack.SetBounds(0, 0, Width, Height);
  InstallButton.SetBounds(ScaleX(325), ScaleY(298), ScaleX(150), ScaleY(50));
  PathEdit.Color := AreaColor;
  PathEdit.Font.Color := TextColor;
  if OptionsExpanded then BottomTop := 506 else BottomTop := 458;
  OptionsToggle.SetBounds(ScaleX(620), ScaleY(BottomTop), ScaleX(130), ScaleY(24));
  ChevronImage.SetBounds(ScaleX(756), ScaleY(BottomTop + 6), ScaleX(16), ScaleY(12));
  if OptionsExpanded then
  begin
    PathEdit.SetBounds(ScaleX(28), ScaleY(384), ScaleX(684), ScaleY(28));
    BrowseImage.SetBounds(ScaleX(720), ScaleY(380), ScaleX(60), ScaleY(36));
    MonitorCheckImage.SetBounds(ScaleX(24), ScaleY(425), ScaleX(22), ScaleY(22));
    MonitorLabel.SetBounds(ScaleX(50), ScaleY(424), ScaleX(300), ScaleY(24));
    DesktopCheckImage.SetBounds(ScaleX(400), ScaleY(425), ScaleX(22), ScaleY(22));
    DesktopLabel.SetBounds(ScaleX(426), ScaleY(424), ScaleX(320), ScaleY(24));
    DiscoveryCheckImage.SetBounds(ScaleX(24), ScaleY(451), ScaleX(22), ScaleY(22));
    DiscoveryLabel.SetBounds(ScaleX(50), ScaleY(450), ScaleX(300), ScaleY(24));
    StartMenuCheckImage.SetBounds(ScaleX(400), ScaleY(451), ScaleX(22), ScaleY(22));
    StartMenuLabel.SetBounds(ScaleX(426), ScaleY(450), ScaleX(320), ScaleY(24));
    RemoteCheckImage.SetBounds(ScaleX(24), ScaleY(477), ScaleX(22), ScaleY(22));
    RemoteLabel.SetBounds(ScaleX(50), ScaleY(476), ScaleX(300), ScaleY(24));
    AutoStartCheckImage.SetBounds(ScaleX(400), ScaleY(477), ScaleX(22), ScaleY(22));
    AutoStartLabel.SetBounds(ScaleX(426), ScaleY(476), ScaleX(320), ScaleY(24));
  end;
end;

procedure LayoutProgress;
var
  Width, Height: Integer;
begin
  Width := WizardForm.InstallingPage.ClientWidth;
  Height := WizardForm.InstallingPage.ClientHeight;
  ProgressBack.SetBounds(0, 0, Width, Height);
  PhaseLabel.SetBounds(ScaleX(26), ScaleY(456), ScaleX(600), ScaleY(24));
  PercentLabel.SetBounds(Width - ScaleX(100), ScaleY(456), ScaleX(74), ScaleY(24));
end;

procedure LayoutFinished;
var
  Width, Height: Integer;
begin
  Width := WizardForm.FinishedPage.ClientWidth;
  Height := WizardForm.FinishedPage.ClientHeight;
  FinishedBack.SetBounds(0, 0, Width, Height);
  FinishButton.SetBounds(ScaleX(325), ScaleY(284), ScaleX(150), ScaleY(50));
end;

procedure RefreshProgress;
var
  Phase: String;
begin
  if ProgressPercent < 1 then ProgressPercent := 1;
  if ProgressPercent > 99 then ProgressPercent := 99;
  if ProgressPercent < 30 then Phase := '正在准备安装'
  else if ProgressPercent < 82 then Phase := '正在安装 HHub 主体'
  else Phase := '正在完成安装';
  PhaseLabel.Caption := Phase + '…';
  PercentLabel.Caption := IntToStr(ProgressPercent) + '%';
end;

procedure Tick(hWnd, Msg, EventID, Time: LongWord);
begin
  SlideTicks := SlideTicks + 1;
  if (SlideTicks mod 24) = 0 then
  begin
    SlideIndex := (SlideIndex + 1) mod 3;
    LoadPicture(ProgressBack, Pic('progress-' + IntToStr(SlideIndex) + '.bmp'));
  end;
  RefreshProgress;
end;

procedure StartSlides;
begin
  SlideIndex := 0;
  SlideTicks := 0;
  ProgressPercent := 1;
  LoadPicture(ProgressBack, Pic('progress-0.bmp'));
  RefreshProgress;
  ProgressTimer := SetTimer(0, 0, 250, CreateCallback(@Tick));
end;

procedure StopSlides;
begin
  if ProgressTimer <> 0 then KillTimer(0, ProgressTimer);
  ProgressTimer := 0;
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  if MaxProgress > 0 then
    ProgressPercent := (CurProgress * 100) div MaxProgress
  else
    ProgressPercent := 1;
  if ProgressTimer <> 0 then RefreshProgress;
end;

procedure InstallClicked(Sender: TObject);
begin
  Log('InstallClicked: advancing to install.');
  WizardForm.NextButton.OnClick(WizardForm.NextButton);
end;

procedure CloseClicked(Sender: TObject);
begin
  Log('CloseClicked: exiting installer.');
  ExitProcess(0);
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  { 叉号直接关闭，不再弹二次确认 }
  Confirm := False;
end;

procedure FinishClicked(Sender: TObject);
var
  ErrorCode: Integer;
begin
  Exec(ExpandConstant('{app}\Hhub.exe'), '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ErrorCode);
  { 走 Inno 自己的“下一步/完成”流程，确保安装程序正常退出 }
  WizardForm.NextButton.OnClick(WizardForm.NextButton);
end;

procedure ToggleMonitor(Sender: TObject);
begin
  WantMonitor := not WantMonitor;
  UpdateChecks;
end;

procedure ToggleDiscovery(Sender: TObject);
begin
  WantDiscovery := not WantDiscovery;
  UpdateChecks;
end;

procedure ToggleRemote(Sender: TObject);
begin
  WantRemote := not WantRemote;
  UpdateChecks;
end;

procedure ToggleDesktop(Sender: TObject);
begin
  WantDesktop := not WantDesktop;
  UpdateChecks;
end;

procedure ToggleStartMenu(Sender: TObject);
begin
  WantStartMenu := not WantStartMenu;
  UpdateChecks;
end;

procedure ToggleAutoStart(Sender: TObject);
begin
  WantAutoStart := not WantAutoStart;
  UpdateChecks;
end;

procedure ToggleOptions(Sender: TObject);
begin
  OptionsExpanded := not OptionsExpanded;
  if OptionsExpanded then
  begin
    LoadPicture(WelcomeBack, Pic('welcome-expanded.bmp'));
    OptionsToggle.Caption := '收起选项';
    ChevronImage.Bitmap.LoadFromFile(ExpandConstant('{tmp}\') + Pic('chevron-up.bmp'));
    SizeWindow(ExpandedHeight);
  end
  else
  begin
    LoadPicture(WelcomeBack, Pic('welcome.bmp'));
    OptionsToggle.Caption := '自定义选项';
    ChevronImage.Bitmap.LoadFromFile(ExpandConstant('{tmp}\') + Pic('chevron-down.bmp'));
    SizeWindow(CompactHeight);
  end;
  ShowInstallOptions(OptionsExpanded);
  LayoutWelcome;
end;

procedure BrowseClicked(Sender: TObject);
var
  Folder: String;
begin
  Folder := PathEdit.Text;
  if BrowseForFolder('选择 HHub 的安装目录', Folder, True) then PathEdit.Text := Folder;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if WizardSilent then Exit;
  if CurPageID <> wpWelcome then Exit;
  if Length(Trim(PathEdit.Text)) <= 3 then
  begin
    MsgBox('请选择有效的安装目录。', mbError, MB_OK);
    Result := False;
    Exit;
  end;
  if WizardForm.DirEdit <> nil then WizardForm.DirEdit.Text := PathEdit.Text;
  if WantDesktop then WizardSelectTasks('desktopicon') else WizardSelectTasks('!desktopicon');
  if WantStartMenu then WizardSelectTasks('startmenuicon') else WizardSelectTasks('!startmenuicon');
  if WantAutoStart then WizardSelectTasks('autostart') else WizardSelectTasks('!autostart');
end;

procedure InitializeWizard;
begin
  if WizardSilent then Log('InitializeWizard: silent mode, UI skipped.');
  if WizardSilent then Exit;

  DarkMode := AppThemeIsDark;
  SetPalette;
  WizardForm.BorderStyle := bsNone;
  WizardForm.BorderIcons := [];
  ApplyWindowChrome;

  WizardForm.Bevel.Visible := False;
  WizardForm.Bevel1.Visible := False;
  WizardForm.MainPanel.Visible := False;
  WizardForm.BackButton.Visible := False;
  WizardForm.CancelButton.Visible := False;
  WizardForm.NextButton.Visible := False;
  WizardForm.WelcomeLabel1.Visible := False;
  WizardForm.WelcomeLabel2.Visible := False;
  WizardForm.WizardBitmapImage.Visible := False;
  WizardForm.WizardBitmapImage2.Visible := False;
  WizardForm.WizardSmallBitmapImage.Visible := False;
  WizardForm.FinishedHeadingLabel.Visible := False;
  WizardForm.FinishedLabel.Visible := False;
  WizardForm.PageNameLabel.Visible := False;
  WizardForm.PageDescriptionLabel.Visible := False;
  WizardForm.BeveledLabel.Visible := False;
  WizardForm.StatusLabel.Visible := False;
  WizardForm.FilenameLabel.Visible := False;
  WizardForm.ProgressGauge.Visible := False;
  WizardForm.Color := PageTopColor;
  WizardForm.WelcomePage.Color := AreaColor;
  WizardForm.InstallingPage.Color := AreaColor;
  WizardForm.FinishedPage.Color := AreaColor;
  WizardForm.InnerPage.Color := AreaColor;

  ExtractTemporaryFile(Pic('welcome.bmp'));
  ExtractTemporaryFile(Pic('welcome-expanded.bmp'));
  ExtractTemporaryFile(Pic('finished.bmp'));
  ExtractTemporaryFile(Pic('progress-0.bmp'));
  ExtractTemporaryFile(Pic('progress-1.bmp'));
  ExtractTemporaryFile(Pic('progress-2.bmp'));
  ExtractTemporaryFile(Pic('button-install.bmp'));
  ExtractTemporaryFile(Pic('button-finish.bmp'));
  ExtractTemporaryFile(Pic('button-browse.bmp'));
  ExtractTemporaryFile(Pic('close.bmp'));
  ExtractTemporaryFile(Pic('chevron-down.bmp'));
  ExtractTemporaryFile(Pic('chevron-up.bmp'));
  ExtractTemporaryFile(Pic('check-on.bmp'));
  ExtractTemporaryFile(Pic('check-off.bmp'));

  WelcomeBack := TBitmapImage.Create(WizardForm);
  WelcomeBack.Parent := WizardForm.WelcomePage;
  WelcomeBack.Stretch := True;
  LoadPicture(WelcomeBack, Pic('welcome.bmp'));

  InstallButton := TBitmapButton.Create(WizardForm);
  InstallButton.Parent := WizardForm.WelcomePage;
  InstallButton.Stretch := True;
  InstallButton.Cursor := crHand;
  InstallButton.Caption := '立即安装';
  InstallButton.OnClick := @InstallClicked;
  LoadButtonPicture(InstallButton, Pic('button-install.bmp'));

  MonitorCheckImage := TBitmapButton.Create(WizardForm);
  MonitorCheckImage.Parent := WizardForm.WelcomePage;
  MonitorCheckImage.Stretch := True;
  MonitorCheckImage.Cursor := crHand;
  MonitorCheckImage.Caption := '安装系统监测';
  MonitorCheckImage.OnClick := @ToggleMonitor;
  MonitorLabel := ThemedLabel(WizardForm.WelcomePage, '系统监测', 0, 22, 10, TextColor);
  MonitorLabel.OnClick := @ToggleMonitor;

  DiscoveryCheckImage := TBitmapButton.Create(WizardForm);
  DiscoveryCheckImage.Parent := WizardForm.WelcomePage;
  DiscoveryCheckImage.Stretch := True;
  DiscoveryCheckImage.Cursor := crHand;
  DiscoveryCheckImage.Caption := '安装设备外设发现';
  DiscoveryCheckImage.OnClick := @ToggleDiscovery;
  DiscoveryLabel := ThemedLabel(WizardForm.WelcomePage, '设备外设发现', 0, 22, 10, TextColor);
  DiscoveryLabel.OnClick := @ToggleDiscovery;

  RemoteCheckImage := TBitmapButton.Create(WizardForm);
  RemoteCheckImage.Parent := WizardForm.WelcomePage;
  RemoteCheckImage.Stretch := True;
  RemoteCheckImage.Cursor := crHand;
  RemoteCheckImage.Caption := '安装手机远控';
  RemoteCheckImage.OnClick := @ToggleRemote;
  RemoteLabel := ThemedLabel(WizardForm.WelcomePage, '手机远控', 0, 22, 10, TextColor);
  RemoteLabel.OnClick := @ToggleRemote;

  OptionsToggle := ThemedLabel(WizardForm.WelcomePage, '自定义选项', 0, 24, 10, HintColor);
  OptionsToggle.Alignment := taRightJustify;
  OptionsToggle.OnClick := @ToggleOptions;

  ChevronImage := TBitmapButton.Create(WizardForm);
  ChevronImage.Parent := WizardForm.WelcomePage;
  ChevronImage.Stretch := True;
  ChevronImage.Cursor := crHand;
  ChevronImage.Caption := '展开或收起选项';
  ChevronImage.OnClick := @ToggleOptions;
  LoadButtonPicture(ChevronImage, Pic('chevron-down.bmp'));

  CloseImage := TBitmapButton.Create(WizardForm);
  CloseImage.Parent := WizardForm;
  CloseImage.Stretch := True;
  CloseImage.Cursor := crHand;
  CloseImage.TabStop := False;
  CloseImage.Caption := '关闭安装程序';
  CloseImage.OnClick := @CloseClicked;
  CloseImage.SetBounds(ScaleX(760), ScaleY(14), ScaleX(28), ScaleY(28));
  LoadButtonPicture(CloseImage, Pic('close.bmp'));

  PreparingCancel := TNewButton.Create(WizardForm);
  PreparingCancel.Parent := WizardForm.PreparingPage;
  PreparingCancel.Caption := '取消';
  PreparingCancel.OnClick := @CloseClicked;
  PreparingCancel.Visible := False;

  PathEdit := TNewEdit.Create(WizardForm);
  PathEdit.Parent := WizardForm.WelcomePage;
  PathEdit.Font.Name := 'Microsoft YaHei UI';
  PathEdit.Font.Size := 10;
  PathEdit.Color := AreaColor;
  PathEdit.Font.Color := TextColor;
  PathEdit.BorderStyle := bsNone;
  if WizardForm.DirEdit <> nil then PathEdit.Text := WizardForm.DirEdit.Text
  else PathEdit.Text := ExpandConstant('{app}');

  BrowseImage := TBitmapButton.Create(WizardForm);
  BrowseImage.Parent := WizardForm.WelcomePage;
  BrowseImage.Stretch := True;
  BrowseImage.Cursor := crHand;
  BrowseImage.Caption := '浏览安装目录';
  BrowseImage.OnClick := @BrowseClicked;
  LoadButtonPicture(BrowseImage, Pic('button-browse.bmp'));

  DesktopCheckImage := TBitmapButton.Create(WizardForm);
  DesktopCheckImage.Parent := WizardForm.WelcomePage;
  DesktopCheckImage.Stretch := True;
  DesktopCheckImage.Cursor := crHand;
  DesktopCheckImage.Caption := '创建桌面快捷方式';
  DesktopCheckImage.OnClick := @ToggleDesktop;
  DesktopLabel := ThemedLabel(WizardForm.WelcomePage, '创建桌面快捷方式', 0, 22, 10, TextColor);
  DesktopLabel.OnClick := @ToggleDesktop;

  StartMenuCheckImage := TBitmapButton.Create(WizardForm);
  StartMenuCheckImage.Parent := WizardForm.WelcomePage;
  StartMenuCheckImage.Stretch := True;
  StartMenuCheckImage.Cursor := crHand;
  StartMenuCheckImage.Caption := '创建开始菜单快捷方式';
  StartMenuCheckImage.OnClick := @ToggleStartMenu;
  StartMenuLabel := ThemedLabel(WizardForm.WelcomePage, '创建开始菜单快捷方式', 0, 22, 10, TextColor);
  StartMenuLabel.OnClick := @ToggleStartMenu;

  AutoStartCheckImage := TBitmapButton.Create(WizardForm);
  AutoStartCheckImage.Parent := WizardForm.WelcomePage;
  AutoStartCheckImage.Stretch := True;
  AutoStartCheckImage.Cursor := crHand;
  AutoStartCheckImage.Caption := '开机自动启动';
  AutoStartCheckImage.OnClick := @ToggleAutoStart;
  AutoStartLabel := ThemedLabel(WizardForm.WelcomePage, '开机自动启动', 0, 22, 10, TextColor);
  AutoStartLabel.OnClick := @ToggleAutoStart;

  ProgressBack := TBitmapImage.Create(WizardForm);
  ProgressBack.Parent := WizardForm.InstallingPage;
  ProgressBack.Stretch := True;

  PhaseLabel := ThemedLabel(WizardForm.InstallingPage, '正在准备安装…', 0, 24, 10, HintColor);
  PercentLabel := ThemedLabel(WizardForm.InstallingPage, '1%', 0, 24, 10, HintColor);
  PercentLabel.Alignment := taRightJustify;

  FinishedBack := TBitmapImage.Create(WizardForm);
  FinishedBack.Parent := WizardForm.FinishedPage;
  FinishedBack.Stretch := True;
  LoadPicture(FinishedBack, Pic('finished.bmp'));

  FinishButton := TBitmapButton.Create(WizardForm);
  FinishButton.Parent := WizardForm.FinishedPage;
  FinishButton.Stretch := True;
  FinishButton.Cursor := crHand;
  FinishButton.Caption := '完成安装';
  FinishButton.OnClick := @FinishClicked;
  LoadButtonPicture(FinishButton, Pic('button-finish.bmp'));

  { 自定义位图按钮不参与键盘焦点，避免按钮上出现虚线焦点框 }
  InstallButton.TabStop := False;
  FinishButton.TabStop := False;
  BrowseImage.TabStop := False;
  ChevronImage.TabStop := False;
  MonitorCheckImage.TabStop := False;
  DiscoveryCheckImage.TabStop := False;
  RemoteCheckImage.TabStop := False;
  DesktopCheckImage.TabStop := False;
  StartMenuCheckImage.TabStop := False;
  AutoStartCheckImage.TabStop := False;

  OptionsExpanded := False;
  WantMonitor := True;
  WantDiscovery := True;
  WantRemote := True;
  WantDesktop := True;
  WantStartMenu := True;
  WantAutoStart := False;
  UpdateChecks;
  ShowInstallOptions(False);
  SizeWindow(CompactHeight);
  LayoutWelcome;
  LayoutProgress;
  LayoutFinished;
  if DarkMode then Log('InitializeWizard: dark theme.') else Log('InitializeWizard: light theme.');
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if WizardSilent then Exit;
  Log('CurPageChanged: ' + IntToStr(CurPageID));
  WizardForm.CancelButton.Visible := False;
  { 安装过程中隐藏叉号，避免强制中断产生半安装状态 }
  CloseImage.Visible := (CurPageID = wpWelcome) or (CurPageID = wpPreparing) or (CurPageID = wpFinished);
  if CurPageID = wpWelcome then
  begin
    ApplyWindowChrome;
    SizeWindow(CompactHeight);
    LayoutWelcome;
  end
  else if CurPageID = wpPreparing then
  begin
    SizeWindow(CompactHeight);
    WizardForm.PreparingPage.Color := AreaColor;
    WizardForm.PreparingLabel.Font.Name := 'Microsoft YaHei UI';
    WizardForm.PreparingLabel.Font.Size := 12;
    WizardForm.PreparingLabel.Font.Color := TextColor;
    WizardForm.PreparingLabel.Color := AreaColor;
    WizardForm.PreparingLabel.AutoSize := False;
    WizardForm.PreparingLabel.WordWrap := True;
    WizardForm.PreparingLabel.SetBounds(ScaleX(36), ScaleY(70), ScaleX(700), ScaleY(180));
    WizardForm.PreparingErrorBitmapImage.SetBounds(ScaleX(36), ScaleY(30), ScaleX(32), ScaleY(32));
    WizardForm.PreparingMemo.Color := AreaColor;
    WizardForm.PreparingMemo.Font.Color := TextColor;
    PreparingCancel.SetBounds(ScaleX(650), ScaleY(444), ScaleX(108), ScaleY(32));
    PreparingCancel.Visible := WizardForm.PreparingErrorBitmapImage.Visible;
    PreparingCancel.BringToFront;
    CloseImage.BringToFront;
  end
  else if CurPageID = wpInstalling then
  begin
    WizardForm.StatusLabel.Visible := False;
    WizardForm.FilenameLabel.Visible := False;
    WizardForm.ProgressGauge.Visible := False;
    SizeWindow(CompactHeight);
    LayoutProgress;
    StartSlides;
  end
  else if CurPageID = wpFinished then
  begin
    StopSlides;
    WizardForm.FinishedHeadingLabel.Visible := False;
    WizardForm.FinishedLabel.Visible := False;
    WizardForm.WizardBitmapImage2.Visible := False;
    SizeWindow(CompactHeight);
    LayoutFinished;
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectDir) or (PageID = wpSelectTasks) or
    (PageID = wpSelectProgramGroup) or (PageID = wpReady);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := PrepareHhubShutdown(GetHhubMutex, ExpandConstant('{app}\Hhub.exe'));
end;

procedure RemoveShortcutIfExists(const FileName: String);
begin
  if not FileExists(FileName) then Exit;
  { 旧版本或残留链接可能是只读/被占用，先清属性再删除，避免覆盖写入被拒绝 }
  SetFileAttributes(FileName, $80);
  if not DeleteFile(FileName) then
  begin
    Log('RemoveShortcutIfExists: delete failed: ' + FileName);
    Sleep(300);
  end;
end;

procedure CreateShortcut(const LinkPath, TargetPath, WorkingDir, IconPath, Description: String);
var
  Attempt: Integer;
  Shell, Link: Variant;
begin
  ForceDirectories(ExtractFileDir(LinkPath));
  for Attempt := 1 to 5 do
  begin
    try
      Shell := CreateOleObject('WScript.Shell');
      Link := Shell.CreateShortcut(LinkPath);
      Link.TargetPath := TargetPath;
      Link.WorkingDirectory := WorkingDir;
      Link.IconLocation := IconPath + ',0';
      Link.Description := Description;
      Link.Save;
      Log('CreateShortcut: created ' + LinkPath);
      Exit;
    except
      Log(Format('CreateShortcut: attempt %d failed (%s): %s', [Attempt, LinkPath, GetExceptionMessage]));
      Sleep(400);
    end;
  end;
  Log('CreateShortcut: giving up on ' + LinkPath);
end;

procedure CreateShortcuts;
var
  DesktopLink, StartMenuLink: String;
begin
  if WantDesktop then
  begin
    DesktopLink := ExpandConstant('{userdesktop}\HHub.lnk');
    RemoveShortcutIfExists(DesktopLink);
    CreateShortcut(DesktopLink, ExpandConstant('{app}\Hhub.exe'), ExpandConstant('{app}'),
      ExpandConstant('{app}\Assets\Hhub.ico'), 'HHub');
  end;
  if WantStartMenu then
  begin
    StartMenuLink := ExpandConstant('{userprograms}\HHub.lnk');
    RemoveShortcutIfExists(StartMenuLink);
    CreateShortcut(StartMenuLink, ExpandConstant('{app}\Hhub.exe'), ExpandConstant('{app}'),
      ExpandConstant('{app}\Assets\Hhub.ico'), 'HHub');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Components, ComponentsPath: String;
  SavedComponents: AnsiString;
  StarterExitCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    { 静默安装不执行 InitializeWizard，按任务默认值补上快捷方式选项 }
    if WizardSilent then
    begin
      WantDesktop := WizardIsTaskSelected('desktopicon');
      WantStartMenu := WizardIsTaskSelected('startmenuicon');
    end;
    if not SaveStringToFile(ExpandConstant('{app}\hhub-installed.marker'), 'HHub', False) then
      RaiseException('无法写入安装标记。请检查安装目录权限。');
    ComponentsPath := ExpandConstant('{app}\hhub-components.txt');
    if WizardSilent then
    begin
      if LoadStringFromFile(ComponentsPath, SavedComponents) and
        (Pos('starter=1', String(SavedComponents)) > 0) then
      begin
        WantMonitor := Pos('monitor=1', String(SavedComponents)) > 0;
        WantDiscovery := Pos('discovery=1', String(SavedComponents)) > 0;
        WantRemote := Pos('phone=1', String(SavedComponents)) > 0;
      end
      else
      begin
        WantMonitor := True;
        WantDiscovery := True;
        WantRemote := True;
      end;
    end;
    Components := 'starter=1' + #13#10;
    if WantMonitor then Components := Components + 'monitor=1' + #13#10;
    if WantDiscovery then Components := Components + 'discovery=1' + #13#10;
    if WantRemote then Components := Components + 'phone=1' + #13#10;
    if not SaveStringToFile(ComponentsPath, Components, False) then
      RaiseException('无法保存组件选项。请检查安装目录权限。');
#ifdef StarterPackagesDir
    if (not Exec(ExpandConstant('{app}\Hhub.exe'), '--install-starter-plugins', ExpandConstant('{app}'),
        SW_HIDE, ewWaitUntilTerminated, StarterExitCode)) or (StarterExitCode <> 0) then
    begin
      Log(Format('Starter plug-ins could not all be installed (exit %d).', [StarterExitCode]));
      if not WizardSilent then
        MsgBox('部分组件未能安装。可在 HHub 的「插件 → 库」中安装对应插件。', mbInformation, MB_OK);
    end;
#endif
    CreateShortcuts;
  end;
end;

function CanSetPluginPackageDefault: Boolean;
var
  ProgId: String;
begin
  Result := not RegValueExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.hhub\UserChoice', 'ProgId')
    and (not RegQueryStringValue(HKCR, '.hhub', '', ProgId) or (ProgId = ''));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ErrorText, ProgId: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    if RegQueryStringValue(HKCU, 'Software\Classes\.hhub', '', ProgId)
      and (CompareText(ProgId, '{#PluginPackageProgId}') = 0) then
      RegDeleteValue(HKCU, 'Software\Classes\.hhub', '');
  end;
  if CurUninstallStep <> usAppMutexCheck then Exit;
  ErrorText := PrepareHhubShutdown(GetHhubMutex, ExpandConstant('{app}\Hhub.exe'));
  if ErrorText <> '' then RaiseException(ErrorText);
end;

procedure DeinitializeSetup;
begin
  StopSlides;
end;
