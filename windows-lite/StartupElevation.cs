using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;

internal static class StartupElevation
{
    internal const string RestartArgument = "--administrator-restart";

    internal static bool IsAdministrator()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static bool ShouldOffer(bool administrator, bool elevationRestart)
    {
        return !administrator && !elevationRestart;
    }

    internal static ProcessStartInfo RestartCommand(string executable)
    {
        return new ProcessStartInfo(executable, RestartArgument) {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Path.GetDirectoryName(executable)
        };
    }

    internal static bool TryRestart(string executable, out string error)
    {
        error = null;
        try {
            using (Process child = Process.Start(RestartCommand(executable))) {
                if (child != null) return true;
            }
            error = UiLanguage.Text("Windows 未启动管理员实例。");
        } catch (Win32Exception failure) {
            if (failure.NativeErrorCode != 1223) error = failure.Message;
        } catch (InvalidOperationException failure) { error = failure.Message; }
        return false;
    }
}
