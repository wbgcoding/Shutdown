[CmdletBinding()]
param(
    [string] $AppVersion,
    [switch] $LocalInstall
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $project

$languages = @{}
$codes = 'en', 'de', 'es', 'pt', 'it', 'nl', 'pl', 'tr', 'ja', 'zh'
foreach ($language in $codes) {
    $languages[$language] = @{}
    $resources = [xml](Get-Content -LiteralPath "src\Shutdown\Lang\$language.resx" -Encoding UTF8 -Raw)
    foreach ($entry in $resources.root.data) {
        if ($entry.name.StartsWith('Installer', [StringComparison]::Ordinal)) {
            $languages[$language][$entry.name] = $entry.value
        }
    }
}
# Console errors follow the Windows display language (any region), English otherwise.
$messages = $languages['en']
$display = [Globalization.CultureInfo]::CurrentUICulture.TwoLetterISOLanguageName
if ($codes -contains $display) {
    $messages = $languages[$display]
}

try {
    $failure = $messages['InstallerCompileFailed']
    if ($LocalInstall) {
        $env:NOPAUSE = '1'
        & "$project\build.bat"
        if ($LASTEXITCODE -ne 0) { exit 1 }
    }
    if (!$AppVersion) {
        $appProject = [xml](Get-Content -LiteralPath 'src\Shutdown\Shutdown.csproj' -Raw)
        $AppVersion = $appProject.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    }

    $compiler = foreach ($folder in @("$env:LOCALAPPDATA\Programs", ${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
        if ($folder) {
            $candidate = Join-Path $folder 'Inno Setup 6\ISCC.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                $candidate
                break
            }
        }
    }
    if (!$compiler) {
        $failure = $messages['InstallerCompilerMissing']
        throw $failure
    }

    $dist = Join-Path $project 'dist'
    $output = Join-Path $dist 'release'
    if ($LocalInstall) { $output = $dist }
    $strings = @('[CustomMessages]')
    foreach ($language in $codes) {
        foreach ($key in ($languages[$language].Keys | Sort-Object)) {
            $strings += "$language.$key=$($languages[$language][$key])"
        }
    }
    Set-Content -LiteralPath (Join-Path $dist 'installer-messages.iss') -Value $strings -Encoding UTF8

    $setup = Join-Path $output "Shutdown-Setup-$AppVersion.exe"
    & $compiler /Qp "/DAppVersion=$AppVersion" "/O$output" "$project\installer\Shutdown.iss"
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $setup -PathType Leaf)) { throw $failure }
    if (!$LocalInstall) { exit 0 }

    $failure = $messages['InstallerCloseFailed']
    # No /f: this only closes windows. The background process that waits for a hibernate or sleep schedule has
    # none; setup ends it and starts it again from the new files, so the schedule carries on.
    function Get-AppWindows {
        Get-CimInstance Win32_Process -Filter "Name = 'Shutdown.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.CommandLine -notmatch '--runner\s*$' }
    }
    if (Get-AppWindows) {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        & "$env:SystemRoot\System32\taskkill.exe" /im Shutdown.exe 2>$null | Out-Null
        while ((Get-AppWindows) -and $timer.ElapsedMilliseconds -lt 5000) {
            Start-Sleep -Milliseconds 100
        }
        if (Get-AppWindows) { throw $failure }
    }

    $failure = $messages['InstallerInstallFailed']
    # Not -Wait: Windows PowerShell then also waits for every process setup started, and setup starts the background
    # process again, which runs until its target. Stopping the hanging script would end that process with it.
    $process = Start-Process -FilePath $setup -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER' -PassThru
    # Taking the handle now keeps the exit code readable once the process has ended.
    $null = $process.Handle
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw $failure }

    $failure = $messages['InstallerStartFailed']
    $installedExe = "$env:LOCALAPPDATA\Programs\Shutdown\Shutdown.exe"
    if ((Get-FileHash -LiteralPath $installedExe).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $dist 'Shutdown.exe')).Hash) { throw $failure }
    # Through Explorer, as a start from the Start menu: a process started from here belongs to the job of whatever
    # ran this script, and a closing terminal or script host would end the window and its background process with it.
    Start-Process -FilePath "$env:SystemRoot\explorer.exe" -ArgumentList "`"$installedExe`""
    exit 0
}
catch {
    [Console]::Error.WriteLine($failure)
    exit 1
}
