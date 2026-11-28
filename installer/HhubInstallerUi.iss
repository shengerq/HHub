var
  InstallProgress: TOutputProgressWizardPage;
  ProgressTitle, ProgressDetail: TNewStaticText;
  ProgressArtwork: TBitmapImage;
  OptionsButton: TNewButton;
  PawnIOChoice, MouseChoice, ShortcutChoice: TNewCheckBox;
  OptionsExpanded: Boolean;
  NextLeft, NextTop, NextWidth, NextHeight: Integer;
  NormalClientHeight: Integer;
  ProgressTimer: LongWord;
  SlideTicks, CurrentSlide: Integer;
  PageColor, ContentColor, AccentColor: LongWord;

function SetTimer(hWnd, nIDEvent, uElapse, lpTimerFunc: LongWord): LongWord;
  external 'SetTimer@user32.dll stdcall';
function KillTimer(hWnd, uIDEvent: LongWord): BOOL;
  external 'KillTimer@user32.dll stdcall';
function DwmSetWindowAttribute(hWnd: HWND; Attribute: LongWord; var Value: LongWord; Size: LongWord): Integer;
  external 'DwmSetWindowAttribute@dwmapi.dll stdcall';

procedure ResizeInstaller(ContentHeight: Integer);
begin
  WizardForm.ClientHeight := ContentHeight;
  WizardForm.OuterNotebook.Height := WizardForm.ClientHeight - WizardForm.OuterNotebook.Top;
  WizardForm.InnerNotebook.Height := WizardForm.InnerPage.ClientHeight - WizardForm.InnerNotebook.Top;
end;

procedure SizeWelcomePage;
begin
  if OptionsExpanded then
  begin
    OptionsButton.Top := ScaleY(260);
    ResizeInstaller(WizardForm.OuterNotebook.Top + ScaleY(294));
  end
  else
  begin
    OptionsButton.Top := ScaleY(187);
    ResizeInstaller(WizardForm.OuterNotebook.Top + ScaleY(221));
  end;
end;

function CenterLabel(Page: TWinControl; const Caption: String; Top, FontSize: Integer): TNewStaticText;
begin
  Result := TNewStaticText.Create(WizardForm);
  Result.Parent := Page;
  Result.AutoSize := False;
  Result.Alignment := taCenter;
  Result.Font.Size := FontSize;
  if not HighContrastActive then Result.Font.Color := ContentColor;
  Result.Caption := Caption;
  Result.SetBounds(0, ScaleY(Top), Page.ClientWidth, ScaleY(FontSize + 20));
end;

function OptionCheck(const Caption: String; Top: Integer; Checked: Boolean): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(WizardForm);
  Result.Parent := WizardForm.WelcomePage;
  Result.Caption := Caption;
  Result.Checked := Checked;
  if not HighContrastActive then Result.Font.Color := ContentColor;
  Result.Visible := False;
  Result.SetBounds(ScaleX(26), ScaleY(Top), WizardForm.WelcomePage.ClientWidth - ScaleX(52), ScaleY(21));
end;

procedure ToggleInstallOptions(Sender: TObject);
begin
  OptionsExpanded := not OptionsExpanded;
  PawnIOChoice.Visible := OptionsExpanded;
  MouseChoice.Visible := OptionsExpanded;
  ShortcutChoice.Visible := OptionsExpanded;
  if OptionsExpanded then OptionsButton.Caption := '收起选项'
  else OptionsButton.Caption := '自定义选项';
  SizeWelcomePage;
end;

procedure InitializeWizard;
var
  Brand, FinishedBrand: TBitmapImage;
  Title: TNewStaticText;
  WelcomeWidth: Integer;
begin
  NextLeft := WizardForm.NextButton.Left;
  NextTop := WizardForm.NextButton.Top;
  NextWidth := WizardForm.NextButton.Width;
  NextHeight := WizardForm.NextButton.Height;
  NormalClientHeight := WizardForm.ClientHeight;
  if IsDarkInstallMode then
  begin
    PageColor := $00271F16;
    ContentColor := $00F7F4EF;
    AccentColor := $00EAC759;
  end
  else
  begin
    PageColor := $00FCF5E8;
    ContentColor := $003D2C15;
    AccentColor := $00B36514;
  end;
  if not HighContrastActive then
  begin
    WizardForm.Color := PageColor;
    WizardForm.WelcomePage.Color := PageColor;
    WizardForm.FinishedPage.Color := PageColor;
    WizardForm.InnerPage.Color := PageColor;
    WizardForm.MainPanel.Color := PageColor;
    WizardForm.PageNameLabel.Font.Color := ContentColor;
    WizardForm.PageDescriptionLabel.Font.Color := ContentColor;
    DwmSetWindowAttribute(WizardForm.Handle, 35, PageColor, 4);
    DwmSetWindowAttribute(WizardForm.Handle, 36, ContentColor, 4);
  end;
  WizardForm.Bevel.Visible := False;
  WizardForm.Bevel1.Visible := False;
  ResizeInstaller(NormalClientHeight);
  WizardForm.WelcomeLabel1.Visible := False;
  WizardForm.WelcomeLabel2.Visible := False;
  WizardForm.WizardBitmapImage.Visible := False;
  WelcomeWidth := WizardForm.WelcomePage.ClientWidth;
  if not WizardSilent then
  begin
    ExtractTemporaryFile('HHubInstallerIcon.ico');
    Brand := TBitmapImage.Create(WizardForm);
    Brand.Parent := WizardForm.WelcomePage;
    Brand.SetBounds((WelcomeWidth - ScaleX(60)) div 2, ScaleY(26), ScaleX(60), ScaleY(60));
    Brand.Center := True;
    InitializeBitmapImageFromIcon(Brand, ExpandConstant('{tmp}\HHubInstallerIcon.ico'),
      WizardForm.WelcomePage.Color, [64, 96, 128]);
    FinishedBrand := TBitmapImage.Create(WizardForm);
    FinishedBrand.Parent := WizardForm.FinishedPage;
    FinishedBrand.SetBounds((WizardForm.FinishedPage.ClientWidth - ScaleX(56)) div 2,
      ScaleY(24), ScaleX(56), ScaleY(56));
    FinishedBrand.Center := True;
    InitializeBitmapImageFromIcon(FinishedBrand, ExpandConstant('{tmp}\HHubInstallerIcon.ico'),
      WizardForm.FinishedPage.Color, [64, 96, 128]);
  end;
  Title := CenterLabel(WizardForm.WelcomePage, 'HHub', 88, 25);
  Title.Font.Style := [fsBold];
  CenterLabel(WizardForm.WelcomePage, 'Windows 外设管理', 124, 10);
  OptionsButton := TNewButton.Create(WizardForm);
  OptionsButton.Parent := WizardForm.WelcomePage;
  OptionsButton.Caption := '自定义选项';
  OptionsButton.SetBounds(WelcomeWidth - ScaleX(102), ScaleY(187), ScaleX(78), ScaleY(23));
  OptionsButton.OnClick := @ToggleInstallOptions;
  PawnIOChoice := OptionCheck('安装 PawnIO 硬件传感器驱动', 195, True);
  MouseChoice := OptionCheck('安装雷柏 VT3S MAX 鼠标插件', 217, False);
  ShortcutChoice := OptionCheck('创建桌面快捷方式', 239, False);

  InstallProgress := CreateOutputProgressPage('安装 HHub', '正在安装软件与选定组件');
  if not HighContrastActive then
  begin
    InstallProgress.Surface.Color := PageColor;
    InstallProgress.Msg1Label.Font.Color := ContentColor;
    InstallProgress.Msg2Label.Font.Color := AccentColor;
  end;
  ProgressTitle := CenterLabel(InstallProgress.Surface, '外设集中管理', 16, 22);
  ProgressTitle.Font.Style := [fsBold];
  ProgressDetail := CenterLabel(InstallProgress.Surface, '在同一个界面查看设备、配置与电量。', 60, 11);
  ProgressArtwork := TBitmapImage.Create(WizardForm);
  ProgressArtwork.Parent := InstallProgress.Surface;
  ProgressArtwork.Stretch := True;
  ProgressArtwork.SetBounds(ScaleX(33), ScaleY(102),
    InstallProgress.SurfaceWidth - ScaleX(66), ScaleY(96));
  InstallProgress.Msg1Label.Top := InstallProgress.SurfaceHeight - ScaleY(55);
  InstallProgress.Msg2Label.Top := InstallProgress.SurfaceHeight - ScaleY(36);
  InstallProgress.ProgressBar.Top := InstallProgress.SurfaceHeight - ScaleY(17);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  WizardForm.Bevel.Visible := False;
  WizardForm.Bevel1.Visible := False;
  WizardForm.CancelButton.Visible := not ((CurPageID = wpWelcome) or (CurPageID = wpFinished)
    or (CurPageID = wpInstalling) or (CurPageID = InstallProgress.ID));
  if CurPageID = wpWelcome then
  begin
    WizardForm.NextButton.Parent := WizardForm.WelcomePage;
    WizardForm.NextButton.SetBounds((WizardForm.WelcomePage.ClientWidth - ScaleX(112)) div 2,
      ScaleY(154), ScaleX(112), ScaleY(29));
    WizardForm.NextButton.Caption := '立即安装';
    WizardForm.ActiveControl := WizardForm.NextButton;
    SizeWelcomePage;
  end
  else if CurPageID = wpFinished then
  begin
    WizardForm.WizardBitmapImage2.Visible := False;
    WizardForm.FinishedHeadingLabel.SetBounds(0, ScaleY(84),
      WizardForm.FinishedPage.ClientWidth, ScaleY(46));
    WizardForm.FinishedHeadingLabel.Alignment := taCenter;
    WizardForm.FinishedHeadingLabel.Caption := '安装完成';
    WizardForm.FinishedLabel.SetBounds(0, ScaleY(135),
      WizardForm.FinishedPage.ClientWidth, ScaleY(37));
    WizardForm.FinishedLabel.Alignment := taCenter;
    WizardForm.FinishedLabel.Caption := 'HHub 已准备好。';
    WizardForm.NextButton.Parent := WizardForm.FinishedPage;
    WizardForm.NextButton.SetBounds((WizardForm.FinishedPage.ClientWidth - ScaleX(112)) div 2,
      ScaleY(185), ScaleX(112), ScaleY(29));
    WizardForm.NextButton.Caption := '完成安装';
    WizardForm.ActiveControl := WizardForm.NextButton;
    ResizeInstaller(WizardForm.OuterNotebook.Top + ScaleY(233));
  end
  else
  begin
    ResizeInstaller(NormalClientHeight);
    WizardForm.NextButton.Parent := WizardForm;
    WizardForm.NextButton.SetBounds(NextLeft, NextTop, NextWidth, NextHeight);
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := PageID = wpSelectTasks;
end;

procedure ApplyInstallOptions;
begin
  if WizardSilent then Exit;
  if PawnIOChoice.Checked then WizardSelectTasks('pawnio') else WizardSelectTasks('!pawnio');
  if MouseChoice.Checked then WizardSelectTasks('mouse') else WizardSelectTasks('!mouse');
  if ShortcutChoice.Checked then WizardSelectTasks('desktopicon') else WizardSelectTasks('!desktopicon');
end;

procedure RefreshInstallProgress(hWnd, Msg, EventID, Time: LongWord);
var
  Progress: AnsiString;
  Percent, Slide: Integer;
  Phase, ArtworkFile: String;
begin
  SlideTicks := SlideTicks + 1;
  Slide := (SlideTicks div 12) mod 3;
  ArtworkFile := ExpandConstant('{tmp}\hhub-slide-') + IntToStr(Slide) + '.bmp';
  if (Slide <> CurrentSlide) and FileExists(ArtworkFile) then
  begin
    CurrentSlide := Slide;
    ProgressArtwork.Bitmap.LoadFromFile(ArtworkFile);
  end;
  case Slide of
    0: begin
      ProgressTitle.Caption := '外设集中管理';
      ProgressDetail.Caption := '在同一个界面查看设备、配置与电量。';
    end;
    1: begin
      ProgressTitle.Caption := '实时系统监测';
      ProgressDetail.Caption := '查看 CPU、显卡、内存和网络状态。';
    end;
    2: begin
      ProgressTitle.Caption := '轻量原生托盘';
      ProgressDetail.Caption := '关闭主窗口后，仍能从托盘查看设备电量。';
    end;
  end;
  if not LoadStringFromFile(ExpandConstant('{tmp}\hhub-install-progress.txt'), Progress) then Exit;
  Percent := StrToIntDef(Trim(String(Progress)), 0);
  if (Percent < 1) or (Percent > 99) then Exit;
  if Percent < 38 then Phase := '正在准备运行环境'
  else if Percent < 70 then Phase := '正在安装 HHub 主体'
  else if Percent < 95 then Phase := '正在安装插件'
  else Phase := '正在完成安装';
  InstallProgress.SetProgress(Percent, 100);
  InstallProgress.SetText(Phase, IntToStr(Percent) + '%');
end;

procedure ShowInstallProgress;
begin
  InstallProgress.SetText('正在解压安装文件', '5%');
  InstallProgress.SetProgress(5, 100);
  InstallProgress.Show;
  SlideTicks := 0;
  CurrentSlide := -1;
  ProgressTimer := SetTimer(0, 0, 240, CreateCallback(@RefreshInstallProgress));
end;

procedure HideInstallProgress;
begin
  if ProgressTimer <> 0 then KillTimer(0, ProgressTimer);
  ProgressTimer := 0;
  InstallProgress.Hide;
end;
