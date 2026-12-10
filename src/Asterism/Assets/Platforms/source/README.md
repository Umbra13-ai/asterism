# Platform icons

The SVG files here are the sources from the Asterism redesign (`assets/` in the redesign folder).
WPF cannot draw SVG, so each one is rendered to a 128 x 128 transparent PNG in the folder above
(headless Microsoft Edge, `--window-size=128,128 --default-background-color=00000000`).
Instinct has two versions, `instinct-dark.svg` (white figure) and `instinct-light.svg` (charcoal figure); the app
shows the one that matches its current theme. Render each through a small HTML page that draws the SVG at
128 x 128 (the SVGs declare 64 x 64), one Edge run at a time.

To change an icon: replace the SVG, render it again to the PNG of the same name, and rebuild.
Only the PNGs are built into Asterism.exe.

`fo.png` is Wajo's own icon for Fo (wajo.ai `apple-touch-icon.png`, 180 x 180), scaled to 128 x 128 and otherwise
unchanged. `fo.svg` is Wajo's `favicon.svg`, kept for reference.
