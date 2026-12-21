#!/bin/sh
# Removes JBLControl for the current user. Your settings in ~/.config/JBLControl are kept;
# delete that folder too to remove them.
set -eu
data=${XDG_DATA_HOME:-$HOME/.local/share}
config=${XDG_CONFIG_HOME:-$HOME/.config}
pkill -x jblcontrol 2>/dev/null || true
rm -f "$HOME/.local/bin/jblcontrol" \
  "$data/applications/io.github.ffrafat.JBLControl.desktop" \
  "$data/icons/hicolor/256x256/apps/io.github.ffrafat.JBLControl.png" \
  "$config/autostart/io.github.ffrafat.JBLControl.desktop"
rm -rf "$data/jblcontrol"
echo "JBLControl is removed."
