param([string]$Exe, [int]$TimeoutSeconds = 180)
# Runs instance-lock.ps1 in the signed-in desktop session (a remote shell has no desktop) and prints its output.
$out = Join-Path $env:TEMP "instance-lock-out.txt"
$script = Join-Path $PSScriptRoot "instance-lock.ps1"
Remove-Item $out -ErrorAction SilentlyContinue
$arg = "-ep bypass -WindowStyle Hidden -command `"& '$script' -Exe '$Exe' *> '$out'`""
$a = New-ScheduledTaskAction -Execute "powershell.exe" -Argument $arg
$p = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive
$task = "ShutdownInstanceLock"
Register-ScheduledTask -TaskName $task -Action $a -Principal $p -Force | Out-Null
try {
    Start-ScheduledTask -TaskName $task
    Start-Sleep -Seconds 2
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ((Get-ScheduledTask -TaskName $task).State -eq "Running") {
        if ($sw.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
            Stop-ScheduledTask -TaskName $task
            throw "instance-lock.ps1 did not finish within $TimeoutSeconds s."
        }
        Start-Sleep -Seconds 1
    }
    $result = (Get-ScheduledTaskInfo -TaskName $task).LastTaskResult
}
finally {
    Unregister-ScheduledTask -TaskName $task -Confirm:$false
    Get-Content $out -ErrorAction SilentlyContinue
}
if ($result -ne 0) { throw "instance-lock.ps1 failed (task result $result)." }
