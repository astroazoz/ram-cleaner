// Setup.exe - installs or removes Game Mode (GameRamCleaner) for the current user.
// Usage: Setup.exe [/uninstall] [/quiet]
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

class Setup
{
    const string Title = "Game Mode Setup";
    const string TaskName = "GameRamCleaner";
    const string ShortcutName = "Game RAM Cleaner.lnk";
    const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameRamCleaner";

    // Program Files is writable by admins only, so the elevated task cannot be hijacked.
    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GameRamCleaner");

    static bool quiet;

    [STAThread]
    static int Main(string[] args)
    {
        bool uninstall = Array.IndexOf(args, "/uninstall") >= 0;
        quiet = Array.IndexOf(args, "/quiet") >= 0;
        try
        {
            string question = uninstall
                ? "Remove Game Mode from this PC?"
                : "Install Game Mode?\n\n" +
                  "A desktop shortcut will CLOSE your other apps (browser, editors, cloud sync and so on) " +
                  "to free RAM before gaming. It keeps Discord, common game launchers, anti-cheat, drivers " +
                  "and Windows.\n\nSave your work before using it.\n\n" +
                  "The shortcut runs with administrator rights without asking again.";
            if (!quiet && MessageBox.Show(question, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return 2;

            if (uninstall) Uninstall(); else Install();

            Tell(uninstall
                ? "Game Mode was removed."
                : "Installed. Double-click \"Game RAM Cleaner\" on your desktop before you play.\n\n" +
                  "Games installed in unusual folders: add the folder to\n" + Path.Combine(Dir, "keep.txt"),
                 MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception e)
        {
            Tell("Failed: " + e.Message, MessageBoxIcon.Error);
            return 1;
        }
    }

    static void Tell(string text, MessageBoxIcon icon)
    {
        if (!quiet) MessageBox.Show(text, Title, MessageBoxButtons.OK, icon);
    }

    static string ShortcutPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName);
    }

    static void StopCleaner()
    {
        foreach (var p in Process.GetProcessesByName(TaskName))
        {
            try { p.Kill(); p.WaitForExit(3000); }
            catch { /* already exited */ }
        }
    }

    static string Quote(string s) { return "'" + s.Replace("'", "''") + "'"; }

    static void RunPowerShell(string script)
    {
        var info = new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(
                "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; " +
                "try { " + script + " } catch { exit 1 }")));
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        using (var p = Process.Start(info))
        {
            p.WaitForExit();
            if (p.ExitCode != 0) throw new Exception("Windows could not update the scheduled task.");
        }
    }

    static void Install()
    {
        StopCleaner();
        Directory.CreateDirectory(Dir);
        string exe = Path.Combine(Dir, "GameRamCleaner.exe");
        using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream("GameRamCleaner.exe"))
        using (var dst = File.Create(exe))
            src.CopyTo(dst);

        string keep = Path.Combine(Dir, "keep.txt");
        if (!File.Exists(keep))
            File.WriteAllText(keep,
                "# Programs Game Mode must not close. One folder or file name per line.\r\n" +
                "# Example: E:\\MyGames\\\r\n");

        string uninstaller = Path.Combine(Dir, "Uninstall.exe");
        if (!string.Equals(Application.ExecutablePath, uninstaller, StringComparison.OrdinalIgnoreCase))
            File.Copy(Application.ExecutablePath, uninstaller, true);

        // Elevated task with no trigger: runs only when started from the shortcut.
        RunPowerShell(
            "$a = New-ScheduledTaskAction -Execute " + Quote(exe) + "; " +
            "$p = New-ScheduledTaskPrincipal -UserId " + Quote(WindowsIdentity.GetCurrent().Name) +
            " -LogonType Interactive -RunLevel Highest; " +
            "$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries " +
            "-ExecutionTimeLimit (New-TimeSpan -Minutes 10) -MultipleInstances IgnoreNew; " +
            "Register-ScheduledTask -TaskName " + TaskName + " -Action $a -Principal $p -Settings $s -Force | Out-Null");

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(ShortcutPath());
        link.TargetPath = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
        link.Arguments = "/run /tn \"" + TaskName + "\"";
        link.WindowStyle = 7;
        link.IconLocation = exe + ",0";
        link.Description = "Game Mode: close other apps and free RAM";
        link.Save();

        using (var key = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "Game Mode RAM Cleaner");
            key.SetValue("DisplayIcon", exe);
            key.SetValue("UninstallString", "\"" + uninstaller + "\" /uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    static void Uninstall()
    {
        StopCleaner();
        RunPowerShell("if (Get-ScheduledTask -TaskName " + TaskName + " -ErrorAction SilentlyContinue) " +
                      "{ Unregister-ScheduledTask -TaskName " + TaskName + " -Confirm:$false }");
        File.Delete(ShortcutPath());
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
        if (!Directory.Exists(Dir)) return;

        if (Application.ExecutablePath.StartsWith(Dir + "\\", StringComparison.OrdinalIgnoreCase))
        {
            // Uninstall.exe cannot delete itself while running; remove the folder shortly after exit.
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/c ping -n 6 127.0.0.1 >nul & rmdir /s /q \"" + Dir + "\"");
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.WorkingDirectory = Environment.SystemDirectory;
            Process.Start(info);
        }
        else Directory.Delete(Dir, true);
    }
}
