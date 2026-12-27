# Frame Meter Lite · macOS

原生 Swift 和 AppKit 菜单栏工具，需要 macOS 13 或更高版本。解压并打开 `Frame Meter Lite.app`，从菜单栏的波形图标打开设置、切换浮窗、查看关于或退出。应用仅使用系统框架，无需管理员、辅助功能或屏幕录制权限。

- CPU 取 Mach 的系统总 CPU 计数差。内存容量来自物理内存，已用值取应用页、连线页和压缩页估算。
- 可选电池和主目录所在卷的容量。无电池或指标不可用时显示横线。卷容量是已用／总量。
- 「监控指标」可勾选系统热状态、交换空间和电池供电状态。热状态是 macOS 提供的四级状态。交换空间显示系统当前分配的已用／总量，读取失败显示横线。供电状态显示充电中、外接电源或电池供电。确认无内置电池时显示「不适用」。
- 网络上下行读取活跃以太网和 Wi-Fi 接口的 64 位字节计数，按实际采样间隔换算。首样本、接口切换、接口读数不全或计数器回绕时显示横线。有效采样区间内没有流量时显示 `0 B/s`。回环、IP 隧道和网桥不参与汇总。
- CPU 和网络在采样间隔超过 8 秒时重新建立基线，历史趋势在缺样处留空。相邻读数不足 50 毫秒时，保留上次有效基线，等下一个正常间隔再计算。
- 浮窗可选纯文字、条形和仪表盘，并设置指标、字体、配色、不透明度、宽度、列数、间距和刷新周期。微型趋势线可选 10–120 个采样点。网络折线以当前窗口的峰值作为上界。
- 「显示预设」可预览精简、条形面板或仪表盘，也可将当前样式存为命名预设。修改和删除先保留在设置草稿，点「保存并锁定」才写入，取消可回退。
- 打开设置后可拖动浮窗。保存后记录位置并恢复鼠标穿透，取消会恢复之前的显示和位置。配置独立保存在 `~/Library/Application Support/Frame Meter Lite Mac/settings.json`，与 Windows Lite 和 Electron 的配置独立。
- 预览下方的「移到屏幕右上角」会把浮窗移到设置窗口所在的屏幕。拔掉副屏时，浮窗会回到就近的可用屏幕。内容超过可用屏幕范围时会等比缩小。
- 浮窗隐藏且设置关闭时停止采样。屏幕休眠或会话停用时暂停浮窗与采样。macOS 版暂未提供 GPU 和系统级游戏 FPS。

## 显示模板

每行一个显示项，最多 10 行。留空时按指标勾选生成。模板中出现的电池或卷容量可以独立取样。双花括号会按原样显示花括号。

```text
CPU {cpu} · 内存 {ram}
已用 {ram_used} ／ {ram_total}
电池 {battery}
启动卷 {disk}
↓ {down} · ↑ {up}
热状态 {thermal} · 供电 {power}
交换空间 {swap}
```

「独立显示项」可混排文字、条形、仪表盘和趋势。每项使用自己的模板、颜色和提醒阈值，可复制、删除和调整顺序。每项最多 200 个字符，总计最多 10 项。

图表和提醒取模板里第一个已识别的数值占位符。CPU、内存和电池的占用率用百分比数值，例如 `80` 表示 80%。内存容量、启动卷和交换空间阈值用 GiB，网络阈值用 B/s。条形和仪表盘使用占用率，网络速率可使用自动缩放的趋势线。到达设定阈值时显示三角标记并切换提醒色，数据缺失时不触发。热状态和供电状态适合用文字显示。

## JSON 显示预设

在「显示预设」中导出当前草稿，或导入 JSON 并实时预览。点「保存并锁定」应用，点「取消」恢复原配置。导入的样式也可另存为命名预设。

预设使用 UTF-8 JSON，大小上限 32 KiB。根对象字段为 `schema`（`frame-meter-display`）、`version`（`1`）、`name` 和 `display`。显示字段包含整体样式、指标、模板、字体、配色、布局、趋势长度和逐项样式。每项使用 `template`、`style`（`text`、`bars`、`gauge`、`trend`）、可选 `color` 和 `alertColor`（`#RRGGBB`）、`rule`（`none`、`atLeast`、`atMost`）及 `threshold`。宽度、列数和字号按接收端范围调整。

Windows Lite 和原生 macOS 版可以互相导入显示预设。导出的结构化字段仅包含显示配置，模板原文随文件共享。导入时，本平台暂不可用的已知指标显示横线，完全未知的模板占位符保留原样。换回支持该指标的平台时会按当地数据源恢复显示。Windows Lite 保留导入的全局趋势设置供往返，其趋势以独立项样式启用。

[双端示例预设](../test/fixtures/frame-meter-display.json) 可直接导入。完成两端的构建和模型测试后，在仓库根目录运行 `bash test/preset-exchange.sh /path/to/dotnet`，检查 Mac → Windows → Mac 和 Windows → Mac → Windows 两条往返。

## 从工作区构建与验证

构建需要 Xcode 命令行工具和 Node.js。版本来自仓库根的 `package.json`。脚本默认编译当前 Mac 的架构，生成本地临时签名的 `.app` 和 ZIP 到 `out/`。
需要保留已有测试包时，用 `FRAME_METER_MAC_OUTPUT_DIR=out/macos-layout-review bash macos-lite/build.sh` 将新构建放进独立目录。

```sh
bash macos-lite/build.sh
bash macos-lite/test.sh
'out/Frame Meter Lite.app/Contents/MacOS/FrameMeterLite' --smoke-test
```

冒烟模式使用默认配置，隐藏菜单栏图标和窗口，检查组件创建、离屏渲染和实时采样。常规启动时的视觉效果和拖动手感由实机验收确认。

`bash macos-lite/test.sh --benchmark` 单独运行 8 次间隔 1 秒的无窗口采样，包含 CPU、内存、网络、模板和历史缓冲。编译后也可用 `/usr/bin/time -lp .tmp/macos-lite-tests/native-tests --benchmark` 记录采样测试进程的 CPU 时间及峰值 RSS。
