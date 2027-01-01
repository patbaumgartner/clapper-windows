; The Windows installer. The packaging workflow builds it from out/app and out/cli:
;
;   ISCC.exe /DVersion=0.3.0 /DLabel=v0.3.0 /DRid=win-x64 installer\clapper.iss
;
; It needs no administrator rights. ffmpeg and speech to text are downloaded by "clapper setup", so the
; addresses and checksums are in one place: src/Clapper.Core/Setup/ToolDownload.cs.

#ifndef Version
  #define Version "0.0.0"
#endif
#ifndef Label
  #define Label "dev"
#endif
#ifndef Rid
  #define Rid "win-x64"
#endif
#define Numbers Pos("-", Version) > 0 ? Copy(Version, 1, Pos("-", Version) - 1) : Version

[Setup]
AppId={{6E0B7C52-5B5B-4C5E-9C0B-5D6E2C1B7F31}
AppName=Clapper
AppVersion={#Version}
AppVerName=Clapper {#Version}
AppPublisher=Patrick Baumgartner
AppPublisherURL=https://patbaumgartner.com
AppContact=contact@patbaumgartner.com
AppSupportURL=https://github.com/patbaumgartner/clapper-windows/issues
VersionInfoVersion={#Numbers}
VersionInfoCompany=Patrick Baumgartner
VersionInfoCopyright=Copyright (c) 2026-2027 Patrick Baumgartner
DefaultDirName={autopf}\Clapper
PrivilegesRequired=lowest
#if Rid == "win-arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.17763
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
ChangesEnvironment=yes
WizardStyle=modern dynamic
WizardSmallImageFile=assets\icon\clapper-512.png
WizardImageFile=installer\side.png
SetupIconFile=src\Clapper.App\Assets\clapper.ico
UninstallDisplayIcon={app}\Clapper.App.exe
SourceDir=..
OutputDir=dist
OutputBaseFilename=clapper-setup-{#Label}-{#Rid}
Compression=lzma2
SolidCompression=yes

[Messages]
FinishedHeadingLabel=Clapper is ready
FinishedLabel=You find it in the Start menu. Name a project, press Record, and do your thing.
FinishedLabelNoIcons=You find it in the Start menu. Name a project, press Record, and do your thing.
ClickFinish=
WizardSelectTasks=Install Clapper
SelectTasksDesc=Recordings, your voice and everything else stay on this PC.
SelectTasksLabel2=Clapper uses two free tools. Setup downloads what you do not have yet. You can also do that later in the app.

[Tasks]
Name: ffmpeg; Description: "ffmpeg, to record and export (120 MB)"; GroupDescription: "Download:"
Name: speech; Description: "Speech to text, to find filler words and write captions. Runs on this PC (200 MB)"; GroupDescription: "Download:"
Name: path; Description: "Use clapper in the terminal"; GroupDescription: "Also:"
Name: desktop; Description: "Icon on the desktop"; GroupDescription: "Also:"; Flags: unchecked

[Files]
Source: "out\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "out\cli\*"; DestDir: "{app}\cli"; Excludes: "\runtime"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Clapper"; Filename: "{app}\Clapper.App.exe"
Name: "{autodesktop}\Clapper"; Filename: "{app}\Clapper.App.exe"; Tasks: desktop

[Registry]
Root: HKCU; Subkey: "Environment"; ValueType: expandsz; ValueName: "Path"; ValueData: "{code:PathWithClapper}"; Tasks: path; Check: IsNotInPath

[Run]
Filename: "{app}\Clapper.App.exe"; Description: "Start Clapper"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
; What setup downloaded. Recordings, settings and models the user added are elsewhere and stay.
Type: filesandordirs; Name: "{localappdata}\Clapper\tools"
Type: dirifempty; Name: "{localappdata}\Clapper"

[Code]
var
  DownloadPage: TOutputProgressWizardPage;
  DownloadFailed: Boolean;

function UserPath: String;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Result) then
    Result := '';
end;

function IsNotInPath: Boolean;
begin
  Result := Pos(';' + Uppercase(ExpandConstant('{app}\cli')) + ';', ';' + Uppercase(UserPath) + ';') = 0;
end;

// Keeps a semicolon at the end if there was one, so that uninstalling restores the exact text.
function PathWithClapper(Param: String): String;
begin
  Result := UserPath;
  if Result = '' then
    Result := ExpandConstant('{app}\cli')
  else if Result[Length(Result)] = ';' then
    Result := Result + ExpandConstant('{app}\cli') + ';'
  else
    Result := Result + ';' + ExpandConstant('{app}\cli');
end;

procedure SkipClick(Sender: TObject);
begin
  SaveStringToFile(ExpandConstant('{tmp}\stop'), '', False);
  TNewButton(Sender).Enabled := False;
end;

procedure InitializeWizard;
var
  Skip: TNewButton;
begin
  DownloadPage := CreateOutputProgressPage('Downloading', 'This takes a few minutes, depending on your connection.');
  Skip := TNewButton.Create(DownloadPage);
  Skip.Parent := DownloadPage.Surface;
  Skip.Caption := 'Skip';
  Skip.Width := ScaleX(90);
  Skip.Height := ScaleY(25);
  Skip.Top := DownloadPage.ProgressBar.Top + DownloadPage.ProgressBar.Height + ScaleY(16);
  Skip.OnClick := @SkipClick;
end;

// The last line of the file clapper setup writes to, for example "Downloading ffmpeg, 119 MB: 45%".
procedure ShowProgress(const Line: String);
var
  Colon: Integer;
begin
  Colon := Pos(': ', Line);
  if (Pos('Downloading ', Line) = 1) and (Colon > 0) then
  begin
    DownloadPage.SetText(Copy(Line, 1, Colon - 1), '');
    DownloadPage.SetProgress(StrToIntDef(Copy(Line, Colon + 2, Length(Line) - Colon - 2), 0), 100);
  end
  else
    DownloadPage.SetProgress(DownloadPage.ProgressBar.Position, 100); // keeps the window alive
end;

// Setup blocks its window while it waits for a program, and Skip would not work. So we do not wait: the
// program keeps its file open as long as it runs, and a file that can be renamed is a finished one.
function RunClapperSetup(const Parts: String): Boolean;
var
  Progress, Finished: String;
  Lines: TArrayOfString;
  I, Waited, ExitCode: Integer;
begin
  Result := False;
  Progress := ExpandConstant('{tmp}\progress');
  Finished := ExpandConstant('{tmp}\finished');
  if not Exec(ExpandConstant('{app}\cli\clapper.exe'), 'setup' + Parts + ' --installer "' + ExpandConstant('{tmp}') + '"',
    '', SW_HIDE, ewNoWait, ExitCode) then
    Exit;

  Waited := 0;
  while not RenameFile(Progress, Finished) do
  begin
    if not FileExists(Progress) then
    begin
      Waited := Waited + 1;
      if Waited > 600 then // a minute without a sign of life
        Exit;
    end
    else if LoadStringsFromLockedFile(Progress, Lines) and (GetArrayLength(Lines) > 0) then
      ShowProgress(Lines[GetArrayLength(Lines) - 1]);
    ShowProgress('');
    Sleep(100);
  end;

  if LoadStringsFromFile(Finished, Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do
    begin
      if Pos('Downloading ', Lines[I]) <> 1 then
        Log('clapper setup: ' + Lines[I]);
      Result := Lines[I] = 'done';
    end;
end;

procedure Download;
var
  Parts: String;
begin
  Parts := '';
  if WizardIsTaskSelected('ffmpeg') then
    Parts := Parts + ' ffmpeg';
  if WizardIsTaskSelected('speech') then
    Parts := Parts + ' whisper';
  if Parts = '' then
    Exit;

  DownloadPage.SetText('Connecting...', '');
  DownloadPage.SetProgress(0, 100);
  DownloadPage.Show;
  try
    DownloadFailed := not RunClapperSetup(Parts);
  finally
    DownloadPage.Hide;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    Download;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
  if (CurPageID = wpFinished) and DownloadFailed then
  begin
    WizardForm.FinishedHeadingLabel.Caption := 'Clapper is installed';
    WizardForm.FinishedLabel.Caption := 'Not everything was downloaded. Start Clapper and press Install at the top of the window to get the rest.';
  end;
end;

// Takes our folder out of the user's PATH and leaves everything else as it is.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Paths, Folder: String;
  At: Integer;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;
  Folder := ExpandConstant('{app}\cli');
  Paths := ';' + UserPath + ';';
  At := Pos(';' + Uppercase(Folder) + ';', Uppercase(Paths));
  if At = 0 then
    Exit;
  Delete(Paths, At, Length(Folder) + 1);
  Paths := Copy(Paths, 2, Length(Paths) - 2);
  RegWriteExpandStringValue(HKCU, 'Environment', 'Path', Paths);
end;
