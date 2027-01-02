; setup.iss - the Setup program of Bluetti Watcher (Inno Setup 6.7). Compile it with tools/build-setup.ps1.
;
; BluettiWatcher.exe does the work (--install, --uninstall). Setup unpacks the release to its temp folder, runs the exe
; from there before it changes anything of its own, and stops when the exe fails: no entry in Settings > Apps then.
; Setup itself installs its uninstaller, and beside it a copy of the exe that the uninstall runs: it is there when bin is not.
;
; Required:  /DPkg=<release folder> /DVersion=X.Y.Z
; For tests: /DAppGuid /DAppFolder /DDataDir /DTaskName give a build that cannot meet the real installation,
;            /DOpenWithExe makes the last page call the exe with --open <address> instead of opening a browser, and
;            /DAppearance=light or dark shows one look whatever Windows is set to.
; The images are drawn by docs/media/setup-images.mjs.

#ifndef Pkg
  #error Pkg is not set: compile with tools/build-setup.ps1
#endif
#ifndef Version
  #error Version is not set: compile with tools/build-setup.ps1
#endif
#ifndef AppGuid
  #define AppGuid "6E0B3C55-4B0E-4D0B-9C9B-2B7C1B7A5D21"
#endif
#ifndef AppName
  #define AppName "Bluetti Watcher"
#endif
#ifndef AppFolder
  #define AppFolder AppName
#endif
#ifndef Appearance
  #define Appearance "dynamic"
#endif
#ifndef DataDir
  #define DataDir "{localappdata}\bluetti-watcher"
#endif
#ifndef TaskName
  #define TaskName "BluettiWatcher"
#endif
#define ExeName "BluettiWatcher.exe"

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#Version}
AppPublisher=Bluetti Watcher
AppPublisherURL=https://github.com/vitaliy-shatskiy/bluetti-watcher
; Without the version: an update by the page's button changes the version of the entry, not its name.
UninstallDisplayName={#AppName}
; Beside the uninstaller, which an install leaves alone; it replaces the exe in bin.
UninstallDisplayIcon={app}\app.ico
VersionInfoVersion={#Version}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Only the uninstaller (unins000.*, app.ico, its exe) lives here. Not in the data folder: an install replaces its bin and
; --uninstall --delete-data deletes all of it, while the uninstaller is running.
DefaultDirName={userpf}\{#AppFolder}
DisableDirPage=yes
DisableProgramGroupPage=yes
; The welcome page carries the Install button; a ready page would only ask the same again.
DisableWelcomePage=no
DisableReadyPage=yes
; The exe stops and starts the service itself; Windows must not restart it in the middle of the swap.
CloseApplications=no
RestartApplications=no
; The language of Windows, every time.
ShowLanguageDialog=no
UsePreviousLanguage=no
; Light or dark, as Windows is set.
WizardStyle=modern {#Appearance}
SetupIconFile=app.ico
WizardImageFile=side-*.png
WizardSmallImageFile=small-*.png
; Without these two a dark Windows gets Inno Setup's own pictures.
WizardImageFileDynamicDark=side-*.png
WizardSmallImageFileDynamicDark=small-*.png
WizardSmallImageBackColor=none
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"

; A Ukrainian line ends where %n says, never by itself: with the UTF-8 system code page (65001) Windows wraps Cyrillic in
; the middle of a word. tools/test-setup-script.ps1 holds the lengths.
[Messages]
en.WelcomeLabel1=Install [name]
uk.WelcomeLabel1=Встановлення%n[name]
en.WelcomeLabel2=[name] shows the charge of your Bluetti station and lets this PC react when the mains power goes out.%n%nIt is installed for your account only and starts by itself when you sign in to Windows.
uk.WelcomeLabel2=[name] показує заряд вашої станції%nBluetti й допомагає комп'ютеру зреагувати,%nколи зникає світло.%n%nПрограма встановлюється лише для вашого%nоблікового запису й запускається сама,%nколи ви входите у Windows.
en.FinishedHeadingLabel=[name] is installed
uk.FinishedHeadingLabel=[name]%nвстановлено
en.FinishedLabelNoIcons=[name] is running. Its page is where you choose your station and see its charge.
uk.FinishedLabelNoIcons=[name] уже працює.%nНа сторінці програми ви вибираєте%nсвою станцію й бачите її заряд.
; The buttons speak for themselves, and the first one is named Install, not Next.
en.ClickNext=
uk.ClickNext=
en.ClickFinish=
uk.ClickFinish=
uk.ExitSetupMessage={#AppName} ще не встановлено.%n%nВийти з програми встановлення?
; Under the reason on the page of a failed install.
en.CannotContinue=Click Back to try again, or Cancel to exit.
uk.CannotContinue=Натисніть «Назад», щоб спробувати ще раз,%nабо «Скасувати» для виходу.
en.ConfirmUninstall=Remove %1 from this computer?
uk.ConfirmUninstall=Видалити %1 з комп'ютера?
uk.UninstallStatusLabel=Зачекайте, %1 видаляється.
uk.UninstalledAll=%1 видалено з комп'ютера.
uk.UninstalledMost=%1 видалено.%n%nДеякі файли залишилися:%nїх можна видалити вручну.

[CustomMessages]
en.OpenApp=Open {#AppName}
uk.OpenApp=Відкрити {#AppName}
en.Installing=Installing
uk.Installing=Встановлення
en.InstallingDetail=This usually takes less than a minute.
uk.InstallingDetail=Зазвичай це триває менше хвилини.
en.InstallingNow=Installing {#AppName} and starting it...
uk.InstallingNow=Встановлюємо й запускаємо {#AppName}...
en.Stopped=Installation stopped
uk.Stopped=Встановлення зупинено
en.InstallFailed=The installation did not finish.
uk.InstallFailed=Встановлення не завершено.
en.UninstallFailed={#AppName} was not removed completely.
uk.UninstallFailed={#AppName} видалено не повністю.
en.NotUninstalled={#AppName} was not removed.
uk.NotUninstalled={#AppName} не видалено.
en.NewerInstalled=A newer version of {#AppName} is already installed
uk.NewerInstalled=Уже встановлено новішу%nверсію {#AppName}
en.NewerQuestion=Replace it with version {#Version}?
uk.NewerQuestion=Замінити її на версію {#Version}?
en.NewerNo=No, keep the newer version
uk.NewerNo=Ні, залишити новішу версію
en.NewerYes=Yes, install version {#Version}
uk.NewerYes=Так, встановити версію {#Version}
en.DeleteData=Also delete the settings and the history?
uk.DeleteData=Видалити також%nналаштування та історію?
en.DeleteDataDetail=If you keep them, {#AppName} finds them again after a new installation.
uk.DeleteDataDetail=Якщо їх залишити, {#AppName}%nзнайде їх після нового встановлення.
en.DeleteDataNo=No, keep them
uk.DeleteDataNo=Ні, залишити
en.DeleteDataYes=Yes, delete them
uk.DeleteDataYes=Так, видалити
; One per code the exe puts before its last error line, "-" written as "_". What follows a colon there is shown below. A
; Remove_ text takes the place of the Reason_ one in the uninstaller.
en.Reason_busy=Another installation, update or removal of {#AppName} is still running.%nWait a minute, then try again.
uk.Reason_busy=Зараз триває інше встановлення, оновлення%nабо видалення {#AppName}.%nЗачекайте хвилину й спробуйте ще раз.
en.Reason_port_taken=Another program uses the port that {#AppName} needs.%nClose that program, then try again:
uk.Reason_port_taken=Порт, потрібний {#AppName},%nзайняла інша програма.%nЗакрийте її та спробуйте ще раз:
en.Reason_disk_full=There is not enough free space on the disk.%nFree some space, then try again.
uk.Reason_disk_full=На диску недостатньо вільного місця.%nЗвільніть місце й спробуйте ще раз.
en.Reason_no_answer=The new version did not start. If another version was installed, it is back.%nRestart the computer, then try again.
uk.Reason_no_answer=Нова версія не запустилася.%nЯкщо була інша версія, її повернуто.%nПерезавантажте комп'ютер%nі спробуйте ще раз.
en.Reason_file_held=Another program is using a file of {#AppName}.%nClose that program or restart the computer, then try again:
uk.Reason_file_held=Файл {#AppName} використовує%nінша програма. Закрийте її або%nперезавантажте комп'ютер%nі спробуйте ще раз:
en.Reason_task_refused=Windows did not allow the scheduled task of {#AppName}.%nAsk the administrator of this computer to allow scheduled tasks for your account, then try again.
uk.Reason_task_refused=Windows не дозволила заплановане завдання%n{#AppName}. Попросіть адміністратора%nдозволити такі завдання для вашого%nоблікового запису й спробуйте ще раз.
en.Reason_in_place=Setup was started from the folder {#AppName} is installed in.%nCopy the setup file to another folder, such as Downloads, and start it there.
uk.Reason_in_place=Програму встановлення запущено з теки,%nу якій установлено {#AppName}.%nСкопіюйте її файл в іншу теку, наприклад%n«Завантаження», і запустіть звідти.
en.Reason_downgrade=A newer version of {#AppName} is already installed. Nothing was changed.
uk.Reason_downgrade=Уже встановлено новішу версію%n{#AppName}. Нічого не змінено.
en.Reason_needs_admin=Only an administrator can change%nthe scheduled task of {#AppName}.%nClose Setup, right-click its file and choose%nRun as administrator. Once is enough.
uk.Reason_needs_admin=Заплановане завдання {#AppName}%nможе змінити лише адміністратор.%nЗакрийте програму встановлення,%nклацніть її файл правою%nкнопкою миші й виберіть%n«Запуск від імені адміністратора».%nЦе потрібно лише один раз.
en.Remove_needs_admin=Only an administrator can remove%nthe scheduled task of {#AppName}.%nRight-click the setup file, choose Run as administrator%nand install {#AppName} again.%nThen repeat the uninstall.
uk.Remove_needs_admin=Заплановане завдання {#AppName}%nможе видалити лише адміністратор.%nКлацніть файл програми встановлення%nправою кнопкою миші, виберіть%n«Запуск від імені адміністратора»%nі встановіть {#AppName} ще раз.%nПотім повторіть видалення.
en.Reason_other_user=Setup runs under another account%nthan the one signed in to Windows.%nStart it without Run as administrator,%nor sign in to that account first.
uk.Reason_other_user=Програму встановлення запущено не від імені%nтого облікового запису, з якого%nви ввійшли у Windows.%nЗапустіть її без прав адміністратора%nабо спершу ввійдіть у Windows%nз потрібного облікового запису.
en.Remove_other_user=The uninstall runs under another account%nthan the one signed in to Windows.%nSign in to the account {#AppName}%nis installed for and uninstall it there.
uk.Remove_other_user=Видалення запущено не від імені того%nоблікового запису, з якого%nви ввійшли у Windows.%nУвійдіть у запис, для якого встановлено%n{#AppName}, і видаліть програму там.
en.Reason_timed_out=It took too long and was stopped.%nTry again. If that does not help,%nrestart the computer.
uk.Reason_timed_out=Робота тривала надто довго,%nтому її зупинено.%nСпробуйте ще раз. Якщо не допоможе,%nперезавантажте комп'ютер.
; On the last page, whose column is narrower: the installation is done.
en.Reason_warning={#AppName} is installed and running,%nbut one step failed.%nTo repeat that step, run Setup again.%n%nDetails:
uk.Reason_warning={#AppName} уже працює,%nале один крок встановлення не вдався.%nЩоб повторити його, запустіть%nпрограму встановлення ще раз.%n%nПодробиці:
en.Reason_unknown=An unexpected error stopped it.%nRestart the computer, then try again.%n%nDetails:
uk.Reason_unknown=Завадила неочікувана помилка.%nПерезавантажте комп'ютер%nі спробуйте ще раз.%n%nПодробиці:
en.FilesMissing=Some of its files are missing, so nothing was removed.%nInstall {#AppName} again, then uninstall it.
uk.FilesMissing=Деяких файлів програми бракує,%nтому нічого не видалено.%nВстановіть {#AppName} ще раз,%nа потім видаліть.
en.ExitCode=exit code %1
uk.ExitCode=код завершення %1

[Files]
; Unpacked by [Code] to the temp folder only.
Source: "{#Pkg}\*"; DestDir: "{tmp}"; Flags: dontcopy recursesubdirs
Source: "app.ico"; DestDir: "{app}"; Flags: ignoreversion
; For the uninstall; stored once, as the same file above. A later --install, an update by the page too, renews it.
Source: "{#Pkg}\bin\{#ExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Run]
#ifdef OpenWithExe
Filename: "{tmp}\bin\{#ExeName}"; Parameters: "--open {code:PageAddress}"; Description: "{cm:OpenApp}"; Flags: postinstall nowait skipifsilent runhidden
#else
Filename: "{code:PageAddress}"; Description: "{cm:OpenApp}"; Flags: postinstall shellexec nowait skipifsilent
#endif

[Code]
const
  { InstallExit, also of --uninstall: nothing was changed. }
  ExitCouldNotRun = 2;
  { InstallExit.DowngradeRefused }
  ExitDowngradeRefused = 5;
  { Installed and running, but a later step failed: the last error line names it. }
  ExitWithWarning = 6;
  DefaultPort = '18940';
  PageStart = 'http://127.0.0.1:';
  { The codes with a Reason_ text. }
  Reasons = '|busy|port-taken|disk-full|no-answer|file-held|task-refused|in-place|downgrade|needs-admin|other-user|timed-out|warning|';
  { Those with a Remove_ text too. }
  OwnInUninstall = '|needs-admin|other-user|';
  { Characters in a line of a text of unknown length: a message, and the narrower last page. }
  WideLine = 50;
  NarrowLine = 40;
  NewLine = #13#10;

var
  { The port the exe named in its output; '' when it named none. }
  PrintedPort: String;
  { The exe's install failed or was refused. }
  Stopped: Boolean;
  { What the last page says of an installation with a step that failed; '' when all went well. }
  Warning: String;
  DeleteData: Boolean;

{ The digits of S from Start on. }
function DigitsAt(const S: String; Start: Integer): String;
begin
  Result := '';
  while (Start <= Length(S)) and (S[Start] >= '0') and (S[Start] <= '9') do begin
    Result := Result + S[Start];
    Start := Start + 1;
  end;
end;

{ The digits that follow Mark in S; '' without them. }
function NumberAfter(const Mark, S: String): String;
var
  At: Integer;
begin
  Result := '';
  At := Pos(Mark, S);
  if At > 0 then
    Result := DigitsAt(S, At + Length(Mark));
end;

{ S without Prefix at its start. }
function WithoutPrefix(const Prefix, S: String): String;
begin
  Result := S;
  if Pos(Prefix, S) = 1 then
    Delete(Result, 1, Length(Prefix));
end;

{ The last line of Lines that says something, without what the exe writes before its errors. }
function LastLine(const Lines: TArrayOfString): String;
var
  I: Integer;
begin
  Result := '';
  for I := GetArrayLength(Lines) - 1 downto 0 do
    if Trim(Lines[I]) <> '' then begin
      Result := WithoutPrefix('COULD NOT RUN: ', WithoutPrefix('Bluetti Watcher: ', Trim(Lines[I])));
      Exit;
    end;
end;

{ A text of unknown length on lines of its own, broken after a space or a backslash: Windows cuts off a long path. }
function Wrapped(const Text: String; Width: Integer): String;
var
  Rest: String;
  I, At: Integer;
begin
  Result := '';
  Rest := Text;
  while Length(Rest) > Width do begin
    At := Width;
    for I := 1 to Width do
      if (Rest[I] = ' ') or (Rest[I] = '\') then
        At := I;
    Result := Result + Copy(Rest, 1, At) + NewLine;
    Delete(Rest, 1, At);
  end;
  Result := Result + Rest;
end;

{ What an error line says after its last colon; all of it without one. }
function DetailOf(const Line: String): String;
begin
  Result := Line;
  while Pos(': ', Result) > 0 do
    Delete(Result, 1, Pos(': ', Result) + 1);
end;

{ What to tell the user for the exe's last error line, "[code] English sentence: value". The sentence is ours, in the
  user's language, with the value below it; a line with no code we know is itself the detail of a general sentence. }
function ReasonText(const Line: String): String;
var
  Code, Value: String;
  At: Integer;
begin
  At := Pos(']', Line);
  if (Copy(Line, 1, 1) = '[') and (At > 2) then
    Code := Copy(Line, 2, At - 2);
  if (Code = '') or (Pos('|' + Code + '|', Reasons) = 0) then begin
    Result := CustomMessage('Reason_unknown') + NewLine + Wrapped(Line, WideLine);
    Exit;
  end;
  if IsUninstaller and (Pos('|' + Code + '|', OwnInUninstall) > 0) then
    Result := 'Remove_'
  else
    Result := 'Reason_';
  StringChangeEx(Code, '-', '_', True);
  Result := CustomMessage(Result + Code);
  Value := DetailOf(Line);
  if Value <> Line then
    Result := Result + NewLine + NewLine + Wrapped(Value, WideLine)
  else if Result[Length(Result)] = ':' then
    Result[Length(Result)] := '.';
end;

{ The text of the last page for the last error line of an installation with ExitWithWarning. }
function WarningText(const Line: String): String;
var
  Detail: String;
begin
  Detail := DetailOf(Line);
  { The page must keep room for its checkbox. }
  if Length(Detail) > 240 then
    Detail := Copy(Detail, 1, 237) + '...';
  Result := CustomMessage('Reason_warning') + NewLine + Wrapped(Detail, NarrowLine);
end;

{ Runs the exe without a window and waits. 0 when it did its work; otherwise Reason is its last error line, for ReasonText.
  The wait has no limit here, the exe ends itself. }
function RunExe(const Exe, Params: String; var Reason: String): Integer;
var
  Output: TExecOutput;
  I: Integer;
begin
  Reason := '';
  Log('Running ' + Exe + ' ' + Params);
  try
    if not ExecAndCaptureOutput(Exe, Params, ExtractFileDir(Exe), SW_SHOWNORMAL, ewWaitUntilTerminated, Result, Output) then begin
      { It did not start: Result is the error of Windows. }
      Reason := SysErrorMessage(Result);
      Result := -1;
    end;
  except
    Reason := GetExceptionMessage;
    Result := -1;
  end;
  for I := 0 to GetArrayLength(Output.StdOut) - 1 do begin
    Log('  ' + Output.StdOut[I]);
    if PrintedPort = '' then
      PrintedPort := NumberAfter(PageStart, Output.StdOut[I]);
  end;
  for I := 0 to GetArrayLength(Output.StdErr) - 1 do
    Log('  ' + Output.StdErr[I]);
  Log('Exit code ' + IntToStr(Result));
  if Result = 0 then
    Exit;
  if Reason = '' then
    Reason := LastLine(Output.StdErr);
  if Reason = '' then
    Reason := LastLine(Output.StdOut);
  if Reason = '' then
    Reason := FmtMessage(CustomMessage('ExitCode'), [IntToStr(Result)]);
end;

{ A question whose default is No: a task dialog's default is its first button, so No comes first and has the code of Yes. }
function AskDefaultNo(const Question, Detail, NoLabel, YesLabel: String): Boolean;
begin
  Result := TaskDialogMsgBox(Question, Detail, mbConfirmation, MB_YESNO, [NoLabel, YesLabel], 0) = IDNO;
end;

{ The port in the arguments of the logon task; '' when there is no such task or it names none. }
function TaskPort: String;
var
  Service: Variant;
begin
  Result := '';
  try
    Service := CreateOleObject('Schedule.Service');
    Service.Connect;
    Result := NumberAfter('--port ', Service.GetFolder('\').GetTask('{#TaskName}').Definition.Actions.Item(1).Arguments);
  except
    Log('No port from the logon task: ' + GetExceptionMessage);
  end;
end;

function PageAddress(Param: String): String;
var
  Port: String;
begin
  Port := TaskPort;
  if Port = '' then
    Port := PrintedPort;
  if Port = '' then
    Port := DefaultPort;
  Result := PageStart + Port + '/';
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and (Warning <> '') then begin
    WizardForm.FinishedLabel.Caption := Warning + NewLine;
    WizardForm.IncTopDecHeight(WizardForm.RunList, WizardForm.AdjustLabelHeight(WizardForm.FinishedLabel));
  end;
  { Setup names the button Install on its ready page only. }
  if CurPageID = wpWelcome then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
  { Shown again with the reason after a failure; its own title says that Setup is still preparing. }
  if (CurPageID = wpPreparing) and Stopped then begin
    WizardForm.PageNameLabel.Caption := CustomMessage('Stopped');
    WizardForm.PageDescriptionLabel.Caption := '';
  end;
end;

{ Runs the exe's install; '' when it is done, otherwise the text Setup stops with. }
function Install: String;
var
  Exe, Params, Reason: String;
  Code: Integer;
begin
  Result := '';
  Warning := '';
  Exe := ExpandConstant('{tmp}\bin\{#ExeName}');
  Params := '--install';
  if WizardSilent then
    Params := Params + ' --unattended';
  ExtractTemporaryFiles('*');
  Code := RunExe(Exe, Params, Reason);
  if Code = ExitDowngradeRefused then begin
    if WizardSilent or not AskDefaultNo(CustomMessage('NewerInstalled'), CustomMessage('NewerQuestion'),
        CustomMessage('NewerNo'), CustomMessage('NewerYes')) then begin
      Result := CustomMessage('Reason_downgrade');
      Exit;
    end;
    Code := RunExe(Exe, Params + ' --allow-downgrade', Reason);
  end;
  if Code = ExitWithWarning then begin
    Warning := WarningText(Reason);
    Log('Installed with a warning: ' + Warning);
  end else if Code <> 0 then
    Result := CustomMessage('InstallFailed') + NewLine + NewLine + ReasonText(Reason);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Page: TOutputMarqueeProgressWizardPage;
begin
  Page := CreateOutputMarqueeProgressPage(CustomMessage('Installing'), CustomMessage('InstallingDetail'));
  Page.SetText(CustomMessage('InstallingNow'), '');
  Page.Show;
  try
    Page.Animate;
    Result := Install;
  finally
    Page.Hide;
  end;
  Stopped := Result <> '';
  { A returned text ends Setup with exit code 7. A silent run shows it in a box that waits for a click, unless it was
    started with /SUPPRESSMSGBOXES: then end without the box, with exit code 1. }
  if Stopped and WizardSilent and (Pos('/SUPPRESSMSGBOXES', Uppercase(GetCmdTail)) = 0) then begin
    Log(Result);
    Abort;
  end;
end;

{ The exe to uninstall with: the one beside this uninstaller. Without it the installed one, or the previous one after an
  install cut in the middle of its swap; '' when there is none. }
function ExeForUninstall: String;
begin
  Result := ExpandConstant('{app}\{#ExeName}');
  if not FileExists(Result) then
    Result := ExpandConstant('{#DataDir}\bin\{#ExeName}');
  if not FileExists(Result) then
    Result := ExpandConstant('{#DataDir}\bin.old\{#ExeName}');
  if not FileExists(Result) then
    Result := '';
end;

{ The exe's uninstall, run from the temp folder of this uninstaller: the exe deletes the folder it was installed in. }
procedure Uninstall;
var
  Source, Exe, Params, Reason: String;
  Code: Integer;
begin
  Code := ExitCouldNotRun;
  Source := ExeForUninstall;
  Exe := ExpandConstant('{tmp}\{#ExeName}');
  Params := '--uninstall';
  if DeleteData then
    Params := Params + ' --delete-data';
  if Source = '' then begin
    if not DirExists(ExpandConstant('{#DataDir}\bin')) and not DirExists(ExpandConstant('{#DataDir}\bin.old')) then begin
      { Deleted by hand: nothing is installed, and the entry in Settings > Apps must not stay for ever. }
      Log('Nothing is installed: only the entry is removed.');
      Exit;
    end;
    { A service may still run from there: to take the entry away would hide that. }
    Reason := CustomMessage('FilesMissing');
  end else if CopyFile(Source, Exe, False) then begin
    Code := RunExe(Exe, Params, Reason);
    if Code = 0 then
      Exit;
    Reason := ReasonText(Reason);
  end else
    Reason := ReasonText(Source);
  if Code = ExitCouldNotRun then
    Reason := CustomMessage('NotUninstalled') + NewLine + NewLine + Reason
  else
    Reason := CustomMessage('UninstallFailed') + NewLine + NewLine + Reason;
  Log('Uninstall failed: ' + Reason);
  if not UninstallSilent then
    MsgBox(Reason, mbError, MB_OK);
  { Before anything of ours is removed: the entry stays for another try, and the exit code is not 0. }
  Abort;
end;

procedure InitializeUninstallProgressForm;
begin
  { Our icon in the corner, as in Setup, in place of the red arrow of Inno Setup. }
  InitializeBitmapImageFromIcon(UninstallProgressForm.WizardSmallBitmapImage, ExpandConstant('{app}\app.ico'), clNone, [32, 48, 64]);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  { After "are you sure", before the progress window. }
  if (CurUninstallStep = usAppMutexCheck) and not UninstallSilent and (ExeForUninstall <> '') then
    DeleteData := AskDefaultNo(CustomMessage('DeleteData'), CustomMessage('DeleteDataDetail'),
      CustomMessage('DeleteDataNo'), CustomMessage('DeleteDataYes'));
  if CurUninstallStep = usUninstall then
    Uninstall;
end;
