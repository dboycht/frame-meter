using System;
using System.IO;
using Microsoft.Win32;

internal static class LoginStartup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "FrameMeterLite";
    internal const string Argument = "--login-start";

    internal static string Command(string executable)
    {
        return "\"" + executable + "\" " + Argument;
    }

    internal static bool Matches(string command, string executable)
    {
        return string.Equals(command, Command(executable), StringComparison.OrdinalIgnoreCase);
    }

    internal static string Read()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey)) return key?.GetValue(ValueName) as string;
    }

    internal static void Write(string command)
    {
        if (command != null && command.Length > 260)
            throw new IOException(UiLanguage.Text("登录项路径超过 Windows 的长度限制。"));
        using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) {
            if (key == null) throw new IOException(UiLanguage.Text("无法修改登录项。"));
            if (command == null) key.DeleteValue(ValueName, false);
            else key.SetValue(ValueName, command, RegistryValueKind.String);
        }
    }
}
