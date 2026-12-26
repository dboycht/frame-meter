# Frame Meter Lite · Windows x64

解压整包，运行 FrameMeterLite.exe。进入游戏后，右键通知区域图标打开「设置」，选左侧的「游戏采集」。按住「拖到窗口」，拖到游戏窗口上松开，再点「保存并锁定」开始采集。也可刷新列表后选择进程，或手填任务管理器显示的 .exe 名。Minecraft Java 版通常使用 javaw.exe。若 FPS 仍显示横线，检查「游戏采集」里的采集状态。包内的 PresentMon.exe 请保留在同一目录。轻量版使用 Windows 自带的 .NET Framework 4.8。

浮窗默认显示纯文字和黑色 2 像素描边。描边可关闭，也可修改颜色和 1 至 6 像素粗细。设置打开时可拖动并预览，保存后恢复鼠标穿透。支持配置 CPU、FPS、内存的显示开关和名称、字体、字号、文字颜色，以及 FPS 实际读数和目标百分比。轻量版的设置保存在 %LOCALAPPDATA%\FrameMeterLite\settings.xml。原有 Electron 版提供进度条、指标排序和更细的指标选项。

在「监控指标」里可以独立开关 1% Low、GPU 占用、专用显存、共享显存和系统内存已用／总容量。1% Low 取最近 5 秒中最慢 1% 已显示帧的平均帧时间并换算为 FPS，至少需要 100 帧。GPU 显示最忙引擎的占用率，专用和共享显存分别显示所有适配器的已用 GiB。系统未提供相应计数器时显示横线。

请将 FrameMeterLite.exe.config 保留在 EXE 旁边。该配置启用每显示器 DPI 感知，浮窗会为当前缩放比例重新绘制抗锯齿文字。首次从某个路径运行时，程序会为当前 Windows 用户把该 EXE 的高 DPI 缩放替代设为「应用程序」，需要应用变更时会自行重启一次。以后从该路径启动会保留用户在属性中做的调整。

在「浮窗外观 → 字体」可从当前 Windows 已安装的字体中选择。修改后立即预览，点「保存并锁定」记住选择，取消可恢复之前的设置。

## 浮窗与显示编辑器

「浮窗外观」可选纯文字、条形面板和仪表盘，并设置透明背景、字体、描边、强调色、面板底色和不透明度。「显示编辑器」可调整宽度、对齐、仪表盘列数、行距和内边距。右侧与桌面浮窗同步预览。

模板留空时按「监控指标」的勾选生成内容。每行是一项，最多 12 行，输入顺序就是显示顺序。下面的示例用实时占位符组合帧率和硬件读数。

```text
FPS {fps} · 1% Low {low}
GPU {gpu} · CPU {cpu}
显存 {vram} · 内存 {ram}
```

模板里使用的指标会自动取样。图形模式下，每行使用第一个可绘制的指标生成刻度。FPS 和 1% Low 以目标 FPS 作为刻度，百分比以 100% 为满刻度。显存容量没有统一的满刻度，按实际容量显示。双大括号显示原样花括号，例如 `{{fps}}` 显示为 `{fps}`。

设置侧栏和托盘菜单都可以打开「关于」，查看当前版本。

## 构建

用 Roslyn C# 编译器编译此目录的 .cs 文件，目标为 x64 Windows GUI 程序。通过 `-win32manifest` 嵌入 FrameMeter.manifest，通过 `-win32icon` 嵌入 FrameMeter.ico。从仓库根 package.json 读取版本，生成 AssemblyFileVersion 和 AssemblyInformationalVersion 编译属性。引用 .NET Framework 4.8 的 mscorlib、System、System.Core、System.Drawing、System.Windows.Forms、System.Xml 和 System.Management。交付 EXE 时附带 FrameMeterLite.exe.config、PresentMon.exe 和 PresentMon-LICENSE.txt。
