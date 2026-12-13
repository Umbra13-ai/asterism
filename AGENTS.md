# Asterism

Before any coding task, read these two files in full and follow them:

- `ENGINEERING_STANDARDS.md`: general standards for coding agents.
- `PROJECT_STANDARDS.md`: Asterism's own rules, which take precedence over the general defaults.

## Commands (run from the repo root)

- Build: `dotnet build src/Asterism.sln -c Debug`
- Test: `dotnet test src/Asterism.Tests --no-build`
- Publish: `dotnet publish src/Asterism -c Release -o dist/publish`
- Installer: `ISCC.exe /Q src/installer/Asterism.iss` (Inno Setup 6, after publishing) makes `dist/AsterismSetup.exe`
- Git hooks: `git config core.hooksPath .githooks` (once per clone)
