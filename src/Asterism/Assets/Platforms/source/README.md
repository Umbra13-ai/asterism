# Platform icons

The SVG files here are original, generic icons from the Asterism redesign (`assets/` in the redesign folder).
They are not any company's logo. Each platform has its own color, which the app also uses for the avatar
tint and the platform tag.

WPF cannot draw SVG, so each one is rendered to a 128 x 128 transparent PNG in the folder above
(headless Microsoft Edge, `--window-size=128,128 --default-background-color=00000000`). Render each through a
small HTML page that draws the SVG at 128 x 128 (the SVGs declare 64 x 64), one Edge run at a time.

To change an icon: replace the SVG, render it again to the PNG of the same name, and rebuild.
Only the PNGs are built into Asterism.exe.
