# Frame Meter

**轻量级帧率显示工具**

你厌倦了那些广告肆意的软件了吗？我们的 Frame Meter Lite 完美解决你的痛点！把游戏帧率、CPU、GPU 和内存占用放进一个可自定义的小浮窗，解压即用，没有广告。

Frame Meter 是一个支持鼠标穿透的桌面性能浮窗。Windows 显示指定游戏实际送到屏幕上的帧率，以及系统 CPU 和内存用量。macOS 和 Linux 显示 CPU 和内存用量。

作者：[Mizuki（@dboycht）](https://github.com/dboycht)

## 打开和使用

- **Windows x64**：[Lite 单文件版](windows-lite/README.md)双击 EXE 即可启动。Electron 版需要解压便携包再打开 `FrameMeter.exe`。右击任务栏右侧的 Frame Meter 托盘图标，选择「设置」。图标收起时可在通知区域的隐藏图标菜单中找到。
- **Apple Silicon Mac**：解压后打开 `Frame Meter.app`，从菜单栏的波形图标进入设置。便携测试包使用本地临时签名。
- **Linux**：通过下方源码命令启动，需要支持托盘图标的桌面环境。建议在 X11 下验收拖动和位置还原。Wayland 合成器可以限制普通应用的窗口定位。
- **游戏 FPS**：Lite 版内置 PresentMon，首次启动默认跟随指针选择采集目标。Electron 便携包会查找同目录的 PresentMon，手动采集时可填写任务管理器「详细信息」里显示的可执行文件名，例如 `game.exe`。源码运行时，可在设置里选择从 Intel 下载的命令行 EXE。采集权限不足时，检查账户的 Performance Log Users 组成员资格，或以管理员身份启动再试。[PresentMon 下载](https://github.com/GameTechDev/PresentMon/releases) · [采集选项](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)

## Lite 1.0.3 双端验收

本地构建包位于项目的 `out/`。完整解压后再启动。

| 平台 | 构建包 | 实机检查 |
| --- | --- | --- |
| Windows x64 | `out/frame-meter-1.0.3-lite-windows-x64.zip` | 在 150% 缩放下检查设置和浮窗清晰度。进 Minecraft，切换两档帧率上限，对照 FPS 和 1% Low，退出后看读数是否及时清空，重进后看采集是否恢复。检查 GPU、显存和内存的同口径读数。 |
| Apple Silicon Mac | `out/frame-meter-1.0.3-macos-lite-arm64.zip` | 从菜单栏打开设置，勾选热状态、交换空间和电池供电，检查浮窗文字。对照活动监视器的交换空间已用值，有内置电池时检查插拔电源后的显示。在独立显示项中试用文字、条形、仪表盘和趋势。 |
| 两端 | [示例显示预设](test/fixtures/frame-meter-display.json) | 导入后先预览，取消检查原设置，保存后重开核对样式和位置。拖动只在设置打开时检查，锁定后检查点击与滚轮穿透。 |

## 交互设计

在「浮窗外观」勾选「纯文字」，桌面只显示左对齐的读数，例如 `CPU: 32%` 和 `FPS: 90`。如需显示帧率达成率，打开「监控指标」里的「帧率显示为目标百分比」，填入目标 FPS。实际帧率除以目标帧率后换算为百分比，超过目标时可高于 100%。

```mermaid
flowchart LR
    Locked["显示模式<br/>置顶显示 · 鼠标穿透"]
    Tray["系统托盘 / 菜单栏"]
    Settings["设置面板<br/>外观 · 指标 · 数据源"]
    Preview["浮窗预览<br/>可拖动 · 即时更新"]
    Locked --> Tray
    Tray -->|"选择设置"| Settings
    Settings -->|"调整设置"| Preview
    Preview -->|"保存并锁定"| Locked
    Settings -->|"取消、Esc 或关窗"| Locked
```

- **外观**支持设置浮窗标题、字体、字号、字重、宽度、文字颜色、进度条颜色、告警颜色、背景颜色和背景不透明度。
- **指标**可分别开关、排序、改名和改单位。支持小数位、读数刷新间隔、进度条、告警阈值与手动值。CPU 和内存达到阈值时变色，帧率低于阈值时变色。手动值会在浮窗里标出，留空即可恢复实时采样。
- **位置**在设置打开时拖动浮窗，或点「移回右上角」。保存会记住位置及配置，取消会回到上一次保存的状态。
- **采样**采用系统 CPU 时间差和各系统内存统计。Windows 通过 PresentMon 读取已显示帧的时间间隔，优先采用当前采样窗口内最活跃的交换链。停止出帧后，读数回到「—」。游戏验收使用窗口化或无边框全屏，独占全屏下的叠加显示取决于系统和游戏。

## 源码运行

需要 Node.js 22.12+ 和 pnpm。

```sh
pnpm install --frozen-lockfile
pnpm test
pnpm start
```

`pnpm start --smoke-test` 可检查窗口、托盘、系统采样和设置预览的基础链路。Windows 实机请再验证游戏帧率、底层窗口的点击与滚轮、取消和保存后的穿透状态，以及重启后的位置恢复。仓库中的 `package.json` 是版本号的唯一来源。源码经 GitHub 交接，Windows 实机测试结果经私有协同仓回报。版本号和标签由用户触发，正式 Release 以验收后的指令为准。
