function OpenEvent(Access: Cardinal; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function GetWindowThreadProcessId(Window: HWND; var ProcessId: Cardinal): Cardinal;
  external 'GetWindowThreadProcessId@user32.dll stdcall';
function OpenProcess(Access: Cardinal; Inherit: Boolean; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function QueryFullProcessImageName(Process: THandle; Flags: Cardinal; Name: String; var Size: Cardinal): Boolean;
  external 'QueryFullProcessImageNameW@kernel32.dll stdcall';
function PostHhubClose(Window: HWND; Message: Cardinal; WParam, LParam: LongWord): Boolean;
  external 'PostMessageW@user32.dll stdcall';
function WaitForHhubProcess(Process: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function RmStartSession(var Session: Cardinal; Flags: Cardinal; Key: String): Cardinal;
  external 'RmStartSession@rstrtmgr.dll stdcall';
function RmRegisterResources(Session, Count: Cardinal; Files: TArrayOfString;
  ProcessCount, Processes, ServiceCount, Services: Cardinal): Cardinal;
  external 'RmRegisterResources@rstrtmgr.dll stdcall';
function RmGetList(Session: Cardinal; var Needed, Count: Cardinal;
  Processes: Cardinal; var RebootReasons: Cardinal): Cardinal;
  external 'RmGetList@rstrtmgr.dll stdcall';
function RmShutdown(Session, Flags, Callback: Cardinal): Cardinal;
  external 'RmShutdown@rstrtmgr.dll stdcall';
function RmEndSession(Session: Cardinal): Cardinal;
  external 'RmEndSession@rstrtmgr.dll stdcall';

function LegacyHhubPath(InstalledExecutable: String): String;
var
  Window: HWND;
  Process: THandle;
  ProcessId, Size: Cardinal;
  Path: String;
begin
  Result := InstalledExecutable;
  Window := FindWindowByWindowName('Hhub');
  if Window = 0 then Exit;
  if GetWindowThreadProcessId(Window, ProcessId) = 0 then Exit;
  Process := OpenProcess($1000, False, ProcessId);
  if Process = 0 then Exit;
  try
    Size := 32768;
    Path := StringOfChar(#0, Size);
    if QueryFullProcessImageName(Process, 0, Path, Size) then begin
      SetLength(Path, Size);
      if CompareText(ExtractFileName(Path), 'Hhub.App.exe') = 0 then Result := Path;
    end;
  finally
    CloseHandle(Process);
  end;
end;

function RequestUnifiedTrayExit(Executable: String): Boolean;
var
  Window: HWND;
  Process: THandle;
  ProcessId, Size: Cardinal;
  Path: String;
begin
  Result := False;
  Window := FindWindowByClassName('Hhub.Unified.Tray');
  if Window = 0 then Exit;
  if GetWindowThreadProcessId(Window, ProcessId) = 0 then Exit;
  Process := OpenProcess($101000, False, ProcessId);
  if Process = 0 then Exit;
  try
    Size := 32768;
    Path := StringOfChar(#0, Size);
    if not QueryFullProcessImageName(Process, 0, Path, Size) then Exit;
    SetLength(Path, Size);
    if CompareText(Path, Executable) <> 0 then Exit;
    Log('Requesting shutdown of the verified Hhub tray window.');
    if not PostHhubClose(Window, $0010, 0, 0) then Exit;
    Result := WaitForHhubProcess(Process, 15000) = 0;
    if not Result then Log('The Hhub tray did not finish closing in time.');
  finally
    CloseHandle(Process);
  end;
end;

function InstalledExecutableInUse(Executable: String; Shutdown: Boolean): Cardinal;
var
  Session, Needed, Count, Reasons: Cardinal;
  Key: String;
  Files: TArrayOfString;
begin
  Key := StringOfChar(#0, 33);
  Result := RmStartSession(Session, 0, Key);
  if Result <> 0 then Exit;
  try
    SetArrayLength(Files, 1);
    Files[0] := Executable;
    Result := RmRegisterResources(Session, 1, Files, 0, 0, 0, 0);
    if Result <> 0 then Exit;
    Needed := 0;
    Count := 0;
    Reasons := 0;
    Result := RmGetList(Session, Needed, Count, 0, Reasons);
    if Result = 234 then
    begin
      Log(Format('Restart Manager found %d running Hhub process(es).', [Needed]));
      if Shutdown then Result := RmShutdown(Session, 0, 0);
    end;
  finally
    RmEndSession(Session);
  end;
end;

function PrepareHhubShutdown(MutexName, Executable: String): String;
var
  Request: THandle;
  LegacyResult: Cardinal;
  Attempt: Integer;
  Requested: Boolean;
begin
  Result := '';
  Requested := False;
  Request := OpenEvent(2, False, MutexName + '.ExitForUpdate.v1');
  if Request <> 0 then begin
    try
      Log('Requesting Hhub shutdown for update.');
      Requested := SetEvent(Request);
    finally
      CloseHandle(Request);
    end;
    if not Requested then begin
      Result := '无法向 Hhub 发送关闭通知。请从托盘退出后重试。';
      Exit;
    end;
  end else begin
    if CheckForMutexes(MutexName) then Executable := LegacyHhubPath(Executable);
    if FileExists(Executable) then begin
      if RequestUnifiedTrayExit(Executable) then
      begin
        // The tray signals its services and plug-in workers as it closes.
        for Attempt := 1 to 40 do
        begin
          LegacyResult := InstalledExecutableInUse(Executable, False);
          if LegacyResult <> 234 then Break;
          Sleep(250);
        end;
      end;
      Log('Checking for any remaining installation processes through Restart Manager.');
      LegacyResult := InstalledExecutableInUse(Executable, True);
      if LegacyResult <> 0 then begin
        Log(Format('Restart Manager result: %d', [LegacyResult]));
        Result := '旧版 Hhub 未能正常关闭。请从托盘退出后重试。';
        Exit;
      end;
    end;
  end;
  if Requested then begin
    for Attempt := 1 to 300 do begin
      if not CheckForMutexes(MutexName) then Break;
      Sleep(200);
    end;
  end;
  if CheckForMutexes(MutexName) then
    Result := 'Hhub 尚未退出。请检查插件是否仍在运行，然后从托盘退出并重试。'
  else if Requested then
    Log('Hhub released the instance lease after shutdown.');
end;
