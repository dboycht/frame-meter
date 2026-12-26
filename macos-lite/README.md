# Frame Meter Lite · macOS

原生 Swift 和 AppKit 菜单栏工具，需要 macOS 13 或更高版本。解压并打开 `Frame Meter Lite.app`，从菜单栏的波形图标打开设置、切换浮窗、查看关于或退出。应用仅使用系统框架，无需管理员、辅助功能或屏幕录制权限。

- CPU 取 Mach 的系统总 CPU 计数差。内存容量来自物理内存，已用值取应用页、连线页和压缩页估算。
- 可选电池和主目录所在卷的容量。无电池或指标不可用时显示横线。卷容量是已用／总量。
- 网络上下行读取活跃以太网和 Wi-Fi 接口的 64 位字节计数，按实际采样间隔换算。首样本、接口切换、计数器重置或回绕后的首个区间显示横线。回环、IP 隧道和网桥不参与汇总。
- 浮窗可选纯文字、条形和仪表盘，并设置指标、字体、配色、不透明度、宽度、列数、间距和刷新周期。微型趋势线可选 10–120 个采样点。网络折线以当前窗口的峰值作为上界。
- 「显示预设」可预览精简、条形面板或仪表盘，也可将当前样式存为命名预设。修改和删除先保留在设置草稿，点「保存并锁定」才写入，取消可回退。
- 打开设置后可拖动浮窗。保存后记录位置并恢复鼠标穿透，取消会恢复之前的显示和位置。配置独立保存在 `~/Library/Application Support/Frame Meter Lite Mac/settings.json`，与 Windows Lite 和 Electron 的配置独立。
- 浮窗隐藏且设置关闭时停止采样。屏幕休眠或会话停用时暂停浮窗与采样。macOS 版暂未提供 GPU 和系统级游戏 FPS。

## 显示模板

每行一个显示项，最多 10 行。留空时按指标勾选生成。模板中出现的电池或卷容量可以独立取样。双花括号会按原样显示花括号。

```text
CPU {cpu} · 内存 {ram}
已用 {ram_used} ／ {ram_total}
电池 {battery}
启动卷 {disk}
↓ {down} · ↑ {up}
```

## 从工作区构建与验证

构建需要 Xcode 命令行工具和 Node.js。版本来自仓库根的 `package.json`。脚本默认编译当前 Mac 的架构，生成本地临时签名的 `.app` 和 ZIP 到 `out/`。

```sh
bash macos-lite/build.sh
bash macos-lite/test.sh
'out/Frame Meter Lite.app/Contents/MacOS/FrameMeterLite' --smoke-test
```

冒烟模式使用默认配置，隐藏菜单栏图标和窗口，检查组件创建、离屏渲染和实时采样。常规启动时的视觉效果和拖动手感由实机验收确认。

`bash macos-lite/test.sh --benchmark` 单独运行 8 次间隔 1 秒的无窗口采样，包含 CPU、内存、网络、模板和历史缓冲。编译后也可用 `/usr/bin/time -lp .tmp/macos-lite-tests/native-tests --benchmark` 记录采样测试进程的 CPU 时间及峰值 RSS。
