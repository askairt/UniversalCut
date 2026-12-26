#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APP_DIR="${HOME}/.local/share/universalcut"
BIN_DIR="${HOME}/.local/bin"
DESKTOP_DIR="${HOME}/.local/share/applications"
ICON_DIR="${HOME}/.local/share/icons/hicolor/scalable/apps"

mkdir -p "${APP_DIR}" "${BIN_DIR}" "${DESKTOP_DIR}" "${ICON_DIR}"

# Copy package to ~/.local/share/universalcut so it stays launchable even if external drives unmount
rm -rf "${APP_DIR}/universalcut"
cp -r "${SCRIPT_DIR}/universalcut" "${APP_DIR}/universalcut"

# Install launcher in ~/.local/bin/universalcut
cat > "${BIN_DIR}/universalcut" <<EOF
#!/usr/bin/env bash
set -euo pipefail
export PYTHONPATH="${APP_DIR}\${PYTHONPATH:+:\$PYTHONPATH}"
exec python3 -m universalcut "\$@"
EOF
chmod +x "${BIN_DIR}/universalcut"

# Install icon and desktop entry
cp "${SCRIPT_DIR}/universalcut.svg" "${ICON_DIR}/universalcut.svg"
cp "${SCRIPT_DIR}/universalcut.desktop" "${DESKTOP_DIR}/universalcut.desktop"
sed -i "s|^Exec=.*|Exec=${BIN_DIR}/universalcut|" "${DESKTOP_DIR}/universalcut.desktop"

if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database "${DESKTOP_DIR}" || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
    gtk-update-icon-cache -f -t "${HOME}/.local/share/icons/hicolor" >/dev/null 2>&1 || true
fi

echo "Installed UniversalCut!"
echo "  Command: ${BIN_DIR}/universalcut"
echo "  Desktop: ${DESKTOP_DIR}/universalcut.desktop"
