#!/usr/bin/env bash
# Install ego-browser Linux CLI bridge, Wayland launcher, and link the Skill
# across all major AI coding agent harnesses on Linux.
set -euo pipefail

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN_DIR="${HOME}/.local/bin"
CONF_DIR="${EGO_VM_CONF_DIR:-${HOME}/.config/ego-vm}"
APP_DIR="${HOME}/.local/share/applications"
CANONICAL_SKILL="${REPO_DIR}/skills/ego-browser"

chmod +x "${REPO_DIR}/bin/ego-browser" "${REPO_DIR}/bin/ego-workspace" "${REPO_DIR}/host/configure-libvirt-vm.sh"

mkdir -p "${BIN_DIR}" "${CONF_DIR}" "${APP_DIR}"
chmod 700 "${CONF_DIR}"

ln -sfn "${REPO_DIR}/bin/ego-browser" "${BIN_DIR}/ego-browser"
ln -sfn "${REPO_DIR}/bin/ego-workspace" "${BIN_DIR}/ego-workspace"

if [[ ! -f "${CONF_DIR}/token" ]]; then
    head -c 24 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' > "${CONF_DIR}/token"
    chmod 600 "${CONF_DIR}/token"
    echo "[ego-browser] Generated new auth token at ${CONF_DIR}/token"
    echo "             Copy this file to windows-guest/token.txt before running install-bridge.ps1 in the VM."
fi

if [[ ! -f "${CONF_DIR}/env" ]]; then
    cat > "${CONF_DIR}/env" <<'EOF'
EGO_VM_NAME="ego-win"
EGO_LIBVIRT_URI="qemu:///system"
EGO_VM_IP="192.168.122.156"
EGO_BRIDGE_PORT="19527"
EGO_RDP_USER="ego"
EGO_RDP_PASS=""
EGO_RDP_SIZE="1600x1000"
EOF
    chmod 600 "${CONF_DIR}/env"
    echo "[ego-browser] Created config template at ${CONF_DIR}/env (fill EGO_RDP_USER / EGO_RDP_PASS)."
fi

# Install desktop launcher
cat > "${APP_DIR}/ego-lite.desktop" <<EOF
[Desktop Entry]
Name=ego lite
Comment=AI Multi-Agent Browser (KVM Wayland Workspace)
Exec=${BIN_DIR}/ego-workspace
Icon=${CANONICAL_SKILL}/assets/logo.png
Terminal=false
Type=Application
Categories=Network;WebBrowser;
EOF
update-desktop-database "${APP_DIR}" 2>/dev/null || true

# Link into all common AI agent harnesses
HARNESS_SKILL_DIRS=(
    "${HOME}/.agents/skills"
    "${HOME}/.gemini/config/skills"
    "${HOME}/.zcode/skills"
    "${HOME}/.claude/skills"
    "${HOME}/.codex/skills"
    "${HOME}/.cursor/skills"
    "${HOME}/.config/opencode/skills"
    "${HOME}/.pi/agent/skills"
)

for dir in "${HARNESS_SKILL_DIRS[@]}"; do
    mkdir -p "${dir}"
    target="${dir}/ego-browser"
    if [[ -L "${target}" || ! -e "${target}" ]]; then
        ln -sfn "${CANONICAL_SKILL}" "${target}"
    fi
done

echo "[ego-browser] Installed CLI to ${BIN_DIR}/{ego-browser,ego-workspace}"
echo "[ego-browser] Linked ego-browser Skill across ${#HARNESS_SKILL_DIRS[@]} agent harness directories."
