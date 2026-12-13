# Asterism Project Standards

These are the project rules for Asterism. They sit at level 3 of the precedence in `ENGINEERING_STANDARDS.md`: they add to its defaults and narrow them for this project. Read both files in full before any coding task.

## The project

- Asterism is a Windows desktop app: C# on .NET 10, WPF for the window, Windows Forms only for the tray icon.
- `src/Asterism.Core` holds the engine: folder watching, alert routing, delivery, the local HTTP API and the MCP connector. It has no UI code.
- `src/Asterism` holds the app: the window, views, tray icon and startup.
- `src/Asterism.Tests` holds the xUnit tests.
- `src/installer/Asterism.iss` is the Inno Setup script that makes `dist/AsterismSetup.exe`.
- `docs/GUIDE.md`, `docs/SETUP.md`, `README.md`, `CHANGELOG.md` and the in-app Help (`src/Asterism/HelpWindow.cs`) are the user documentation.

## Commands

Run from the repo root.

| Purpose | Command |
|---|---|
| Build | `dotnet build src/Asterism.sln -c Debug` |
| Test (all) | `dotnet test src/Asterism.Tests --no-build` |
| Publish the app | `dotnet publish src/Asterism -c Release -o dist/publish` |
| Build the installer | `ISCC.exe /Q src/installer/Asterism.iss` (Inno Setup 6), after publishing |
| Turn on the git hooks | `git config core.hooksPath .githooks` (once per clone) |

## Rules

### Building and testing
- Run the full test suite before every commit. The pre-commit hook does this.
- Finish every code change by publishing and rebuilding `dist/AsterismSetup.exe`. Report the installer's path, build time and SHA-256 with the change.
- Run the full test suite against the exact code that goes into an installer or a release.
- Test with a separate data folder (`Asterism.exe --data-dir <folder>`), with alerts paused, never against the owner's real data folder.
- Stop only the processes you started. A running copy of Asterism locks its build output; build around it, don't stop the owner's copy.

### Installing and releasing
- Install Asterism on the owner's PC only when the owner says "install it".
- Show the owner screenshots of every window change before an install or a release. Take them from a test copy with alerts paused.
- Push and release only when the owner asks. Push only the public branch to the public repository.
- Bump only the last version number for ordinary fixes and features (1.0.8 to 1.0.9). Keep `<Version>` in `src/Asterism/Asterism.csproj` and `MyAppVersion` in the installer script in step.
- Write a dated `CHANGELOG.md` entry for every release.

### Keeping the public repository clean
- Keep real people's names, agent and character names, private paths, email addresses and account details out of code, tests, docs and commit messages. Use example names in tests and docs: Ada, Bram, Cleo, Dov.
- Never commit `SPEC-*.md`, `CODE-REVIEW-*.md`, `FIX-PLAN-*.md` or PDFs. They are internal documents that name private people and agents.
- Never commit secrets, tokens or keys. Refer to them by name.

### Code
- Keep the engine free of UI code. The app calls the engine; the engine never calls the app.
- Never write the app's former name; always write "Asterism".
- Keep the app's icons and platform logos exactly as supplied. Resize them only where Windows needs another size.
- Update the guide, setup guide, in-app Help and change log in the same change when user-visible behavior changes.
- Keep the user-facing wording plain: say what the user sees and what to do.

## Where the general standards don't fit

- **Responsive layouts (Section 7):** Asterism is a desktop app with no web or mobile views. Check window changes at the default window size and at the minimum size instead.
- **Databases and migrations (Sections 11 and 13):** Asterism has no database server. Its settings live in JSON files in the user's data folder. Treat a change to a settings file's shape as a migration: read old files correctly, keep unknown fields, and test loading a file from the previous version.
- **Formatting checks:** the repository does not use `dotnet format`, and the current code does not pass it (mostly mixed line endings). Don't reformat files you aren't otherwise changing. Adopting `dotnet format` would be its own change.
