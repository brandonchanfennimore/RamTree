// RAMTree for Windows: see which apps use this PC's memory as a live circle or as bars.
//
// Build:       powershell -ExecutionPolicy Bypass -File windows\build.ps1
// Self-check:  RAMTree.exe --test
// Pictures:    RAMTree.exe --screenshots <folder>   (made-up sample data, not your apps)
//
// Written for the C# 5 compiler that comes with Windows, so nothing has to be installed to build it.
// Update now:  RAMTree.exe --update   (what "Install and Restart" does, without asking)
//
// Nothing is quit unless you confirm it. The only thing it contacts is GitHub, to look for a newer version.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("RAMTree")]
[assembly: AssemblyProduct("RAMTree")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

static class Native
{
    public const int QueryLimited = 0x1000, Terminate = 0x0001;
    public delegate bool EnumProc(IntPtr window, IntPtr extra);

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [DllImport("ntdll.dll")] public static extern int NtQuerySystemInformation(int what, IntPtr buffer, int length, out int needed);
    [DllImport("ntdll.dll")] public static extern int NtQueryInformationProcess(IntPtr process, int what, IntPtr buffer, int length, out int needed);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] public static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] public static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] public static extern bool IsProcessCritical(IntPtr process, out bool critical);
    [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern int QueryDosDevice(string drive, StringBuilder target, int length);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc each, IntPtr extra);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr window, uint what);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);
}

static class Text
{
    /// Memory in the same binary units Task Manager uses.
    public static string Size(long bytes)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB" };
        double b = bytes;
        int i = 0;
        while (b >= 999.5 && i < 4) { b /= 1024; i++; }
        return b.ToString(i > 2 && b < 100 ? "0.0" : "0", CultureInfo.InvariantCulture) + " " + units[i];
    }
    public static string Percent(long n, long total)
    {
        double p = total > 0 ? (double)n / total * 100 : 0;
        return p > 0 && p < 0.1 ? "<0.1%" : p.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }
}

// ---- Sampling ----

sealed class Proc
{
    public int Pid, Parent;
    public long Started, Size;
    public string Image = "", Path = "";  // Path is empty for parts of the kernel, such as "System"
    string job;
    public string Job { get { return job ?? (job = Paths.Role(Paths.CommandLine(Pid))); } set { job = value; } }
    public string Key { get { return Path != "" ? Path : Image; } }
    public string Name { get { return Image != "" ? Image : "Process " + Pid; } }
}

static class Paths
{
    static readonly string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
    static readonly Dictionary<string, string> titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static Dictionary<string, string> devices;

    static bool Under(string path, string folder) { return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase); }

    public static bool IsSystem(string path) { return path == "" || Under(path, windows); }

    /// Turns "\Device\HarddiskVolume3\x" into "C:\x".
    static string FromDevice(string path)
    {
        if (devices == null)
        {
            devices = new Dictionary<string, string>();
            foreach (string drive in Environment.GetLogicalDrives())
            {
                var target = new StringBuilder(1024);
                if (Native.QueryDosDevice(drive.TrimEnd('\\'), target, target.Capacity) > 0) devices[target + "\\"] = drive;
            }
        }
        foreach (var d in devices) if (Under(path, d.Key)) return d.Value + path.Substring(d.Key.Length);
        if (Under(path, @"\Device\Mup\")) return @"\\" + path.Substring(12);
        if (Under(path, @"\SystemRoot\")) return windows + path.Substring(12);
        return path;
    }

    /// Asks the system rather than the process, so it also works for other users' processes.
    public static string OfProcess(int pid)
    {
        const int room = 65534;
        IntPtr info = Marshal.AllocHGlobal(24), text = Marshal.AllocHGlobal(room);
        try
        {
            Marshal.WriteInt64(info, 0, pid);
            Marshal.WriteInt64(info, 8, 0);
            Marshal.WriteInt16(info, 10, unchecked((short)room));
            Marshal.WriteIntPtr(info, 16, text);
            int needed;
            if (Native.NtQuerySystemInformation(88, info, 24, out needed) != 0) return "";
            return FromDevice(Marshal.PtrToStringUni(text, (ushort)Marshal.ReadInt16(info, 8) / 2));
        }
        finally { Marshal.FreeHGlobal(info); Marshal.FreeHGlobal(text); }
    }

    public static string CommandLine(int pid)
    {
        IntPtr process = Native.OpenProcess(Native.QueryLimited, false, pid);
        if (process == IntPtr.Zero) return "";
        const int room = 16 + 65536;
        IntPtr buffer = Marshal.AllocHGlobal(room);
        try
        {
            int needed;
            if (Native.NtQueryInformationProcess(process, 60, buffer, room, out needed) != 0) return "";
            int length = (ushort)Marshal.ReadInt16(buffer, 0) / 2;
            return length == 0 ? "" : Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 8), length);
        }
        finally { Marshal.FreeHGlobal(buffer); Native.CloseHandle(process); }
    }

    /// What a Chromium/Electron helper does, from its --type flags; "" for anything else.
    public static string Role(string args)
    {
        Match type = Regex.Match(args, @"--type=([^\s""]+)");
        if (!type.Success) return "";
        if (args.Contains("--extension-process")) return "extension";
        string t = type.Groups[1].Value;
        if (t == "renderer") return "tab / window";
        if (t == "gpu-process") return "graphics (GPU)";
        Match sub = Regex.Match(args, @"--utility-sub-type=([^.\s""]+)");
        return sub.Success ? sub.Groups[1].Value + " service" : t;
    }

    /// The name a program gives itself, such as "Google Chrome" for chrome.exe.
    public static string Title(Proc p)
    {
        string title;
        if (titles.TryGetValue(p.Key, out title)) return title;
        title = "";
        try { if (p.Path != "") title = (FileVersionInfo.GetVersionInfo(p.Path).FileDescription ?? "").Trim(); }
        catch (Exception) { }  // not readable; the file name will do
        if (title == "") title = Regex.Replace(p.Name, @"\.exe$", "", RegexOptions.IgnoreCase);
        return titles[p.Key] = title;
    }

    /// The process whose program this one belongs to: itself, or the program that started it as a helper.
    /// ponytail: a helper whose parent has ended stands on its own; job objects could tell, but need more access.
    public static Proc Owner(Proc p, IDictionary<int, Proc> all)
    {
        for (int depth = 0; depth < 32; depth++)
        {
            Proc parent;
            // A parent that started later is a different process that was given the same number.
            if (IsSystem(p.Path) || !all.TryGetValue(p.Parent, out parent) || parent.Started > p.Started || parent.Pid == p.Pid || IsSystem(parent.Path)) return p;
            string folder = parent.Path.Substring(0, parent.Path.LastIndexOf('\\') + 1);
            bool inside = folder.Length > 3 && Under(p.Path, folder)
                && p.Path.IndexOf(@"\steamapps\", StringComparison.OrdinalIgnoreCase) < 0;  // games sit inside Steam's own folder
            if (!inside && !p.Path.EndsWith(@"\msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) return p;
            p = parent;
        }
        return p;
    }
}

/// Reads every process in one call. Paths are remembered.
sealed class Sampler
{
    public Dictionary<int, Proc> Procs = new Dictionary<int, Proc>();
    int room = 1 << 20;

    public void Read()
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            while (true)
            {
                buffer = Marshal.AllocHGlobal(room);
                int needed, status = Native.NtQuerySystemInformation(5, buffer, room, out needed);
                if (status == 0) break;
                Marshal.FreeHGlobal(buffer);
                buffer = IntPtr.Zero;
                if (status != unchecked((int)0xC0000004)) return;  // anything but "too small": keep the last reading
                room = Math.Max(room * 2, needed + (1 << 16));
            }
            var next = new Dictionary<int, Proc>();
            // Field positions are those of SYSTEM_PROCESS_INFORMATION in a 64-bit process.
            for (IntPtr at = buffer; ; )
            {
                int pid = (int)Marshal.ReadInt64(at, 80);
                long started = Marshal.ReadInt64(at, 32);
                if (pid != 0)  // 0 is idle time, not a process
                {
                    Proc p;
                    if (!Procs.TryGetValue(pid, out p) || p.Started != started)
                    {
                        int length = (ushort)Marshal.ReadInt16(at, 56) / 2;
                        p = new Proc { Pid = pid, Started = started, Parent = (int)Marshal.ReadInt64(at, 88), Path = Paths.OfProcess(pid) };
                        if (length > 0) p.Image = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at, 64), length);
                        if (!p.Path.Contains("\\")) p.Path = "";
                    }
                    p.Size = Marshal.ReadInt64(at, 8);  // private working set, as in Task Manager
                    next[pid] = p;
                }
                int step = Marshal.ReadInt32(at, 0);
                if (step == 0) break;
                at = IntPtr.Add(at, step);
            }
            Procs = next;
        }
        finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
    }
}

sealed class Group
{
    public string Name;
    public long Size;
    public List<Proc> Procs = new List<Proc>();
}

sealed class Item
{
    public string Name, Detail, Kind;  // Kind names the same thing from one reading to the next
    public long Size;
    public List<Proc> Procs = new List<Proc>();  // what Quit would act on; empty when quitting makes no sense
    public bool Opens { get { return Kind == "system" || (Kind.StartsWith("program|") && Procs.Count > 1); } }
}

/// One reading, split so that every byte in use lands in exactly one place.
sealed class Snapshot
{
    public readonly long Total, Used;
    readonly Dictionary<string, Group> apps = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Group> system = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);

    public Snapshot(long total, long used, IDictionary<int, Proc> procs)
    {
        Total = total;
        Used = used;
        foreach (Proc p in procs.Values)
        {
            Proc owner = Paths.Owner(p, procs);
            var groups = Paths.IsSystem(owner.Path) ? system : apps;
            Group g;
            if (!groups.TryGetValue(owner.Key, out g)) groups[owner.Key] = g = new Group { Name = Paths.Title(owner) };
            g.Procs.Add(p);
            g.Size += p.Size;
        }
    }

    public static Snapshot Now(Sampler sampler)
    {
        sampler.Read();
        var m = new Native.MemoryStatus();
        m.Length = (uint)Marshal.SizeOf(m);
        if (!Native.GlobalMemoryStatusEx(ref m)) return null;
        return new Snapshot((long)m.Total, (long)(m.Total - m.Available), sampler.Procs);
    }

    long Unexplained { get { return Math.Max(0, Used - apps.Values.Sum(g => g.Size) - system.Values.Sum(g => g.Size)); } }

    static IEnumerable<Item> Items(Dictionary<string, Group> groups)
    {
        return groups.Select(g => new Item
        {
            Name = g.Value.Name, Size = g.Value.Size, Kind = "program|" + g.Key, Procs = g.Value.Procs,
            Detail = (g.Value.Procs.Count > 1 ? g.Value.Procs.Count + " processes · " : "") + g.Key
        });
    }
    static List<Item> Sorted(IEnumerable<Item> items)
    {
        return items.OrderByDescending(x => x.Size).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public List<Item> Overview()
    {
        return Sorted(Items(apps).Concat(new[] {
            new Item { Name = "Windows and system", Detail = "System processes, drivers and shared memory", Size = system.Values.Sum(g => g.Size) + Unexplained, Kind = "system" },
            new Item { Name = "Free memory", Detail = "Available, or holding files Windows can drop", Size = Total - Used, Kind = "free" } }));
    }

    public Group Find(string kind)
    {
        Group g;
        string key = kind.StartsWith("program|") ? kind.Substring(8) : "";
        return apps.TryGetValue(key, out g) || system.TryGetValue(key, out g) ? g : null;
    }

    /// What is inside something that opens; empty once it is gone.
    public List<Item> Children(string kind)
    {
        if (kind == "system")
        {
            var rest = new Item { Name = "Drivers and shared memory", Detail = "Not part of any one process", Size = Unexplained, Kind = "kernel" };
            return Sorted(Items(system).Concat(rest.Size > 0 ? new[] { rest } : new Item[0]));
        }
        Group g = Find(kind);
        if (g == null) return new List<Item>();
        return Sorted(g.Procs.Select(p => new Item
        {
            Name = p.Name + (p.Job == "" ? "" : " · " + p.Job), Detail = "Process " + p.Pid, Size = p.Size, Kind = "process|" + p.Pid, Procs = new List<Proc> { p }
        }));
    }
}

static class Quitter
{
    // Ending any of these takes Windows down with it.
    static readonly HashSet<string> untouchable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "csrss.exe", "smss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "lsaiso.exe" };

    /// A handle to exactly this process, or zero. `gone` means it ended, even if its number is in use again.
    static IntPtr Open(Proc p, int access, out bool gone)
    {
        gone = false;
        IntPtr h = Native.OpenProcess(access | Native.QueryLimited, false, p.Pid);
        if (h == IntPtr.Zero) { gone = Marshal.GetLastWin32Error() == 87; return h; }
        long created, exited, kernel, user;
        if (Native.GetProcessTimes(h, out created, out exited, out kernel, out user) && created == p.Started && exited == 0) return h;
        Native.CloseHandle(h);
        gone = true;
        return IntPtr.Zero;
    }

    public static List<Proc> Alive(IEnumerable<Proc> procs)
    {
        return procs.Where(p =>
        {
            bool gone;
            IntPtr h = Open(p, 0, out gone);
            if (h != IntPtr.Zero) Native.CloseHandle(h);
            return !gone;
        }).ToList();
    }

    /// Main windows of these processes.
    /// ponytail: Store apps draw inside a window of another process, so they count as having none and get the force-end warning.
    public static List<IntPtr> Windows(IEnumerable<Proc> procs)
    {
        var pids = new HashSet<int>(Alive(procs).Select(p => p.Pid));
        var found = new List<IntPtr>();
        Native.EnumWindows((w, extra) =>
        {
            int pid;
            Native.GetWindowThreadProcessId(w, out pid);
            if (!pids.Contains(pid) || !Native.IsWindowVisible(w) || Native.GetWindow(w, 4) != IntPtr.Zero) return true;
            var name = new StringBuilder(256);
            Native.GetClassName(w, name, name.Capacity);
            string c = name.ToString();
            // The desktop and taskbar: closing those asks to shut Windows down.
            if (c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd") found.Add(w);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// Closes windows the normal way, so the app can offer to save. Returns how many Windows did not let us touch.
    public static int Close(IEnumerable<Proc> procs)
    {
        return Windows(procs).Count(w => !Native.PostMessage(w, 0x0010, IntPtr.Zero, IntPtr.Zero));
    }

    /// Ends processes at once. Returns how many were refused.
    public static int End(IEnumerable<Proc> procs)
    {
        int refused = 0;
        foreach (Proc p in procs)
        {
            bool gone, critical;
            IntPtr h = Open(p, Native.Terminate, out gone);
            if (h == IntPtr.Zero) { if (!gone) refused++; continue; }
            bool never = (Paths.IsSystem(p.Path) && untouchable.Contains(p.Image)) || !Native.IsProcessCritical(h, out critical) || critical;
            if (never || !Native.TerminateProcess(h, 1)) refused++;
            Native.CloseHandle(h);
        }
        return refused;
    }
}

// ---- Updates ----

sealed class Update
{
    public const string Feed = "https://api.github.com/repos/brandonchanfennimore/RamTree/releases/latest";
    public const string DownloadPage = "https://github.com/brandonchanfennimore/RamTree/releases/latest";
    public string Version, File, Sha256;

    /// Set by build.ps1. "0.0" means built from source: such a copy does not look for updates by itself.
    public static string Current
    {
        get
        {
            var a = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(typeof(Update).Assembly, typeof(AssemblyInformationalVersionAttribute));
            return a == null ? "0.0" : a.InformationalVersion;
        }
    }

    static int[] Parts(string version)
    {
        int n;
        return version.Split('.').Select(p => int.TryParse(p, out n) ? n : 0).Concat(new[] { 0, 0, 0 }).Take(3).ToArray();
    }
    public static bool IsNewer(string a, string b)
    {
        int[] x = Parts(a), y = Parts(b);
        for (int i = 0; i < 3; i++) if (x[i] != y[i]) return x[i] > y[i];
        return false;
    }

    /// Reads GitHub's description of a release.
    public static Update Parse(string release)
    {
        var r = new JavaScriptSerializer { MaxJsonLength = 1 << 24 }.Deserialize<Dictionary<string, object>>(release);
        foreach (object item in (System.Collections.IEnumerable)r["assets"])
        {
            var asset = (Dictionary<string, object>)item;
            object digest;
            if ((string)asset["name"] != "RAMTree-Setup.exe" || !asset.TryGetValue("digest", out digest)) continue;
            string sum = digest as string ?? "";
            if (sum.StartsWith("sha256:")) return new Update { Version = ((string)r["tag_name"]).TrimStart('v'), File = (string)asset["browser_download_url"], Sha256 = sum.Substring(7) };
        }
        throw new Exception("The latest release has no download for Windows.");
    }

    static WebClient Client()
    {
        var web = new WebClient { Encoding = Encoding.UTF8 };
        web.Headers[HttpRequestHeader.UserAgent] = "RAMTree";  // GitHub refuses requests without one
        return web;
    }

    /// The newest release, or null when this copy is up to date.
    public static async Task<Update> Find(string feed)
    {
        using (WebClient web = Client())
        {
            Update update = Parse(await web.DownloadStringTaskAsync(feed));
            return IsNewer(update.Version, Current) ? update : null;
        }
    }

    /// Downloads the new version's setup, checks it and starts it. The setup waits for this copy to end, then opens the new one.
    public async Task Install()
    {
        string setup = Path.Combine(Path.GetTempPath(), "RAMTree-Setup.exe");
        using (WebClient web = Client())
        {
            byte[] data = await web.DownloadDataTaskAsync(File);
            using (SHA256 sha = SHA256.Create())
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(data)).Replace("-", ""), Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("The download is damaged.");
            System.IO.File.WriteAllBytes(setup, data);
        }
        Program.Running.Dispose();  // the setup refuses to start while this exists
        Process.Start(new ProcessStartInfo(setup, "/SILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = false });
    }
}

// ---- Views ----

static class Theme
{
    static readonly int[] light = { 0x257de0, 0xf47230, 0x00b894, 0xf2a600, 0xee7fac, 0x008a17, 0x6a4ce2 };
    static readonly int[] dark = { 0x338ced, 0xe76624, 0x00a888, 0xd28e05, 0xe24d8b, 0x0aac23, 0x9887ef };
    public static Brush[] Palette;
    public static Brush Back, Fore, Mute, Link, Rest, Free, Hover, Selected, Line;
    public static bool Dark;

    static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Brush Solid(int rgb, byte alpha = 255) { return Solid(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); }

    public static bool SystemIsDark()
    {
        object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        return v is int && (int)v == 0;
    }

    public static void Apply(bool isDark, ResourceDictionary to)
    {
        Dark = isDark;
        Palette = (isDark ? dark : light).Select(c => Solid(c)).ToArray();
        Back = Solid(isDark ? 0x202020 : 0xf6f6f6);
        Fore = Solid(isDark ? 0xf2f2f2 : 0x1d1d1f);
        Mute = Solid(isDark ? 0xa6a6ac : 0x62626a);
        Link = Solid(isDark ? 0x6cb4ff : 0x0b62c4);
        Rest = Solid(isDark ? 0x6b6f78 : 0xa9adb5);
        Free = Solid(isDark ? 0x34373d : 0xe3e5ea);
        Hover = Solid(isDark ? 0xffffff : 0x000000, 18);
        Selected = Solid(isDark ? 0xffffff : 0x000000, 34);
        Line = Solid(isDark ? 0x4a4a4f : 0xcfcfd4);
        if (SystemParameters.HighContrast)
        {
            Back = SystemColors.WindowBrush;
            Fore = Mute = Line = SystemColors.WindowTextBrush;
            Link = SystemColors.HotTrackBrush;
        }
        to["Back"] = Back; to["Fore"] = Fore; to["Mute"] = Mute; to["Link"] = Link;
        to["Hover"] = Hover; to["Selected"] = Selected; to["Line"] = Line;
    }

    public const string Styles = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='Focus'><Setter Property='Control.Template'><Setter.Value><ControlTemplate>
    <Rectangle Margin='-2' RadiusX='6' RadiusY='6' Stroke='{DynamicResource Link}' StrokeThickness='2'/></ControlTemplate></Setter.Value></Setter></Style>
  <Style TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource Fore}'/><Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Line}'/><Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='12,5'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
      <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='5'>
        <Border x:Name='over' CornerRadius='4' Padding='{TemplateBinding Padding}'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border></Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='over' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
        <Trigger Property='IsPressed' Value='True'><Setter TargetName='over' Property='Background' Value='{DynamicResource Selected}'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/></Trigger>
      </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
  <Style TargetType='RadioButton'>
    <Setter Property='Foreground' Value='{DynamicResource Fore}'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RadioButton'>
      <Border x:Name='box' Background='Transparent' BorderBrush='{DynamicResource Line}' BorderThickness='1' CornerRadius='5' Padding='12,5'><ContentPresenter/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='box' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
        <Trigger Property='IsChecked' Value='True'><Setter TargetName='box' Property='Background' Value='{DynamicResource Selected}'/><Setter TargetName='box' Property='BorderBrush' Value='{DynamicResource Mute}'/></Trigger>
      </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
  <Style TargetType='ListBoxItem'>
    <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Margin' Value='2,0'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
      <Border x:Name='box' Background='Transparent' CornerRadius='6'><ContentPresenter/></Border>
      <ControlTemplate.Triggers><Trigger Property='IsSelected' Value='True'><Setter TargetName='box' Property='Background' Value='{DynamicResource Selected}'/></Trigger></ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter></Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='12'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
      <Grid Background='Transparent'><Track x:Name='PART_Track' IsDirectionReversed='True'>
        <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>
        <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>
        <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>
          <Border Background='Transparent'><Border Background='{DynamicResource Mute}' Opacity='0.6' CornerRadius='3' Width='6'/></Border></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
      </Track></Grid></ControlTemplate></Setter.Value></Setter></Style>
</ResourceDictionary>";
}

/// Base for the two views that draw themselves.
abstract class Canvas2 : FrameworkElement
{
    static readonly Typeface regular = new Typeface("Segoe UI");
    static readonly Typeface bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    protected void Write(DrawingContext dc, string text, double x, double y, double width, double size, Brush color,
                         TextAlignment align = TextAlignment.Left, bool heavy = false)
    {
        if (width < 1) return;
        var t = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, heavy ? bold : regular, size, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        t.MaxTextWidth = width;
        t.MaxLineCount = 1;
        t.Trimming = TextTrimming.CharacterEllipsis;
        t.TextAlignment = align;
        dc.DrawText(t, new Point(x, y));
    }
}

sealed class Slice
{
    public string Name;
    public long Size;
    public Brush Color, LabelColor;
    public bool Opens;
}

struct Hit
{
    public int Slice;  // -1 for none
    public bool InHole;
}

/// The chart, as a circle or as bars.
sealed class Chart : Canvas2
{
    public List<Slice> Slices = new List<Slice>();
    public long Total, Centre;
    public string Title = "";
    public bool CanGoBack, AsBar;
    public int Hover = -1;
    public Action<int> OnHover = i => { }, OnOpen = i => { };
    public Action OnBack = () => { };

    const double Heading = 64;
    double Radius { get { return Math.Max(1, Math.Min(ActualWidth, ActualHeight) / 2 - 4); } }
    double Hole { get { return Radius * 0.575; } }
    Point Middle { get { return new Point(ActualWidth / 2, Radius + 4); } }
    double RowHeight { get { return Math.Max(1, Math.Min(46, (ActualHeight - Heading) / Math.Max(Slices.Count, 1))); } }

    public Hit Find(Point p)
    {
        var none = new Hit { Slice = -1 };
        if (AsBar)
        {
            int row = (int)Math.Floor((p.Y - Heading) / RowHeight);
            return p.X >= 0 && p.X <= ActualWidth && row >= 0 && row < Slices.Count ? new Hit { Slice = row } : none;
        }
        double x = p.X - Middle.X, y = p.Y - Middle.Y, d = Math.Sqrt(x * x + y * y);
        if (d <= Hole) return new Hit { Slice = -1, InHole = true };
        if (d >= Radius || Total <= 0) return none;
        double angle = Math.Atan2(x, -y) / (2 * Math.PI);
        if (angle < 0) angle += 1;
        double left = angle * Total;
        for (int i = 0; i < Slices.Count; i++)
        {
            left -= Slices[i].Size;
            if (left < 0) return new Hit { Slice = i };
        }
        return none;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Hit at = Find(e.GetPosition(this));
        bool clickable = at.Slice >= 0 ? Slices[at.Slice].Opens : at.InHole && CanGoBack;
        Cursor = clickable ? Cursors.Hand : Cursors.Arrow;
        if (at.Slice != Hover) OnHover(at.Slice);
    }
    protected override void OnMouseLeave(MouseEventArgs e) { OnHover(-1); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Hit at = Find(e.GetPosition(this));
        if (at.Slice >= 0) { if (Slices[at.Slice].Opens) OnOpen(at.Slice); }
        else if (at.InHole && CanGoBack) OnBack();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));  // so the pointer is seen everywhere
        if (AsBar) DrawBars(dc); else DrawRing(dc);
    }

    void Fill(DrawingContext dc, int i, Geometry shape, Pen edge)
    {
        dc.PushOpacity(Hover < 0 || Hover == i ? 1 : 0.35);
        dc.DrawGeometry(Slices[i].Color, null, shape);
        dc.Pop();
        if (edge != null) dc.DrawGeometry(null, edge, shape);
    }

    void DrawBars(DrawingContext dc)
    {
        double w = ActualWidth, room = 80, thick = Math.Max(2, Math.Min(16, RowHeight - 20));
        Write(dc, Text.Size(Centre), 0, -4, w, 28, Theme.Fore, TextAlignment.Left, true);
        Write(dc, Title, 0, 36, w, 13, Theme.Mute);
        double largest = Math.Max(1, Slices.Count == 0 ? 1 : Slices.Max(s => s.Size));
        for (int i = 0; i < Slices.Count; i++)
        {
            Slice s = Slices[i];
            double y = Heading + i * RowHeight, length = Math.Max(2, Math.Max(0, w - room) * s.Size / largest), r = Math.Min(4, Math.Min(length, thick) / 2);
            Write(dc, s.Name, 0, y - 1, w - 60, 13, Theme.Fore);
            if (Hover == i) Write(dc, Text.Percent(s.Size, Total), w - 60, y - 1, 60, 13, Theme.Mute, TextAlignment.Right);
            // Rounded at the end, square at the baseline.
            var shape = new StreamGeometry();
            using (StreamGeometryContext g = shape.Open())
            {
                double top = y + 18, end = top + thick;
                g.BeginFigure(new Point(0, top), true, true);
                g.LineTo(new Point(length - r, top), false, false);
                g.ArcTo(new Point(length, top + r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                g.LineTo(new Point(length, end - r), false, false);
                g.ArcTo(new Point(length - r, end), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                g.LineTo(new Point(0, end), false, false);
            }
            Fill(dc, i, shape, null);
            Write(dc, Text.Size(s.Size), length + 8, y + 18 + thick / 2 - 8, room - 8, 12, Theme.Mute);
        }
    }

    static Point At(Point c, double radius, double degrees)
    {
        double a = degrees * Math.PI / 180;
        return new Point(c.X + radius * Math.Cos(a), c.Y + radius * Math.Sin(a));
    }

    void DrawRing(DrawingContext dc)
    {
        Point c = Middle;
        double outer = Radius, hole = Hole, mid = (outer + hole) / 2, start = -90;
        var whole = new GeometryGroup();  // even-odd, so the smaller circle is a hole
        whole.Children.Add(new EllipseGeometry(c, outer, outer));
        whole.Children.Add(new EllipseGeometry(c, hole, hole));
        if (Total == 0) dc.DrawGeometry(Theme.Free, null, whole);
        var gap = new Pen(Theme.Back, 2);
        for (int i = 0; i < Slices.Count; i++)
        {
            Slice s = Slices[i];
            if (s.Size <= 0) continue;
            double sweep = (double)s.Size / Total * 360, end = start + sweep;
            if (sweep >= 359.9) Fill(dc, i, whole, null);
            else
            {
                var shape = new StreamGeometry();
                using (StreamGeometryContext g = shape.Open())
                {
                    g.BeginFigure(At(c, outer, start), true, true);
                    g.ArcTo(At(c, outer, end), new Size(outer, outer), 0, sweep > 180, SweepDirection.Clockwise, true, false);
                    g.LineTo(At(c, hole, end), true, false);
                    g.ArcTo(At(c, hole, start), new Size(hole, hole), 0, sweep > 180, SweepDirection.Counterclockwise, true, false);
                }
                Fill(dc, i, shape, gap);
            }
            if (sweep > 17)
            {
                Point p = At(c, mid, start + sweep / 2);
                Write(dc, Math.Round((double)s.Size / Total * 100).ToString(CultureInfo.InvariantCulture) + "%", p.X - 30, p.Y - 9, 60, 13, s.LabelColor, TextAlignment.Center, true);
            }
            start = end;
        }
        Slice over = Hover >= 0 && Hover < Slices.Count ? Slices[Hover] : null;
        double w = hole * 1.6, x = c.X - w / 2;
        Write(dc, Text.Size(over != null ? over.Size : Centre), x, c.Y - 40, w, 30, Theme.Fore, TextAlignment.Center, true);
        Write(dc, over != null ? over.Name : Title, x, c.Y + 6, w, 13, Theme.Mute, TextAlignment.Center);
        if (over != null) Write(dc, Text.Percent(over.Size, Total), x, c.Y + 28, w, 13, Theme.Mute, TextAlignment.Center);
        else if (CanGoBack) Write(dc, "Go back", x, c.Y + 28, w, 13, Theme.Link, TextAlignment.Center);
    }
}

/// One row of the list.
sealed class Row : Canvas2
{
    public Item Item;
    public string Share = "";
    public Brush Color;
    public bool Lit;
    public Row() { Height = 48; }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRoundedRectangle(Lit ? Theme.Hover : Brushes.Transparent, null, new Rect(RenderSize), 6, 6);
        if (Item == null) return;
        dc.DrawRoundedRectangle(Color, null, new Rect(10, 11, 12, 12), 3, 3);
        double right = 90, w = ActualWidth - 32 - right - 20, x = ActualWidth - right - 10;
        Write(dc, Item.Name, 32, 5, w, 14, Item.Opens ? Theme.Link : Theme.Fore);
        Write(dc, Item.Detail, 32, 25, w, 12, Theme.Mute);
        Write(dc, Text.Size(Item.Size), x, 5, right, 14, Theme.Fore, TextAlignment.Right);
        Write(dc, Share, x, 25, right, 12, Theme.Mute, TextAlignment.Right);
    }
}

// ---- App ----

sealed class Place
{
    public string Kind, Name;  // no kind: the overview
    public int Skip;
}

sealed class MainWindow : Window
{
    const string Settings = @"HKEY_CURRENT_USER\Software\RAMTree";
    readonly Snapshot sample;  // shown instead of this PC's own memory, for pictures
    readonly Sampler sampler = new Sampler();
    readonly Chart chart = new Chart();
    readonly ListBox list = new ListBox();
    readonly StackPanel crumbs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0), ClipToBounds = true };
    readonly Button back = new Button { Content = "Back" }, quit = new Button { MaxWidth = 220 };
    readonly RadioButton circle = new RadioButton { Content = "Circle", GroupName = "view" }, bars = new RadioButton { Content = "Bars", GroupName = "view", Margin = new Thickness(4, 0, 12, 0) };
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
    readonly Dictionary<string, int> colorOf = new Dictionary<string, int>();  // so colours stay put while the order changes
    List<Place> trail = new List<Place> { new Place { Name = "This PC" } };
    List<Item> items = new List<Item>();
    Snapshot snapshot;
    int colored, litRow = -1;
    bool filling;

    public MainWindow(Snapshot sample)
    {
        this.sample = sample;
        Title = "RAMTree";
        Width = 1040; Height = 680; MinWidth = 760; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Theme.Styles));
        SetTheme(Theme.SystemIsDark());
        Content = Build();

        back.Click += (s, e) => GoBack();
        quit.Click += (s, e) => QuitSelected();
        circle.Checked += (s, e) => SetView(false);
        bars.Checked += (s, e) => SetView(true);
        chart.OnHover = i => Highlight(i < colored ? i : -1, i);
        chart.OnOpen = i => { if (i < colored) Open(i); else OpenRest(); };
        chart.OnBack = GoBack;
        list.SelectionChanged += (s, e) => { if (!filling) UpdateQuit(); };
        list.ContextMenuOpening += (s, e) => { if (!FillMenu()) e.Handled = true; };
        PreviewKeyDown += OnKey;
        timer.Tick += (s, e) => Refresh();
        StateChanged += (s, e) =>
        {
            if (WindowState == WindowState.Minimized) timer.Stop();  // nobody is looking, so do nothing at all
            else if (!timer.IsEnabled) { Refresh(); timer.Start(); }
        };
        SourceInitialized += (s, e) => PaintTitleBar(this);
        UserPreferenceChangedEventHandler changed = (s, e) => Dispatcher.BeginInvoke(new Action(() => { SetTheme(Theme.SystemIsDark()); Show(false); }));
        if (sample == null) SystemEvents.UserPreferenceChanged += changed;
        Closed += (s, e) => { timer.Stop(); SystemEvents.UserPreferenceChanged -= changed; };

        object saved = Registry.GetValue(Settings, "AsBar", 0);
        bool asBar = sample == null && saved is int && (int)saved == 1;
        (asBar ? bars : circle).IsChecked = true;
        Go(trail);
        if (sample == null) timer.Start();
        Loaded += (s, e) =>
        {
            list.Focus();
            if (sample == null && Update.Current != "0.0") LookForUpdate(false);
        };
    }

    UIElement Build()
    {
        var top = new DockPanel { Margin = new Thickness(20, 14, 20, 14) };
        DockPanel.SetDock(back, Dock.Left);
        DockPanel.SetDock(quit, Dock.Right);
        DockPanel.SetDock(bars, Dock.Right);
        DockPanel.SetDock(circle, Dock.Right);
        foreach (UIElement e in new UIElement[] { back, quit, bars, circle, crumbs }) top.Children.Add(e);

        list.Background = Brushes.Transparent;
        list.BorderThickness = new Thickness(0);
        list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        list.ContextMenu = new ContextMenu();
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, "Memory use, largest first");

        var body = new Grid { Margin = new Thickness(20, 0, 20, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42, GridUnitType.Star), MaxWidth = 480 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58, GridUnitType.Star) });
        Grid.SetColumn(list, 2);
        body.Children.Add(chart);
        body.Children.Add(list);

        var help = new Button { Content = "How Memory Is Measured", Margin = new Thickness(0, 0, 8, 0) };
        help.Click += (s, e) => MessageBox.Show(this,
            "Each size is the private working set that Task Manager shows: memory in RAM that belongs to that process alone, including helpers inside the app.\n\n"
            + "Memory shared between processes, drivers and the kernel counts towards Windows and system. Free memory includes files Windows keeps around and can drop at any time.\n\n"
            + "The chart updates every 3 seconds and stops while the window is minimized.", "How memory is measured");

        var check = new Button { Content = "Check for Updates" };
        check.Click += (s, e) => LookForUpdate(true);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 12, 20, 14) };
        bottom.Children.Add(help);
        bottom.Children.Add(check);

        var root = new DockPanel();
        root.SetResourceReference(Panel.BackgroundProperty, "Back");
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(body);
        return root;
    }

    public void SetTheme(bool dark)
    {
        Theme.Apply(dark, Resources);
        Background = Theme.Back;
        PaintTitleBar(this);
    }
    static void PaintTitleBar(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        int dark = Theme.Dark ? 1 : 0;
        if (handle != IntPtr.Zero) Native.DwmSetWindowAttribute(handle, 20, ref dark, 4);  // older Windows 10 ignores this
    }

    public void SetView(bool asBar)
    {
        if (sample == null) Registry.SetValue(Settings, "AsBar", asBar ? 1 : 0);
        chart.AsBar = asBar;
        chart.Hover = -1;
        (asBar ? bars : circle).IsChecked = true;
        Show(false);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control, alt = Keyboard.Modifiers == ModifierKeys.Alt;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (ctrl && key == Key.D1) SetView(false);
        else if (ctrl && key == Key.D2) SetView(true);
        else if (key == Key.F5 || (ctrl && key == Key.R)) Refresh();
        else if (key == Key.Back || (alt && key == Key.Left)) GoBack();
        else if (key == Key.Enter && list.IsKeyboardFocusWithin) Open(list.SelectedIndex);
        else if (key == Key.Delete && list.IsKeyboardFocusWithin) QuitSelected();
        else return;
        e.Handled = true;
    }

    // ---- Browsing ----

    void Refresh()
    {
        snapshot = sample ?? Snapshot.Now(sampler) ?? snapshot;
        Show(false);
    }

    void Go(List<Place> to)
    {
        trail = to;
        colorOf.Clear();
        chart.Hover = litRow = -1;
        filling = true;
        list.SelectedIndex = -1;
        filling = false;
        if (snapshot == null) Refresh(); else Show(true);
    }

    /// Puts the current reading on screen, keeping the selection.
    void Show(bool toTop)
    {
        if (snapshot == null) return;
        List<Item> all;
        while (true)
        {
            Place p = trail[trail.Count - 1];
            all = p.Kind == null ? snapshot.Overview() : snapshot.Children(p.Kind);
            if (all.Count > p.Skip || trail.Count == 1) break;
            trail = trail.Take(trail.Count - 1).ToList();  // it quit while open
            colorOf.Clear();
        }
        Place here = trail[trail.Count - 1];
        Item was = Selected;
        items = all.Skip(here.Skip).ToList();
        long total = items.Sum(x => x.Size);

        // Colour the biggest items; fold the rest into one slice that can be opened too.
        var top = new List<Item>();
        foreach (Item x in items)
        {
            int used = top.Count(t => t.Kind != "free");
            if (x.Kind != "free" && (used >= Theme.Palette.Length || x.Size == 0 || (used > 0 && x.Size < total * 0.005))) break;
            top.Add(x);
        }
        foreach (string gone in colorOf.Keys.Where(k => top.All(t => t.Kind != k)).ToList()) colorOf.Remove(gone);
        var slices = new List<Slice>();
        foreach (Item x in top)
        {
            if (x.Kind == "free") { slices.Add(new Slice { Name = x.Name, Size = x.Size, Color = Theme.Free, LabelColor = Theme.Fore }); continue; }
            int c;
            if (!colorOf.TryGetValue(x.Kind, out c)) colorOf[x.Kind] = c = Enumerable.Range(0, Theme.Palette.Length).First(i => !colorOf.ContainsValue(i));
            slices.Add(new Slice { Name = x.Name, Size = x.Size, Color = Theme.Palette[c], LabelColor = c == 3 ? Brushes.Black : Brushes.White, Opens = x.Opens });
        }
        colored = slices.Count;
        int restCount = items.Count - colored;
        long restSize = items.Skip(colored).Sum(x => x.Size);
        if (restCount == 1 && restSize > 0)
        {
            Item x = items[colored++];
            slices.Add(new Slice { Name = x.Name, Size = x.Size, Color = Theme.Rest, LabelColor = Brushes.White, Opens = x.Opens });
        }
        else if (restSize > 0) slices.Add(new Slice { Name = restCount + " smaller items", Size = restSize, Color = Theme.Rest, LabelColor = Brushes.White, Opens = true });

        bool overview = trail.Count == 1;
        chart.Slices = slices;
        chart.Total = total;
        chart.CanGoBack = !overview;
        chart.Centre = overview ? snapshot.Used : total;
        chart.Title = overview ? "used of " + Text.Size(snapshot.Total) : here.Name;
        if (chart.Hover >= slices.Count) chart.Hover = -1;
        chart.InvalidateVisual();

        FillList(was, total);
        if (toTop && items.Count > 0) list.ScrollIntoView(list.Items[0]);
        back.IsEnabled = !overview;
        FillCrumbs();
        UpdateQuit();
    }

    void FillList(Item was, long total)
    {
        filling = true;
        while (list.Items.Count > items.Count) list.Items.RemoveAt(list.Items.Count - 1);
        while (list.Items.Count < items.Count)
        {
            int index = list.Items.Count;
            var row = new Row();
            row.MouseEnter += (s, e) => Highlight(index, index < colored ? index : -1);
            row.MouseLeave += (s, e) => Highlight(-1, -1);
            row.MouseLeftButtonUp += (s, e) => Open(index);
            list.Items.Add(new ListBoxItem { Content = row });
        }
        if (litRow >= items.Count) litRow = -1;
        for (int i = 0; i < items.Count; i++)
        {
            var holder = (ListBoxItem)list.Items[i];
            var row = (Row)holder.Content;
            row.Item = items[i];
            row.Share = Text.Percent(items[i].Size, total);
            row.Color = i < colored ? chart.Slices[i].Color : Theme.Rest;
            row.Lit = i == litRow;
            row.InvalidateVisual();
            AutomationProperties.SetName(holder, items[i].Name + ", " + Text.Size(items[i].Size) + ", " + row.Share);
        }
        list.SelectedIndex = was == null ? -1 : items.FindIndex(x => x.Kind == was.Kind);
        filling = false;
    }

    void FillCrumbs()
    {
        if (crumbs.Children.OfType<Button>().Select(b => (string)b.Tag).SequenceEqual(trail.Select(p => p.Name))) return;
        crumbs.Children.Clear();
        for (int i = 0; i < trail.Count; i++)
        {
            int depth = i + 1;
            if (i > 0) crumbs.Children.Add(new TextBlock { Text = "›", Foreground = Theme.Mute, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Tag = trail[i].Name, Content = new TextBlock { Text = trail[i].Name }, BorderThickness = new Thickness(0), Padding = new Thickness(6, 5, 6, 5) };
            b.Click += (s, e) => { if (depth < trail.Count) Go(trail.Take(depth).ToList()); };
            crumbs.Children.Add(b);
        }
    }

    Item Selected { get { int i = list.SelectedIndex; return i >= 0 && i < items.Count ? items[i] : null; } }

    void Enter(Place place) { Go(trail.Concat(new[] { place }).ToList()); }
    public void Open(string name) { Open(items.FindIndex(x => x.Name == name)); }
    void Open(int row)
    {
        if (row >= 0 && row < items.Count && items[row].Opens) Enter(new Place { Kind = items[row].Kind, Name = items[row].Name });
    }
    void OpenRest()
    {
        Place here = trail[trail.Count - 1];
        Enter(new Place { Kind = here.Kind, Name = "Smaller items", Skip = here.Skip + colored });
    }
    void GoBack() { if (trail.Count > 1) Go(trail.Take(trail.Count - 1).ToList()); }

    void Highlight(int row, int slice)
    {
        if (chart.Hover != slice) { chart.Hover = slice; chart.InvalidateVisual(); }
        if (row == litRow) return;
        foreach (int i in new[] { litRow, row })
        {
            if (i < 0 || i >= list.Items.Count) continue;
            var r = (Row)((ListBoxItem)list.Items[i]).Content;
            r.Lit = i == row;
            r.InvalidateVisual();
        }
        litRow = row;
    }

    // ---- Updating ----

    /// Runs each time the app opens. Unless you asked, it says nothing when there is no news or no connection.
    async void LookForUpdate(bool asked)
    {
        Update update = null;
        string problem = null;
        try { update = await Update.Find(Update.Feed); }
        catch (Exception e) { problem = e.Message; }  // C# 5 cannot await or show windows neatly from here
        if (!IsLoaded) return;
        if (update == null)
        {
            if (asked) MessageBox.Show(this, problem == null ? "RAMTree is up to date. You have version " + Update.Current + "." : "Could not check for updates.\n\n" + problem, "RAMTree");
            return;
        }
        if (!UpdateDialog(update.Version).ShowDialog().GetValueOrDefault()) return;
        Title = "RAMTree: downloading update…";
        try { await update.Install(); }
        catch (Exception e) { problem = e.Message; }
        Title = "RAMTree";
        if (problem == null) { Application.Current.Shutdown(); return; }
        if (IsLoaded && Ask("RAMTree could not be updated. " + problem + "\n\nYour current version still works. Open the download page to get the new one yourself?")) Process.Start(Update.DownloadPage);
    }

    public Window UpdateDialog(string version)
    {
        var install = new Button { Content = "Install and Restart", IsDefault = true };
        var skip = new Button { Content = "Skip for Now", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(install);
        buttons.Children.Add(skip);
        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 20), Width = 380 };
        body.Children.Add(new TextBlock { Text = "RAMTree " + version + " is available", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Theme.Fore });
        body.Children.Add(new TextBlock { Text = "You have version " + Update.Current + ". RAMTree will download the new version and reopen.", TextWrapping = TextWrapping.Wrap, Foreground = Theme.Mute, Margin = new Thickness(0, 8, 0, 0) });
        body.Children.Add(buttons);
        var dialog = new Window
        {
            Owner = this, Title = "RAMTree Update", Content = body, Background = Theme.Back, FontFamily = FontFamily, FontSize = FontSize,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.Resources.MergedDictionaries.Add(Resources);
        dialog.SourceInitialized += (s, e) => PaintTitleBar(dialog);
        install.Click += (s, e) => dialog.DialogResult = true;
        return dialog;
    }

    // ---- Quitting ----

    /// The selected row, or else the app that is open.
    bool QuitTarget(out string name, out List<Proc> procs)
    {
        name = null;
        procs = null;
        Item x = Selected;
        if (x != null) { name = x.Name; procs = x.Procs; }
        else
        {
            string kind = trail[trail.Count - 1].Kind;
            Group g = kind == null || snapshot == null ? null : snapshot.Find(kind);
            if (g != null) { name = g.Name; procs = g.Procs; }
        }
        return procs != null && procs.Count > 0;
    }
    void UpdateQuit()
    {
        string name;
        List<Proc> procs;
        quit.IsEnabled = QuitTarget(out name, out procs);
        quit.Content = new TextBlock { Text = quit.IsEnabled ? "Quit " + name + "…" : "Quit…", TextTrimming = TextTrimming.CharacterEllipsis };
    }
    void QuitSelected()
    {
        string name;
        List<Proc> procs;
        if (QuitTarget(out name, out procs)) ConfirmQuit(name, procs);
    }

    bool FillMenu()
    {
        Item x = Selected;
        if (x == null || x.Procs.Count == 0) return false;
        // Plain text blocks, because a menu would turn "_" in a name into a shortcut.
        var end = new MenuItem { Header = new TextBlock { Text = "Quit " + x.Name + "…" } };
        end.Click += (s, e) => ConfirmQuit(x.Name, x.Procs);
        string path = x.Kind.StartsWith("program|") ? x.Kind.Substring(8) : x.Procs[0].Path;
        var reveal = new MenuItem { Header = "Show in File Explorer", IsEnabled = File.Exists(path) };
        reveal.Click += (s, e) => Process.Start("explorer.exe", "/select,\"" + path + "\"");
        list.ContextMenu.Items.Clear();
        list.ContextMenu.Items.Add(end);
        list.ContextMenu.Items.Add(reveal);
        return true;
    }

    bool Ask(string text)
    {
        return MessageBox.Show(this, text, "RAMTree", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }

    void ConfirmQuit(string name, List<Proc> procs)
    {
        bool system = procs.Any(p => Paths.IsSystem(p.Path)), force = Quitter.Windows(procs).Count == 0;
        string text = "Quit " + name + "?\n\n" + (procs.Count > 1 ? procs.Count + " processes, " : "") + Text.Size(procs.Sum(p => p.Size)) + "."
            + (force ? " It has no window to close, so it will be ended at once. Unsaved work in it will be lost." : "")
            + (system ? " This is part of Windows. Quitting it may make your PC unstable." : "");
        if (!Ask(text)) return;
        int refused = force ? Quitter.End(procs) : Quitter.Close(procs);
        After(force ? 0.8 : 3, () =>
        {
            Refresh();
            if (refused > 0) { Refused(name, refused); return; }
            if (force || system) return;
            // Closed its window but still running: usually an app that lives on in the notification area.
            // With a window still open it is most likely asking about unsaved work, so leave it alone.
            List<Proc> left = Quitter.Alive(procs);
            if (left.Count == 0 || Quitter.Windows(left).Count > 0) return;
            if (!Ask(name + " closed its window but is still running in the background.\n\nEnd it now? Unsaved work in it will be lost.")) return;
            refused = Quitter.End(left);
            After(0.8, () => { Refresh(); if (refused > 0) Refused(name, refused); });
        });
    }
    void Refused(string name, int count)
    {
        MessageBox.Show(this, name + " could not be quit.\n\nWindows refused for " + count + " of its processes or windows, usually because they belong to the system or run as administrator.", "RAMTree");
    }
    void After(double seconds, Action action)
    {
        var once = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        once.Tick += (s, e) => { once.Stop(); if (IsLoaded) action(); };
        once.Start();
    }
}

// ---- Self-check and pictures ----

static class Program
{
    static void Check(bool ok, string what) { if (!ok) throw new Exception("FAILED: " + what); }

    static Proc Make(int pid, int parent, string path, long mb)
    {
        return new Proc { Pid = pid, Parent = parent, Started = pid, Path = path, Image = path.Substring(path.LastIndexOf('\\') + 1), Size = mb << 20, Job = "" };
    }
    static Snapshot Of(long total, long used, params Proc[] procs) { return new Snapshot(total << 20, used << 20, procs.ToDictionary(p => p.Pid)); }
    static string Sizes(IEnumerable<Item> items) { return string.Join(", ", items.Select(x => x.Name + " " + (x.Size >> 20))); }

    static void Test()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\";
        Check(Text.Size(1536L << 20) == "1.5 GB" && Text.Size(512) == "512 bytes", "size text");
        Check(Paths.Role("x --type=renderer --extension-process") == "extension", "extension role");
        Check(Paths.Role("x --type=renderer --lang=en") == "tab / window", "renderer role");
        Check(Paths.Role("x --type=gpu-process") == "graphics (GPU)", "GPU role");
        Check(Paths.Role("x --type=utility --utility-sub-type=network.mojom.NetworkService") == "network service", "utility role");
        Check(Paths.Role("x --type=utility") == "utility" && Paths.Role("x") == "", "plain roles");
        Check(Update.IsNewer("1.10", "1.9") && Update.IsNewer("2.0", "1.9.9") && Update.IsNewer("1.0.1", "1.0"), "newer version");
        Check(!Update.IsNewer("1.0", "1.0.0") && !Update.IsNewer("1.0", "1.1") && !Update.IsNewer("", "0.0"), "not a newer version");
        string release = @"{'tag_name':'v1.2','assets':[{'name':'x','browser_download_url':'https://e.com/x'},{'name':'RAMTree-Setup.exe','browser_download_url':'https://e.com/z','digest':'sha256:ab'}]}".Replace('\'', '"');
        Update found = Update.Parse(release);
        Check(found.Version == "1.2" && found.File == "https://e.com/z" && found.Sha256 == "ab", "release details");
        bool refused = false;
        try { Update.Parse(release.Replace("sha256:ab", "")); } catch (Exception) { refused = true; }
        Check(refused, "a download without a checksum was accepted");
        Check(Paths.IsSystem(win + "explorer.exe") && !Paths.IsSystem(@"C:\Program Files\A\a.exe"), "system path");

        Snapshot s = Of(1000, 600,
            Make(10, 1, @"C:\X\Chat\chat.exe", 100), Make(11, 10, @"C:\X\Chat\bin\helper.exe", 40), Make(12, 10, @"C:\X\Edge\msedgewebview2.exe", 60),
            Make(13, 12, @"C:\X\Edge\msedgewebview2.exe", 10), Make(14, 10, @"C:\X\Other\other.exe", 20),
            Make(20, 1, @"C:\X\Steam\steam.exe", 30), Make(21, 20, @"C:\X\Steam\steamapps\common\Game\game.exe", 50),
            Make(30, 40, @"C:\X\Late\part.exe", 5), Make(40, 1, @"C:\X\Late\late.exe", 5), Make(50, 1, win + "foo.exe", 80));
        string want = "Free memory 400, Windows and system 280, chat 210, game 50, steam 30, other 20, late 5, part 5";
        Check(Sizes(s.Overview()) == want, "overview: " + Sizes(s.Overview()));
        Check(Sizes(s.Children("system")) == "Drivers and shared memory 200, foo 80", "system view: " + Sizes(s.Children("system")));
        Check(s.Children(@"program|C:\X\Chat\chat.exe").Count == 4 && s.Children("program|gone").Count == 0, "app view");

        var chart = new Chart { Total = 100, AsBar = true };
        foreach (int n in new[] { 60, 40 }) chart.Slices.Add(new Slice { Name = "", Size = n });
        chart.Measure(new Size(400, 400));
        chart.Arrange(new Rect(0, 0, 400, 400));
        Check(chart.Find(new Point(5, 70)).Slice == 0 && chart.Find(new Point(5, 115)).Slice == 1, "bar hit test");
        Check(chart.Find(new Point(5, 10)).Slice == -1 && chart.Find(new Point(5, 300)).Slice == -1, "bar hit outside rows");
        chart.AsBar = false;
        Check(chart.Find(new Point(350, 200)).Slice == 0 && chart.Find(new Point(50, 190)).Slice == 1 && chart.Find(new Point(200, 200)).InHole, "circle hit test");

        var sampler = new Sampler();
        Snapshot now = Snapshot.Now(sampler);
        Check(now != null && now.Used > 0 && now.Used < now.Total && sampler.Procs.Count > 10, "live reading");
        Check(sampler.Procs.Values.Count(p => p.Path != "") > sampler.Procs.Count / 2, "most processes have a path");

        // A real process without a window: found with its arguments, not touched when its identity differs, then ended.
        Process child = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
        try
        {
            sampler.Read();
            Proc p;
            Check(sampler.Procs.TryGetValue(child.Id, out p), "child not listed");
            Check(p.Path.StartsWith(win, StringComparison.OrdinalIgnoreCase) && p.Path.EndsWith("ping.exe", StringComparison.OrdinalIgnoreCase) && p.Size > 0, "child details: " + p.Path);
            Check(Paths.CommandLine(p.Pid).Contains("-n 60"), "child arguments");
            Quitter.End(new[] { new Proc { Pid = p.Pid, Started = p.Started + 1, Path = p.Path, Image = p.Image } });
            Check(!child.WaitForExit(300), "a reused process number was ended");
            Check(Quitter.End(new[] { p }) == 0 && child.WaitForExit(5000), "child did not end");
            Check(Quitter.Alive(new[] { p }).Count == 0, "an ended process still counts as running");
        }
        finally { if (!child.HasExited) child.Kill(); }

        // A real window: closed the normal way.
        Process windowed = Process.Start(new ProcessStartInfo(win + @"System32\charmap.exe") { UseShellExecute = false });
        try
        {
            windowed.WaitForInputIdle(10000);
            Proc p = null;
            for (int i = 0; i < 50 && (p == null || Quitter.Windows(new[] { p }).Count == 0); i++)
            {
                Thread.Sleep(100);
                sampler.Read();
                sampler.Procs.TryGetValue(windowed.Id, out p);
            }
            Check(p != null && Quitter.Windows(new[] { p }).Count > 0, "window not found");
            Check(Quitter.Close(new[] { p }) == 0 && windowed.WaitForExit(5000), "window did not close");
        }
        finally { if (!windowed.HasExited) windowed.Kill(); }
        Console.WriteLine("ok");
    }

    /// Made-up apps, so that the pictures do not show what anyone really runs.
    static Snapshot Sample()
    {
        var procs = new List<Proc>();
        int pid = 500;
        Action<string, long, string> add = (path, mb, job) => { Proc p = Make(pid += 4, 1, path, mb); p.Job = job; procs.Add(p); };
        const string web = @"C:\Program Files\Browser\Browser.exe";
        add(web, 610, ""); add(web, 420, "graphics (GPU)"); add(web, 96, "network service"); add(web, 180, "extension");
        foreach (int mb in new[] { 720, 510, 340, 260, 150 }) add(web, mb, "tab / window");
        string[] names = { "Code Editor", "Music", "Chat", "Photos", "Notes", "Mail", "Calendar", "Terminal" };
        int[] sizes = { 1480, 410, 890, 640, 190, 330, 120, 85 };
        for (int i = 0; i < names.Length; i++) add(@"C:\Program Files\" + names[i] + @"\" + names[i] + ".exe", sizes[i], "");
        add(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\sample.exe", 700, "");
        return Of(16 << 10, 11 << 10, procs.ToArray());
    }

    static void Screenshots(string folder)
    {
        Directory.CreateDirectory(folder);
        var window = new MainWindow(Sample());
        window.Show();
        Action<string, Window> picture = (name, of) =>
        {
            of.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
            var root = (FrameworkElement)of.Content;
            var area = new Rect(0, 0, root.ActualWidth + root.Margin.Left + root.Margin.Right, root.ActualHeight + root.Margin.Top + root.Margin.Bottom);
            var image = new RenderTargetBitmap((int)area.Width * 2, (int)area.Height * 2, 192, 192, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) dc.DrawRectangle(of.Background, null, area);
            image.Render(back);
            image.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using (FileStream file = File.Create(Path.Combine(folder, name + ".png"))) png.Save(file);
        };
        Action<string, bool, bool> save = (name, asBar, dark) =>
        {
            window.SetTheme(dark);
            window.SetView(asBar);
            picture(name, window);
        };
        save("windows-circle", false, false);
        save("windows-bar", true, false);
        save("windows-bar-dark", true, true);
        window.Open("Browser");
        save("windows-inside-app", false, false);
        Window dialog = window.UpdateDialog("99.0");
        dialog.Show();
        picture("windows-update", dialog);
        dialog.Close();
        window.Close();
    }

    /// Tells the setup and the uninstaller (AppMutex in setup.iss) that RAMTree is running.
    public static Mutex Running;

    [STAThread]
    static int Main(string[] args)
    {
        Running = new Mutex(false, "RAMTree.Running");
        if (args.Length == 0) { new Application().Run(new MainWindow(null)); return 0; }
        try
        {
            if (args[0] == "--test") Test();
            else if (args[0] == "--screenshots" && args.Length > 1) Screenshots(args[1]);
            else if (args[0] == "--update")
            {
                Update update = Update.Find(args.Length > 1 ? args[1] : Update.Feed).GetAwaiter().GetResult();  // another feed can be named, for testing
                if (update != null) update.Install().GetAwaiter().GetResult();
                Console.WriteLine(update == null ? "Up to date (" + Update.Current + ")" : "Updating from " + Update.Current + " to " + update.Version);
            }
            else { Console.WriteLine("Usage: RAMTree.exe [--test | --screenshots <folder> | --update]"); return 2; }
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
