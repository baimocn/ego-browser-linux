#!/usr/bin/env bash
# Configure an existing libvirt/KVM Windows 11 VM with VirtIOFS ($HOME -> Z:\),
# VirtIO memory balloon freePageReporting, VirtIO NIC, and QEMU Guest Agent.
set -euo pipefail

VM_NAME="${1:-ego-win}"
SHARE_DIR="${2:-$HOME}"
URI="${EGO_LIBVIRT_URI:-qemu:///system}"

echo "[1/5] Enabling shared memfd backing (required for VirtIOFS)..."
virt-xml -c "$URI" "$VM_NAME" --edit --memorybacking access.mode=shared,source.type=memfd

echo "[2/5] Enabling VirtIO memory balloon freePageReporting & autodeflate..."
virt-xml -c "$URI" "$VM_NAME" --edit --memballoon model=virtio,freePageReporting=on,autodeflate=on

echo "[3/5] Switching network interface model to VirtIO..."
virt-xml -c "$URI" "$VM_NAME" --edit --network model=virtio

echo "[4/5] Attaching VirtIOFS shared directory (${SHARE_DIR} -> tag 'linux-home' -> Z:\\)..."
virt-xml -c "$URI" "$VM_NAME" --add-device --filesystem "type=mount,accessmode=passthrough,driver.type=virtiofs,driver.queue=1024,source.dir=${SHARE_DIR},target.dir=linux-home" || true

echo "[5/5] Attaching QEMU Guest Agent channel..."
virt-xml -c "$URI" "$VM_NAME" --add-device --channel unix,target.type=virtio,target.name=org.qemu.guest_agent.0 || true

echo "Done. Restart '${VM_NAME}' (virsh -c ${URI} reboot ${VM_NAME}) for hardware changes to take effect."
