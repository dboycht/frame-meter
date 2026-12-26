# Frame Meter Lite · Windows x64

解压整包，运行 FrameMeterLite.exe。右键通知区域图标进入「设置」，填写任务管理器中显示的游戏进程名，例如 game.exe。包内的 PresentMon.exe 请保留在同一目录。轻量版使用 Windows 自带的 .NET Framework 4.8。

浮窗默认显示纯文字。设置打开时可拖动并预览，保存后恢复鼠标穿透。支持配置 CPU、FPS、内存的显示开关和名称、字体、字号、文字颜色，以及 FPS 实际读数和目标百分比。轻量版的设置保存在 %LOCALAPPDATA%\FrameMeterLite\settings.xml。原有 Electron 版提供进度条、指标排序和更细的指标选项。

## 构建

用 Roslyn C# 编译器编译 FrameMeter.cs，目标为 x64 Windows GUI 程序，引用 .NET Framework 4.8 的 mscorlib、System、System.Core、System.Drawing、System.Windows.Forms、System.Xml。交付 EXE 时附带原版 Windows 包中的 PresentMon.exe 和 PresentMon-LICENSE.txt。
