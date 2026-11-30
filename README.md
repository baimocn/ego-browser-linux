# ego-browser-linux

在 Linux 桌面（Wayland / X11）上 **100% 原汁原味运行官方 Windows 版 `ego lite` 多 Agent 协作浏览器**，并通过超低延迟守护桥与 `VirtIOFS` 共享内存目录，将原生 `ego-browser` CLI 与 Skill 零修改暴露给 Linux 上的所有 AI Agent Harness（Antigravity、ZCode、Claude Code、Codex、Cursor、OpenCode、Pi 等）。

## 为什么不用 Wine 或纯 CDP 仿制品？

- **Wine 直接崩溃**：`ego lite` 内嵌定制 Chromium 158 + 原生 V8/Mojo 桥与内置 Node 运行时，在 Wine 下初始化阶段即触发 `chrome.dll` 断点退出。
- **纯 CDP 仿制缺少内核能力**：缺少引擎级多 Frame 语义快照、内核强制的 `TaskSpace` 人机控制权锁（`handOff` / `takeOver`）以及原生反自动化特征隔离。
- **本方案（KVM + Session-1 `ego-agentd` + Native Wayland `sdl-freerdp3` + `VirtIOFS`）**：
  - **真原生体验**：100% 官方 `ego lite` 多 Agent 侧边栏、所有权锁与反检测；
  - **毫秒级透明 CLI**：Linux 端直接执行 `ego-browser nodejs <<'EOF'` / `ego-browser skill`，后台守护进程 `ego-agentd.exe` 在 Windows 桌面会话（普通完整性令牌，绕开管理员令牌拦截与 Win32-OpenSSH 管道挂死）内直调 `ego-browser.exe`；
  - **零拷贝文件系统互通**：通过 `VirtIOFS + WinFsp` 将 Linux `$HOME` 直接映射为虚拟机本地盘 `Z:\`，截图、下载、文件上传直接读写 `Z:/...`；
  - **原生 Wayland 独立工作区窗口**：基于 `sdl-freerdp3`（AVC444 硬件加速 + 动态分辨率缩放 + 双向剪贴板），完美规避 XWayland RemoteApp 顶栏点击失灵问题。

```
┌────────────────────────── Linux Host (Wayland / X11) ──────────────────────────┐
│  Any AI Harness (Antigravity / ZCode / Claude / Codex / Cursor / OpenCode / Pi)│
│        │                                                                       │
│        ▼                                                                       │
│  ~/.local/bin/ego-browser  ── HTTP :19527 (Token Auth) ──┐                     │
│  ~/.local/bin/ego-workspace ── sdl-freerdp3 (AVC444) ──┐ │                     │
│  $HOME  ◄──────────── VirtIOFS Shared Memory ──────────┼─┼──► Z:\              │
└────────────────────────────────────────────────────────┼─┼─────────────────────┘
                                                         ▼ ▼
┌─────────────────────── Local KVM Guest (Windows 11 Pro) ───────────────────────┐
│  Interactive Session (Medium Integrity, Single-Session Enforced)               │
│   ├── ego-agentd.exe (Windowless TcpListener Daemon, Auto-Heals ego.exe)       │
│   └── ego.exe + ego-browser.exe (100% Native Multi-Agent Browser)              │
└────────────────────────────────────────────────────────────────────────────────┘
```

---

## 快速安装

### 1. 在已有 `ego-win` 虚拟机的 Linux 宿主机上一键接入所有 Harness

```bash
git clone https://github.com/baimocn/ego-browser-linux.git
cd ego-browser-linux
./install.sh
```

`./install.sh` 会自动：
- 安装 `~/.local/bin/ego-browser` 与 `~/.local/bin/ego-workspace`；
- 生成 `~/.config/ego-vm/token` 与 `~/.config/ego-vm/env` 配置模板（权限 `600`，不入库）；
- 将 `skills/ego-browser` 软链接注入到：
  - `~/.agents/skills/ego-browser`（Codex / 通用 Agent Skills）
  - `~/.gemini/config/skills/ego-browser`（Antigravity）
  - `~/.zcode/skills/ego-browser`（ZCode）
  - `~/.claude/skills/ego-browser`（Claude Code）
  - `~/.codex/skills/ego-browser`（Codex CLI）
  - `~/.cursor/skills/ego-browser`（Cursor）
  - `~/.config/opencode/skills/ego-browser`（OpenCode）
  - `~/.pi/agent/skills/ego-browser`（Pi）

也可以通过通用 Skills CLI 直接在任意项目或全局安装 Skill：

```bash
npx skills add baimocn/ego-browser-linux
```

### 2. 新建或初始化 Windows 11 KVM 虚拟机端（仅首次）

1. 在 Windows 11 虚拟机中安装官方 `ego lite`、`WinFsp` 以及 `virtio-win-guest-tools.exe`；
2. 在 Linux 宿主机执行硬件加速与 `VirtIOFS` 挂载脚本：
   ```bash
   ./host/configure-libvirt-vm.sh ego-win "$HOME"
   ```
3. 将宿主机 `~/.config/ego-vm/token` 复制为虚拟机内 `windows-guest/token.txt`，在虚拟机管理员 PowerShell 中运行：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\windows-guest\install-bridge.ps1
   ```
4. 在宿主机 `~/.config/ego-vm/env` 填入虚拟机的 `EGO_VM_IP`、`EGO_RDP_USER` 与 `EGO_RDP_PASS`。

---

## 日常命令

```bash
# 查看桥接守护进程与 ego 运行状态
ego-browser vm-health

# 打开原生 Wayland 前台协作窗口（推荐固定在独立工作区，如 Workspace 2）
ego-browser vm-view

# 启动 / 关闭后台虚拟机（平时直接调 ego-browser 也会按需自动唤醒）
ego-browser vm-start
ego-browser vm-stop

# 与原生完全一致的脚本调用（Z:/ 即 Linux $HOME）
ego-browser nodejs <<'EOF'
const task = await taskSpace("demo");
const page = task.page("p1");
await page.goto("https://example.com");
console.log(await page.snapshot());
await page.screenshot({ path: "Z:/example.png" });
await task.finish({ keep: [] });
EOF
```

## License

MIT（`skills/ego-browser` 上游引导文档源自 [citrolabs/ego-lite](https://github.com/citrolabs/ego-lite)，同样遵循 MIT 协议）。
