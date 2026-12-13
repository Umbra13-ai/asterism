# Asterism

Follow both standards files in full:

@ENGINEERING_STANDARDS.md
@PROJECT_STANDARDS.md

## Commands (run from the repo root)

- Build: `dotnet build src/Asterism.sln -c Debug`
- Test: `dotnet test src/Asterism.Tests --no-build`
- Publish: `dotnet publish src/Asterism -c Release -o dist/publish`
- Installer: `ISCC.exe /Q src/installer/Asterism.iss` (Inno Setup 6, after publishing) makes `dist/AsterismSetup.exe`
- Git hooks: `git config core.hooksPath .githooks` (once per clone)
