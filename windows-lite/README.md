# Frame Meter Lite · Windows x64

解压整包，运行 FrameMeterLite.exe。进入游戏后，右键通知区域图标打开「设置」，选左侧的「游戏采集」。按住「拖到窗口」，拖到游戏窗口上松开，再点「保存并锁定」开始采集。也可刷新列表后选择进程，或手填任务管理器显示的 .exe 名。Minecraft Java 版通常使用 javaw.exe。若 FPS 仍显示横线，检查「游戏采集」里的采集状态。包内的 PresentMon.exe 请保留在同一目录。轻量版使用 Windows 自带的 .NET Framework 4.8。

浮窗默认显示纯文字和黑色 2 像素描边。描边可关闭，也可修改颜色和 1 至 6 像素粗细。设置打开时可拖动并预览，保存后恢复鼠标穿透。支持配置 CPU、FPS、内存的显示开关和名称、字体、字号、文字颜色，以及 FPS 实际读数和目标百分比。轻量版的设置保存在 %LOCALAPPDATA%\FrameMeterLite\settings.xml。原有 Electron 版提供进度条、指标排序和更细的指标选项。

## 构建

用 Roslyn C# 编译器编译 FrameMeter.cs，目标为 x64 Windows GUI 程序，引用 .NET Framework 4.8 的 mscorlib、System、System.Core、System.Drawing、System.Windows.Forms、System.Xml。交付 EXE 时附带原版 Windows 包中的 PresentMon.exe 和 PresentMon-LICENSE.txt。
