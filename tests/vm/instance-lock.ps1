param([string]$Exe)
# A process that is still tearing down keeps the instance mutex alive without running a window.
# Simulate that state: hold an open handle (not owned) and start the app.
$name = [IO.Path]::GetFileNameWithoutExtension($Exe)
function WaitWindow([int]$ms) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $ms) {
        $p = Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 }
        if ($p) { return $p | Select-Object -First 1 }
        Start-Sleep -Milliseconds 50
    }
    return $null
}
# Notepad windows that were open before belong to someone else and stay.
$foreignNotepads = @(Get-Process notepad -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
function Stop-OwnNotepad {
    Get-Process notepad -ErrorAction SilentlyContinue | Where-Object { $foreignNotepads -notcontains $_.Id } | Stop-Process -Force
}
$failures = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$line) {
    if ($ok) { "OK    $line" } else { $failures.Add($line); "FAIL  $line" }
}
$dir = Split-Path $Exe
$newName = "$name-newer"
$newer = Join-Path $dir "$newName.exe"
$m = $null

Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

try {
    # Case 1: lingering handle, nobody owns the lock.
    $m = New-Object System.Threading.Mutex($false, 'Local\BGCoding.Shutdown.Instance')
    Start-Process $Exe | Out-Null
    Check ([bool](WaitWindow 8000)) "lingering handle: a window opens"
    $m.Dispose()
    Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500

    # Case 2: owner releases late (exit still running) after the new start already began.
    $m = New-Object System.Threading.Mutex($true, 'Local\BGCoding.Shutdown.Instance')
    Start-Process $Exe | Out-Null
    Start-Sleep -Milliseconds 1200
    $m.ReleaseMutex(); $m.Dispose()
    Check ([bool](WaitWindow 8000)) "late release: a window opens"
    Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500

    # Case 3: a real running instance still wins: second start must not open a second window.
    try {
        Start-Process $Exe | Out-Null
        $p = WaitWindow 8000
        Start-Process $Exe | Out-Null
        Start-Sleep -Milliseconds 3000
        $all = @(Get-Process -Name $name -ErrorAction SilentlyContinue)
        Check ($all.Count -eq 1) "running instance: $($all.Count) process(es) after a second start"

        # The guest's original window should display the timer sent by the next launch.
        function Send-Command([string[]]$CommandArgs) {
            $sender = Start-Process -FilePath $Exe -ArgumentList $CommandArgs -WindowStyle Hidden -PassThru
            if (-not $sender.WaitForExit(8000)) {
                Stop-Process -Id $sender.Id -Force -ErrorAction SilentlyContinue
                throw "Command launcher did not exit: $CommandArgs"
            }
            if ($sender.ExitCode -ne 0) { throw "Command launcher failed: $CommandArgs" }
        }

        function HasPendingCard {
            $p.Refresh()
            $root = [Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
            $abort = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $pendingAbortId)
            return $null -ne $abort -and -not $abort.Current.IsOffscreen
        }

        function WaitPendingCard([bool]$Visible) {
            $sw = [Diagnostics.Stopwatch]::StartNew()
            while ($sw.ElapsedMilliseconds -lt 3000) {
                if ((HasPendingCard) -eq $Visible) { return $true }
                Start-Sleep -Milliseconds 50
            }
            return $false
        }

        if (-not $p -or $all.Count -ne 1 -or $all[0].Id -ne $p.Id) { throw "The original instance did not stay open." }
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
        $pendingAbortId = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::AutomationIdProperty, 'Abort')
        if (HasPendingCard) { throw "The guest already has a pending schedule." }
        Send-Command @('--shutdown')
        try {
            Send-Command @('--in', '30')
            if (-not (WaitPendingCard $true)) { throw "The original window did not show the pending card." }
            Send-Command @('--abort')
            if (-not (WaitPendingCard $false)) { throw "The original window did not clear the pending card." }
            "command handover: original window showed and cleared the pending card"
        }
        finally {
            # Cancel the guest timer even if the acknowledgement or card check failed.
            $shutdownExe = Join-Path ([Environment]::SystemDirectory) 'shutdown.exe'
            Start-Process -FilePath $shutdownExe -ArgumentList '/a' -WindowStyle Hidden -Wait
        }
    }
    catch { Check $false "running instance and command handover: $_" }

    Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500

    # Builds of the same version are ordered by the exe's write time: a copy dated later counts as newer.
    Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr h, out uint pid);
[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, System.IntPtr extra);'
    # Windows lets only the program that got the last input bring a window to the front, as a click on the icon
    # does. A key press gives this script the same right (F24: no program reacts to it).
    function Start-AsUser([string]$Path) {
        [W.U]::keybd_event(0x87, 0, 0, [IntPtr]::Zero)
        [W.U]::keybd_event(0x87, 0, 2, [IntPtr]::Zero)
        Start-Sleep -Milliseconds 100
        Start-Process $Path | Out-Null
    }
    function ForegroundPid { $fp = 0; [W.U]::GetWindowThreadProcessId([W.U]::GetForegroundWindow(), [ref]$fp) | Out-Null; $fp }
    Copy-Item $Exe $newer -Force
    (Get-Item $newer).LastWriteTime = (Get-Item $Exe).LastWriteTime.AddHours(1)
    function WaitWindowOf([string]$n, [int]$ms) {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($sw.ElapsedMilliseconds -lt $ms) {
            $p = Get-Process -Name $n -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 }
            if ($p) { return $p | Select-Object -First 1 }
            Start-Sleep -Milliseconds 50
        }
        return $null
    }

    # Case 4: a newer build replaces the running older one.
    Start-AsUser $Exe
    $old = WaitWindowOf $name 8000
    Start-AsUser $newer
    $new = WaitWindowOf $newName 8000
    Start-Sleep -Milliseconds 1000
    $oldLeft = @(Get-Process -Name $name -ErrorAction SilentlyContinue).Count
    $front = $new -and (ForegroundPid) -eq $new.Id
    Check ($oldLeft -eq 0 -and $new -and $front) "newer build: old processes left=$oldLeft, new window=$([bool]$new), foreground is new=$([bool]$front)"

    # Case 5: an older build started while the newer one runs only brings the newer one to the front.
    Start-AsUser notepad
    Start-Sleep -Milliseconds 1500
    Start-AsUser $Exe
    Start-Sleep -Milliseconds 3000
    $oldLeft = @(Get-Process -Name $name -ErrorAction SilentlyContinue).Count
    $newLeft = @(Get-Process -Name $newName -ErrorAction SilentlyContinue).Count
    $front = $new -and (ForegroundPid) -eq $new.Id
    Check ($oldLeft -eq 0 -and $newLeft -eq 1 -and $front) "older build: old processes=$oldLeft, newer processes=$newLeft, foreground is newer=$([bool]$front)"
    Stop-OwnNotepad

    # Case 6: the same build started again comes to the front over another window.
    Start-AsUser notepad
    Start-Sleep -Milliseconds 1500
    Start-AsUser $newer
    Start-Sleep -Milliseconds 3000
    $newLeft = @(Get-Process -Name $newName -ErrorAction SilentlyContinue).Count
    $front = $new -and (ForegroundPid) -eq $new.Id
    Check ($newLeft -eq 1 -and $front) "same build: newer processes=$newLeft, foreground is running=$([bool]$front)"
}
catch { Check $false "stopped early: $_" }
finally {
    if ($m) { $m.Dispose() }
    Stop-OwnNotepad
    Get-Process -Name $name, $newName -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Remove-Item $newer -Force -ErrorAction SilentlyContinue
}

if ($failures.Count) {
    "$($failures.Count) case(s) failed"
    exit 1
}
