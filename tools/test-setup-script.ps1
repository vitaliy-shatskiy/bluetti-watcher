<#
test-setup-script.ps1 - installer/setup.iss and tools/build-setup.ps1 as real silent runs (the switches winget uses),
around a stand-in BluettiWatcher.exe that records its arguments and answers as told. The Setup it compiles has the
product's name, for the real length of every line, and an AppId, a program folder, a data folder and a task name of its
own: it cannot meet an installed Bluetti Watcher. What it puts into the user's Apps list and Programs folder is removed
at the end, also after a failure.

  pwsh -NoProfile -File tools/test-setup-script.ps1 [-Iscc <ISCC.exe>]
  pwsh -NoProfile -File tools/test-setup-script.ps1 -Build <empty folder> [-Appearance light|dark]
                                                            only compiles that Setup, to click through by hand

By hand: set BW_STUB to <folder>\stub before starting it; answers.txt there holds lines "<arguments>|<exit code>|<error>".

Exit: 0 every case passed · 1 a case failed · 2 did not run (no Inno Setup 6.7).
#>
param([string] $Iscc, [string] $Build, [string] $Appearance = 'dynamic')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version 3.0

# Appends "<its folder>|<arguments>" to calls.txt, and the arguments to console.txt when it has a console window; an install that succeeds, with exit 6 too, copies itself to data\bin, as the real one does.
$stubSource = @'
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
[assembly: AssemblyTitle("Bluetti Watcher test stand-in")]
static class Stub
{
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();

    static int Main(string[] args)
    {
        string root = Environment.GetEnvironmentVariable("BW_STUB");
        string me = Assembly.GetExecutingAssembly().Location, line = string.Join(" ", args);
        File.AppendAllText(Path.Combine(root, "calls.txt"), Path.GetDirectoryName(me) + "|" + line + "\n");
        if (GetConsoleWindow() != IntPtr.Zero) File.AppendAllText(Path.Combine(root, "console.txt"), line + "\n");
        string answers = Path.Combine(root, "answers.txt"), wait = Path.Combine(root, "wait-ms.txt");
        if (File.Exists(wait)) Thread.Sleep(int.Parse(File.ReadAllText(wait)));
        string[] answer = File.Exists(answers) ? File.ReadAllLines(answers).Select(l => l.Split('|')).FirstOrDefault(a => a[0] == line) : null;
        int exit = answer == null ? 0 : int.Parse(answer[1]);
        if (answer != null)
        {
            Console.WriteLine("a step of the install");
            Console.Error.WriteLine("Bluetti Watcher: " + answer[2]);
            if (exit != 6) return exit;
        }
        string data = Path.Combine(root, "data"), bin = Path.Combine(data, "bin");
        if (args[0] == "--install")
        {
            Directory.CreateDirectory(bin);
            File.Copy(me, Path.Combine(bin, "BluettiWatcher.exe"), true);
            File.WriteAllText(Path.Combine(data, "config.json"), "{}");
            Console.WriteLine("Bluetti Watcher is running: http://127.0.0.1:18999/");
        }
        if (args[0] == "--uninstall")
        {
            if (Directory.Exists(bin)) Directory.Delete(bin, true);
            if (args.Contains("--delete-data") && Directory.Exists(data)) Directory.Delete(data, true);
        }
        return exit;
    }
}
'@
$builder = Join-Path $PSScriptRoot 'build-setup.ps1'
$version = '9.8.7'
$id = [guid]::NewGuid().ToString().ToUpperInvariant()
$appName = 'Bluetti Watcher'
$appFolder = "Bluetti Watcher Test $($id.Substring(0, 4))"
$entry = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$id}_is1"
$appDir = Join-Path $env:LOCALAPPDATA "Programs\$appFolder"
$silent = '/SP-', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'

# The folder of a release around the stand-in, and the Setup compiled from it: its path.
function New-TestSetup([string] $Root) {
    $pkg = Join-Path $Root 'pkg'
    $null = New-Item -ItemType Directory -Force -Path "$pkg\bin", "$pkg\tools", "$Root\stub"
    [IO.File]::WriteAllText("$Root\stub.cs", $stubSource)
    [IO.File]::WriteAllText("$pkg\LICENSE", 'test')
    [IO.File]::WriteAllText("$pkg\tools\a.ps1", '# test')
    $csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path -LiteralPath $csc)) { throw "no $csc" }
    $said = & $csc /nologo /target:exe "/out:$pkg\bin\BluettiWatcher.exe" "$Root\stub.cs" 2>&1
    if ($LASTEXITCODE -ne 0) { throw "the stand-in did not compile: $said" }
    $define = "AppGuid=$id;AppFolder=$appFolder;Appearance=$Appearance;DataDir=$Root\stub\data;TaskName=BluettiWatcherTest-$id;OpenWithExe"
    $said = & pwsh -NoProfile -NonInteractive -File $builder -Pkg $pkg -Version $version -Out $Root -Iscc $Iscc -Define $define
    if ($LASTEXITCODE -eq 2) { throw ($said -join "`n") }
    if ($LASTEXITCODE -ne 0) { $said | Write-Output; exit 1 }
    @($said)[-1]
}

$script:failed = 0
$script:passed = 0
function Expect([string] $Name, $Actual, $Wanted) {
    if ("$Actual" -ceq "$Wanted") { $script:passed++ } else { $script:failed++; Write-Output "FAIL  $Name -> '$Actual', expected '$Wanted'" }
}

# Runs a program that has no window and waits for it: its exit code. 60 s, then it is ended and the case fails.
function Invoke-Silent([string] $Exe, [string[]] $Arguments = $silent) {
    $p = Start-Process -FilePath $Exe -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    if (-not $p.WaitForExit(60000)) { $p.Kill($true); return 'did not end' }
    $p.ExitCode
}

# The arguments of every call since the last question, joined by ";"; Where = the folders the exe ran from.
function Read-Calls([switch] $Where) {
    $file = "$env:BW_STUB\calls.txt"
    if (-not (Test-Path -LiteralPath $file)) { return '' }
    $calls = @(Get-Content -LiteralPath $file | ForEach-Object { , ($_ -split '\|', 2) })
    if (-not $Where) { Remove-Item -LiteralPath $file }
    ($calls | ForEach-Object { $_[[int](-not $Where)] }) -join ';'
}

function Set-Answer([string] $Line) { [IO.File]::WriteAllText("$env:BW_STUB\answers.txt", $Line) }

# What a log says after $Mark, its lines joined by " / ".
function Read-LogText([string] $Log, [string] $Mark) {
    $text = [regex]::Match([IO.File]::ReadAllText($Log), "(?s)${Mark}: (.*?)\r?\n\d{4}-\d\d-\d\d ").Groups[1].Value
    @($text -split '\r?\n' | ForEach-Object Trim | Where-Object { $_ }) -join ' / '
}

# What a failed install tells the user, for the exe's last error line, from the log of a silent run.
function Read-Reason([string] $Language, [string] $Line) {
    Set-Answer "--install --unattended|1|$Line"
    $null = Invoke-Silent $setup ($silent + "/LANG=$Language" + "/LOG=$root\reason.log")
    Read-LogText "$root\reason.log" 'PrepareToInstall failed'
}

# The uninstaller ends a moment before its copy has removed the last file.
function Wait-Gone([string] $Path) {
    for ($i = 0; $i -lt 50 -and (Test-Path -LiteralPath $Path); $i++) { Start-Sleep -Milliseconds 100 }
    -not (Test-Path -LiteralPath $Path)
}

if ($args.Count) { Write-Output "test-setup-script: COULD NOT RUN: unknown argument $($args -join ' ')"; exit 2 }
if ($Build) {
    try { New-TestSetup ([IO.Path]::GetFullPath($Build, $PWD.ProviderPath)); exit 0 }
    catch { Write-Output "test-setup-script: COULD NOT RUN: $($_.Exception.Message)"; exit 2 }
}

$root = Join-Path ([IO.Path]::GetTempPath()) "bw-setup-test-$($id.Substring(0, 8))"
$stubBefore = $env:BW_STUB
try {
    $setup = New-TestSetup $root
    $env:BW_STUB = "$root\stub"
    $uninstaller = "$appDir\unins000.exe"
    # The exe Setup leaves beside its uninstaller, for the uninstall.
    $kept = "$appDir\BluettiWatcher.exe"
    $installedBin = "$root\stub\data\bin"
    $hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    Expect 'the .sha256 file' ([IO.File]::ReadAllText("$setup.sha256")) "$hash  bluetti-watcher-$version-setup.exe"

    # No Ukrainian line, and no line of the English reasons broken by hand, may need Windows to wrap it: the longest that fits its place at every scaling, in characters.
    # Reason_warning stands in the narrow column of the last page.
    $limits = [ordered]@{ '^en\.Reason_warning$' = 44; '^en\.' = 58; '^uk\.Reason_warning$' = 40; '^uk\.(WelcomeLabel1|FinishedHeadingLabel)$' = 22; '^uk\.(NewerInstalled|DeleteData)$' = 32; '.' = 45 }
    $texts = Get-Content -LiteralPath (Join-Path (Split-Path $PSScriptRoot -Parent) 'installer/setup.iss') | Where-Object { $_ -match '^(uk\.\w+|en\.(?:Reason_(?:needs_admin|other_user|timed_out|warning)|Remove_\w+|FilesMissing))=(.+)$' } | ForEach-Object { , @($Matches[1], $Matches[2]) }
    Expect 'texts found' ($texts.Count -gt 30) $true
    foreach ($text in $texts) {
        $limit = @($limits.GetEnumerator() | Where-Object { $text[0] -match $_.Key })[0].Value
        $long = $text[1] -creplace '\[name\]|\{#AppName\}|%1', $appName -creplace '\{#Version\}', '10.20.30' -split '%n' | Where-Object Length -gt $limit
        Expect "the lines of $($text[0]), at most $limit" ($long -join ' / ') ''
    }

    # Failures on a clean PC: an exit code, and nothing of ours left behind.
    Set-Answer '--install --unattended|1|the service did not answer'
    Expect 'a failed install: exit code' (Invoke-Silent $setup) 7
    Expect 'a failed install: calls' (Read-Calls) '--install --unattended'
    Expect 'a failed install: an entry' (Test-Path -LiteralPath $entry) $false
    Expect 'a failed install: a folder' (Test-Path -LiteralPath $appDir) $false
    Expect 'a failed install, /VERYSILENT alone: ends without a box' (Invoke-Silent $setup '/VERYSILENT') 1
    $null = Read-Calls
    Set-Answer '--install --unattended|5|version 9.9.9 is installed'
    Expect 'a silent downgrade: exit code' (Invoke-Silent $setup) 7
    Expect 'a silent downgrade: never forced' (Read-Calls) '--install --unattended'
    Expect 'a silent downgrade: an entry' (Test-Path -LiteralPath $entry) $false

    # Every code of the exe has a sentence of the wizard's own; a value after the colon stands below it, a long one broken.
    $failedUk = 'Встановлення не завершено.'
    $path = 'C:\Homes\Someone With A Long Name\AppData\Local\bluetti-watcher\bin\BluettiWatcher.exe'
    foreach ($case in @(
            , @('uk', '[busy] another install is at work', "$failedUk / Зараз триває інше встановлення, оновлення / або видалення $appName. / Зачекайте хвилину й спробуйте ще раз.")
            , @('uk', '[port-taken] port 18940 is taken by: nginx.exe', "$failedUk / Порт, потрібний $appName, / зайняла інша програма. / Закрийте її та спробуйте ще раз: / nginx.exe")
            , @('uk', '[disk-full] no space left', "$failedUk / На диску недостатньо вільного місця. / Звільніть місце й спробуйте ще раз.")
            , @('uk', '[no-answer] the new version did not start', "$failedUk / Нова версія не запустилася. / Якщо була інша версія, її повернуто. / Перезавантажте комп'ютер / і спробуйте ще раз.")
            , @('uk', "[file-held] a file is held: $path", "$failedUk / Файл $appName використовує / інша програма. Закрийте її або / перезавантажте комп'ютер / і спробуйте ще раз: / C:\Homes\Someone With A Long Name\AppData\Local\ / bluetti-watcher\bin\BluettiWatcher.exe")
            , @('uk', '[file-held] a file is held', "$failedUk / Файл $appName використовує / інша програма. Закрийте її або / перезавантажте комп'ютер / і спробуйте ще раз.")
            , @('uk', '[task-refused] access denied', "$failedUk / Windows не дозволила заплановане завдання / $appName. Попросіть адміністратора / дозволити такі завдання для вашого / облікового запису й спробуйте ще раз.")
            , @('uk', '[in-place] started from bin', "$failedUk / Програму встановлення запущено з теки, / у якій установлено $appName. / Скопіюйте її файл в іншу теку, наприклад / «Завантаження», і запустіть звідти.")
            , @('uk', '[downgrade] newer', "$failedUk / Уже встановлено новішу версію / $appName. Нічого не змінено.")
            , @('uk', '[needs-admin] made elevated', "$failedUk / Заплановане завдання $appName / може змінити лише адміністратор. / Закрийте програму встановлення, / клацніть її файл правою / кнопкою миші й виберіть / «Запуск від імені адміністратора». / Це потрібно лише один раз.")
            , @('uk', '[other-user] another account', "$failedUk / Програму встановлення запущено не від імені / того облікового запису, з якого / ви ввійшли у Windows. / Запустіть її без прав адміністратора / або спершу ввійдіть у Windows / з потрібного облікового запису.")
            , @('uk', '[timed-out] over 4 minutes', "$failedUk / Робота тривала надто довго, / тому її зупинено. / Спробуйте ще раз. Якщо не допоможе, / перезавантажте комп'ютер.")
            , @('en', '[needs-admin] made elevated', "The installation did not finish. / Only an administrator can change / the scheduled task of $appName. / Close Setup, right-click its file and choose / Run as administrator. Once is enough.")
            , @('en', '[other-user] another account', 'The installation did not finish. / Setup runs under another account / than the one signed in to Windows. / Start it without Run as administrator, / or sign in to that account first.')
            , @('en', '[timed-out] over 4 minutes', 'The installation did not finish. / It took too long and was stopped. / Try again. If that does not help, / restart the computer.')
            , @('uk', '[new-code] the moon is full', "$failedUk / Завадила неочікувана помилка. / Перезавантажте комп'ютер / і спробуйте ще раз. / Подробиці: / [new-code] the moon is full")
            , @('en', 'COULD NOT RUN: no code at all', 'The installation did not finish. / An unexpected error stopped it. / Restart the computer, then try again. / Details: / no code at all')
            , @('en', '[port-taken] port 18940 is taken by: nginx.exe', "The installation did not finish. / Another program uses the port that $appName needs. / Close that program, then try again: / nginx.exe"))) {
        Expect "the reason, $($case[0]), $($case[1])" (Read-Reason $case[0] $case[1]) $case[2]
    }
    $null = Read-Calls
    Set-Answer ''

    foreach ($case in 'clean', 'over itself') {
        Expect "install, ${case}: exit code" (Invoke-Silent $setup) 0
        Expect "install, ${case}: no page is opened" (Read-Calls) '--install --unattended'
        $apps = Get-ItemProperty -LiteralPath $entry
        Expect "install, ${case}: the entry" "$($apps.DisplayName)|$($apps.DisplayVersion)|$($apps.Publisher)" "$appName|$version|Bluetti Watcher"
        Expect "install, ${case}: files of Setup" ((Get-ChildItem -LiteralPath $appDir -Name) -join ' ') 'app.ico BluettiWatcher.exe unins000.dat unins000.exe'
        Expect "install, ${case}: the exe for the uninstall is the release's" $(if (Test-Path -LiteralPath $kept) { (Get-FileHash -LiteralPath $kept).Hash }) (Get-FileHash -LiteralPath "$root\pkg\bin\BluettiWatcher.exe").Hash
    }

    # Exit 6: installed and running, a later step failed. That is an installation, and what failed is said.
    $null = Invoke-Silent $uninstaller
    $null = Wait-Gone $appDir
    $null = Read-Calls
    foreach ($case in @(
            , @('en', "$appName is installed and running, / but one step failed. / To repeat that step, run Setup again. / Details: / the wake task was not registered / (access denied)")
            , @('uk', "$appName уже працює, / але один крок встановлення не вдався. / Щоб повторити його, запустіть / програму встановлення ще раз. / Подробиці: / the wake task was not registered / (access denied)"))) {
        Set-Answer "--install --unattended|6|[warning] $appName is installed and runs, but a later step failed: the wake task was not registered (access denied)"
        Expect "a warning, $($case[0]): exit code" (Invoke-Silent $setup ($silent + "/LANG=$($case[0])" + "/LOG=$root\warning.log")) 0
        Expect "a warning, $($case[0]): the text" (Read-LogText "$root\warning.log" 'Installed with a warning') $case[1]
        Expect "a warning, $($case[0]): the entry" (Test-Path -LiteralPath $entry) $true
    }
    $null = Read-Calls

    # The uninstall's own sentences; the last Setup was Ukrainian, so its uninstaller is.
    foreach ($case in @(
            , @(2, '[needs-admin] made elevated', "$appName не видалено. / Заплановане завдання $appName / може видалити лише адміністратор. / Клацніть файл програми встановлення / правою кнопкою миші, виберіть / «Запуск від імені адміністратора» / і встановіть $appName ще раз. / Потім повторіть видалення.")
            , @(2, '[other-user] another account', "$appName не видалено. / Видалення запущено не від імені того / облікового запису, з якого / ви ввійшли у Windows. / Увійдіть у запис, для якого встановлено / $appName, і видаліть програму там.")
            , @(1, '[timed-out] over 5 minutes', "$appName видалено не повністю. / Робота тривала надто довго, / тому її зупинено. / Спробуйте ще раз. Якщо не допоможе, / перезавантажте комп'ютер."))) {
        Set-Answer "--uninstall|$($case[0])|$($case[1])"
        $null = Invoke-Silent $uninstaller ($silent + "/LOG=$root\un.log")
        Expect "the uninstall's reason, $($case[1])" (Read-LogText "$root\un.log" 'Uninstall failed') $case[2]
    }
    $null = Read-Calls

    Set-Answer '--uninstall|1|the service did not stop'
    Expect 'a failed uninstall: not 0' ((Invoke-Silent $uninstaller) -ne 0) $true
    Expect 'a failed uninstall: the entry stays' (Test-Path -LiteralPath $entry) $true
    Expect 'a failed uninstall: the uninstaller stays' (Test-Path -LiteralPath $uninstaller) $true
    Set-Answer ''
    $null = Read-Calls

    Expect 'uninstall: exit code' (Invoke-Silent $uninstaller) 0
    Expect 'uninstall: not run from the folder it deletes' ((Read-Calls -Where).StartsWith("$root\stub\data", 'OrdinalIgnoreCase')) $false
    Expect 'uninstall: the data is kept' (Read-Calls) '--uninstall'
    Expect 'uninstall: config.json' (Test-Path -LiteralPath "$root\stub\data\config.json") $true
    Expect 'uninstall: the entry is gone' (Wait-Gone $entry) $true
    Expect 'uninstall: the folder is gone' (Wait-Gone $appDir) $true

    # Whatever is left of an installation, the exe beside the uninstaller removes it.
    foreach ($case in @(
            @{ Name = 'the data folder deleted by hand'; Do = { Remove-Item -LiteralPath "$root\stub\data" -Recurse -Force }; Calls = '--uninstall' }
            @{ Name = 'only the exe in bin gone'; Do = { [IO.File]::Move("$installedBin\BluettiWatcher.exe", "$installedBin\BluettiWatcherService.exe") }; Calls = '--uninstall' }
            @{ Name = 'an exe in bin that cannot uninstall'; Do = { [IO.File]::WriteAllText("$installedBin\BluettiWatcher.exe", '2.2.0') }; Calls = '--uninstall' }
            @{ Name = 'the exe beside the uninstaller gone'; Do = { [IO.File]::Delete($kept) }; Calls = '--uninstall' }
            @{ Name = 'no exe and no bin'; Do = { [IO.File]::Delete($kept); Remove-Item -LiteralPath $installedBin -Recurse -Force }; Calls = '' })) {
        $null = Invoke-Silent $setup
        $null = Read-Calls
        & $case.Do
        Expect "uninstall, $($case.Name): exit code" (Invoke-Silent $uninstaller) 0
        Expect "uninstall, $($case.Name): calls" (Read-Calls) $case.Calls
        Expect "uninstall, $($case.Name): bin" (Test-Path -LiteralPath $installedBin) $false
        Expect "uninstall, $($case.Name): the entry is gone" (Wait-Gone $entry) $true
        $null = Wait-Gone $appDir
    }
    $null = Invoke-Silent $setup ($silent + '/LANG=en')
    [IO.File]::Delete($kept)
    [IO.File]::Move("$installedBin\BluettiWatcher.exe", "$installedBin\BluettiWatcherService.exe")
    Expect 'uninstall, both exes gone and the service left: not 0' ((Invoke-Silent $uninstaller ($silent + "/LOG=$root\un.log")) -ne 0) $true
    Expect 'uninstall, both exes gone and the service left: the reason' (Read-LogText "$root\un.log" 'Uninstall failed') "$appName was not removed. / Some of its files are missing, so nothing was removed. / Install $appName again, then uninstall it."
    Expect 'uninstall, both exes gone and the service left: the entry stays' (Test-Path -LiteralPath $entry) $true

    # Setup sets no limit of its own: an exe that is ended, by its own limit or in the Task Manager, ends the wait.
    [IO.File]::WriteAllText("$env:BW_STUB\wait-ms.txt", '60000')
    $null = Read-Calls
    $waiting = Start-Process -FilePath $setup -ArgumentList $silent -WindowStyle Hidden -PassThru
    for ($i = 0; $i -lt 300 -and -not (Test-Path -LiteralPath "$env:BW_STUB\calls.txt"); $i++) { Start-Sleep -Milliseconds 100 }
    $exeFolder = Read-Calls -Where
    # By the folder's own name, which Setup makes for each run: TEMP can hold a short name (RUNNER~1) that Windows writes out.
    Get-Process -Name BluettiWatcher -ErrorAction Ignore | Where-Object { $exeFolder -and $_.Path -and (Split-Path (Split-Path $_.Path) -Leaf) -eq (Split-Path $exeFolder -Leaf) } | Stop-Process -Force
    Expect 'the exe is ended while Setup waits: exit code' $(if ($waiting.WaitForExit(20000)) { $waiting.ExitCode } else { $waiting.Kill($true); 'still waiting' }) 7
    [IO.File]::Delete("$env:BW_STUB\wait-ms.txt")

    # The stand-in notes every run that has a console window; started directly it has one (hidden here), from Setup never.
    $seen = "$root\stub\console.txt"
    Expect 'no console window' (Test-Path -LiteralPath $seen) $false
    $null = Invoke-Silent "$root\pkg\bin\BluettiWatcher.exe" '--control'
    Expect 'no console window: the check can see one' (Test-Path -LiteralPath $seen) $true

    $null = & pwsh -NoProfile -NonInteractive -File $builder -Pkg "$root\stub" -Version $version -Out $root -Iscc $Iscc
    Expect 'build-setup: a package without the exe' $LASTEXITCODE 1
    $null = & pwsh -NoProfile -NonInteractive -File $builder -Pkg "$root\pkg" -Version '1.2' -Out $root -Iscc $Iscc
    Expect 'build-setup: a version that is not X.Y.Z' $LASTEXITCODE 2
    $null = & pwsh -NoProfile -NonInteractive -File $builder -Pkg "$root\pkg" -Version $version -Out $root -Iscc $Iscc -Define 'AppGuid=x";DataDir='
    Expect 'build-setup: a script that does not compile' $LASTEXITCODE 1
    Expect 'build-setup: no Setup after a failure' (Test-Path -LiteralPath $setup) $false
}
# A failed case can break a later step: that run failed, it is not one that did not happen.
catch { Write-Output "test-setup-script: COULD NOT RUN: $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"; exit $(if ($script:failed) { 1 } else { 2 }) }
finally {
    $env:BW_STUB = $stubBefore
    foreach ($left in $entry, $appDir, $root) { if (Test-Path -LiteralPath $left) { Remove-Item -LiteralPath $left -Recurse -Force } }
}
Write-Output "test-setup-script: $script:passed passed, $script:failed failed"
exit $(if ($script:failed) { 1 } else { 0 })
