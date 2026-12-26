// GameRamCleaner - game mode. Closes every app except Discord, games,
// launchers, anti-cheat, drivers and Windows itself.
// Programs that still show a window after a polite close request (for example
// a "save changes?" prompt) are left open so no work is lost.
// Run with /dry to list what would close without closing anything.
// Extra programs to keep: one path fragment per line in keep.txt beside the exe.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

class GameRamCleaner
{
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
                     ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
    const uint WM_CLOSE = 0x0010;

    // Any program whose full path contains one of these stays open.
    static readonly string[] KeepPaths = {
        @"\Discord",
        // Games and launchers
        @"\steamapps\", @"\Steam\", @"\games\", @"\Riot Games\", @"\Epic Games\",
        @"\XboxGames\", @"D:\WindowsApps\", @"\Rockstar Games\", @"\Electronic Arts\",
        @"\EA Games\", @"\Ubisoft\", @"\Battle.net\", @"\GOG Galaxy\", @"\FiveM",
        @"\Roblox\", @"Minecraft", @"\javaw.exe", @"GamingApp", @"GamingServices",
        // Anti-cheat
        @"Vanguard", @"EasyAntiCheat", @"BattlEye", @"FACEIT",
        // Drivers, devices, network, security
        @"\NVIDIA Corporation\", @"\AMD\", @"\Intel\", @"\Realtek\", @"NGenuity",
        @"\Razer\", @"\Logi", @"\LGHUB\", @"\Corsair\", @"\SteelSeries\",
        @"\Tailscale\", @"\Windows Defender",
        // Belongs to other apps; exits together with its owner.
        @"\EdgeWebView\"
    };

    // Closed even though the path matches a keep rule above.
    static readonly string[] AlwaysClose = {
        "wallpaper32", "wallpaper64", "NVIDIA Broadcast", "NVIDIA Overlay"
    };

    static ulong AvailMB()
    {
        var m = new MEMORYSTATUSEX();
        m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        GlobalMemoryStatusEx(ref m);
        return m.ullAvailPhys / (1024 * 1024);
    }

    static bool Has(string text, string part)
    {
        return text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    static readonly string[] UserKeep = LoadKeepFile();

    static string[] LoadKeepFile()
    {
        try
        {
            string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "keep.txt");
            return File.ReadAllLines(file).Select(l => l.Trim())
                       .Where(l => l.Length > 0 && !l.StartsWith("#")).ToArray();
        }
        catch { return new string[0]; } // no keep file
    }

    static bool ShouldClose(string name, string path)
    {
        if (string.IsNullOrEmpty(path)) return false; // protected or unknown
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        if (path.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return false;
        if (AlwaysClose.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        return !KeepPaths.Concat(UserKeep).Any(k => Has(path, k));
    }

    // Programs to close in this user session: name -> process ids.
    static SortedDictionary<string, HashSet<uint>> FindTargets()
    {
        var result = new SortedDictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
        var self = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == self.Id || p.SessionId != self.SessionId) continue;
                if (!ShouldClose(p.ProcessName, p.MainModule.FileName)) continue;
                if (!result.ContainsKey(p.ProcessName)) result[p.ProcessName] = new HashSet<uint>();
                result[p.ProcessName].Add((uint)p.Id);
            }
            catch { /* protected or already exited - leave alone */ }
            finally { p.Dispose(); }
        }
        return result;
    }

    static List<IntPtr> VisibleWindows(HashSet<uint> pids)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, l) =>
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pids.Contains(pid) && IsWindowVisible(h) && GetWindowTextLength(h) > 0) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static void Main(string[] args)
    {
        bool dry = args.Contains("/dry");
        Console.WriteLine("=== Game Mode ===\n");
        ulong before = AvailMB();
        Console.WriteLine("Available before: {0} MB\n", before);

        var targets = FindTargets();
        if (dry)
        {
            foreach (var t in targets)
                Console.WriteLine("would close {0} ({1} processes, {2} windows)",
                    t.Key, t.Value.Count, VisibleWindows(t.Value).Count);
            return;
        }

        // 1. Ask politely, then wait up to 8 seconds for windows to close.
        foreach (var t in targets)
            foreach (var h in VisibleWindows(t.Value))
                PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        for (int i = 0; i < 16 && targets.Any(t => VisibleWindows(t.Value).Count > 0); i++)
            System.Threading.Thread.Sleep(500);

        // 2. End background leftovers. Skip programs that still show a window.
        foreach (var t in FindTargets())
        {
            if (VisibleWindows(t.Value).Count > 0)
            {
                Console.WriteLine("left open {0} (it may be asking you to save)", t.Key);
                continue;
            }
            foreach (uint id in t.Value)
            {
                try { using (var p = Process.GetProcessById((int)id)) { p.Kill(); p.WaitForExit(3000); } }
                catch { /* already exited */ }
            }
        }
        System.Threading.Thread.Sleep(1500);

        var left = FindTargets();
        foreach (var t in targets)
            if (!left.ContainsKey(t.Key)) Console.WriteLine("closed {0}", t.Key);

        ulong after = AvailMB();
        Console.WriteLine("\nAvailable after: {0} MB (freed {1} MB)", after, (long)after - (long)before);
        Console.WriteLine("\nReady to game. Press any key to exit...");
        if (!Console.IsInputRedirected) Console.ReadKey(true);
    }
}
