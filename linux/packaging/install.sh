#!/bin/sh
# Installs JBLControl for the current user (no root needed): the app goes to ~/.local/share/jblcontrol, a
# `jblcontrol` command to ~/.local/bin, and it appears in your app menu. Run it again to update.
# Remove it with: ~/.local/share/jblcontrol/uninstall.sh
set -eu
here=$(cd "$(dirname "$0")" && pwd)
data=${XDG_DATA_HOME:-$HOME/.local/share}
app=$data/jblcontrol
bin=$HOME/.local/bin

# Stop a running copy so its files can be replaced.
pkill -x jblcontrol 2>/dev/null || true

rm -rf "$app"
mkdir -p "$app" "$bin" "$data/applications" "$data/icons/hicolor/256x256/apps"
cp -R "$here/app/." "$app/"
cp "$here/uninstall.sh" "$app/uninstall.sh"
chmod +x "$app/jblcontrol" "$app/uninstall.sh"
ln -sf "$app/jblcontrol" "$bin/jblcontrol"
sed "s|^Exec=.*|Exec=$app/jblcontrol|" "$here/io.github.ffrafat.JBLControl.desktop" > "$data/applications/io.github.ffrafat.JBLControl.desktop"
cp "$app/Assets/AppIcon.png" "$data/icons/hicolor/256x256/apps/io.github.ffrafat.JBLControl.png"
update-desktop-database "$data/applications" 2>/dev/null || true
gtk-update-icon-cache -q "$data/icons/hicolor" 2>/dev/null || true

echo "JBLControl is installed. Open it from your app menu, or run: jblcontrol"
if ! systemctl is-active --quiet bluetooth 2>/dev/null; then
  echo "Note: Bluetooth (BlueZ) isn't running. Start it with: sudo systemctl enable --now bluetooth"
fi
