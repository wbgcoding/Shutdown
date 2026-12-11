# Security policy

## Supported versions

Only the latest release receives security fixes.

## Reporting a vulnerability

Please do not open a public issue for a security problem. Report it privately through GitHub
instead: open the **Security** tab of this repository and choose **Report a vulnerability**,
or go straight to https://github.com/wbgcoding/Shutdown/security/advisories/new.

Helpful details:

- the Shutdown version and your Windows version
- what an attacker could do and the steps to reproduce it

You get an answer within a few days. Once a fix is released, the report is credited in the
changelog unless you prefer to stay anonymous.

## Scope

Shutdown makes no network connections. It starts the Windows `shutdown.exe` with the chosen
arguments, and for hibernation and sleep a hidden copy of itself (`Shutdown.exe --runner`) waits
for the target time. It keeps its settings and log in `%APPDATA%\Shutdown\`, passes command-line
switches to an open window within the same Windows session, and registers its notification name
and icon under `HKEY_CURRENT_USER\Software\Classes\AppUserModelId\BGCoding.Shutdown`. Reports about
any of these, Setup or the uninstaller are in scope.
