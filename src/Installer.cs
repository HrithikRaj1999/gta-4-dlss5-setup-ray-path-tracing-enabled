// install_GTA_IV_DLSS5.exe - one-click setup of RTX Remix path tracing + DLSS 5 for GTA IV: The Complete Edition.
//
// Asks no questions. It finds the game, checks the packages next to this exe (and downloads any that are missing),
// backs up what it replaces, installs everything and applies settings\user.conf.
//
// Build: src\build.bat (uses the C# compiler that is part of Windows, so this file sticks to C# 5).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("GTA IV DLSS 5 / path tracing installer")]
[assembly: AssemblyProduct("gta-4-dlss5-setup-ray-path-tracing-enabled")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.6.2", FrameworkDisplayName = ".NET Framework 4.6.2")]

class SetupException : Exception
{
    public SetupException(string message) : base(message) { }
}

class Package
{
    public string Kind, File, Sha256, Url, LocalPath;
    public long Size;
}

class Card
{
    public string Name;
    public int Series;   // 20, 30, 40, 50, or 0 when it is not a GeForce RTX card
    public int Speed;    // 2 = about an RTX 5070 Ti or faster, 1 = about an RTX 4070, 0 = slower
    public int MemoryGb; // 0 = unknown
    public bool FrameGen { get { return Series >= 40; } }
    public bool Neural { get { return Series >= 50 && Speed > 0; } }
    public bool FitsHdTextures { get { return MemoryGb == 0 || MemoryGb >= 10; } }
}

// One file inside data1.bin, read in place so nothing has to be unpacked first.
class PartStream : Stream
{
    readonly FileStream file;
    readonly long start, length;
    long at;

    public PartStream(string path, long start, long length)
    {
        file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        this.start = start;
        this.length = length;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (at >= length) return 0;
        if (file.Position != start + at) file.Position = start + at;
        int n = file.Read(buffer, offset, (int)Math.Min(count, length - at));
        at += n;
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long to = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? at + offset : length + offset;
        if (to < 0) throw new IOException("Seek before the start of the file.");
        return at = to;
    }

    public override bool CanRead { get { return true; } }
    public override bool CanSeek { get { return true; } }
    public override bool CanWrite { get { return false; } }
    public override long Length { get { return length; } }
    public override long Position { get { return at; } set { Seek(value, SeekOrigin.Begin); } }
    public override void Flush() { }
    public override void SetLength(long value) { throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    protected override void Dispose(bool disposing) { if (disposing) file.Dispose(); base.Dispose(disposing); }
}

class PlannedFile
{
    public Package Package;
    public string Entry;   // name inside the zip
    public string Target;  // path relative to the game folder, with backslashes
    public long Length;
}

static class Program
{
    const string SupportedVersion = "1.2.0.59";
    const string BaseModCommit = "c8bad49d384a4f38d48276685cf7f02d2cf34bb4";
    const string CompatRoot = "GTAIV-Remix-CompatibilityMod/";
    const string FusionFixRoot = "_installer_options/FusionFix_RTXRemixFork/";
    const string ModeRoot = "_installer_options/mode_fullscreen/";
    const string FusionFixCfg = @"plugins\GTAIV.EFLC.FusionFix.cfg";
    const string CompSettings = @"rtx_comp\comp_settings.toml";
    const string WeatherPresets = @"rtx_comp\weather_presets\";
    const string CarSettings = "a_dlss5_cars.toml";
    const string HdFolder = "A_WARCACORTX";
    const string HdFixes = "0_dlss5_hd_fixes"; // Remix uses the first mod by name, so this one wins over the pack
    const string NikoRoot = "Back from Vice City 1.1/GTA IV files/";
    const string NikoRtxRoot = "Back from Vice City 1.1 RTX/";
    const long BackupLimit = 64L * 1024 * 1024;

    static string root;
    static Dictionary<string, long[]> bin; // data1.bin: name -> offset and length, or null when the loose folders are used
    static string backupDir;
    static StreamWriter log;
    static bool dryRun, noPause, elevated, hdAnyway, noNiko;
    static string gameArg, gpuArg;
    static int vramArg;
    static readonly FieldInfo CrcField = typeof(ZipArchiveEntry).GetField("_crc32", BindingFlags.NonPublic | BindingFlags.Instance);

    static int Main(string[] args)
    {
        root = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            if (a == "--game" && i + 1 < args.Length) gameArg = args[++i];
            else if (a == "--dry-run") dryRun = true;
            else if (a == "--no-pause") noPause = true;
            else if (a == "--elevated") elevated = true;
            else if (a == "--hd-textures") hdAnyway = true;
            else if (a == "--no-niko") noNiko = true;
            else if (a == "--gpu" && i + 1 < args.Length) gpuArg = args[++i];
            else if (a == "--vram" && i + 1 < args.Length && int.TryParse(args[i + 1], out vramArg)) i++;
            else
            {
                Console.WriteLine("Options: --game \"<folder with GTAIV.exe>\"  --dry-run (check only, change nothing)  --no-pause");
                Console.WriteLine("         --hd-textures (install them on a card with little memory too)");
                Console.WriteLine("         --no-niko (keep the original Niko)");
                Console.WriteLine("         --gpu \"RTX 4070\" --vram 12 (use the settings for this card instead of the one found)");
                return 2;
            }
        }

        OpenLog();
        int code;
        try
        {
            code = Run();
        }
        catch (SetupException e)
        {
            Fail(e.Message);
            code = 1;
        }
        catch (Exception e)
        {
            Fail("Unexpected error: " + e.Message);
            if (log != null) log.WriteLine(e.ToString());
            code = 1;
        }
        if (log != null) log.Dispose();
        if (!noPause && !Console.IsInputRedirected)
        {
            Console.WriteLine();
            Console.Write("Press any key to close this window...");
            Console.ReadKey(true);
        }
        return code;
    }

    static int Run()
    {
        Say("GTA IV - DLSS 5 + path tracing one-click installer", ConsoleColor.Cyan);
        if (dryRun) Say("Check only: nothing will be changed.", ConsoleColor.Yellow);

        OpenBin();

        Step(1, "Finding GTA IV");
        string game = FindGame();
        string version = FileVersionInfo.GetVersionInfo(Path.Combine(game, "GTAIV.exe")).FileVersion ?? "unknown";
        version = version.Replace(" ", "").Replace(",", ".");
        Say("  Game:    " + game);
        Say("  Version: " + version);
        if (!version.StartsWith("1.2."))
            throw new SetupException("This is GTA IV " + version + ". The mod needs the Complete Edition (" + SupportedVersion + "). Update the game in Steam or the Rockstar launcher, then run this again.");
        if (version != SupportedVersion)
            Warn("The mod was made for " + SupportedVersion + ". It may not work properly with " + version + ".");

        if (!dryRun)
        {
            if (!CanWrite(game)) return RelaunchElevated(game);
            WaitUntilGameCloses(game);
        }

        Step(2, "Checking this PC");
        Card card = DetectCard();
        bool windows10 = WindowsBuild() < 22000;
        Say("  Windows: " + (windows10 ? "10" : "11"));
        if (!File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "d3dx9_43.dll")))
            Warn("DirectX 9 files are missing. If the game does not start, install the 'DirectX End-User Runtimes (June 2010)' from microsoft.com.");

        Step(3, "Checking the packages");
        List<Package> packages = LoadManifest();
        Package hd = packages.FirstOrDefault(p => p.Kind == "hdtextures");
        packages.Remove(hd);
        Package niko = packages.FirstOrDefault(p => p.Kind == "niko"), nikoRtx = packages.FirstOrDefault(p => p.Kind == "niko-rtx");
        packages.Remove(niko);
        packages.Remove(nikoRtx);
        GetPackages(packages);
        if (niko != null && !noNiko)
        {
            // The RTX materials only fit the new model, so they are never installed alone.
            if (!FindOptional(niko)) Say("  New Niko: not found (optional, see README)");
            else
            {
                packages.Add(niko);
                if (nikoRtx != null && FindOptional(nikoRtx)) packages.Add(nikoRtx);
                else Warn("New Niko: the 'RTX Materials' file is missing, so his skin and hair will look plain.");
            }
        }
        if (hd != null && !card.FitsHdTextures && !hdAnyway && !File.Exists(Path.Combine(game, @"rtx-remix\mods\" + HdFolder + @"\mod.usd")))
        {
            Warn("HD textures are skipped: they need about 10 GB of graphics memory, this card has " + card.MemoryGb + " GB. To install them anyway, start this exe with --hd-textures.");
            hd = null;
        }
        Dictionary<string, long> hdFiles = hd == null ? null : OpenHdPack(hd);
        bool hdThere = hdFiles != null && HdFilesIn(Path.Combine(game, @"rtx-remix\mods"), hdFiles);

        Step(4, "Installing the files");
        List<PlannedFile> plan = BuildPlan(packages, windows10);
        Say("  " + plan.Count + " files, " + Gb(plan.Sum(p => p.Length)));
        if (dryRun)
        {
            CheckSpace(game, plan, hdFiles == null || hdThere ? 0 : hdFiles.Values.Sum());
            Say("");
            Say("Check finished. Everything is ready to install.", ConsoleColor.Green);
            return 0;
        }
        CheckSpace(game, plan, hdFiles == null || hdThere ? 0 : hdFiles.Values.Sum());
        backupDir = Path.Combine(game, "_backup_dlss5_setup_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss"));
        MoveConflictsAside(game);
        int written, same, kept;
        Install(game, plan, out written, out same, out kept);
        if (hdThere) Say("  HD textures: already up to date (" + hdFiles.Count + " files)");
        else if (hdFiles != null) hdThere = InstallHdPack(game, hd, hdFiles);
        if (File.Exists(Path.Combine(game, @"rtx-remix\mods\" + HdFolder + @"\mod.usd"))) InstallHdFixes(game);

        Step(5, "Applying the settings");
        ApplyUserConf(game, card);
        ApplyFusionFixCfg(game, packages);
        ApplySkyAndCars(game);
        bool coloursDone = ApplyCompSettings(game);
        WriteMarkers(game);

        Step(6, "Checking the result");
        int bad = plan.Count(p => !File.Exists(Long(Path.Combine(game, p.Target))));
        if (bad > 0)
            throw new SetupException(bad + " files are missing after installing. Your antivirus may have removed them. Check its history, then run this again.");
        Say("  All " + plan.Count + " files are in place (" + written + " written, " + same + " already up to date" + (kept > 0 ? ", " + kept + " newer NVIDIA files kept" : "") + ").");
        if (Directory.Exists(backupDir)) Say("  Replaced files were saved in: " + backupDir);

        Say("");
        Say("DONE. Start GTA IV the normal way.", ConsoleColor.Green);
        Say("  Alt+X  all graphics settings (change them, then press Save Settings)");
        Say("  F4     mod menu");
        Say("  The first start takes a few minutes while shaders are built.");
        if (hd != null && !hdThere && !File.Exists(Path.Combine(game, @"rtx-remix\mods\" + HdFolder + @"\mod.usd")))
        {
            Say("");
            Say("OPTIONAL: sharper walls, roads and cars with the free HD texture pack", ConsoleColor.Yellow);
            Say("  Its author allows downloads only from Nexus Mods, with your own free login:");
            Say("  " + hd.Url);
            Say("  Save it in your Downloads folder and run this installer again. It does the rest.");
        }
        if (!coloursDone && !noPause && !Console.IsInputRedirected) FinishColoursAfterFirstStart(game);
        else if (!coloursDone) Say("  After the first start, close the game and run this again to finish the colours.");
        return 0;
    }

    // ---------------------------------------------------------------- finding the game

    static string FindGame()
    {
        if (gameArg != null)
        {
            string g = Normalize(gameArg);
            if (g == null) throw new SetupException("GTAIV.exe was not found in: " + gameArg);
            return g;
        }

        List<string> found = new List<string>();
        foreach (string c in Candidates())
        {
            string g = Normalize(c);
            if (g != null && !found.Contains(g, StringComparer.OrdinalIgnoreCase)) found.Add(g);
        }
        if (found.Count == 0)
        {
            Say("  Not registered in Windows or Steam. Searching the drives, this can take a minute...");
            found.AddRange(ScanDrives());
        }
        if (found.Count > 0)
        {
            if (found.Count > 1)
                foreach (string f in found) Say("  Found: " + f);
            return found.FirstOrDefault(f => VersionOf(f) == SupportedVersion) ?? found[0];
        }
        if (noPause || Console.IsInputRedirected)
            throw new SetupException("GTA IV was not found. Install it first, or use: --game \"<folder with GTAIV.exe>\"");

        // Last resort only: nothing on this PC looks like GTA IV.
        Warn("GTA IV was not found on this PC.");
        Console.Write("  Drag GTAIV.exe into this window and press Enter: ");
        string typed = Normalize(Console.ReadLine() ?? "");
        if (typed == null) throw new SetupException("That is not a GTA IV folder.");
        return typed;
    }

    static string VersionOf(string game)
    {
        return (FileVersionInfo.GetVersionInfo(Path.Combine(game, "GTAIV.exe")).FileVersion ?? "").Replace(" ", "").Replace(",", ".");
    }

    static string Normalize(string path)
    {
        try
        {
            path = path.Trim().Trim('"').Replace('/', '\\');
            if (path.Length == 0) return null;
            if (path.EndsWith("GTAIV.exe", StringComparison.OrdinalIgnoreCase)) path = Path.GetDirectoryName(path);
            foreach (string p in new[] { path, Path.Combine(path, "GTAIV") })
                if (File.Exists(Path.Combine(p, "GTAIV.exe"))) return Path.GetFullPath(p).TrimEnd('\\');
        }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
        return null;
    }

    static IEnumerable<string> Candidates()
    {
        List<string> list = new List<string>();
        foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            Add(list, Reg(RegistryHive.LocalMachine, view, @"SOFTWARE\Rockstar Games\Grand Theft Auto IV", "InstallFolder"));
            using (RegistryKey hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (RegistryKey un = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
            {
                if (un == null) continue;
                foreach (string name in un.GetSubKeyNames())
                    using (RegistryKey k = un.OpenSubKey(name))
                    {
                        string title = k == null ? null : k.GetValue("DisplayName") as string;
                        if (title != null && title.IndexOf("Grand Theft Auto IV", StringComparison.OrdinalIgnoreCase) >= 0)
                            Add(list, k.GetValue("InstallLocation") as string);
                    }
            }
        }

        List<string> steam = new List<string>();
        Add(steam, Reg(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Steam", "SteamPath"));
        Add(steam, Reg(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Valve\Steam", "InstallPath"));
        foreach (string s in steam.ToArray())
        {
            string vdf = Path.Combine(s.Replace('/', '\\'), @"steamapps\libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s*\"([^\"]+)\""))
                steam.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        }
        foreach (string s in steam)
        {
            string apps = Path.Combine(s.Replace('/', '\\'), "steamapps");
            string acf = Path.Combine(apps, "appmanifest_12210.acf");
            string dir = "Grand Theft Auto IV";
            if (File.Exists(acf))
            {
                Match m = Regex.Match(File.ReadAllText(acf), "\"installdir\"\\s*\"([^\"]+)\"");
                if (m.Success) dir = m.Groups[1].Value;
            }
            list.Add(Path.Combine(apps, "common", dir));
        }
        return list;
    }

    static void Add(List<string> list, string value)
    {
        if (!string.IsNullOrWhiteSpace(value)) list.Add(value);
    }

    static string Reg(RegistryHive hive, RegistryView view, string key, string value)
    {
        using (RegistryKey h = RegistryKey.OpenBaseKey(hive, view))
        using (RegistryKey k = h.OpenSubKey(key))
            return k == null ? null : k.GetValue(value) as string;
    }

    static List<string> ScanDrives()
    {
        string[] skip = { "Windows", "$Recycle.Bin", "System Volume Information", "ProgramData", "AppData", "node_modules" };
        List<string> found = new List<string>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
            Queue<KeyValuePair<string, int>> queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(d.RootDirectory.FullName, 0));
            while (queue.Count > 0)
            {
                KeyValuePair<string, int> dir = queue.Dequeue();
                try
                {
                    if (File.Exists(Path.Combine(dir.Key, "GTAIV.exe"))) found.Add(dir.Key.TrimEnd('\\'));
                    if (dir.Value >= 7) continue;
                    foreach (DirectoryInfo sub in new DirectoryInfo(dir.Key).GetDirectories())
                        if ((sub.Attributes & FileAttributes.ReparsePoint) == 0 && !skip.Contains(sub.Name, StringComparer.OrdinalIgnoreCase))
                            queue.Enqueue(new KeyValuePair<string, int>(sub.FullName, dir.Value + 1));
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }
        return found;
    }

    // ---------------------------------------------------------------- this PC

    static bool CanWrite(string game)
    {
        string probe = Path.Combine(game, "_dlss5_setup_write_test.tmp");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    static int RelaunchElevated(string game)
    {
        if (elevated || new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            throw new SetupException("Windows does not allow writing to " + game + ". Check the folder's permissions.");
        Say("  This folder needs administrator rights. Windows will ask for permission now.");
        ProcessStartInfo psi = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--elevated --game \"" + game + "\""
            + (hdAnyway ? " --hd-textures" : "") + (gpuArg != null ? " --gpu \"" + gpuArg + "\"" : "") + (vramArg > 0 ? " --vram " + vramArg : ""));
        psi.Verb = "runas";
        psi.UseShellExecute = true;
        if (log != null) { log.Dispose(); log = null; }
        try
        {
            using (Process p = Process.Start(psi))
            {
                p.WaitForExit();
                noPause = true;
                return p.ExitCode;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new SetupException("Administrator permission was declined, so nothing was installed.");
        }
    }

    static void WaitUntilGameCloses(string game)
    {
        bool told = false;
        while (RunsFrom(game, "GTAIV") || RunsFrom(game, "NvRemixBridge"))
        {
            if (!told) Warn("GTA IV is running. Save and close it - the installation continues by itself.");
            told = true;
            Thread.Sleep(2000);
        }
    }

    static bool RunsFrom(string game, string processName)
    {
        foreach (Process p in Process.GetProcessesByName(processName))
            using (p)
                try
                {
                    if (p.MainModule.FileName.StartsWith(game + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (System.ComponentModel.Win32Exception) { return true; } // not readable: better to wait than to break it
                catch (InvalidOperationException) { } // it closed in the meantime
        return false;
    }

    static Card DetectCard()
    {
        List<Card> cards = new List<Card>();
        if (gpuArg != null) cards.Add(RateCard(gpuArg, 0));
        else
            try
            {
                using (ManagementObjectSearcher q = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                    foreach (ManagementBaseObject o in q.Get())
                    {
                        string name = Convert.ToString(o["Name"]);
                        cards.Add(RateCard(name, MemoryOf(name)));
                    }
            }
            catch (ManagementException) { }

        Card best = cards.OrderByDescending(c => c.Series > 0).ThenByDescending(c => c.Speed).ThenByDescending(c => c.Series).FirstOrDefault() ?? RateCard("unknown", 0);
        if (vramArg > 0) best.MemoryGb = vramArg;
        Say("  Graphics: " + best.Name + (best.MemoryGb > 0 ? " (" + best.MemoryGb + " GB)" : ""));
        if (best.Series == 0) Warn("No GeForce RTX card was found. Path tracing will probably run very slowly or not at all.");
        Say("  DLSS 5 neural rendering: " + (best.Neural ? "ON" : best.Series >= 50 ? "OFF to save speed (you can switch it on with Alt+X)" : "OFF (needs an RTX 50 card)"));
        Say("  Frame generation:        " + (best.FrameGen ? "ON" : "OFF (needs an RTX 40 or 50 card)"));
        Say("  Quality:                 " + (best.Speed == 2 ? "full" : best.Speed == 1 ? "medium, to keep the game smooth on this card" : "light, to keep the game as smooth as possible on this card"));
        if (best.Speed == 0) Say("  Tip: a screen resolution of 1920x1080 makes the biggest difference on this card.");
        return best;
    }

    // A rough order of speed. Laptop versions are about one step slower than desktop cards with the same number.
    static Card RateCard(string name, int memoryGb)
    {
        Card c = new Card();
        c.Name = name;
        c.MemoryGb = memoryGb;
        Match m = Regex.Match(name, @"\bRTX\s*([2-9]0)([5-9]0)(\s*Ti)?\b", RegexOptions.IgnoreCase);
        if (!m.Success) return c;
        c.Series = int.Parse(m.Groups[1].Value);
        int model = int.Parse(m.Groups[2].Value) + (m.Groups[3].Success ? 5 : 0); // 5070 Ti = 75
        if (c.Series >= 50) c.Speed = model >= 75 ? 2 : model >= 65 ? 1 : 0;
        else if (c.Series == 40) c.Speed = model >= 80 ? 2 : model >= 70 ? 1 : 0;
        if (c.Speed > 0 && Regex.IsMatch(name, "laptop|max-q|mobile", RegexOptions.IgnoreCase)) c.Speed--;
        return c;
    }

    // Win32_VideoController stops counting at 4 GB, so this reads the size the driver stored in the registry.
    static int MemoryOf(string name)
    {
        const string key = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        double best = 0;
        using (RegistryKey h = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (RegistryKey k = h.OpenSubKey(key))
        {
            if (k == null) return 0;
            foreach (string sub in k.GetSubKeyNames().Where(n => Regex.IsMatch(n, @"^\d{4}$")))
                try
                {
                    using (RegistryKey c = k.OpenSubKey(sub))
                    {
                        if (!name.Equals(c.GetValue("DriverDesc") as string, StringComparison.OrdinalIgnoreCase)) continue;
                        object v = c.GetValue("HardwareInformation.qwMemorySize");
                        if (v is long) best = Math.Max(best, (long)v);
                        else if (v is byte[] && ((byte[])v).Length == 8) best = Math.Max(best, BitConverter.ToInt64((byte[])v, 0));
                    }
                }
                catch (System.Security.SecurityException) { }
        }
        return (int)Math.Round(best / (1 << 30));
    }

    static int WindowsBuild()
    {
        int build;
        int.TryParse(Reg(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber"), out build);
        return build;
    }

    // ---------------------------------------------------------------- packages

    // The private setup has everything in data1.bin: the files one after another, then a list of
    // "offset|length|name" lines, then the position of that list (8 bytes) and the mark "GTA4DATA".
    static void OpenBin()
    {
        string path = Path.Combine(root, "data1.bin");
        if (!File.Exists(path)) return;
        Dictionary<string, long[]> list = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (BinaryReader r = new BinaryReader(f))
        {
            const string damaged = "data1.bin is damaged or was not copied completely. Copy it again.";
            if (f.Length < 16) throw new SetupException(damaged);
            f.Position = f.Length - 16;
            long at = r.ReadInt64();
            if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "GTA4DATA" || at < 0 || at > f.Length - 16) throw new SetupException(damaged);
            f.Position = at;
            foreach (string line in Encoding.UTF8.GetString(r.ReadBytes((int)(f.Length - 16 - at))).Split('\n'))
            {
                string[] p = line.Split('|');
                if (p.Length == 3) list[p[2]] = new[] { long.Parse(p[0], CultureInfo.InvariantCulture), long.Parse(p[1], CultureInfo.InvariantCulture) };
            }
        }
        bin = list;
    }

    static bool HasData(string name)
    {
        return bin != null ? bin.ContainsKey(name) : File.Exists(Path.Combine(root, name));
    }

    static Stream OpenData(string name)
    {
        long[] part;
        if (bin != null && bin.TryGetValue(name, out part)) return new PartStream(Path.Combine(root, "data1.bin"), part[0], part[1]);
        return new FileStream(Path.Combine(root, name), FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    static string[] DataLines(string name)
    {
        if (!HasData(name)) throw new SetupException(name + " is missing. Copy the setup folder again.");
        using (StreamReader r = new StreamReader(OpenData(name)))
            return r.ReadToEnd().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
    }

    static bool InBin(Package p)
    {
        return bin != null && bin.ContainsKey(@"packages\" + p.File);
    }

    static Stream OpenPackage(Package p)
    {
        return InBin(p) ? OpenData(@"packages\" + p.File)
            : new FileStream(p.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
    }

    static ZipArchive OpenZip(Package p)
    {
        return new ZipArchive(OpenPackage(p), ZipArchiveMode.Read);
    }

    static List<Package> LoadManifest()
    {
        if (!HasData(@"packages\packages.txt"))
            throw new SetupException("The setup files are missing. Keep this exe next to 'packages' and 'settings', or next to data1.bin and data2.bin.");
        List<Package> list = new List<Package>();
        foreach (string raw in DataLines(@"packages\packages.txt"))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            string[] f = line.Split('|');
            if (f.Length != 5) throw new SetupException("Bad line in packages.txt: " + line);
            Package p = new Package();
            p.Kind = f[0]; p.File = f[1]; p.Size = long.Parse(f[2], CultureInfo.InvariantCulture); p.Sha256 = f[3]; p.Url = f[4];
            p.LocalPath = bin != null && p.Kind == "hdtextures" ? Path.Combine(root, "data2.bin") : Path.Combine(root, "packages", p.File);
            list.Add(p);
        }
        return list;
    }

    static bool HasRightSize(Package p)
    {
        if (InBin(p)) return bin[@"packages\" + p.File][1] == p.Size;
        return File.Exists(p.LocalPath) && (p.Size == 0 || new FileInfo(p.LocalPath).Length == p.Size);
    }

    static void GetPackages(List<Package> packages)
    {
        // A file with the wrong size is a Git LFS placeholder: the repo has it, but it was not downloaded.
        if (packages.Any(p => File.Exists(p.LocalPath) && !HasRightSize(p)) && !dryRun) GitLfsPull();

        // The base mod is either packed in this repo (basemod) or downloaded from its author (basemod-source).
        bool packed = packages.Any(p => p.Kind == "basemod") && packages.All(p => p.Kind != "basemod" || HasRightSize(p));
        if (packed || packages.Any(p => p.Kind == "basemod-source"))
            packages.RemoveAll(p => p.Kind == (packed ? "basemod-source" : "basemod"));

        foreach (Package p in packages)
        {
            if (!HasRightSize(p))
            {
                if (p.Url.Length == 0)
                    throw new SetupException(p.File + " is missing. Run 'git lfs install' and 'git lfs pull' in this folder, then start the installer again.");
                if (dryRun)
                {
                    Say("  " + p.File + ": missing, would be downloaded" + (p.Size > 0 ? " (" + Gb(p.Size) + ")" : ""));
                    throw new SetupException("Packages are missing, so the check stops here. A normal run downloads them.");
                }
                Download(p);
            }
            if (p.Size == 0) continue; // checked when it was downloaded, and file by file while unpacking
            Progress bar = new Progress("  Checking " + p.File, p.Size);
            string hash = Sha256(p, bar);
            bar.Done();
            if (!hash.Equals(p.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new SetupException(p.File + " is damaged (wrong checksum). " + (InBin(p) ? "Copy data1.bin again." : "Delete it from 'packages' and run this again."));
        }
    }

    static void GitLfsPull()
    {
        if (!Directory.Exists(Path.Combine(root, ".git"))) return;
        Say("  Some packages are not downloaded yet. Getting them with Git LFS...");
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("git", "lfs pull");
            psi.WorkingDirectory = root;
            psi.UseShellExecute = false;
            using (Process p = Process.Start(psi)) p.WaitForExit();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Warn("Git was not found. Trying the official download links instead.");
        }
    }

    static void Download(Package p)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        Directory.CreateDirectory(Path.GetDirectoryName(p.LocalPath));
        string part = p.LocalPath + ".part";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (have > p.Size || p.Size == 0) { File.Delete(part); have = 0; }
                if (have < p.Size || p.Size == 0)
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(p.Url);
                    req.UserAgent = "gta4-dlss5-setup";
                    req.ReadWriteTimeout = 60000;
                    if (have > 0) req.AddRange(have);
                    Progress bar = new Progress("  Downloading " + p.File, p.Size);
                    using (HttpWebResponse res = (HttpWebResponse)req.GetResponse())
                    {
                        bool resumed = res.StatusCode == HttpStatusCode.PartialContent;
                        using (Stream src = res.GetResponseStream())
                        using (FileStream dst = new FileStream(part, resumed ? FileMode.Append : FileMode.Create))
                        {
                            if (resumed) bar.Add(have);
                            byte[] buf = new byte[1 << 20];
                            int n;
                            while ((n = src.Read(buf, 0, buf.Length)) > 0) { dst.Write(buf, 0, n); bar.Add(n); }
                        }
                    }
                    bar.Done();
                }
                if (p.Size > 0 && new FileInfo(part).Length != p.Size) throw new IOException("incomplete download");
                if (p.Size == 0)
                    try { using (ZipFile.OpenRead(part)) { } }
                    catch (InvalidDataException) { throw new IOException("incomplete download"); }
                if (File.Exists(p.LocalPath)) File.Delete(p.LocalPath);
                File.Move(part, p.LocalPath);
                return;
            }
            catch (Exception e)
            {
                if (!(e is WebException) && !(e is IOException)) throw;
                if (attempt == 5) throw new SetupException("Could not download " + p.File + ": " + e.Message);
                Warn("Download interrupted (" + e.Message + "). Trying again...");
                Thread.Sleep(3000 * attempt);
            }
        }
    }

    static string Sha256(Package p, Progress bar)
    {
        using (SHA256 sha = new SHA256Cng())
        using (Stream f = OpenPackage(p))
        {
            byte[] buf = new byte[4 << 20];
            int n;
            while ((n = f.Read(buf, 0, buf.Length)) > 0) { sha.TransformBlock(buf, 0, n, null, 0); bar.Add(n); }
            sha.TransformFinalBlock(buf, 0, 0);
            return BitConverter.ToString(sha.Hash).Replace("-", "");
        }
    }

    // ---------------------------------------------------------------- installing

    // Decides which zip entry ends up at which path. Later packages win over earlier ones.
    static List<PlannedFile> BuildPlan(List<Package> packages, bool windows10)
    {
        Dictionary<string, PlannedFile> plan = new Dictionary<string, PlannedFile>(StringComparer.OrdinalIgnoreCase);
        foreach (Package p in packages)
        {
            string[] roots = p.Kind == "compat" ? new[] { CompatRoot, FusionFixRoot, ModeRoot }
                : p.Kind == "basemod-source" ? new[] { "gta4-rtx-base-mod-" + BaseModCommit + "/mods/" }
                : p.Kind == "niko" ? new[] { NikoRoot }
                : p.Kind == "niko-rtx" ? new[] { NikoRtxRoot + "0_NikoGTA6/", NikoRtxRoot + "0_NikoGTA6Young/" } : new[] { "" };
            using (ZipArchive zip = OpenZip(p))
                foreach (string prefix in roots)
                {
                    // 'update' is FusionFix's folder for changed game files, so the player's original Niko stays untouched.
                    string into = p.Kind == "basemod-source" ? @"rtx-remix\mods\"
                        : p.Kind == "niko" ? @"update\pc\models\cdimages\"
                        : p.Kind == "niko-rtx" ? @"rtx-remix\mods\" + prefix.Substring(NikoRtxRoot.Length).Replace('/', '\\') : "";
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string name = e.FullName.Replace('\\', '/');
                        if (name.EndsWith("/") || !name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        string target = into + name.Substring(prefix.Length).Replace('/', '\\');
                        if (p.Kind == "basemod-source" && !target.StartsWith(@"rtx-remix\mods\gta4rtx\")) continue;
                        if (target.Split('\\').Contains("..") || Path.IsPathRooted(target))
                            throw new SetupException("Unsafe path in " + p.File + ": " + name);
                        if (target.Equals(FusionFixCfg, StringComparison.OrdinalIgnoreCase)) continue; // merged in step 5
                        if (windows10)
                        {
                            if (target.Equals(@".trex\rtxio.dll", StringComparison.OrdinalIgnoreCase)) target = @".trex\rtxio_win11.dll";
                            else if (target.Equals(@".trex\rtxio_win10.dll", StringComparison.OrdinalIgnoreCase)) target = @".trex\rtxio.dll";
                        }
                        PlannedFile f = new PlannedFile();
                        f.Package = p; f.Entry = e.FullName; f.Target = target; f.Length = e.Length;
                        plan[target] = f;
                    }
                }
        }
        return plan.Values.ToList();
    }

    static void CheckSpace(string game, List<PlannedFile> plan, long extra)
    {
        long need = 300L * 1024 * 1024 + extra;
        foreach (PlannedFile f in plan)
        {
            string t = Long(Path.Combine(game, f.Target));
            if (!File.Exists(t)) need += f.Length;
        }
        long free = new DriveInfo(Path.GetPathRoot(game)).AvailableFreeSpace;
        Say("  Space needed: " + Gb(need) + ", free: " + Gb(free));
        if (free < need) throw new SetupException("Not enough free space on " + Path.GetPathRoot(game) + " Free up " + Gb(need - free) + " and run this again.");
    }

    // Things an earlier, different setup may have left that would clash with this one.
    static void MoveConflictsAside(string game)
    {
        // The normal FusionFix and the RTX Remix version of it cannot share their 'update' folder.
        if (File.Exists(Path.Combine(game, @"plugins\GTAIV.EFLC.FusionFix.asi")) && !File.Exists(Path.Combine(game, @"plugins\GTAIV.EFLC.FusionFix.RTXRemix.txt")))
        {
            string update = Path.Combine(game, "update"), vulkan = Path.Combine(game, "vulkan.dll");
            if (Directory.Exists(update) && !Directory.Exists(update + "_originalFF"))
            {
                Directory.Move(update, update + "_originalFF");
                Say("  The normal FusionFix was found: its 'update' folder is now 'update_originalFF'.");
            }
            if (File.Exists(vulkan) && !File.Exists(vulkan + ".originalFF")) File.Move(vulkan, vulkan + ".originalFF");
        }
        // The AutoPBR texture pack does nothing when it is unzipped into the game's main folder.
        if (File.Exists(Path.Combine(game, "mod.usd")) && File.Exists(Path.Combine(game, "mod000.pkg")))
        {
            Directory.CreateDirectory(backupDir);
            foreach (string n in new[] { "mod.usd", "mod000.pkg", "mod001.pkg", "version.txt" })
                if (File.Exists(Path.Combine(game, n))) File.Move(Path.Combine(game, n), Path.Combine(backupDir, n));
            Say("  A texture pack was lying in the wrong folder. It is installed in the right one now.");
        }
    }

    static void Install(string game, List<PlannedFile> plan, out int written, out int same, out int kept)
    {
        written = same = kept = 0;
        Progress bar = new Progress("  Installing", plan.Sum(p => p.Length));
        foreach (IGrouping<Package, PlannedFile> group in plan.GroupBy(p => p.Package))
            using (ZipArchive zip = OpenZip(group.Key))
                foreach (PlannedFile f in group)
                {
                    ZipArchiveEntry entry = zip.GetEntry(f.Entry);
                    uint crc = (uint)CrcField.GetValue(entry);
                    string target = Long(Path.Combine(game, f.Target));
                    bool exists = File.Exists(target);
                    if (exists && f.Target.Equals(CompSettings, StringComparison.OrdinalIgnoreCase))
                    {
                        same++; // the mod writes the player's F4 menu settings here, the package only has a placeholder
                        bar.Add(f.Length);
                        continue;
                    }
                    if (exists && (new FileInfo(target).Length == f.Length && Crc32.OfFile(target) == crc || IsOurSky(entry, f, target)))
                    {
                        same++;
                        bar.Add(f.Length);
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    string tmp = target + ".dlss5tmp";
                    uint got = 0;
                    using (Stream src = entry.Open())
                    using (FileStream dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    {
                        byte[] buf = new byte[1 << 20];
                        int n;
                        while ((n = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            dst.Write(buf, 0, n);
                            got = Crc32.Append(got, buf, n);
                            bar.Add(n);
                        }
                    }
                    if (got != crc)
                    {
                        File.Delete(tmp);
                        throw new SetupException("Could not unpack " + f.Target + " correctly. Run this again.");
                    }

                    if (exists)
                    {
                        if (Path.GetFileName(target).StartsWith("nvngx_", StringComparison.OrdinalIgnoreCase) && DllVersion(target) > DllVersion(tmp))
                        {
                            File.Delete(tmp); // the PC already has a newer NVIDIA DLSS file
                            kept++;
                            continue;
                        }
                        Backup(game, f.Target);
                        File.SetAttributes(target, FileAttributes.Normal);
                        File.Delete(target);
                    }
                    File.Move(tmp, target);
                    written++;
                }
        bar.Done();
    }

    static Version DllVersion(string path)
    {
        FileVersionInfo v = FileVersionInfo.GetVersionInfo(path);
        return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
    }

    static void Backup(string game, string relative)
    {
        string src = Long(Path.Combine(game, relative));
        if (!File.Exists(src) || new FileInfo(src).Length > BackupLimit) return;
        string dst = Long(Path.Combine(backupDir, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(dst));
        File.Copy(src, dst, true);
    }

    // ---------------------------------------------------------------- optional files from Nexus Mods

    // These cannot be in the repo and cannot be downloaded automatically: their authors allow downloads only from
    // Nexus Mods, with the player's own login. Once found, they are kept in 'packages', so later installs need nothing.
    static bool FindOptional(Package p)
    {
        if (!HasRightSize(p))
        {
            string downloads = Reg(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", "{374DE290-123F-4565-9164-39C4925E467B}")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            string found = new[] { Path.Combine(root, "packages"), root, Environment.ExpandEnvironmentVariables(downloads) }
                .Where(Directory.Exists)
                .SelectMany(d => Directory.GetFiles(d, "*" + Path.GetExtension(p.File)))
                .FirstOrDefault(f => new FileInfo(f).Length == p.Size);
            if (found == null) return false;
            // A hard link keeps the file without using the space twice, even if the player empties Downloads.
            if (dryRun || File.Exists(p.LocalPath) || !CreateHardLink(p.LocalPath, found, IntPtr.Zero)) p.LocalPath = found;
        }
        Progress bar = new Progress("  Checking " + p.File, p.Size);
        string hash = Sha256(p, bar);
        bar.Done();
        if (hash.Equals(p.Sha256, StringComparison.OrdinalIgnoreCase)) return true;
        Warn(InBin(p) ? p.File + " is damaged and will be skipped. Copy data1.bin again." : "This file is damaged and will be skipped. Delete it and download it again: " + p.LocalPath);
        return false;
    }

    // Returns the files in the HD texture pack, or null when it is not available. It is optional, so nothing here stops the setup.
    static Dictionary<string, long> OpenHdPack(Package p)
    {
        if (!HasRightSize(p) && bin != null && File.Exists(p.LocalPath)) Warn("data2.bin was not copied completely. Copy it again to get the HD textures.");
        if (!FindOptional(p))
        {
            Say("  HD textures: not found (optional, see the note at the end)");
            return null;
        }

        Dictionary<string, long> files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        List<string> lines = new List<string>();
        if (RunTar("-tvf \"" + p.LocalPath + "\"", lines, null) != 0)
        {
            Warn("Windows could not open the HD texture pack, so it is skipped.");
            return null;
        }
        foreach (string line in lines)
        {
            Match m = Regex.Match(line, @"^-\S*\s+\d+\s+\S+\s+\S+\s+(\d+)\s+\S+\s+\S+\s+\S+\s(.+)$");
            if (!m.Success) continue;
            string name = m.Groups[2].Value.Replace('/', '\\');
            if (!name.StartsWith(HdFolder + "\\", StringComparison.OrdinalIgnoreCase)) continue; // the author's tutorial and pictures
            string type = Path.GetExtension(name).ToLowerInvariant();
            if (name.Split('\\').Contains("..")
                || new[] { ".exe", ".dll", ".asi", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".lnk", ".scr", ".msi" }.Contains(type))
            {
                Warn("The HD texture pack holds something unexpected (" + name + "), so it is skipped.");
                return null;
            }
            files[name] = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        Say("  HD textures: " + files.Count + " files, " + Gb(files.Values.Sum()));
        return files.Count > 0 ? files : null;
    }

    static bool HdFilesIn(string folder, Dictionary<string, long> files)
    {
        return files.All(f =>
        {
            FileInfo i = new FileInfo(Long(Path.Combine(folder, f.Key)));
            return i.Exists && i.Length == f.Value;
        });
    }

    // Unpacks next to the mods folder first, so the game never sees half a pack.
    static bool InstallHdPack(string game, Package p, Dictionary<string, long> files)
    {
        string target = Path.Combine(game, @"rtx-remix\mods\" + HdFolder);
        string temp = Path.Combine(game, @"rtx-remix\_dlss5_unpack");
        if (Directory.Exists(Long(temp))) Directory.Delete(Long(temp), true);
        Directory.CreateDirectory(temp);
        Progress bar = new Progress("  Installing HD textures", files.Values.Sum());
        int code = RunTar("-xf \"" + p.LocalPath + "\" -C \"" + temp + "\" " + HdFolder, null, () =>
        {
            foreach (string f in files.Keys.ToList())
            {
                FileInfo i = new FileInfo(Long(Path.Combine(temp, f)));
                if (!i.Exists || i.Length != files[f]) continue;
                bar.Set(f, files[f]);
            }
        });
        if (code != 0 || !HdFilesIn(temp, files))
        {
            Directory.Delete(Long(temp), true);
            Console.WriteLine();
            Warn("The HD texture pack could not be unpacked. Everything else is installed. Run this again to retry.");
            return false;
        }
        bar.Done();
        if (Directory.Exists(target))
        {
            Directory.CreateDirectory(backupDir);
            Directory.Move(target, Path.Combine(backupDir, HdFolder));
        }
        Directory.Move(Path.Combine(temp, HdFolder), target);
        Directory.Delete(Long(temp), true);
        return true;
    }

    // The pack turns car paint into a mirror. Our own small mod corrects that and leaves the author's files alone.
    static void InstallHdFixes(string game)
    {
        string source = "settings\\" + HdFixes + "\\mod.usda";
        if (!HasData(source)) { Warn(source + " is missing, so some cars may look like mirrors."); return; }
        string folder = Path.Combine(game, @"rtx-remix\mods\" + HdFixes);
        Directory.CreateDirectory(folder);
        using (Stream from = OpenData(source))
        using (FileStream to = File.Create(Path.Combine(folder, "mod.usda"))) from.CopyTo(to);
    }

    // Windows 10 and 11 come with tar.exe, which also reads RAR files.
    static int RunTar(string arguments, List<string> output, Action whileRunning)
    {
        ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"), arguments);
        psi.UseShellExecute = false;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        try
        {
            using (Process t = Process.Start(psi))
            {
                t.OutputDataReceived += (o, e) => { if (e.Data != null && output != null) output.Add(e.Data); };
                t.ErrorDataReceived += (o, e) => { if (e.Data != null && log != null) lock (log) log.WriteLine("tar: " + e.Data); };
                t.BeginOutputReadLine();
                t.BeginErrorReadLine();
                while (!t.WaitForExit(1000))
                    if (whileRunning != null) whileRunning();
                t.WaitForExit();
                if (whileRunning != null) whileRunning();
                return t.ExitCode;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return -1; // very old Windows 10 without tar.exe
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);

    // ---------------------------------------------------------------- settings

    // user.conf is the file behind the Alt+X menu, so every value here can be seen and changed there.
    static void ApplyUserConf(string game, Card card)
    {
        // Slower cards: a lower DLSS mode, and the mod author's own lighter values wherever ours cost speed
        // (null = leave our line out, so the value from the mod's rtx.conf counts).
        Dictionary<string, string> change = new Dictionary<string, string>();
        if (!card.Neural) change["rtx.neuralUplift.enable"] = "False";
        if (!card.FrameGen) { change["rtx.dlfg.enable"] = "False"; change["rtx.frameGenerationType"] = "0"; }
        if (card.Speed < 2)
        {
            foreach (string k in new[] { "qualityPreset", "trainingMaxPathBounces", "terminationHeuristicThreshold", "smallestResolvableFeatureSizeMeters", "targetNumTrainingIterations" })
                change["rtx.neuralRadianceCache." + k] = null;
            change["rtx.qualityDLSS"] = card.Speed == 1 ? "2" : "1"; // 3 = Quality, 2 = Balanced, 1 = Performance
            change["rtx.pathMaxBounces"] = card.Speed == 1 ? "3" : null;
        }
        if (card.Speed == 0)
            foreach (string k in new[] { "rtx.pathMinBounces", "rtx.di.initialSampleCount", "rtx.enableTransmissionApproximationInIndirectRays" })
                change[k] = null;
        if (card.MemoryGb < 15) change["rtx.texturemanager.budgetPercentageOfAvailableVram"] = card.MemoryGb >= 10 ? "70" : "50";
        if (card.MemoryGb < 10) change["rtx.upscalingMipBias"] = null;

        List<string> lines = new List<string>();
        foreach (string raw in DataLines(@"settings\user.conf"))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            string key = line.Split('=')[0].Trim();
            string value;
            if (change.TryGetValue(key, out value)) line = value == null ? null : key + " = " + value;
            if (line != null) lines.Add(line);
        }
        string target = Path.Combine(game, "user.conf");
        if (!File.Exists(target) || !File.ReadAllLines(target).SequenceEqual(lines))
        {
            Backup(game, "user.conf");
            File.WriteAllLines(target, lines.ToArray(), new UTF8Encoding(false));
        }
        Say("  " + lines.Count + " graphics settings written (visible in game with Alt+X)");
    }

    // Keeps whatever the player already has in this file and sets only our keys.
    static void ApplyFusionFixCfg(string game, List<Package> packages)
    {
        string target = Path.Combine(game, FusionFixCfg);
        List<string> lines = File.Exists(target) ? File.ReadAllLines(target).ToList() : new List<string>();
        string before = string.Join("\n", lines);
        using (ZipArchive zip = OpenZip(packages.First(p => p.Kind == "compat")))
        using (StreamReader r = new StreamReader(zip.GetEntry(ModeRoot + FusionFixCfg.Replace('\\', '/')).Open()))
            MergeIni(lines, r.ReadToEnd().Split('\n'));
        MergeIni(lines, DataLines(@"settings\FusionFix.cfg"));
        if (string.Join("\n", lines) != before)
        {
            Backup(game, FusionFixCfg);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.WriteAllLines(target, lines.ToArray(), new UTF8Encoding(false));
        }
        Say("  Borderless window and fast car camera set (in game: pause menu > Controls)");
    }

    // The mod's own settings. Only our values are changed, the player's other choices stay as they are.
    // The mod creates this file when the game starts for the first time. Never add lines before that:
    // the game crashes at startup when the file holds only some of the settings.
    // The mod reads its weather presets after the add-on settings, so the sky values have to go into the presets.
    static string[] WithSky(string[] preset)
    {
        string[] after = (string[])preset.Clone();
        foreach (string line in DataLines(@"settings\sky.conf"))
        {
            string key = line.StartsWith("rtx.") ? line.Split('=')[0].Trim() : null;
            int at = key == null ? -1 : Array.FindIndex(after, l => l.Split('=')[0].Trim() == key);
            if (at >= 0) after[at] = line.Trim();
        }
        return after;
    }

    static bool IsOurSky(ZipArchiveEntry entry, PlannedFile f, string target)
    {
        if (!f.Target.StartsWith(WeatherPresets, StringComparison.OrdinalIgnoreCase)) return false;
        List<string> lines = new List<string>();
        using (StreamReader r = new StreamReader(entry.Open()))
            for (string l; (l = r.ReadLine()) != null; ) lines.Add(l);
        return WithSky(lines.ToArray()).SequenceEqual(File.ReadAllLines(target));
    }

    static void ApplySkyAndCars(string game)
    {
        foreach (string file in Directory.GetFiles(Path.Combine(game, WeatherPresets), "*.conf"))
        {
            string[] before = File.ReadAllLines(file), after = WithSky(before);
            if (after.SequenceEqual(before)) continue;
            Backup(game, WeatherPresets + Path.GetFileName(file));
            File.WriteAllLines(file, after, new UTF8Encoding(false));
        }
        string folder = Path.Combine(game, @"rtx_comp\addon_settings");
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, CarSettings), DataLines("settings\\" + CarSettings), new UTF8Encoding(false));
        Say("  Clearer sky and cleaner cars set");
    }

    static bool ApplyCompSettings(string game)
    {
        string target = Path.Combine(game, CompSettings);
        string[] before = File.Exists(target) ? File.ReadAllLines(target) : new string[0];
        string[] after = (string[])before.Clone();
        bool found = false;
        foreach (string line in DataLines(@"settings\mod_colours.toml"))
        {
            string key = KeyOf(line);
            int at = key == null ? -1 : Array.FindIndex(after, l => KeyOf(l) == key);
            if (at < 0) continue;
            after[at] = line.Trim();
            found = true;
        }
        if (!found) return false;
        if (!after.SequenceEqual(before))
        {
            Backup(game, CompSettings);
            File.WriteAllLines(target, after, new UTF8Encoding(false));
        }
        Say("  Natural colours set");
        return true;
    }

    static void FinishColoursAfterFirstStart(string game)
    {
        Say("");
        Say("ONE LAST THING: leave this window open and start GTA IV once.", ConsoleColor.Yellow);
        Say("  When you close the game, the colours are finished automatically.");
        Say("  (You can also close this window and run the installer again later.)");
        while (true)
        {
            Thread.Sleep(3000);
            if (RunsFrom(game, "GTAIV") || RunsFrom(game, "NvRemixBridge")) continue;
            try
            {
                if (ApplyCompSettings(game)) break;
            }
            catch (IOException) { } // the game is just writing it
        }
        Say("All finished. Have fun!", ConsoleColor.Green);
    }

    static string KeyOf(string tomlLine)
    {
        Match m = Regex.Match(tomlLine, @"^([A-Za-z0-9_]+)\s*=");
        return m.Success ? m.Groups[1].Value : null;
    }

    static void MergeIni(List<string> lines, IEnumerable<string> changes)
    {
        string section = "";
        foreach (string raw in changes)
        {
            string c = raw.Trim();
            if (c.Length == 0 || c[0] == '#' || c[0] == ';') continue;
            if (c[0] == '[') { section = c; continue; }
            string key = c.Split('=')[0].Trim();

            int start = lines.FindIndex(l => l.Trim().Equals(section, StringComparison.OrdinalIgnoreCase));
            if (start < 0)
            {
                if (lines.Count > 0 && lines[lines.Count - 1].Trim().Length > 0) lines.Add("");
                lines.Add(section);
                start = lines.Count - 1;
            }
            int end = start + 1, hit = -1, last = start;
            for (; end < lines.Count && !lines[end].TrimStart().StartsWith("["); end++)
            {
                if (lines[end].Trim().Length > 0) last = end;
                if (lines[end].Split('=')[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) hit = end;
            }
            if (hit >= 0) lines[hit] = c;
            else lines.Insert(last + 1, c);
        }
    }

    // Lets the original mod installer recognise what is installed.
    static void WriteMarkers(string game)
    {
        string mods = Path.Combine(game, @"rtx-remix\mods");
        File.WriteAllText(Path.Combine(mods, "gta4rtx_commit.txt"), BaseModCommit);
        foreach (string n in new[] { "gta4rtx_delivery.txt", "gta4rtx_autopbr_delivery.txt" })
            if (!File.Exists(Path.Combine(mods, n))) File.WriteAllText(Path.Combine(mods, n), "delivery=packaged");
    }

    // ---------------------------------------------------------------- small helpers

    // Some texture paths are long, this form lifts the 260 character limit.
    static string Long(string path)
    {
        return path.StartsWith(@"\\") ? path : @"\\?\" + path;
    }

    public static string Gb(long bytes)
    {
        return (bytes / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
    }

    static void OpenLog()
    {
        foreach (string dir in new[] { root, Path.GetTempPath() })
            try
            {
                log = new StreamWriter(Path.Combine(dir, "install_log.txt"), false, new UTF8Encoding(false));
                log.AutoFlush = true;
                return;
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
    }

    static void Step(int n, string text)
    {
        Say("");
        Say("[" + n + "/6] " + text, ConsoleColor.Cyan);
    }

    static void Warn(string text) { Say("  ! " + text, ConsoleColor.Yellow); }

    static void Fail(string text)
    {
        Say("");
        Say("NOT INSTALLED: " + text, ConsoleColor.Red);
    }

    public static void Say(string text, ConsoleColor color = ConsoleColor.Gray)
    {
        Console.ForegroundColor = color;
        Console.WriteLine(text);
        Console.ResetColor();
        if (log != null) log.WriteLine(text);
    }
}

class Progress
{
    readonly string label;
    readonly long total;
    readonly Stopwatch clock = Stopwatch.StartNew();
    long done;
    int shown = -1;
    readonly HashSet<string> counted = new HashSet<string>();

    public Progress(string label, long total) { this.label = label; this.total = total; }

    public void Add(long n)
    {
        done += n;
        int now = total > 0 ? (int)Math.Min(100, done * 100 / total) : (int)(done >> 24);
        if (now == shown || Console.IsOutputRedirected) return;
        shown = now;
        Console.Write("\r" + label + ": " + (total > 0 ? now + "%   " : Program.Gb(done) + "   "));
    }

    // For work done by another program: counts every finished file once.
    public void Set(string file, long size)
    {
        if (counted.Add(file)) Add(size);
    }

    public void Done()
    {
        if (!Console.IsOutputRedirected) Console.Write("\r");
        Program.Say(label + ": OK (" + Program.Gb(done) + ", " + clock.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s)   ");
    }
}

static class Crc32
{
    static readonly uint[][] T = Build();

    static uint[][] Build()
    {
        uint[][] t = new uint[8][];
        for (int k = 0; k < 8; k++) t[k] = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int j = 0; j < 8; j++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[0][i] = c;
        }
        for (int i = 0; i < 256; i++)
            for (int k = 1; k < 8; k++) t[k][i] = (t[k - 1][i] >> 8) ^ t[0][t[k - 1][i] & 0xFF];
        return t;
    }

    public static uint Append(uint crc, byte[] b, int count)
    {
        uint c = ~crc;
        int i = 0;
        for (; i + 8 <= count; i += 8)
        {
            c ^= (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24);
            c = T[7][c & 0xFF] ^ T[6][(c >> 8) & 0xFF] ^ T[5][(c >> 16) & 0xFF] ^ T[4][c >> 24]
              ^ T[3][b[i + 4]] ^ T[2][b[i + 5]] ^ T[1][b[i + 6]] ^ T[0][b[i + 7]];
        }
        for (; i < count; i++) c = T[0][(c ^ b[i]) & 0xFF] ^ (c >> 8);
        return ~c;
    }

    public static uint OfFile(string path)
    {
        uint crc = 0;
        byte[] buf = new byte[1 << 20];
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan))
        {
            int n;
            while ((n = f.Read(buf, 0, buf.Length)) > 0) crc = Append(crc, buf, n);
        }
        return crc;
    }
}
