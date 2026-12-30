# LockShowPaper（LSP）— 自由锁屏壁纸/视频替换

![三屏锁屏效果](docs/demo-triple-screen.jpg)

![设置界面](docs/settings-ui.png)

## 痛点

Win11 锁屏状态下，副屏是黑的：没有壁纸，也没有任何设置项能改。主屏有锁屏图，副屏一片漆黑，多屏桌面锁屏瞬间破相。微软不给这个选项，那就自己做一个。

## 这是什么

LockShowPaper，简称 LSP（懂的都懂）。一个自由替换 Windows 锁屏壁纸/视频的工具：Windows 锁屏（`Win+L`）时，为每块显示器铺上自定义视频/图片作为锁屏背景；主屏保留登录框可正常输入密码，副屏播放你自己的素材。锁屏时每块屏幕展示什么，由你说了算，图片视频随你换，不再受系统锁屏的限制。

## 来历

这个软件用 AI 辅助开发，总共花了约 20 块钱的 token 做出来的。免费开源，MIT 许可，随便用、随便改。

## 适合谁

- 双屏/三屏办公、直播、展示场景，想让锁屏也好看的人
- 想研究 Windows 锁屏层/安全桌面实现细节的开发者

## 功能特性

- **多屏独立布局**：每块屏独立素材、填充方式（cover/contain）、帧率；可把多块屏合并成分组跨屏拼接一张画面
- **运行时直解 mp4**：使用 Windows 自带 Media Foundation 硬件解码，不需要 ffmpeg、不需要预抽帧、不占额外磁盘
- **图形化设置窗口**：可视化屏幕布局图、点选素材、保存后 1~2 秒热重载，不用重启
- **锁屏禁用走注册表组策略项**：不修改系统文件、不抢所有权，可一键还原
- **解锁自动停机**：切回用户桌面即销毁覆盖窗口并停止解码

## 快速使用

环境：Windows 10/11 x64，.NET Framework 4.x（系统自带），需管理员权限。

1. 仓库根目录运行 `build.cmd` 编译，得到 `bin\LockShow.exe`（无需 Visual Studio）。
2. 自备 PsExec：到 Microsoft Sysinternals 官网下载 PsExec64.exe 放工具目录（仓库不附带第三方二进制）。
3. 把自己的图片/视频素材放进素材目录（默认数据目录下 `scenery`），或在 `layout.json` 写绝对路径；`file` 模式直接写 mp4 名即可。
4. 管理员命令提示符运行 `lsp.cmd start` 启动；按 `Win+L` 锁屏验证。
5. 运行 `LockShow.exe --ui` 打开设置窗口：可视化布局、点选素材、调帧率与填充方式，保存后 1~2 秒热重载，不用重启。
6. 停止：`lsp.cmd stop`；还原系统锁屏策略：`lsp.cmd restore`（原注册表值有备份，可完整还原）。

注意：无代码签名，可能被杀软误报，请先审计源码；双屏视频实测流畅，三屏未验证。完整安装、配置与卸载说明见下文。

## 工作原理（必读）

1. 以 SYSTEM 身份在交互式会话（Session 1）运行
2. `OpenWindowStation("winsta0")` + `OpenDesktop("Winlogon")` + `SetThreadDesktop` 切到 Winlogon 安全桌面
3. 在安全桌面上按 `layout.json` 为每块屏创建无边框全屏窗口播放素材；主屏按「挖洞」参数保留密码输入区域
4. Windows 11 的锁屏界面是 UWP 应用 LockApp，层级高于普通用户态窗口，会把副屏内容盖住 → 本程序通过写入 HKLM 策略 `NoLockScreen=1` 关闭系统锁屏界面，让锁屏回落成传统登录窗口
5. 解锁后（桌面切回 Default）自动销毁窗口

## 风险声明（请务必阅读）

- **写注册表策略**：会写入 `HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization\NoLockScreen = 1`（原值会自动备份到 `%ProgramData%\LockShowPaper\install-state.json`，日志在同目录 `install.log`）。副作用：默认锁屏界面不再显示（看不到锁屏壁纸/小组件）。可用 `--lockpolicy-restore`（或 `lsp.cmd restore`）或手动删值还原。
- **高权限运行**：完整体验需要以 SYSTEM 身份在 Session 1 运行，并占用 Winlogon 安全桌面。这是**非官方支持**的做法，Windows 更新、安全策略变化随时可能使其失效或改变行为。
- **未公开 API**：程序使用 user32.dll 的 `SetWindowBand` 调整窗口 z 序，该接口未文档化，未来系统版本可能移除或变更。
- **无代码签名**：可能被杀毒软件/EDR 拦截或误报，请自行审计源码后再决定是否使用。
- **已知限制**：三块屏同时播视频的性能未验证（双屏实测流畅）；更换接口/驱动更新导致 DISPLAY 编号变化后需要重新配置。
- **风险自担**：作者不对因使用本程序造成的任何损失负责。

## 环境要求

- Windows 10 / 11 x64
- .NET Framework 4.x（系统自带 `csc.exe` 即可编译，无需 Visual Studio）
- 管理员权限；完整运行需要能以 SYSTEM 身份在 Session 1 启动进程（见「安装」中的 PsExec 说明）

## 编译

```bat
build.cmd
```

产物为 `bin\LockShow.exe`（`bin/` 已被 `.gitignore` 排除，不进仓库）。脚本自动查找
`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（找不到则回退 Framework 32 位版本）。

手动等价命令（在仓库根目录执行）：

```bat
csc /nologo /codepage:65001 /target:winexe /win32icon:lsp.ico /out:bin\LockShow.exe ^
  /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll ^
  /reference:System.Management.dll ^
  LockOverlay.cs NoLockScreen.cs MiniJson.cs LayoutMgr.cs SettingsUI.cs ScreenMapEditor.cs MfDecoder.cs AppConfig.cs
```

`ScenerySaver.cs` 是独立的屏保示例程序（带时钟），不参与 `build.cmd`；需要时自行用 `ScenerySaver.cs + AppConfig.cs + MiniJson.cs` 编译为 `.scr`。

## 安装步骤

1. 编译：在仓库根目录运行 `build.cmd` 得到 `bin\LockShow.exe`。也可以把 `LockShow.exe` 拷到自己的运行目录，例如 `C:\ProgramData\LockShow\`（目录需自行创建）。
2. **PsExec 自备**：到 Microsoft Sysinternals 官网下载 PsExec 工具包，把 `PsExec64.exe` 放在你自己的工具目录。本仓库**不附带**任何第三方二进制（PsExec 受 Microsoft 自己的许可条款约束）。`lsp.cmd start` 会按 `LSP_PSEXEC` 环境变量 / `tools\PsExec64.exe` / `PATH` / `%ProgramFiles%\Sysinternals\PsExec64.exe` 的顺序查找，也可用 `set LSP_PSEXEC=完整路径` 指定。
3. 以管理员身份打开命令提示符，在仓库根目录运行：

```bat
lsp.cmd start
```

   或者手动依次执行：

```bat
LockShow.exe --lockpolicy-apply
PsExec64.exe -accepteula -s -i 1 -d "C:\ProgramData\LockShow\LockShow.exe"
```

4. 按 `Win+L` 验证效果
5. 需要用设置界面调整时，直接运行 `LockShow.exe --ui`（或在仓库根目录运行 `bin\LockShow.exe --ui`）

首次运行若数据目录没有 `layout.json`，程序会按当前显示器自动推断默认布局；在设置窗口点「保存并应用」后写入 `layout.json`。

## 使用方法

| 命令 | 作用 |
|---|---|
| `lsp.cmd start` | 应用锁屏策略并通过 PsExec 以 SYSTEM 启动覆盖层（需管理员 + 自备 PsExec） |
| `lsp.cmd stop` | 停止覆盖层进程 |
| `lsp.cmd status` | 查看覆盖层进程与锁屏策略状态 |
| `lsp.cmd restore` | 还原锁屏策略并停止覆盖层（需管理员） |
| `lsp.cmd policy` | 只查看锁屏策略状态 |
| `LockShow.exe --ui` | 打开设置窗口（屏幕布局 / 素材 / 帧率 / 填充） |
| `LockShow.exe --lockpolicy-apply` | 写入 `NoLockScreen=1` 策略（先备份原值，回读校验） |
| `LockShow.exe --lockpolicy-restore` | 按备份还原策略 |
| `LockShow.exe --lockpolicy-status` | 查看当前策略与备份状态 |
| `LockShow.exe --dump [目录]` | 调试：渲染后把各屏画面存 PNG |
| `LockShow.exe --shot [目录]` | 调试：切到 Winlogon 桌面后截全屏 |
| `LockShow.exe --uidump [文件]` | 调试：导出设置窗口控件树 |

### layout.json 说明

- `screens.<设备名>`：`\\\\.\\DISPLAY1` 等；字段 `enabled` / `mode` / `source` / `group` / `fps` / `fit` / `offx` / `offy`
- `mode`：`file`（视频文件，推荐）/ `image`（静态图）/ `video`（旧帧序列）/ `solid`（纯色）/ `none`（不显示）
- `source`：素材文件名（相对素材目录）或绝对路径
- `groups.<组名>`：把多块屏合并成一组，同一组共享同一 `source`
- `drawOnPrimary`：主屏是否也绘制内容；`hole*` 为登录框挖洞参数
- 参考 `layout.sample.json`

## config.json（可选）

把 `config.sample.json` 复制为 `config.json`（已被 `.gitignore` 忽略）。所有字段都可以留空，留空即用默认值：

| 字段 | 说明 | 默认值 |
|---|---|---|
| `dataDir` | 数据目录（layout.json / 日志；策略备份与 `install.log` 仍固定写 `%ProgramData%\LockShowPaper`） | `%ProgramData%\LockShow` |
| `debugOutputDir` | `--dump` / `--shot` / `--uidump` 默认输出目录 | `%TEMP%\LockShowPaper-dbg` |
| `sceneryDir` | 素材目录 | `<dataDir>\scenery` |
| `sourceUrl` | 可选的素材镜像地址（配合 `scripts/fetch-assets.ps1`） | 空 = 不联网 |

路径字段支持 `%ENV%` 环境变量展开。

## 素材自备说明

因版权原因，**仓库不包含任何图片/视频素材**。请把你自己的 mp4 / jpg 放到素材目录（默认 `<数据目录>\scenery`），或在 `layout.json` 里直接写绝对路径。设置界面的默认背景图 `bg-default.jpg` 也需自备（可选，放在 exe 同目录）。

- 视频模式 `file`：直接写 mp4 文件名，运行时 Media Foundation 解码，无需预处理
- 帧序列模式 `video`（旧方案）：需自行用 ffmpeg 抽帧到 `scenery\vidN\vidN_0001.jpg` 形式
- 若你自建了素材镜像，可在 `config.json` 填 `sourceUrl` 后执行：
  `powershell -ExecutionPolicy Bypass -File scripts\fetch-assets.ps1 -Names demo.mp4`

## 目录结构

```
LockShowPaper/
├─ LockOverlay.cs      主程序：Winlogon 桌面建窗、绘制、素材加载、热重载
├─ SettingsUI.cs       设置窗口
├─ LayoutMgr.cs        layout.json 读写与布局应用逻辑
├─ ScreenMapEditor.cs  屏幕布局可视化编辑器
├─ NoLockScreen.cs     锁屏禁用注册表策略（备份 / 写入 / 还原）
├─ MfDecoder.cs        Media Foundation 直解 mp4（GUID / vtable 顺序取自 Windows SDK 头文件）
├─ MiniJson.cs         极简 JSON 解析（自写，零第三方依赖）
├─ AppConfig.cs        config.json 读取
├─ ScenerySaver.cs     独立屏保示例（不参与 build.cmd）
├─ build.cmd           编译脚本（.NET Framework csc.exe）
├─ lsp.cmd             生命周期入口：start / stop / status / restore / policy
├─ lsp.ico             程序图标
├─ config.sample.json  运行时配置样例
├─ layout.sample.json  布局配置样例
├─ scripts/fetch-assets.ps1  从镜像拉取素材（可选）
├─ LICENSE             MIT
└─ .gitignore
```

## 卸载与还原

1. 结束进程：`taskkill /F /IM LockShow.exe /T`（或 `lsp.cmd stop`）
2. 还原锁屏策略：`LockShow.exe --lockpolicy-restore`（或 `lsp.cmd restore`）
   （或手动删除 `HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization` 下的 `NoLockScreen` 值）
3. 如你自己建过开机自启计划任务，一并删除
4. 删除运行目录、数据目录（默认 `C:\ProgramData\LockShow`，如配置了 `dataDir` 则删对应目录）以及策略备份/日志目录 `C:\ProgramData\LockShowPaper`
5. PsExec 只是工具，无需特殊处理

## 许可

MIT License，详见 [LICENSE](LICENSE)。Copyright (c) 2026 star

第三方说明：`MfDecoder.cs` 中的 Media Foundation 接口 GUID / vtable 顺序参考自 Windows SDK 头文件（`mfreadwrite.h` / `mfobjects.h`）；仓库不包含任何第三方二进制与素材。
