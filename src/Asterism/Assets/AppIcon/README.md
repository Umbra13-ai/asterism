# App icon

These are the supplied icon files, used exactly as given. Do not edit, recolor or redraw them.

| File | Used for |
|---|---|
| `asterism-icon-umbra.png` / `.svg` | The app icon: title bar, sidebar logo, the tray while running, and the source of `..\asterism.ico` |
| `asterism-icon-umbra-paused.png` / `.svg` | The tray icon while alerts are paused |
| `asterism-icon-umbra-error.png` / `.svg` | The tray icon while something needs attention |
| `asterism-icon-umbra-inbox.png`, `-paused-inbox.png`, `-error-inbox.png` / `.svg` | The same three with a yellow dot in the top-right corner, shown while the owner's inbox has items waiting. Made from the three above by adding only the dot (owner's request, Dec 21, 2026) |

The app scales the PNGs at run time with Windows' high-quality scaler. Only the SVGs are kept as sources; the app
does not use them.

`..\asterism.ico` (exe, Start menu, taskbar, title bar, Alt+Tab, installer) holds the main PNG resized to 16-256 px,
including 30, 36 and 42 px, the taskbar's icon size at 125 %, 150 % and 175 % display scaling:

```powershell
pwsh make-sizes.ps1 -Source asterism-icon-umbra.png -Sizes 16,20,24,30,32,36,40,42,48,64,96,128,256 -OutDir <temp folder> -Prefix asterism
python make_ico.py <temp folder> ..\asterism.ico
```

The installer's wizard images are made the same way; see `src\installer\images\README.md`.
