# Contributing

## Before you start

- **Bugs and ideas:** open an issue with the matching template first, so we can agree on the
  approach before you spend time on code.
- **Security problems:** never in a public issue, see [SECURITY.md](SECURITY.md).

## Build and test

You need Windows 10 or 11 and the .NET 8 SDK or newer (it builds the .NET Framework 4.8 app
through reference assemblies).

```bat
dotnet test tests/Shutdown.Tests
build.bat
```

`build.bat` builds the release exe into `dist\`.

## Guidelines

- **Small and portable.** One exe that also runs without Setup, no extra runtime, no network
  access. Settings stay in `%APPDATA%\Shutdown\`, never beside the exe.
- **Tests with every change.** New behaviour comes with a test; a bug fix comes with a test that
  failed before the fix.
- **All languages.** Every user-facing text goes into every `Lang/<code>.resx` (en, de, es, pt, it, nl, pl, tr, ja, zh) with the same keys and placeholders. The window is a fixed 360 units wide, so a translation that does not fit is shortened; the tests check the fit.
- **Automation ids.** Every interactive control gets an `AutomationId`.
- **One topic per pull request,** with a short description of what changed and how you tested it.

## License

By contributing you agree that your contribution is licensed under the [MIT License](LICENSE).
