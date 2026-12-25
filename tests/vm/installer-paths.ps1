# Installs, updates and uninstalls the setup silently and checks what stays behind: a changed folder, a foreign Start
# menu shortcut, an uninstall with another account. Test VM only, never on a PC in use.
#
# Put into %USERPROFILE%\shutdown-rig before the run:
#   setup.exe        the build under test
#   setup-old.exe    the previous build, for the update over its uninstaller
#   setup-other.exe  the build under test compiled with ISCC /DTestOtherAccount, which treats the signed-in user as
#                    another account (a real second account is not created)
# Run elevated (a remote shell of an administrator); everything a user would do runs on the desktop with the standard
# token through a scheduled task. Takes several minutes.
param([string]$Work = (Join-Path $env:USERPROFILE 'shutdown-rig'), [string]$Only = '')

$ErrorActionPreference = 'Stop'
$AppKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{03870C1B-3769-4707-8325-757EFA963233}_is1'
$Setup = Join-Path $Work 'setup.exe'
$OldSetup = Join-Path $Work 'setup-old.exe'
$OtherSetup = Join-Path $Work 'setup-other.exe'
$A = Join-Path $Work 'A'
$B = Join-Path $Work 'B'
$MachineRoot = Join-Path $env:ProgramFiles 'ShutdownRig'
$StartMenu = [Environment]::GetFolderPath('Programs')
$CommonStartMenu = [Environment]::GetFolderPath('CommonPrograms')
$Link = Join-Path $StartMenu 'Shutdown.lnk'
$OldLink = Join-Path $StartMenu 'Shutdown\Shutdown.lnk'
$Desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Shutdown.lnk'
$CommonLink = Join-Path $CommonStartMenu 'Shutdown.lnk'
$CommonDesktop = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'Shutdown.lnk'
$Data = Join-Path $env:APPDATA 'Shutdown'
$Settings = Join-Path $Data 'Shutdown.settings.json'
$Foreign = Join-Path $env:SystemRoot 'System32\shutdown.exe'
$Task = 'ShutdownInstallerRig'
$Log = Join-Path $Work 'step.log'
$script:Failed = 0
$script:Passed = 0

function Check($Condition, [string]$What) {
    if ($Condition) { $script:Passed++; "  pass  $What" }
    else { $script:Failed++; "  FAIL  $What" }
}

# Runs PowerShell code on the signed-in desktop with the standard user token and waits for it.
function Invoke-User([string]$Code, [int]$Seconds = 180) {
    $step = Join-Path $Work 'step.ps1'
    $done = Join-Path $Work 'step.done'
    Remove-Item $done -ErrorAction SilentlyContinue
    $body = "`$ErrorActionPreference = 'Stop'`r`ntry {`r`n$Code`r`n} catch { `$result = 'error: ' + `$_ }`r`n" +
        "Set-Content -LiteralPath '$done' -Value `$result -Encoding UTF8`r`n"
    Set-Content -LiteralPath $step -Value $body -Encoding UTF8
    Start-ScheduledTask -TaskName $Task
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path $done) -or (Get-ScheduledTask -TaskName $Task).State -eq 'Running') {
        if ($watch.Elapsed.TotalSeconds -gt $Seconds) {
            Stop-ScheduledTask -TaskName $Task
            throw "Desktop step did not finish within $Seconds s."
        }
        Start-Sleep -Milliseconds 300
    }
    $value = @(Get-Content -LiteralPath $done -Encoding UTF8)
    if ("$value" -like 'error: *') { throw "Desktop step failed: $value" }
    $value
}

# Exit code of a program run by the signed-in user.
function Invoke-AsUser([string]$Exe, [string]$Arguments) {
    [int]@(Invoke-User ("`$p = Start-Process -FilePath '$Exe' -ArgumentList '$Arguments' -PassThru`r`n" +
        "`$null = `$p.Handle`r`n`$p.WaitForExit()`r`n`$result = `$p.ExitCode"))[0]
}

# Exit code of a program run with the rig's own administrator token.
function Invoke-Admin([string]$Exe, [string]$Arguments) {
    $p = Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru
    $null = $p.Handle
    if (!$p.WaitForExit(180000)) { throw "$Exe did not finish." }
    $p.ExitCode
}

$Quiet = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'

function Install([string]$Folder, [string]$Exe = $Setup) {
    Invoke-AsUser $Exe "$Quiet /CURRENTUSER /DIR=`"$Folder`" /LOG=`"$Log`""
}

function Uninstall([string]$Folder) {
    $code = Invoke-AsUser (Join-Path $Folder 'unins000.exe') "$Quiet /LOG=`"$Log`""
    # The last file of the uninstaller goes shortly after its process has ended.
    Wait-Gone (Join-Path $Folder 'unins000.exe')
    $code
}

function Wait-Gone([string]$Path) {
    for ($i = 0; $i -lt 50 -and (Test-Path -LiteralPath $Path); $i++) { Start-Sleep -Milliseconds 200 }
}

function Entry([string]$Hive = 'HKCU') {
    Get-ItemProperty -Path "${Hive}:\$AppKey" -ErrorAction SilentlyContinue
}

# The entry's command is the quoted uninstaller, with a switch behind it.
function Uninstaller($Entry) { $Entry.UninstallString -replace '^"([^"]+)".*$', '$1' }

function Target([string]$Path) {
    if (!(Test-Path -LiteralPath $Path)) { return '' }
    (New-Object -ComObject WScript.Shell).CreateShortcut($Path).TargetPath
}

function New-Link([string]$Path, [string]$To) {
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    Remove-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($Path)
    $shortcut.TargetPath = $To
    if ($To -eq $Foreign) { $shortcut.Arguments = '/s /t 600' }
    $shortcut.Save()
    (Get-FileHash -LiteralPath $Path).Hash
}

function Same([string]$Path, [string]$Hash) {
    (Test-Path -LiteralPath $Path) -and (Get-FileHash -LiteralPath $Path).Hash -eq $Hash
}

function Exe([string]$Folder) { Join-Path $Folder 'Shutdown.exe' }

# Nothing of the program is left in the folder or in Windows.
function Check-Removed([string]$Folder, [string]$What) {
    Check (!(Test-Path (Exe $Folder))) "$What`: Shutdown.exe gone"
    Check (!(Test-Path (Join-Path $Folder 'unins000.exe'))) "$What`: uninstaller gone"
}

function Check-NothingLeft([string]$Folder, [string]$What) {
    Check-Removed $Folder $What
    Check ($null -eq (Entry)) "$What`: no uninstall entry"
    Check (!(Test-Path $Link)) "$What`: no Start menu link"
    Check (!(Test-Path $Desktop)) "$What`: no desktop link"
}

function Check-Installed([string]$Folder, [string]$What) {
    Check (Test-Path (Exe $Folder)) "$What`: Shutdown.exe in $Folder"
    $entry = Entry
    Check ($entry -and $entry.InstallLocation.TrimEnd('\') -eq $Folder) "$What`: entry names $Folder"
    Check ($entry -and (Uninstaller $entry) -eq (Join-Path $Folder 'unins000.exe')) "$What`: entry uninstalls from $Folder"
}

function Runners {
    @(Get-CimInstance Win32_Process -Filter "Name='Shutdown.exe'" | Where-Object { $_.CommandLine -like '*--runner*' })
}

# A hibernate schedule eight hours ahead with its background process, as the app leaves it.
function Start-Schedule([string]$Folder) {
    $query = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27] and EventData[Data[@Name='BootType']!=2]]"
    $boot = (Get-WinEvent -LogName System -FilterXPath $query -MaxEvents 1).RecordId
    $up = [long]((Get-Date) - (Get-CimInstance Win32_OperatingSystem).LastBootUpTime).TotalMilliseconds
    New-Item -ItemType Directory -Force $Data | Out-Null
    $json = "{`"Version`":1,`"PendingAction`":`"Hibernate`",`"PendingDue`":$($up + 28800000),`"PendingBoot`":`"boot:$boot`"}"
    [IO.File]::WriteAllText($Settings, $json)
    Invoke-User "Start-Process -FilePath '$(Exe $Folder)' -ArgumentList '--runner' -WindowStyle Hidden`r`nStart-Sleep 2`r`n`$result = 'ok'" | Out-Null
}

function Stop-Ours {
    # An uninstall a failed step left waiting at a question.
    Get-Process | Where-Object { $_.Name -like '_unins*' -or $_.Name -eq 'unins000' } | Stop-Process -Force -ErrorAction SilentlyContinue

    Get-CimInstance Win32_Process -Filter "Name='Shutdown.exe'" |
        Where-Object { $_.ExecutablePath -and ($_.ExecutablePath.StartsWith($Work) -or $_.ExecutablePath.StartsWith($MachineRoot)) } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}

# Back to a machine without the program, whatever a failed scenario left.
function Reset-Machine {
    Stop-Ours
    Start-Sleep -Milliseconds 500
    foreach ($hive in 'HKCU', 'HKLM') {
        $entry = Entry $hive
        if ($entry) {
            $uninstaller = Uninstaller $entry
            if (Test-Path $uninstaller) {
                if ($hive -eq 'HKCU') { Invoke-AsUser $uninstaller $Quiet | Out-Null }
                else { Invoke-Admin $uninstaller $Quiet | Out-Null }
                Wait-Gone $uninstaller
            }
            Remove-Item "${hive}:\$AppKey" -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    foreach ($path in $Link, $OldLink, $Desktop, $CommonLink, $CommonDesktop, $A, $B, $MachineRoot, $Settings) {
        Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath (Join-Path $StartMenu 'Shutdown') -ErrorAction SilentlyContinue
}

# Clicks through an uninstall the way a user does and returns every question it showed.
function Invoke-Uninstall([string]$Folder, [string]$Notice, [string]$Arguments = '') {
    $code = @'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -Namespace Rig -Name Native -MemberDefinition '[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l); [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr window, int index);'
$ui = [Windows.Automation.AutomationElement]
$list = "/LOG=`"__LOG__`" __ARGS__".Trim()
Start-Process -FilePath '__UNINSTALLER__' -ArgumentList $list
$result = @()
$watch = [Diagnostics.Stopwatch]::StartNew()
$seen = $false
while ($watch.Elapsed.TotalSeconds -lt 90) {
    Start-Sleep -Milliseconds 400
    $ids = @(Get-Process | Where-Object { $_.Name -like '_iu*' -or $_.Name -like '_unins*' -or $_.Name -like 'unins*' } | ForEach-Object { $_.Id })
    if (!$ids) { if ($seen) { break }; continue }
    $seen = $true
    foreach ($window in $ui::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
        if ($ids -notcontains $window.Current.ProcessId) { continue }
        $all = @($window.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition))
        $buttons = @{}
        foreach ($element in $all) {
            if ($element.Current.ClassName -ne 'Button') { continue }
            if ($element.Current.AutomationId -match '^(CommandButton_)?([1267])$') { $buttons[$Matches[2]] = $element }
        }
        if ($buttons.Count -eq 0) { continue }
        $text = (@($window.Current.Name) + @($all | ForEach-Object { $_.Current.Name })) -join ' ' -replace '\s+', ' '
        if ($text -match 'anderen Konto|different account') {
            # The button Enter presses carries the style BS_DEFPUSHBUTTON.
            $focus = @($buttons.Keys | Where-Object { ([Rig.Native]::GetWindowLong([IntPtr]$buttons[$_].Current.NativeWindowHandle, -16) -band 15) -eq 1 }) -join '+'
            $result += "notice default=$focus"
            $press = if ('__NOTICE__' -eq 'yes') { '6' } else { '7' }
        }
        elseif ($text -match 'Einstellungen und Protokolle|settings and logs') { $result += 'keep-data'; $press = '7' }
        elseif ($buttons.ContainsKey('6')) { $result += 'confirm'; $press = '6' }
        else { $result += 'done'; $press = if ($buttons.ContainsKey('1')) { '1' } else { '2' } }
        # BM_CLICK: these windows offer no click of their own to a program without the desktop's providers.
        [Rig.Native]::PostMessage([IntPtr]$buttons[$press].Current.NativeWindowHandle, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
        Start-Sleep -Milliseconds 800
        break
    }
}
'@
    $code = $code.Replace('__LOG__', $Log).Replace('__ARGS__', $Arguments).Replace('__NOTICE__', $Notice)
    $code = $code.Replace('__UNINSTALLER__', (Join-Path $Folder 'unins000.exe'))
    Invoke-User $code
}

$scenarios = [ordered]@{}

$scenarios['58 update into another folder'] = {
    Check ((Install $A) -eq 0) 'first install'
    Start-Schedule $A
    Check (@(Runners).Count -eq 1) 'schedule waits in the background'
    Check ((Install $B) -eq 0) 'update into B'
    Start-Sleep 2
    Check-Removed $A 'old folder'
    Check (!(Test-Path $A)) 'old folder itself gone'
    Check-Installed $B 'new folder'
    Check ((Target $Link) -eq (Exe $B)) 'Start menu link starts B'
    Check ((Target $Desktop) -eq (Exe $B)) 'desktop link starts B'
    Check ((Get-Content $Settings -Raw -ErrorAction SilentlyContinue) -match '"PendingAction":"Hibernate"') 'settings and schedule survive'
    $runners = @(Runners)
    Check ($runners.Count -eq 1 -and $runners[0].ExecutablePath -eq (Exe $B)) 'background process runs from B'
    Check ((Uninstall $B) -eq 0) 'uninstall B'
    Check-NothingLeft $B 'after uninstalling B'
    Check (@(Runners).Count -eq 0) 'background process ended'
    Check (Test-Path $Settings) 'settings file kept by a silent uninstall'
}

# The Windows timer belongs to Windows, not to the copy: it has to outlive the folder change.
$scenarios['58 a pending Windows timer survives'] = {
    Check ((Install $A) -eq 0) 'first install'
    $json = '{"Version":1,"PendingAction":"Shutdown","PendingDue":99999999999,"PendingBoot":"boot:0"}'
    New-Item -ItemType Directory -Force $Data | Out-Null
    [IO.File]::WriteAllText($Settings, $json)
    & $Foreign /s /f /t 36000 | Out-Null
    try {
        Check ((Install $B) -eq 0) 'update into B'
        Check ((Get-Content $Log -Raw) -match 'Old copy removed, no cancel from here on') 'no cancel after the old copy is gone'
        Check-Removed $A 'old folder'
        Check ([IO.File]::ReadAllText($Settings) -eq $json) 'saved timer untouched'
    }
    finally {
        & $Foreign /a
        Check ($LASTEXITCODE -eq 0) 'Windows timer was still running'
    }
}

$scenarios['58 same folder and no desktop link'] = {
    Check ((Install $A) -eq 0) 'first install'
    Remove-Item $Desktop
    Check ((Install $A) -eq 0) 'update in place'
    Check-Installed $A 'same folder'
    Check (!(Test-Path $Desktop)) 'removed desktop link stays away'
    Check ((Install $B) -eq 0) 'update into B'
    Check-Installed $B 'new folder'
    Check (!(Test-Path $Desktop)) 'removed desktop link stays away in B'
}

$scenarios['58 old folder deleted by hand'] = {
    Check ((Install $A) -eq 0) 'first install'
    Remove-Item $A -Recurse -Force
    Check ((Install $B) -eq 0) 'update into B is not blocked'
    Check-Installed $B 'new folder'
    Check ((Target $Link) -eq (Exe $B)) 'Start menu link starts B'
    Check ((Uninstall $B) -eq 0) 'uninstall B'
    Check-NothingLeft $B 'after uninstalling B'
}

$scenarios['58 old copy cannot be removed'] = {
    Check ((Install $A) -eq 0) 'first install'
    Start-Schedule $A
    $lock = [IO.File]::Open((Exe $A), 'Open', 'Read', 'Read')
    try { $code = Install $B } finally { $lock.Dispose() }
    Start-Sleep 2
    Check ($code -ne 0) "update stops (exit $code)"
    Check-Installed $A 'old copy stays'
    Check (!(Test-Path (Exe $B))) 'nothing installed into B'
    $runners = @(Runners)
    Check ($runners.Count -eq 1 -and $runners[0].ExecutablePath -eq (Exe $A)) 'background process runs from A again'
}

$scenarios['58 elevated setup over a per-user copy'] = {
    Check ((Install $A) -eq 0) 'first install'
    $code = Invoke-Admin $Setup "$Quiet /CURRENTUSER /DIR=`"$B`""
    Check ($code -ne 0) "elevated update into B stops (exit $code)"
    Check-Installed $A 'per-user copy stays'
    Check (!(Test-Path (Exe $B))) 'nothing installed into B'
}

$scenarios['58 all users'] = {
    $ma = Join-Path $MachineRoot 'A'
    $mb = Join-Path $MachineRoot 'B'
    Check ((Invoke-Admin $Setup "$Quiet /ALLUSERS /DIR=`"$ma`"") -eq 0) 'first install'
    Check ((Target $CommonLink) -eq (Exe $ma)) 'Start menu link starts A'
    Check ((Invoke-Admin $Setup "$Quiet /ALLUSERS /DIR=`"$mb`"") -eq 0) 'update into B'
    Start-Sleep 2
    Check-Removed $ma 'old folder'
    Check ((Entry 'HKLM').InstallLocation.TrimEnd('\') -eq $mb) 'entry names B'
    Check ((Target $CommonLink) -eq (Exe $mb)) 'Start menu link starts B'
    Check ((Target $CommonDesktop) -eq (Exe $mb)) 'desktop link starts B'
    Check ((Invoke-Admin $Setup "$Quiet /ALLUSERS /DIR=`"$mb`"") -eq 0) 'update in place'
    Check ((Target $CommonLink) -eq (Exe $mb)) 'Start menu link still starts B'
    Check ((Invoke-Admin (Join-Path $mb 'unins000.exe') $Quiet) -eq 0) 'uninstall B'
    Wait-Gone (Join-Path $mb 'unins000.exe')
    Check-Removed $mb 'after uninstalling B'
    Check ($null -eq (Entry 'HKLM')) 'no uninstall entry'
    Check (!(Test-Path $CommonLink)) 'no Start menu link'
    Check (!(Test-Path $CommonDesktop)) 'no desktop link'
}

$scenarios['59 foreign link from the start'] = {
    $hash = New-Link $Link $Foreign
    Check ((Install $A) -eq 0) 'install'
    Check (Same $Link $hash) 'install leaves it'
    Check ((Get-Content $Log -Raw) -match 'Start menu shortcut belongs to something else') 'log says why the link is left out'
    Check ((Install $A) -eq 0) 'update'
    Check (Same $Link $hash) 'update leaves it'
    Check ((Install $B) -eq 0) 'update into B'
    Check (Same $Link $hash) 'folder change leaves it'
    Check ((Uninstall $B) -eq 0) 'uninstall'
    Check (Same $Link $hash) 'uninstall leaves it'
}

$scenarios['59 foreign links, all users'] = {
    $ma = Join-Path $MachineRoot 'A'
    $mb = Join-Path $MachineRoot 'B'
    $hash = New-Link $CommonLink $Foreign
    $desktopHash = New-Link $CommonDesktop $Foreign
    foreach ($folder in $ma, $mb) {
        Check ((Invoke-Admin $Setup "$Quiet /ALLUSERS /DIR=`"$folder`"") -eq 0) "install into $folder"
        Check (Same $CommonLink $hash) 'Start menu link left alone'
        Check (Same $CommonDesktop $desktopHash) 'desktop link left alone'
    }
    Check ((Invoke-Admin (Join-Path $mb 'unins000.exe') $Quiet) -eq 0) 'uninstall'
    Wait-Gone (Join-Path $mb 'unins000.exe')
    Check (Same $CommonLink $hash) 'Start menu link left alone by the uninstall'
    Check (Same $CommonDesktop $desktopHash) 'desktop link left alone by the uninstall'
}

$scenarios['59 free name'] = {
    Check ((Install $A) -eq 0) 'install'
    Check ((Target $Link) -eq (Exe $A)) 'own link created'
    Check ((Install $A) -eq 0) 'update'
    Check ((Target $Link) -eq (Exe $A)) 'own link stays'
    Check ((Uninstall $A) -eq 0) 'uninstall'
    Check (!(Test-Path $Link)) 'own link removed'
}

# The log of the earlier install lists the link, so its uninstaller would take the user's one with it.
$scenarios['59 own link replaced later'] = {
    Check ((Install $A) -eq 0) 'install'
    $hash = New-Link $Link $Foreign
    Check ((Install $A) -eq 0) 'update'
    Check (Same $Link $hash) 'update leaves it'
    Check ((Uninstall $A) -eq 0) 'uninstall'
    Check (Same $Link $hash) 'uninstall leaves it'
    Remove-Item $Link
    Check ((Install $A) -eq 0) 'install again'
    $hash = New-Link $Link $Foreign
    Check ((Install $B) -eq 0) 'update into B'
    Check (Same $Link $hash) 'folder change leaves it'
    Check ((Uninstall $B) -eq 0) 'uninstall B'
    Check (Same $Link $hash) 'uninstall of B leaves it'
}

$scenarios['59 update over the previous build'] = {
    Check ((Install $A $OldSetup) -eq 0) 'previous build installed'
    $hash = New-Link $Link $Foreign
    $desktopHash = New-Link $Desktop $Foreign
    Check ((Install $B) -eq 0) 'update into B'
    Check (Same $Link $hash) 'its uninstaller cannot take the Start menu link'
    Check (Same $Desktop $desktopHash) 'nor the desktop link'
    Check ((Uninstall $B) -eq 0) 'uninstall B'
    Check (Same $Link $hash) 'uninstall leaves the Start menu link'
    Check (Same $Desktop $desktopHash) 'uninstall leaves the desktop link'
}

$scenarios['59 old Start menu folder'] = {
    $hash = New-Link $OldLink $Foreign
    Check ((Install $A) -eq 0) 'install'
    Check (Same $OldLink $hash) 'foreign link in the old folder stays on install'
    Check ((Install $A) -eq 0) 'update'
    Check (Same $OldLink $hash) 'and on update'
    Check ((Uninstall $A) -eq 0) 'uninstall'
    Check (Same $OldLink $hash) 'and on uninstall'
    Remove-Item $OldLink
    Check ((Install $A) -eq 0) 'install again'
    New-Link $OldLink (Exe $A) | Out-Null
    Check ((Install $A) -eq 0) 'update'
    Check (!(Test-Path $OldLink)) 'own link in the old folder removed'
    Check (!(Test-Path (Split-Path $OldLink))) 'empty old folder removed'
}

$scenarios['60 same account'] = {
    Check ((Install $A) -eq 0) 'install'
    $shown = Invoke-Uninstall $A 'no'
    Wait-Gone (Join-Path $A 'unins000.exe')
    Check (($shown -join ',') -eq 'confirm,keep-data,done') "questions: $($shown -join ',')"
    $text = Get-Content $Log -Raw
    Check ($text -match 'Uninstalling with the account of the signed-in user') 'both accounts read and equal'
    Check-NothingLeft $A 'uninstalled'
}

$scenarios['60 other account, answer No'] = {
    Check ((Install $A $OtherSetup) -eq 0) 'install'
    Start-Schedule $A
    $runner = @(Runners).ProcessId
    $before = (Get-FileHash $Settings).Hash
    $linkHash = (Get-FileHash $Link).Hash
    $shown = Invoke-Uninstall $A 'no'
    Check (($shown -join ',') -eq 'confirm,notice default=7') "questions: $($shown -join ',')"
    Check-Installed $A 'nothing removed'
    Check (Same $Link $linkHash) 'Start menu link untouched'
    Check ((Target $Desktop) -eq (Exe $A)) 'desktop link untouched'
    Check ((Get-FileHash $Settings).Hash -eq $before) 'settings and schedule untouched'
    Check (@(Runners).Count -eq 1 -and @(Runners).ProcessId -eq $runner) 'background process still the same'
}

$scenarios['60 other account, answer Yes'] = {
    Check ((Install $A $OtherSetup) -eq 0) 'install'
    $shown = Invoke-Uninstall $A 'yes'
    Wait-Gone (Join-Path $A 'unins000.exe')
    Check (($shown -join ',') -eq 'confirm,notice default=7,keep-data,done') "questions: $($shown -join ',')"
    Check-NothingLeft $A 'uninstalled'
}

$scenarios['60 other account, silent and from setup'] = {
    Check ((Install $A $OtherSetup) -eq 0) 'install'
    Check ((Uninstall $A) -eq 0) 'silent uninstall'
    Check ((Get-Content $Log -Raw) -match 'Uninstalling with another account') 'log line instead of a question'
    Check-NothingLeft $A 'uninstalled'
    Check ((Install $A $OtherSetup) -eq 0) 'install again'
    $shown = Invoke-Uninstall $A 'no' '/FROMSETUP'
    Wait-Gone (Join-Path $A 'unins000.exe')
    Check (($shown -join ',') -notmatch 'notice') "no notice when setup removes the copy: $($shown -join ',')"
}

foreach ($file in $Setup, $OldSetup, $OtherSetup) {
    if (!(Test-Path $file)) { throw "Missing $file" }
}
if ((Entry 'HKCU') -or (Entry 'HKLM')) { throw 'Shutdown is installed on this machine; the rig starts from none.' }

$action = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless powershell -NoProfile -WindowStyle Hidden -ep bypass -file `"$(Join-Path $Work 'step.ps1')`""
$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited
Register-ScheduledTask -TaskName $Task -Action $action -Principal $principal -Force | Out-Null
$keptSettings = if (Test-Path $Settings) { [IO.File]::ReadAllBytes($Settings) }
try {
    Reset-Machine
    foreach ($name in $scenarios.Keys) {
        if ($Only -and $name -notlike "$Only*") { continue }
        "== $name"
        try { & $scenarios[$name] }
        catch { $script:Failed++; "  FAIL  $_ (line $($_.InvocationInfo.ScriptLineNumber))" }
        Reset-Machine
    }
}
finally {
    if ($keptSettings) {
        New-Item -ItemType Directory -Force $Data | Out-Null
        [IO.File]::WriteAllBytes($Settings, $keptSettings)
    }
    Unregister-ScheduledTask -TaskName $Task -Confirm:$false -ErrorAction SilentlyContinue
}
"RESULT passed=$($script:Passed) failed=$($script:Failed)"
if ($script:Failed) { exit 1 }
