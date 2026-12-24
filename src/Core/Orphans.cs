using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace AGCleaner.Core
{
    /// <summary>一条残留项：可能是目录、注册表项、快捷方式或失效启动项。</summary>
    public class OrphanItem
    {
        public string GroupId = "";
        public string Kind = "";      // dir / reg / lnk / startup
        public string Name = "";
        public string Target = "";    // 目录路径 / 注册表项路径 / 快捷方式文件
        public string Detail = "";
        public long Bytes = 0;
        public string Hive = "HKLM";
        public string KeyPath = "";
        /// <summary>只删一个值（不删整个键）时使用，例如扩展名下的 OpenWithProgids 里那一条。</summary>
        public string ValueName = "";
        public bool AdminNeeded = false;
        /// <summary>弱证据项：同名软件仍在别处安装，这里可能只是旧版本副本，默认不勾选。</summary>
        public bool Weak = false;
        public object Data;
    }

    public class OrphanGroup
    {
        public string Id = "";
        public string Name = "";
        public string Desc = "";
        public bool AdminOnly = false;
        public List<OrphanItem> Items = new List<OrphanItem>();
    }

    /// <summary>残留清理：查找已卸载软件留下的目录、无效卸载注册表项、失效快捷方式与启动项。</summary>
    public static class Orphans
    {
        private class Installed
        {
            public string Name = "";
            public string Location = "";
            public string Icon = "";
            public string Uninstall = "";
        }

        private static readonly string[] SkipDirs = new string[]
        {
            "microsoft", "windows", "common files", "windows nt", "windows defender", "windowsapps",
            "modifiable", "temp", "packages", "package cache", "installer", "agcleaner", "public",
            "system", "config", "drivers", "desktop.ini", "dotnet", "reference assemblies",
            "windows defender advanced threat protection", "comms", "connecteddevicesplatform",
            "ebwebview", "webview", "edgeupdate", "edgecore", "microsoft edge", "python"
        };

        private const int MinAgeDays = 90;
        private const long MinBytes = 20 * 1024 * 1024;

        /// <summary>目录扫描的整体时间预算：宁可少报，也不让“扫描”变成无底洞。</summary>
        private static DateTime _dirDeadline = DateTime.MaxValue;
        private static readonly int DirBudgetSeconds = 42;

        private static bool OutOfBudget()
        {
            return DateTime.Now > _dirDeadline;
        }

        /// <summary>目录里有卸载程序（uninst*.exe / unins*.exe），说明它原本是一个软件安装目录。</summary>
        private static bool HasUninstaller(string dir)
        {
            string[] files;
            try { files = Directory.GetFiles(dir, "*.*", SearchOption.TopDirectoryOnly); }
            catch (Exception) { return false; }
            for (int i = 0; i < files.Length; i++)
            {
                string n = Path.GetFileName(files[i]).ToLowerInvariant();
                if (!n.EndsWith(".exe")) continue;
                if (n.StartsWith("uninst") || n.StartsWith("unins") || n.StartsWith("unwise") || n == "uninstall.exe") return true;
            }
            return false;
        }


        /// <summary>目录里最近一次文件写入时间（只看前两层，够判断有没有人在用）。</summary>
        private static DateTime NewestWrite(string dir)
        {
            DateTime newest = DateTime.MinValue;
            try { newest = Directory.GetLastWriteTime(dir); }
            catch (Exception) { }
            WalkNewest(dir, 0, 2, ref newest, 0);
            return newest;
        }

        private static void WalkNewest(string dir, int depth, int maxDepth, ref DateTime newest, int visited)
        {
            if (depth > maxDepth || visited > 3000) return;
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(dir); }
            catch (Exception) { return; }
            for (int i = 0; i < entries.Length; i++)
            {
                string e = entries[i];
                try
                {
                    FileAttributes attr = File.GetAttributes(e);
                    if ((attr & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                    DateTime t = File.GetLastWriteTime(e);
                    if (t > newest) newest = t;
                    if ((attr & FileAttributes.Directory) == FileAttributes.Directory)
                    {
                        WalkNewest(e, depth + 1, maxDepth, ref newest, visited + 1);
                    }
                }
                catch (Exception) { }
            }
        }

        public static List<OrphanGroup> Scan(Action<string> report)
        {
            return Scan(report, null);
        }

        public static List<OrphanGroup> Scan(Action<string> report, StepProgress prog)
        {
            return Scan(report, prog, null);
        }

        /// <summary>精细进度回调：fine(0..1, 说明)，用于把单个大目录的枚举折算成连续进度。</summary>
        public static List<OrphanGroup> Scan(Action<string> report, StepProgress prog, Action<double, string> fine)
        {
            List<OrphanGroup> groups = new List<OrphanGroup>();
            _fine = fine;
            if (prog != null) prog(4, Lang.T("读取已安装程序索引..."));
            List<Installed> apps = ReadInstalled();
            R(report, Lang.T("读取已安装程序索引：") + apps.Count + Lang.T(" 条"));
            if (prog != null) prog(12, Lang.T("扫描孤儿安装目录..."));
            OrphanGroup dirs = ScanDirs(apps, report, prog);
            groups.Add(dirs);
            if (prog != null) prog(45, Lang.T("扫描残留注册表键..."));
            groups.Add(ScanRegResidue(dirs, report));
            // 空壳目录先扫：厂商残留键要靠它做旁证，光凭“键里没值”会把系统自己的键也扫进来
            if (prog != null) prog(50, Lang.T("扫描软件卸载后留下的空壳目录..."));
            OrphanGroup leftovers = ScanProgramLeftovers(apps, report);
            groups.Add(leftovers);
            if (prog != null) prog(52, Lang.T("扫描盘根目录下的遗留目录..."));
            groups.Add(ScanRootLeftovers(apps, report));
            if (prog != null) prog(54, Lang.T("扫描厂商残留键..."));
            groups.Add(ScanVendorKeys(apps, leftovers, report));
            if (prog != null) prog(58, Lang.T("扫描无效卸载注册表项..."));
            groups.Add(ScanRegistry(report));
            if (prog != null) prog(72, Lang.T("扫描失效快捷方式..."));
            groups.Add(ScanShortcuts(report));
            if (prog != null) prog(88, Lang.T("扫描失效启动项..."));
            groups.Add(ScanStartup(report));
            if (prog != null) prog(92, Lang.T("扫描空目录与空文件..."));
            groups.Add(ScanEmptyDirs(report));
            groups.Add(ScanEmptyFiles(report));
            if (prog != null) prog(97, Lang.T("扫描空注册表键..."));
            groups.Add(ScanEmptyRegKeys(report));
            if (prog != null) prog(99, Lang.T("扫描文件关联残留..."));
            groups.Add(ScanClassesResidue(report));
            // 浏览器插件、图标覆盖、App Paths、调试劫持、服务这些位置不在 Software 树的一二层，
            // 上面几轮都够不到，单独扫一遍
            groups.Add(RegClean.Scan(report));
            if (prog != null) prog(100, Lang.T("残留扫描完成"));
            return groups;
        }

        private static void R(Action<string> report, string msg) { if (report != null) report(msg); }

        [ThreadStatic] private static Action<double, string> _fine;

        /// <summary>把一个根目录枚举到第几个折算成百分比区间内的连续进度。</summary>
        private static void Fine(double f, string msg)
        {
            Action<double, string> h = _fine;
            if (h == null) return;
            if (f < 0) f = 0;
            if (f > 0.999) f = 0.999;
            try { h(f, msg); } catch (Exception) { }
        }

        private static string Str(object o)
        {
            if (o == null) return "";
            return o.ToString();
        }

        // ---------- 已安装程序索引 ----------

        private static readonly string[] UninstallRoots = new string[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        private static List<Installed> ReadInstalled()
        {
            List<Installed> list = new List<Installed>();
            ReadHive(Registry.LocalMachine, UninstallRoots[0], list);
            ReadHive(Registry.LocalMachine, UninstallRoots[1], list);
            ReadHive(Registry.CurrentUser, UninstallRoots[0], list);
            return list;
        }

        private static void ReadHive(RegistryKey hive, string rootPath, List<Installed> list)
        {
            try
            {
                using (RegistryKey root = hive.OpenSubKey(rootPath))
                {
                    if (root == null) return;
                    string[] names = root.GetSubKeyNames();
                    for (int i = 0; i < names.Length; i++)
                    {
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(names[i]))
                            {
                                if (k == null) continue;
                                string display = Str(k.GetValue("DisplayName"));
                                if (display.Length == 0) continue;
                                Installed a = new Installed();
                                a.Name = display;
                                a.Location = Str(k.GetValue("InstallLocation")).Trim('"');
                                a.Icon = Str(k.GetValue("DisplayIcon")).Trim('"');
                                a.Uninstall = Str(k.GetValue("UninstallString")).Trim('"');
                                list.Add(a);
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
        }

        // ---------- 孤儿安装目录 ----------

        private static OrphanGroup ScanDirs(List<Installed> apps, Action<string> report, StepProgress prog)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "dir";
            g.Name = Lang.T("孤儿安装目录");
            g.Desc = Lang.T("已卸载软件留下、且没有被任何已安装程序引用的目录（默认不勾选，逐个确认）");
            g.AdminOnly = true;
            R(report, Lang.T("扫描孤儿安装目录..."));
            _dirDeadline = DateTime.Now.AddSeconds(DirBudgetSeconds);

            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string ra = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string lap = Path.Combine(la, "Programs");

            // 系统盘上的常规位置
            int step = 0;
            bool sysOn = DriveAllowed(pf);
            // 每个根目录占一个百分比窗口，窗口内再按“枚举到第几个子目录”连续推进
            step = Step(prog, step, 14, Lang.T("扫描 Program Files（系统盘）..."));
            if (sysOn) ScanRoot(g, apps, pf, 90, false, 14, 18);
            step = Step(prog, step, 18, Lang.T("扫描 Program Files (x86)（系统盘）..."));
            if (sysOn) ScanRoot(g, apps, pf86, 90, false, 18, 21);
            step = Step(prog, step, 21, Lang.T("扫描用户 Programs 目录..."));
            if (sysOn) ScanRoot(g, apps, lap, 60, false, 21, 24);
            step = Step(prog, step, 24, Lang.T("扫描 ProgramData..."));
            if (sysOn) ScanRoot(g, apps, pd, 60, false, 24, 27);
            step = Step(prog, step, 27, Lang.T("扫描 LocalAppData..."));
            if (sysOn) ScanRoot(g, apps, la, 40, false, 27, 30);
            step = Step(prog, step, 30, Lang.T("扫描 Roaming..."));
            if (sysOn) ScanRoot(g, apps, ra, 40, false, 30, 32);

            // 其他磁盘上的同类位置（软件常装到 D/E 盘，这里以前漏扫）
            string[] driveRoots = DriveRoots();
            for (int i = 0; i < driveRoots.Length; i++)
            {
                string dr = driveRoots[i];
                double dlo = 32 + i * 3;
                step = Step(prog, step, (int)dlo, Lang.T("扫描 ") + dr + Lang.T(" 下的软件目录..."));
                if (!DriveAllowed(dr)) continue;
                ScanRoot(g, apps, Path.Combine(dr, "Program Files"), 60, false, dlo, dlo + 1);
                ScanRoot(g, apps, Path.Combine(dr, "Program Files (x86)"), 60, false, dlo + 1, dlo + 2);
                ScanRoot(g, apps, Path.Combine(dr, "Programs"), 40, false, dlo + 2, dlo + 3);
                // 盘根目录下的厂商目录（例如 D:\360、D:\2345Soft），只认带卸载程序的那种
                ScanRoot(g, apps, dr, 30, true, dlo + 3, dlo + 4);
            }
            return g;
        }

        /// <summary>设置里限定扫描磁盘时，只扫勾选的盘；为空表示全部固定盘。</summary>
        public static string DriveOverride = "C"; // 默认只扫 C 盘，用户要清别的盘再改

        private static bool DriveAllowed(string root)
        {
            try
            {
                string sel = Settings.Load().ScanDrives; if (sel == null || sel.Trim().Length == 0) sel = DriveOverride;
                if (sel == null || sel.Trim().Length == 0) return true;
                // "C" 与 "C:" 两种写法都认，别因为少个冒号就把整盘排除掉
                string letter = Path.GetPathRoot(root).TrimEnd('\\').TrimEnd(':').ToUpperInvariant();
                string[] parts = sel.Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i].Trim().ToUpperInvariant().TrimEnd(':') == letter) return true;
                }
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static int Step(StepProgress prog, int step, int percent, string msg)
        {
            if (percent <= step) percent = step + 1;
            if (prog != null) prog(percent, msg);
            return percent;
        }

        /// <summary>所有固定磁盘的根路径（不含光驱、可移动盘）。</summary>
        private static string[] DriveRoots()
        {
            List<string> list = new List<string>();
            System.IO.DriveInfo[] all;
            try { all = System.IO.DriveInfo.GetDrives(); }
            catch (Exception) { return new string[0]; }
            for (int i = 0; i < all.Length; i++)
            {
                try
                {
                    if (all[i].DriveType != System.IO.DriveType.Fixed) continue;
                    if (!all[i].IsReady) continue;
                    list.Add(all[i].RootDirectory.FullName);
                }
                catch (Exception) { }
            }
            return list.ToArray();
        }

        private static readonly string[] CommonUserDirs = new string[]
        {
            "users", "windows", "program files", "program files (x86)", "programdata", "programs",
            "projects", "project", "downloads", "documents", "desktop", "pictures", "videos", "music",
            "backup", "backups", "data", "temp", "tmp", "cache", "games", "steam", "steamapps",
            "tools", "work", "workspace", "code", "src", "iso", "vm", "vms", "movie", "media",
            "onedrive", "bin", "drivers", "logs", "dump", "dumps", "reference", "release"
        };

        private static bool IsCommonUserDir(string name)
        {
            string low = name.ToLowerInvariant();
            for (int i = 0; i < CommonUserDirs.Length; i++) if (low == CommonUserDirs[i]) return true;
            return false;
        }

        /// <summary>缓存所有正在运行进程的可执行文件路径，用来判断“这目录其实是一个在跑的程序”。</summary>
        private static List<string> _procPaths;

        private static List<string> ProcPaths()
        {
            if (_procPaths != null) return _procPaths;
            List<string> list = new List<string>();
            try
            {
                System.Diagnostics.Process[] ps = System.Diagnostics.Process.GetProcesses();
                for (int i = 0; i < ps.Length; i++)
                {
                    try
                    {
                        string exe = ps[i].MainModule == null ? null : ps[i].MainModule.FileName;
                        if (exe != null && exe.Length > 0) list.Add(exe);
                    }
                    catch (Exception) { }
                    finally { try { ps[i].Dispose(); } catch (Exception) { } }
                }
            }
            catch (Exception) { }
            _procPaths = list;
            return list;
        }

        /// <summary>
        /// 目录里有正在运行的进程（exe 就在这个目录下）就绝不当作残留：
        /// 有些软件不写卸载注册表项，按“没人引用”判断会被误判成孤儿目录，实际它正在运行。
        /// </summary>
        private static bool RunningFrom(string dir)
        {
            if (dir.Length == 0) return false;
            string norm = dir.TrimEnd('\\');
            List<string> paths = ProcPaths();
            for (int i = 0; i < paths.Count; i++)
            {
                string exe = paths[i];
                if (exe.Length <= norm.Length) continue;
                if (exe.StartsWith(norm + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // ---------- “这个目录其实还被别处引用”的证据 ----------

        /// <summary>全机“有东西指向它”的路径清单：快捷方式目标、服务、计划任务、App Paths、
        /// 卸载项、启动项、厂商注册表键里的安装路径。命中即说明软件还在用，不能算残留。</summary>
        private static List<string> _liveRefs;

        private static List<string> LiveRefs()
        {
            if (_liveRefs != null) return _liveRefs;
            List<string> list = new List<string>();
            try
            {
                string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string deskC = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                string startU = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
                string startC = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
                AddLnkTargets(list, desk, 0);
                AddLnkTargets(list, deskC, 0);
                AddLnkTargets(list, startU, 0);
                AddLnkTargets(list, startC, 0);
            }
            catch (Exception) { }

            try
            {
                using (RegistryKey svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                {
                    if (svc != null)
                    {
                        string[] names = svc.GetSubKeyNames();
                        for (int i = 0; i < names.Length; i++)
                        {
                            object ip = null;
                            try { ip = svc.OpenSubKey(names[i]).GetValue("ImagePath"); }
                            catch (Exception) { }
                            AddPath(list, ip as string);
                        }
                    }
                }
            }
            catch (Exception) { }

            // App Paths：软件自己登记的 exe 全路径
            AddRegValues(list, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", -1, true);
            // 卸载项：InstallLocation / DisplayIcon / UninstallString
            AddRegValues(list, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", 1, false);
            AddRegValues(list, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", 1, false);
            // 启动项
            AddRegValues(list, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", 0, false);
            AddRegValues(list, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", 0, false);
            // 厂商键里的安装路径（HKCU\SOFTWARE\Kingsoft 这类）
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey("SOFTWARE"))
                {
                    if (k != null)
                    {
                        string[] subs = k.GetSubKeyNames();
                        for (int i = 0; i < subs.Length && i < 400; i++)
                        {
                            try
                            {
                                using (RegistryKey vk = k.OpenSubKey(subs[i]))
                                {
                                    if (vk == null) continue;
                                    string[] vn = vk.GetValueNames();
                                    for (int j = 0; j < vn.Length; j++)
                                    {
                                        string nm = vn[j].ToLowerInvariant();
                                        if (nm == "installpath" || nm == "installdir" || nm == "installlocation" ||
                                            nm == "path" || nm == "apppath" || nm == "exepath")
                                        { object v = null; try { v = vk.GetValue(vn[j]); } catch (Exception) { } AddPath(list, v as string); }
                                    }
                                    string[] ss = vk.GetSubKeyNames();
                                    for (int j = 0; j < ss.Length && j < 60; j++)
                                    {
                                        using (RegistryKey sk = vk.OpenSubKey(ss[j]))
                                        {
                                            if (sk == null) continue;
                                            string[] sn = sk.GetValueNames();
                                            for (int q = 0; q < sn.Length; q++)
                                            {
                                                string nm2 = sn[q].ToLowerInvariant();
                                                if (nm2 == "installpath" || nm2 == "installdir" || nm2 == "installlocation" || nm2 == "path")
                                                { object v = null; try { v = sk.GetValue(sn[q]); } catch (Exception) { } AddPath(list, v as string); }
                                            }
                                        }
                                    }
                                }
                            }
                            catch (Exception) { }
                        }
                    }
                }
            }
            catch (Exception) { }

            // 计划任务：任务文件里写死的程序路径
            try
            {
                AddTaskPaths(list);
            }
            catch (Exception) { }

            _liveRefs = list;
            return list;
        }

        private static void AddLnkTargets(List<string> list, string dir, int depth)
        {
            if (dir.Length == 0 || depth > 4) return;
            string[] files;
            try { files = Directory.GetFiles(dir, "*.lnk"); }
            catch (Exception) { return; }
            for (int i = 0; i < files.Length && i < 400; i++)
            {
                string t = ShortcutTarget(files[i]);
                AddPath(list, t);
            }
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch (Exception) { return; }
            for (int i = 0; i < subs.Length && i < 200; i++) AddLnkTargets(list, subs[i], depth + 1);
        }

        private static void AddTaskPaths(List<string> list)
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks");
            CollectTaskFiles(list, root, 0);
        }

        private static void CollectTaskFiles(List<string> list, string dir, int depth)
        {
            if (depth > 3) return;
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch (Exception) { return; }
            for (int i = 0; i < files.Length && i < 400; i++)
            {
                try
                {
                    string text = File.ReadAllText(files[i]);
                    // 任务 XML 里的 <Command> 与 <Arguments> 是最直接的证据
                    int a = 0;
                    while (a < text.Length)
                    {
                        int s1 = text.IndexOf("<Command>", a, StringComparison.OrdinalIgnoreCase);
                        if (s1 < 0) break;
                        int e1 = text.IndexOf("</Command>", s1, StringComparison.OrdinalIgnoreCase);
                        if (e1 < 0) break;
                        AddPath(list, text.Substring(s1 + 9, e1 - s1 - 9));
                        a = e1 + 10;
                    }
                }
                catch (Exception) { }
            }
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch (Exception) { return; }
            for (int i = 0; i < subs.Length && i < 60; i++) CollectTaskFiles(list, subs[i], depth + 1);
        }

        private static void AddRegValues(List<string> list, string sub, int childDepth, bool allValues)
        {
            RegistryKey[] views = new RegistryKey[0];
            try
            {
                RegistryKey k64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(sub);
                RegistryKey k86 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(sub);
                if (k64 != null) WalkReg(list, k64, childDepth, allValues, 0);
                if (k86 != null) WalkReg(list, k86, childDepth, allValues, 0);
                RegistryKey ku = Registry.CurrentUser.OpenSubKey(sub);
                if (ku != null) WalkReg(list, ku, childDepth, allValues, 0);
            }
            catch (Exception) { }
            for (int i = 0; i < views.Length; i++) { try { views[i].Dispose(); } catch (Exception) { } }
        }

        private static void WalkReg(List<string> list, RegistryKey k, int childDepth, bool allValues, int depth)
        {
            try
            {
                string[] names = k.GetValueNames();
                for (int i = 0; i < names.Length; i++)
                {
                    string nm = names[i].ToLowerInvariant();
                    if (!allValues && nm != "installlocation" && nm != "displayicon" && nm != "uninstallstring" &&
                        nm != "quietuninstallstring" && nm != "modifypath" && nm != "default") continue;
                    object v = null;
                    try { v = k.GetValue(names[i]); } catch (Exception) { }
                    AddPath(list, v as string);
                }
                if (depth >= childDepth) return;
                string[] subs = k.GetSubKeyNames();
                for (int i = 0; i < subs.Length && i < 200; i++)
                {
                    using (RegistryKey sk = k.OpenSubKey(subs[i]))
                    {
                        if (sk != null) WalkReg(list, sk, childDepth, allValues, depth + 1);
                    }
                }
            }
            catch (Exception) { }
        }

        /// <summary>把注册表值里的“可执行文件全路径”摘出来，去掉引号、参数与环境变量。</summary>
        private static void AddPath(List<string> list, string raw)
        {
            if (raw == null) return;
            string s = raw.Trim();
            if (s.Length == 0 || s.Length > 400) return;
            try { s = Environment.ExpandEnvironmentVariables(s); } catch (Exception) { }
            s = s.Trim();
            if (s.StartsWith("\""))
            {
                int q = s.IndexOf('"', 1);
                if (q > 1) s = s.Substring(1, q - 1);
                else s = s.Substring(1);
            }
            int exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe >= 0) s = s.Substring(0, exe + 4);
            else
            {
                int cm = s.IndexOf(",", StringComparison.Ordinal);
                if (cm > 3 && s.Substring(0, cm).IndexOf('\\') >= 0) s = s.Substring(0, cm);
            }
            s = s.Replace('/', '\\').Trim().TrimEnd('.');
            while (s.Length > 0 && s[s.Length - 1] == ' ') s = s.Substring(0, s.Length - 1);
            if (s.Length < 4) return;
            if (s.IndexOf(":\\", StringComparison.Ordinal) < 0) return;
            list.Add(s);
        }

        /// <summary>返回指向该目录的引用（没有则 null）。这是“别把它当残留”的硬证据。</summary>
        public static string LiveRefIn(string dir)
        {
            if (dir.Length == 0) return null;
            string norm = dir.TrimEnd('\\');
            List<string> refs = LiveRefs();
            for (int i = 0; i < refs.Count; i++)
            {
                string r = refs[i].TrimEnd('\\');
                if (r.Equals(norm, StringComparison.OrdinalIgnoreCase)) return r;
                if (r.Length > norm.Length && r.StartsWith(norm + "\\", StringComparison.OrdinalIgnoreCase)) return r;
            }
            return null;
        }

        /// <summary>目录里是否还有可执行文件（exe/dll/sys/msi）；有的话一律降级成“需确认”。</summary>
        private static bool HasBinaries(string dir, int depth, ref int budget)
        {
            if (depth > 3 || budget-- <= 0) return false;
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(dir); }
            catch (Exception) { return false; }
            for (int i = 0; i < entries.Length && i < 800; i++)
            {
                if (budget-- <= 0) return false;
                try
                {
                    FileAttributes att = File.GetAttributes(entries[i]);
                    if ((att & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                    if ((att & FileAttributes.Directory) == FileAttributes.Directory)
                    {
                        if (HasBinaries(entries[i], depth + 1, ref budget)) return true;
                        continue;
                    }
                    string ext = Path.GetExtension(entries[i]).ToLowerInvariant();
                    if (ext == ".exe" || ext == ".dll" || ext == ".sys" || ext == ".msi" || ext == ".scr" ||
                        ext == ".com" || ext == ".ocx" || ext == ".cpl") return true;
                }
                catch (Exception) { }
            }
            return false;
        }

        private static bool HasBinaries(string dir)
        {
            int budget = 4000;
            return HasBinaries(dir, 0, ref budget);
        }

        private static void ScanRoot(OrphanGroup g, List<Installed> apps, string root, int max, bool driveRoot)
        {
            ScanRoot(g, apps, root, max, driveRoot, -1, -1);
        }

        /// <summary>loPct/hiPct 是本根目录在残留扫描 0-100 里占的百分比窗口；&lt;0 表示不报精细进度。</summary>
        private static void ScanRoot(OrphanGroup g, List<Installed> apps, string root, int max, bool driveRoot, double loPct, double hiPct)
        {
            if (root.Length == 0 || !Directory.Exists(root)) return;
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); }
            catch (Exception) { return; }
            if (loPct >= 0 && hiPct > loPct)
                Fine(loPct / 100.0, Lang.T("扫描 ") + Path.GetFileName(root) + Lang.T(" 目录..."));
            int added = 0;
            string owner;
            for (int i = 0; i < dirs.Length; i++)
            {
                if (OutOfBudget()) return;
                if (g.Items.Count > 90) return;
                string dir = dirs[i];
                string name = Path.GetFileName(dir);
                if (loPct >= 0 && hiPct > loPct)
                    Fine(loPct / 100.0 + (hiPct - loPct) / 100.0 * ((double)i / Math.Max(1, dirs.Length)),
                         Lang.T("扫描 ") + Path.GetFileName(root) + " · " + name);
                if (Skip(name)) continue;
                if (Guard.IsWhitelisted(dir)) continue;
                // 正在运行的程序目录不能算残留（有的软件不写卸载项，会被误判成孤儿目录）
                if (RunningFrom(dir)) continue;
                // 快捷方式、服务、计划任务、App Paths、卸载项里还指着这个目录，说明软件还在用
                if (LiveRefIn(dir) != null) continue;
                // 最近一个月里还被写过，说明软件还在用：装在别的盘、数据写在这里的软件
                // （ONLYOFFICE 这类）用户数据目录没有任何路径引用，只看“应用列表”会被当残留删掉
                if (RecentlyUsed(dir)) continue;
                // 盘根目录只处理像软件安装目录的（带卸载程序、非用户常见文件夹）
                if (driveRoot && IsCommonUserDir(name)) continue;

                int strength = RefStrength(dir, apps, out owner);
                if (strength == 0)
                {
                    if (!HasUninstaller(dir))
                    {
                        if (IsCopyDir(dir))
                        {
                            if (AddCopy(g, root, dir, name)) added++;
                            continue;
                        }
                        // 厂商父目录本身不带卸载程序（例如 D:\360），继续看它的下一层
                        added += ScanChildren(g, apps, dir, max - added);
                        continue;
                    }
                    if (Evaluate(g, root, dir, name, added)) added++;
                    continue;
                }
                if (strength == 1 && HasUninstaller(dir))
                {
                    if (AddWeak(g, root, dir, name, owner)) added++;
                    continue;
                }

                // 厂商父目录里混着已安装产品：只挑里面没人引用的子目录再看
                added += ScanChildren(g, apps, dir, max - added);
                if (max <= 0) return;
            }
        }

        private static int ScanChildren(OrphanGroup g, List<Installed> apps, string dir, int max)
        {
            if (max <= 0) return 0;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch (Exception) { return 0; }
            int added = 0;
            string owner;
            for (int i = 0; i < subs.Length && added < max; i++)
            {
                if (OutOfBudget()) return added;
                string sub = subs[i];
                string n = Path.GetFileName(sub);
                if (Skip(n)) continue;
                if (Guard.IsWhitelisted(sub)) continue;
                if (RunningFrom(sub)) continue;
                if (LiveRefIn(sub) != null) continue;
                if (RecentlyUsed(sub)) continue;
                int strength = RefStrength(sub, apps, out owner);
                if (strength >= 2) continue;
                if (!HasUninstaller(sub))
                {
                    if (IsCopyDir(sub))
                    {
                        string cl = Path.GetFileName(dir) + "\\" + n;
                        if (AddCopy(g, dir, sub, cl)) added++;
                    }
                    continue;
                }
                string label = Path.GetFileName(dir) + "\\" + n;
                if (strength == 1)
                {
                    if (AddWeak(g, dir, sub, label, owner)) added++;
                    continue;
                }
                if (Evaluate(g, dir, sub, label, added)) added++;
            }
            return added;
        }

        /// <summary>只看本层的最近写入时间，用来快速排除明显在用的目录。</summary>
        private static DateTime ShallowNewest(string dir)
        {
            DateTime newest = DateTime.MinValue;
            try { newest = Directory.GetLastWriteTime(dir); }
            catch (Exception) { return newest; }
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(dir); }
            catch (Exception) { return newest; }
            for (int i = 0; i < entries.Length && i < 400; i++)
            {
                try
                {
                    DateTime t = File.GetLastWriteTime(entries[i]);
                    if (t > newest) newest = t;
                }
                catch (Exception) { }
            }
            return newest;
        }

        /// <summary>
        /// 最近一个月里还被写过，就认为软件还在用，不列入残留。
        /// 有些软件装在别的盘、只把用户数据写在 %LOCALAPPDATA% 下（ONLYOFFICE 就是），
        /// 那条目录既没有快捷方式也没有卸载项指过来，只按“应用列表里没有”判断会被当孤儿删掉，
        /// 用户下次打开软件就发现设置全没了。真正卸载掉的残留不会天天被写。
        /// </summary>
        private static bool RecentlyUsed(string dir)
        {
            DateTime newest;
            try { newest = ShallowNewest(dir); }
            catch (Exception) { return false; }
            if (newest == DateTime.MinValue) return false;
            return newest > DateTime.Now.AddDays(-30);
        }

        /// <summary>判断目录名是否是同级目录的“副本”：带数字后缀、副本、copy、(2) 等。</summary>
        private static bool IsCopyDir(string dir)
        {
            string name = Path.GetFileName(dir);
            string parent = Path.GetDirectoryName(dir);
            if (name.Length < 3 || parent == null) return false;
            string baseName = "";
            if (name.EndsWith(Lang.T("副本"))) baseName = name.Substring(0, name.Length - 2);
            else if (name.EndsWith("(2)") || name.EndsWith("（2）")) baseName = name.Substring(0, name.Length - 3);
            else
            {
                int cut = name.Length;
                while (cut > 0 && char.IsDigit(name[cut - 1])) cut--;
                if (cut > 0 && cut < name.Length) baseName = name.Substring(0, cut);
            }
            baseName = baseName.Trim();
            if (baseName.Length < 3) return false;
            if (baseName.ToLowerInvariant() == name.ToLowerInvariant()) return false;
            string sibling = Path.Combine(parent, baseName);
            return Directory.Exists(sibling);
        }

        /// <summary>加入“升级副本目录”残留（同一软件的正规目录还在，这一份没人引用）。</summary>
        private static bool AddCopy(OrphanGroup g, string root, string dir, string label)
        {
            long size = 0;
            try { size = FileUtil.SizeOf(dir); }
            catch (Exception) { }
            if (size < MinBytes) return false;
            string norm = Guard.Norm(dir);
            for (int i = 0; i < g.Items.Count; i++)
            {
                if (Guard.Norm(g.Items[i].Target) == norm) return false;
            }
            DateTime newest = DateTime.MinValue;
            try { newest = ShallowNewest(dir); }
            catch (Exception) { }
            OrphanItem it = new OrphanItem();
            it.GroupId = g.Id;
            it.Kind = "dir";
            it.Name = label;
            it.Target = dir;
            it.Detail = root + Lang.T(" 下 · 升级/安装留下的副本目录，同级的正规目录仍在安装 · 无程序引用") +
                (newest > DateTime.MinValue ? Lang.T(" · 最近改动 ") + newest.ToString("yyyy-MM-dd") : "");
            it.Bytes = size;
            it.AdminNeeded = !Native.IsAdmin();
            g.Items.Add(it);
            return true;
        }

        /// <summary>判定一个目录是否为残留，命中则加入清单并返回 true。</summary>
        private static bool Evaluate(OrphanGroup g, string root, string dir, string label, int added)
        {
            // 判据只看“应用列表里有没有它”：带着卸载程序的目录没必要再按住时间条件猜
            if (!HasUninstaller(dir)) return false;
            DateTime newest;
            try { newest = ShallowNewest(dir); }
            catch (Exception) { newest = DateTime.MinValue; }
            long size = 0;
            try { size = FileUtil.SizeOf(dir); }
            catch (Exception) { }
            if (size < MinBytes) return false;

            string normTarget = Guard.Norm(dir);
            for (int i = 0; i < g.Items.Count; i++)
            {
                if (Guard.Norm(g.Items[i].Target) == normTarget) return false;
            }

            OrphanItem it = new OrphanItem();
            it.GroupId = g.Id;
            it.Kind = "dir";
            it.Name = label;
            it.Target = dir;
            it.Detail = root + Lang.T(" 下 · 应用列表里没有对应安装记录（按“设置-应用”核对）") +
                (newest > DateTime.MinValue ? Lang.T(" · 最近改动 ") + newest.ToString("yyyy-MM-dd") : "");
            it.Bytes = size;
            it.AdminNeeded = !Native.IsAdmin();
            // 目录里还有 exe/dll 的，不当成“可放心删”的强证据：降级为需确认，默认不勾
            if (HasBinaries(dir))
            {
                it.Weak = true;
                it.Detail += Lang.T(" · 目录里还有程序文件，确认确实不用了再删");
            }
            g.Items.Add(it);
            return true;
        }

        /// <summary>同名软件仍在别处安装的目录：只登记、不默认勾选，避免误删正常软件。</summary>
        private static bool AddWeak(OrphanGroup g, string root, string dir, string label, string owner)
        {
            long size = 0;
            try { size = FileUtil.SizeOf(dir); }
            catch (Exception) { }
            if (size < MinBytes) return false;
            string normTarget = Guard.Norm(dir);
            for (int i = 0; i < g.Items.Count; i++)
            {
                if (Guard.Norm(g.Items[i].Target) == normTarget) return false;
            }
            OrphanItem it = new OrphanItem();
            it.GroupId = g.Id;
            it.Kind = "dir";
            it.Name = label;
            it.Target = dir;
            it.Weak = true;
            it.Detail = root + Lang.T(" 下 · 同名软件“") + owner + Lang.T("”已在别处安装，此处疑似旧版本副本，请确认后再删");
            it.Bytes = size;
            it.AdminNeeded = !Native.IsAdmin();
            g.Items.Add(it);
            return true;
        }

        private static bool Skip(string name)
        {
            string low = name.ToLowerInvariant();
            // $Recycle.Bin 这类系统隐藏夹永远不该被当成“软件残留”，
            // 而且安全软件会对它的目录访问做拦截，扫它只会把程序卡住
            if (low.StartsWith("$")) return true;
            for (int i = 0; i < SkipDirs.Length; i++) if (low == SkipDirs[i]) return true;
            return false;
        }

        private static string NameToken(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static bool Referenced(string dir, List<Installed> apps)
        {
            return RefStrength(dir, apps, out _owner) >= 1;
        }

        private static string _owner = "";

        /// <summary>
        /// 2 = 应用列表里的安装路径/图标/卸载命令直接指向这个目录（确定在用，绝不动）
        /// 1 = 同名产品在别处安装（大概率是旧版本副本，列出但不默认勾选）
        /// 0 = 应用列表里查不到任何对应记录（才可能是残留）
        /// 判据只有“设置-应用”里的安装清单，不看修改时间——时间新不代表在用，时间旧也不代表被卸载。
        /// </summary>
        private static int RefStrength(string dir, List<Installed> apps, out string owner)
        {
            owner = "";
            string d = Guard.Norm(dir);
            string leaf = Path.GetFileName(dir).ToLowerInvariant();
            string token = NameToken(Path.GetFileName(dir));
            for (int i = 0; i < apps.Count; i++)
            {
                Installed a = apps[i];
                string loc = Guard.Norm(a.Location);
                if (loc.Length > 0)
                {
                    if (loc == d) { owner = a.Name; return 2; }
                    if (loc.StartsWith(d + "\\")) { owner = a.Name; return 2; }
                    if (d.StartsWith(loc + "\\")) { owner = a.Name; return 2; }
                }
                string icon = Guard.Norm(a.Icon);
                if (icon.Length > 0 && (icon.Contains(d + "\\") || icon.StartsWith(d))) { owner = a.Name; return 2; }
                string un = Guard.Norm(a.Uninstall);
                if (un.Length > 0 && (un.Contains(d + "\\") || un.StartsWith(d))) { owner = a.Name; return 2; }
                if (token.Length >= 4 && NameToken(a.Name) == token) { owner = a.Name; return 2; }
            }
            // 弱证据：这个目录名作为“产品名”出现在已安装程序的名字或路径里（360zip、PotPlayer 这类）
            if (leaf.Length >= 3)
            {
                for (int i = 0; i < apps.Count; i++)
                {
                    Installed a = apps[i];
                    if (NameToken(a.Name).Contains(token) && token.Length >= 3) { owner = a.Name; return 1; }
                    if (Guard.Norm(a.Location).Contains(leaf) && leaf.Length >= 4) { owner = a.Name; return 1; }
                    if (Guard.Norm(a.Icon).Contains(leaf) && leaf.Length >= 4) { owner = a.Name; return 1; }
                    if (Guard.Norm(a.Uninstall).Contains(leaf) && leaf.Length >= 4) { owner = a.Name; return 1; }
                }
            }
            return 0;
        }

        // ---------- 无效卸载注册表项 ----------

        private static readonly string[] SoftRoots = new string[]
        {
            @"SOFTWARE",
            @"SOFTWARE\WOW6432Node"
        };

        private static readonly string[] SoftSkipKeys = new string[]
        {
            "microsoft", "windows", "windows nt", "classes", "policies", "clients",
            "registeredapplications", "wow6432node", "odbc", "registeredapplications"
        };

        /// <summary>注册表里仍指向“已不存在目录”的软件键：键值里出现孤儿目录路径即判定。</summary>
        private static OrphanGroup ScanRegResidue(OrphanGroup dirs, Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "regres";
            g.Name = Lang.T("残留注册表键");
            g.Desc = Lang.T("注册表值里还写着已删软件目录的键（直接删除，不留备份）");
            R(report, Lang.T("扫描残留注册表键..."));

            List<string> targets = new List<string>();
            for (int i = 0; i < dirs.Items.Count; i++)
            {
                OrphanItem d = dirs.Items[i];
                if (d.Kind != "dir") continue;
                targets.Add(Guard.Norm(d.Target));
            }
            List<Installed> apps = ReadInstalled();
            // 没有孤儿目录也要扫：键值直接指向已经不存在的 exe，同样属于卸载残留
            if (targets.Count > 0)
            {
                ScanSoftHive(Registry.LocalMachine, "HKLM", @"SOFTWARE", targets, g, apps);
                ScanSoftHive(Registry.LocalMachine, "HKLM", @"SOFTWARE\WOW6432Node", targets, g, apps);
                ScanSoftHive(Registry.CurrentUser, "HKCU", @"SOFTWARE", targets, g, apps);
            }
            ScanDeadExeHive(Registry.LocalMachine, "HKLM", @"SOFTWARE", g, apps);
            ScanDeadExeHive(Registry.LocalMachine, "HKLM", @"SOFTWARE\WOW6432Node", g, apps);
            ScanDeadExeHive(Registry.CurrentUser, "HKCU", @"SOFTWARE", g, apps);
            return g;
        }

        /// <summary>没有已知孤儿目录时的兜底：顶层厂商键里写着已不存在的 exe，且该软件不在应用列表里。</summary>
        private static void ScanDeadExeHive(RegistryKey hive, string hiveName, string rootPath, OrphanGroup g, List<Installed> apps)
        {
            try
            {
                using (RegistryKey root = hive.OpenSubKey(rootPath))
                {
                    if (root == null) return;
                    string[] vendors = root.GetSubKeyNames();
                    for (int i = 0; i < vendors.Length && g.Items.Count < 80; i++)
                    {
                        string v = vendors[i];
                        if (IsSoftSkip(v)) continue;
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(v))
                            {
                                if (k == null) continue;
                                string dead = DeadExeInKey(k);
                                if (dead.Length == 0) continue;
                                if (NameLikelyInstalled(v, apps)) continue;
                                OrphanItem it = new OrphanItem();
                                it.GroupId = g.Id;
                                it.Kind = "reg";
                                it.Name = v;
                                it.Target = hiveName + "\\" + rootPath + "\\" + v;
                                it.Detail = Lang.T("键值指向已不存在的程序：") + dead;
                                it.Hive = hiveName;
                                it.KeyPath = rootPath + "\\" + v;
                                it.Weak = true;
                                it.AdminNeeded = !Native.IsAdmin();
                                g.Items.Add(it);
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
        }

        /// <summary>键值里写的 exe 已经不存在、连所在目录都没了，返回那个路径。</summary>
        private static string DeadExeInKey(RegistryKey k)
        {
            string[] names;
            try { names = k.GetValueNames(); }
            catch (Exception) { return ""; }
            for (int i = 0; i < names.Length; i++)
            {
                object val;
                try { val = k.GetValue(names[i]); }
                catch (Exception) { continue; }
                if (!(val is string)) continue;
                string s = (string)val;
                if (s.Length < 6) continue;
                if (s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string exe = ExtractExe(s);
                if (exe.Length == 0) continue;
                if (File.Exists(exe)) continue;
                string dir = Path.GetDirectoryName(exe);
                if (dir != null && dir.Length > 3 && Directory.Exists(dir)) continue;
                return exe;
            }
            return "";
        }

        private static void ScanSoftHive(RegistryKey hive, string hiveName, string rootPath, List<string> targets, OrphanGroup g, List<Installed> apps)
        {
            try
            {
                using (RegistryKey root = hive.OpenSubKey(rootPath))
                {
                    if (root == null) return;
                    string[] vendors = root.GetSubKeyNames();
                    for (int i = 0; i < vendors.Length && g.Items.Count < 80; i++)
                    {
                        string v = vendors[i];
                        if (IsSoftSkip(v)) continue;
                        ScanSoftKey(root, hiveName, rootPath, v, targets, g, true, apps);
                    }
                }
            }
            catch (Exception) { }
        }

        private static bool IsSoftSkip(string name)
        {
            string low = name.ToLowerInvariant();
            for (int i = 0; i < SoftSkipKeys.Length; i++) if (low == SoftSkipKeys[i]) return true;
            return false;
        }

        private static void ScanSoftKey(RegistryKey parent, string hiveName, string rootPath, string name, List<string> targets, OrphanGroup g, bool deep, List<Installed> apps)
        {
            string keyPath = rootPath + "\\" + name;
            try
            {
                using (RegistryKey k = parent.OpenSubKey(name))
                {
                    if (k == null) return;
                    string hit = HitValue(k, targets);
                    if (hit.Length > 0)
                    {
                        OrphanItem it = new OrphanItem();
                        it.GroupId = g.Id;
                        it.Kind = "reg";
                        it.Name = name;
                        it.Target = hiveName + "\\" + keyPath;
                        it.Detail = Lang.T("键值指向已不存在的目录：") + hit;
                        it.Hive = hiveName;
                        it.KeyPath = keyPath;
                        it.AdminNeeded = !Native.IsAdmin();
                        g.Items.Add(it);
                        return;
                    }
                    if (!deep) return;
                    // 没有命中已知孤儿目录，再看一眼：键值指向的 exe 与所在目录是否都没了
                    string dead = DeadExeInKey(k);
                    if (dead.Length > 0 && !NameLikelyInstalled(name, apps))
                    {
                        OrphanItem it = new OrphanItem();
                        it.GroupId = g.Id;
                        it.Kind = "reg";
                        it.Name = name;
                        it.Target = hiveName + "\\" + keyPath;
                        it.Detail = Lang.T("键值指向已不存在的程序：") + dead + Lang.T("，疑似卸载残留，请确认后再删");
                        it.Hive = hiveName;
                        it.KeyPath = keyPath;
                        it.Weak = true;
                        it.AdminNeeded = !Native.IsAdmin();
                        g.Items.Add(it);
                        return;
                    }
                    string[] subs;
                    try { subs = k.GetSubKeyNames(); }
                    catch (Exception) { return; }
                    for (int i = 0; i < subs.Length && g.Items.Count < 80; i++)
                    {
                        string sn = subs[i];
                        if (sn.ToLowerInvariant() == "uninstall") continue;
                        ScanSoftKey(k, hiveName, keyPath, sn, targets, g, false, apps);
                    }
                }
            }
            catch (Exception) { }
        }

        /// <summary>在键值里找孤儿目录路径，返回命中的值片段。</summary>
        private static string HitValue(RegistryKey k, List<string> targets)
        {
            string[] names;
            try { names = k.GetValueNames(); }
            catch (Exception) { return ""; }
            for (int i = 0; i < names.Length; i++)
            {
                string s;
                try
                {
                    object val = k.GetValue(names[i]);
                    if (val == null) continue;
                    if (!(val is string)) continue;
                    s = (string)val;
                }
                catch (Exception) { continue; }
                if (s.Length < 4) continue;
                string norm = Guard.Norm(s);
                for (int j = 0; j < targets.Count; j++)
                {
                    string t = targets[j];
                    if (t.Length < 4) continue;
                    if (norm.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) return s;
                }
            }
            return "";
        }

        private static OrphanGroup ScanRegistry(Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "reg";
            g.Name = Lang.T("无效卸载项");
            g.Desc = Lang.T("注册表里还在、但程序早已不存在的卸载记录（直接删除，不留备份）");
            R(report, Lang.T("扫描无效卸载注册表项..."));

            ReadReg(Registry.LocalMachine, "HKLM", UninstallRoots[0], g);
            ReadReg(Registry.LocalMachine, "HKLM", UninstallRoots[1], g);
            ReadReg(Registry.CurrentUser, "HKCU", UninstallRoots[0], g);
            return g;
        }

        private static void ReadReg(RegistryKey hive, string hiveName, string rootPath, OrphanGroup g)
        {
            try
            {
                using (RegistryKey root = hive.OpenSubKey(rootPath))
                {
                    if (root == null) return;
                    string[] names = root.GetSubKeyNames();
                    for (int i = 0; i < names.Length; i++)
                    {
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(names[i]))
                            {
                                if (k == null) continue;
                                string display = Str(k.GetValue("DisplayName"));
                                if (display.Length == 0) continue;
                                string uninstall = Str(k.GetValue("UninstallString"));
                                if (uninstall.Length == 0) continue;
                                if (uninstall.ToLowerInvariant().Contains("msiexec")) continue;
                                string exe = ExtractExe(uninstall);
                                if (exe.Length == 0) continue;
                                if (File.Exists(exe)) continue;

                                string loc = Str(k.GetValue("InstallLocation")).Trim('"');
                                bool locGone = loc.Length == 0 || !Directory.Exists(loc);
                                string icon = IconPath(Str(k.GetValue("DisplayIcon")));
                                bool iconGone = icon.Length == 0 || !File.Exists(icon);

                                if (!locGone || !iconGone) continue;

                                OrphanItem it = new OrphanItem();
                                it.GroupId = g.Id;
                                it.Kind = "reg";
                                it.Name = display;
                                it.Hive = hiveName;
                                it.KeyPath = rootPath + "\\" + names[i];
                                it.Target = hiveName + "\\" + it.KeyPath;
                                it.Detail = Lang.T("卸载命令指向的文件已不存在");
                                it.AdminNeeded = hiveName == "HKLM" && !Native.IsAdmin();
                                g.Items.Add(it);
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
        }

        private static string IconPath(string icon)
        {
            if (icon.Length == 0) return "";
            string p = icon.Trim();
            int comma = p.LastIndexOf(',');
            if (comma > 0) p = p.Substring(0, comma);
            return p.Trim('"');
        }

        /// <summary>从命令行里取出可执行文件路径（支持带引号、带参数、rundll32 等）。</summary>
        private static string ExtractExe(string cmd)
        {
            string s = cmd.Trim();
            if (s.Length == 0) return "";
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                if (end > 1) return Guard.Expand(s.Substring(1, end - 1));
                return "";
            }
            int space = s.IndexOf(' ');
            string first = space > 0 ? s.Substring(0, space) : s;
            if (first.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Guard.Expand(first);
            // “cmd /c xxx.exe”之类
            if (first.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase) || first.EndsWith("rundll32.exe", StringComparison.OrdinalIgnoreCase))
            {
                string rest = space > 0 ? s.Substring(space + 1).Trim() : "";
                if (rest.StartsWith("/c ")) rest = rest.Substring(3).Trim();
                if (rest.StartsWith("\""))
                {
                    int end = rest.IndexOf('"', 1);
                    if (end > 1) return Guard.Expand(rest.Substring(1, end - 1));
                }
                int sp2 = rest.IndexOf(' ');
                string f2 = sp2 > 0 ? rest.Substring(0, sp2) : rest;
                if (f2.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Guard.Expand(f2);
                return "";
            }
            return "";
        }

        // ---------- 失效快捷方式 ----------

        private static OrphanGroup ScanShortcuts(Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "lnk";
            g.Name = Lang.T("失效快捷方式");
            g.Desc = Lang.T("桌面与开始菜单里指向已不存在程序的快捷方式（删除时移入回收站）");
            R(report, Lang.T("扫描失效快捷方式..."));

            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            string desktopCommon = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            string startUser = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs");
            string startCommon = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs");

            ScanLnkDir(g, desktop, 0, 3);
            ScanLnkDir(g, desktopCommon, 0, 3);
            ScanLnkDir(g, startUser, 0, 4);
            ScanLnkDir(g, startCommon, 0, 4);
            return g;
        }

        private static void ScanLnkDir(OrphanGroup g, string dir, int depth, int maxDepth)
        {
            if (depth > maxDepth || !Directory.Exists(dir)) return;
            string[] files;
            try { files = Directory.GetFiles(dir, "*.lnk"); }
            catch (Exception) { files = new string[0]; }
            for (int i = 0; i < files.Length; i++)
            {
                string target = ShortcutTarget(files[i]);
                if (target.Length == 0) continue;
                target = Guard.Expand(target);
                if (target.Length < 4) continue;
                if (File.Exists(target) || Directory.Exists(target)) continue;
                if (target.ToLowerInvariant().Contains("%")) continue;
                OrphanItem it = new OrphanItem();
                it.GroupId = g.Id;
                it.Kind = "lnk";
                it.Name = Path.GetFileNameWithoutExtension(files[i]);
                it.Target = files[i];
                string shortTarget = target.Length > 70 ? "..." + target.Substring(target.Length - 66) : target;
                it.Detail = Lang.T("指向 ") + shortTarget;
                it.Bytes = 0;
                it.AdminNeeded = !Native.IsAdmin() && dir.Contains("ProgramData");
                g.Items.Add(it);
            }
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch (Exception) { return; }
            for (int i = 0; i < subs.Length; i++) ScanLnkDir(g, subs[i], depth + 1, maxDepth);
        }

        private static string ShortcutTarget(string lnk)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                Type scType = sc.GetType();
                object v = scType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null);
                return v == null ? "" : v.ToString();
            }
            catch (Exception) { return ""; }
        }

        // ---------- 失效启动项 ----------

        private static OrphanGroup ScanStartup(Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "startup";
            g.Name = Lang.T("失效启动项");
            g.Desc = Lang.T("指向已不存在程序的启动项（禁用前会备份，可从“启动项管理”还原）");
            R(report, Lang.T("扫描失效启动项..."));
            List<StartupItem> items = Startup.List();
            for (int i = 0; i < items.Count; i++)
            {
                StartupItem s = items[i];
                if (s.IsFile) continue;
                if (s.IsService || s.IsTask) continue;
                string exe = ExtractExe(s.Command);
                if (exe.Length == 0) continue;
                if (File.Exists(exe)) continue;
                OrphanItem it = new OrphanItem();
                it.GroupId = g.Id;
                it.Kind = "startup";
                it.Name = s.Name;
                it.Target = s.Source + " · " + s.Command;
                it.Detail = Lang.T("启动命令指向的文件不存在");
                it.AdminNeeded = s.Machine && !Native.IsAdmin();
                it.Data = s;
                g.Items.Add(it);
            }
            return g;
        }

        // ---------- 空目录 / 空文件 / 空注册表键 ----------

        private static string[] EmptyRoots()
        {
            List<string> roots = new List<string>();
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
            List<string> ok = new List<string>();
            for (int i = 0; i < roots.Count; i++)
            {
                if (roots[i] != null && roots[i].Length > 0 && Directory.Exists(roots[i]) && !ok.Contains(roots[i])) ok.Add(roots[i]);
            }
            return ok.ToArray();
        }

        private static bool SkipEmptyName(string name)
        {
            string n = name.ToLowerInvariant();
            return n == "system volume information" || n == "$recycle.bin" || n == ".git" ||
                   n == "node_modules" || n == "desktop.ini" || n == ".gitkeep" || n == "thumbs.db";
        }

        private static int[] VisitBudget = new int[] { 20000 };

        /// <summary>返回该目录是否（在忽略空子目录后）完全为空；顺带收集空子目录。</summary>
        private static bool WalkEmpty(string dir, int depth, List<string> found, int limit)
        {
            if (depth > 4 || found.Count >= limit) return false;
            if (VisitBudget[0]-- <= 0) return false;
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(dir); }
            catch (Exception) { return false; }
            bool allEmpty = true;
            for (int i = 0; i < entries.Length; i++)
            {
                string e = entries[i];
                try
                {
                    FileAttributes attr = File.GetAttributes(e);
                    if ((attr & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) { allEmpty = false; continue; }
                    if ((attr & FileAttributes.Directory) != FileAttributes.Directory) { allEmpty = false; continue; }
                    if (SkipEmptyName(Path.GetFileName(e))) { allEmpty = false; continue; }
                    if (WalkEmpty(e, depth + 1, found, limit))
                    {
                        if (found.Count < limit) found.Add(e);
                    }
                    else
                    {
                        allEmpty = false;
                    }
                }
                catch (Exception) { allEmpty = false; }
            }
            return allEmpty;
        }

        private static OrphanGroup ScanEmptyDirs(Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "empty";
            g.Name = Lang.T("空目录");
            g.Desc = Lang.T("桌面、文档、下载、图片、音乐、视频里不含任何文件的目录（删除不影响任何数据）");
            R(report, Lang.T("扫描空目录..."));
            VisitBudget[0] = 6000;
            string[] roots = EmptyRoots();
            List<string> found = new List<string>();
            for (int i = 0; i < roots.Length && found.Count < 400; i++)
            {
                string root = roots[i];
                string[] entries;
                try { entries = Directory.GetDirectories(root); }
                catch (Exception) { continue; }
                for (int j = 0; j < entries.Length && found.Count < 400; j++)
                {
                    if (SkipEmptyName(Path.GetFileName(entries[j]))) continue;
                    try
                    {
                        if ((File.GetAttributes(entries[j]) & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                    }
                    catch (Exception) { continue; }
                    if (WalkEmpty(entries[j], 0, found, 400)) found.Add(entries[j]);
                }
            }
            // 只保留最外层：父目录本身也是空的就不用再单列子目录
            List<string> top = new List<string>();
            Dictionary<string, bool> set = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < found.Count; i++) set[Guard.Norm(found[i])] = true;
            for (int i = 0; i < found.Count; i++)
            {
                string parent = Path.GetDirectoryName(found[i]);
                if (parent != null && set.ContainsKey(Guard.Norm(parent))) continue;
                top.Add(found[i]);
            }
            found = top;
            for (int i = 0; i < found.Count; i++)
            {
                OrphanItem it = new OrphanItem();
                it.GroupId = g.Id;
                it.Kind = "emptyDir";
                it.Name = Path.GetFileName(found[i]);
                it.Target = found[i];
                it.Detail = found[i];
                it.Bytes = 0;
                g.Items.Add(it);
            }
            R(report, Lang.T("空目录：") + g.Items.Count + Lang.T(" 项"));
            return g;
        }

        private static OrphanGroup ScanEmptyFiles(Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "emptyfile";
            g.Name = Lang.T("空文件");
            g.Desc = Lang.T("桌面、文档、下载、图片、音乐、视频里 7 天前创建、大小为 0 的文件");
            R(report, Lang.T("扫描空文件..."));
            VisitBudget[0] = 6000;
            string[] roots = EmptyRoots();
            DateTime cutoff = DateTime.Now.AddDays(-7);
            for (int r = 0; r < roots.Length && g.Items.Count < 400; r++)
            {
                CollectEmptyFiles(g, roots[r], cutoff, 0, report);
            }
            R(report, Lang.T("空文件：") + g.Items.Count + Lang.T(" 项"));
            return g;
        }

        private static void CollectEmptyFiles(OrphanGroup g, string dir, DateTime cutoff, int depth, Action<string> report)
        {
            if (depth > 4 || g.Items.Count >= 400) return;
            if (VisitBudget[0]-- <= 0) return;
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch (Exception) { files = new string[0]; }
            for (int i = 0; i < files.Length && g.Items.Count < 400; i++)
            {
                string f = files[i];
                string n = Path.GetFileName(f).ToLowerInvariant();
                if (n == "desktop.ini" || n == ".gitkeep" || n == "thumbs.db") continue;
                try
                {
                    FileInfo fi = new FileInfo(f);
                    if (fi.Length != 0 || fi.LastWriteTime >= cutoff) continue;
                    if (!Guard.CanDelete(f, true)) continue;
                    OrphanItem it = new OrphanItem();
                    it.GroupId = g.Id;
                    it.Kind = "emptyFile";
                    it.Name = Path.GetFileName(f);
                    it.Target = f;
                    it.Detail = f;
                    it.Bytes = 0;
                    g.Items.Add(it);
                }
                catch (Exception) { }
            }
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch (Exception) { return; }
            for (int i = 0; i < subs.Length; i++)
            {
                try
                {
                    FileAttributes attr = File.GetAttributes(subs[i]);
                    if ((attr & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                }
                catch (Exception) { continue; }
                if (SkipEmptyName(Path.GetFileName(subs[i]))) continue;
                CollectEmptyFiles(g, subs[i], cutoff, depth + 1, report);
            }
        }

        private static readonly string[] RegSkipNames = new string[]
        {
            "microsoft", "classes", "policies", "wow6432node", "registeredapplications", "clients",
            "licensedposix", "microsoft\\windows", "microsoft\\office", "microsoft\\internet"
        };

        private static OrphanGroup ScanEmptyRegKeys(Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "emptyreg";
            g.Name = Lang.T("空注册表键");
            g.Desc = Lang.T("HKCU\\Software 下既没有值也没有子键的空壳键（直接删除，软件会按需重建）");
            R(report, Lang.T("扫描空注册表键..."));
            try
            {
                using (RegistryKey soft = Registry.CurrentUser.OpenSubKey("Software"))
                {
                    if (soft != null)
                    {
                        string[] names = soft.GetSubKeyNames();
                        for (int i = 0; i < names.Length && g.Items.Count < 200; i++)
                        {
                            string vendor = names[i];
                            if (vendor.ToLowerInvariant() == "agcleaner") continue;
                            using (RegistryKey vk = soft.OpenSubKey(vendor))
                            {
                                if (vk == null) continue;
                                if (vk.ValueCount == 0 && vk.SubKeyCount == 0)
                                {
                                    AddEmptyReg(g, "Software\\" + vendor, vendor);
                                    continue;
                                }
                                string[] subs = vk.GetSubKeyNames();
                                for (int j = 0; j < subs.Length && g.Items.Count < 200; j++)
                                {
                                    using (RegistryKey sk = vk.OpenSubKey(subs[j]))
                                    {
                                        if (sk == null) continue;
                                        if (sk.ValueCount == 0 && sk.SubKeyCount == 0)
                                        {
                                            AddEmptyReg(g, "Software\\" + vendor + "\\" + subs[j], vendor + "\\" + subs[j]);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception) { }
            R(report, Lang.T("空注册表键：") + g.Items.Count + Lang.T(" 项"));
            return g;
        }

        private static void AddEmptyReg(OrphanGroup g, string path, string label)
        {
            OrphanItem it = new OrphanItem();
            it.GroupId = g.Id;
            it.Kind = "reg";
            it.Name = label;
            it.Target = "HKCU\\" + path;
            it.Detail = Lang.T("空键，无任何值与子键");
            it.Hive = "HKCU";
            it.KeyPath = path;
            g.Items.Add(it);
        }

        // ---------- 软件卸载后留下的空壳目录 / 文件关联残留 ----------

        private static readonly string[] LeftoverSkip = new string[]
        {
            "windows", "windows nt", "windows powershell", "windows kits", "windowsapps", "modifiablewindowsapps",
            "uninstall information", "common files", "internet explorer", "windows mail", "windows media player",
            "windows multimedia platform", "windows portable devices", "windows sidebar", "windows defender",
            "windows defender advanced threat protection", "softwaredistribution", "usoprivate",
            "windows master store", "windowsholographicdevices", "oem links", "microsoft onedrive",
            "microsoft sdks", "reference assemblies", "dotnet", "msbuild", "ssh", "boost_interprocess",
            "crashdumps", "wdi", "temp", "packages", "connecteddevicesplatform", "comms", "system",
            "config", "drivers", "installer", "public", "agcleaner", "edgeupdate", "edgecore",
            "ebwebview", "webview", "microsoft edge",
            // Windows 自己在 ProgramData/AppData 里建的运行目录，不是谁的卸载残留
            "usoshared", "d3dscache", "peerdistrepub", "msdownload", "package cache", "placeholdertilelog",
            "diagnostics", "whesvc", "container manager"
        };

        private static bool SkipLeftover(string name)
        {
            string low = name.ToLowerInvariant();
            if (low.StartsWith("$")) return true;
            if (Skip(name)) return true;
            // 目录名常把空格省掉（WindowsPowerShell / WindowsSidebar），比较时统一去空格
            string flat = low.Replace(" ", "");
            for (int i = 0; i < LeftoverSkip.Length; i++)
            {
                if (low == LeftoverSkip[i] || flat == LeftoverSkip[i].Replace(" ", "")) return true;
            }
            return false;
        }

        /// <summary>真正为空：整棵子树里一个文件都没有（只允许空目录），空壳目录判定用它。</summary>
        private static bool IsTrulyEmpty(string dir, int depth, ref int budget)
        {
            if (depth > 8) return false;
            if (budget-- <= 0) return false;
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(dir); }
            catch (Exception) { return false; }
            for (int i = 0; i < entries.Length; i++)
            {
                if (budget-- <= 0) return false;
                try
                {
                    FileAttributes attr = File.GetAttributes(entries[i]);
                    if ((attr & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) return false;
                    if ((attr & FileAttributes.Directory) != FileAttributes.Directory) return false;
                    if (!IsTrulyEmpty(entries[i], depth + 1, ref budget)) return false;
                }
                catch (Exception) { return false; }
            }
            return true;
        }

        public static bool IsTrulyEmpty(string dir)
        {
            int budget = 3000;
            return IsTrulyEmpty(dir, 0, ref budget);
        }

        /// <summary>软件实际会落地的根目录：两个 Program Files、ProgramData、AppData、其它盘的同名目录。</summary>
        private static List<string> ProgramRoots()
        {
            List<string> roots = new List<string>();
            List<string> raw = new List<string>();
            raw.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            raw.Add(@"C:\Program Files");
            raw.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            raw.Add(@"C:\Program Files (x86)");
            raw.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            raw.Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            raw.Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            raw.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
            string[] drives = DriveRoots();
            for (int i = 0; i < drives.Length; i++)
            {
                raw.Add(Path.Combine(drives[i], "Program Files"));
                raw.Add(Path.Combine(drives[i], "Program Files (x86)"));
                raw.Add(Path.Combine(drives[i], "Programs"));
            }
            for (int i = 0; i < raw.Count; i++)
            {
                string r = raw[i];
                if (r == null || r.Length == 0) continue;
                if (!Directory.Exists(r)) continue;
                if (!DriveAllowed(r)) continue;
                if (roots.Contains(r)) continue;
                roots.Add(r);
            }
            return roots;
        }

        /// <summary>
        /// Common Files 是厂商共享组件的公共落地点（Program Files\Common Files\厂商）：
        /// 它在 Program Files 的下一层，上面按“根目录只取一层”的扫法永远碰不到，所以单独列一组根。
        /// </summary>
        private static List<string> CommonRoots()
        {
            List<string> roots = new List<string>();
            List<string> raw = new List<string>();
            raw.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Common Files"));
            raw.Add(@"C:\Program Files\Common Files");
            raw.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Common Files"));
            raw.Add(@"C:\Program Files (x86)\Common Files");
            string[] drives = DriveRoots();
            for (int i = 0; i < drives.Length; i++)
            {
                raw.Add(Path.Combine(drives[i], "Program Files", "Common Files"));
                raw.Add(Path.Combine(drives[i], "Program Files (x86)", "Common Files"));
            }
            for (int i = 0; i < raw.Count; i++)
            {
                string r = raw[i];
                if (r == null || r.Length == 0) continue;
                if (!Directory.Exists(r)) continue;
                if (!DriveAllowed(r)) continue;
                if (roots.Contains(r)) continue;
                roots.Add(r);
            }
            return roots;
        }

        /// <summary>
        /// Common Files 下属于 Windows 自身的共享组件，永远不列为残留：
        /// microsoft shared 里是触摸键盘/手写（ink）与 VSTO，删了系统功能直接坏。
        /// </summary>
        private static readonly string[] CommonSharedSkip = new string[]
        {
            "microsoft shared", "microsoft", "system", "services", "windows portable devices",
            "windows multimedia platform", "windows photo viewer", "designer", "odbc", "msmapi"
        };

        private static bool IsCommonShared(string name)
        {
            string low = name.ToLowerInvariant();
            for (int i = 0; i < CommonSharedSkip.Length; i++) if (low == CommonSharedSkip[i]) return true;
            return false;
        }

        /// <summary>厂商在常规安装位置是否一个目录都没有了；都没有才说明主程序确实卸载干净。</summary>
        private static bool VendorDirsGone(string vendor)
        {
            if (vendor == null || vendor.Length < 2) return false;
            string[] spots = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), vendor),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), vendor),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), vendor),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), vendor),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), vendor),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", vendor)
            };
            for (int i = 0; i < spots.Length; i++)
            {
                try { if (Directory.Exists(spots[i])) return false; }
                catch (Exception) { }
            }
            return true;
        }

        /// <summary>整根子树里有多少个注册表值（深度 ≤4）；一个都没有，这个厂商键就只剩空壳。</summary>
        private static int ValueCountDeep(RegistryKey k, int depth)
        {
            if (k == null || depth > 4) return 0;
            int n = 0;
            try { n = k.ValueCount; }
            catch (Exception) { }
            if (n > 0) return n;
            string[] subs;
            try { subs = k.GetSubKeyNames(); }
            catch (Exception) { return n; }
            for (int i = 0; i < subs.Length; i++)
            {
                try
                {
                    using (RegistryKey s = k.OpenSubKey(subs[i]))
                    {
                        n += ValueCountDeep(s, depth + 1);
                    }
                }
                catch (Exception) { }
                if (n > 0) return n;
            }
            return n;
        }

        /// <summary>目录里有没有真正能运行的东西（exe/dll/sys/msi）；只看前两层，够用且快。</summary>
        private static bool HasBinary(string dir, int depth, ref int budget)
        {
            if (depth > 2 || budget <= 0) return false;
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch (Exception) { return false; }
            for (int i = 0; i < files.Length; i++)
            {
                budget--;
                if (budget <= 0) return false;
                string ext = Path.GetExtension(files[i]).ToLowerInvariant();
                if (ext == ".exe" || ext == ".dll" || ext == ".sys" || ext == ".msi" || ext == ".msix" || ext == ".com") return true;
            }
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch (Exception) { return false; }
            for (int i = 0; i < subs.Length; i++)
            {
                if (HasBinary(subs[i], depth + 1, ref budget)) return true;
            }
            return false;
        }

        /// <summary>
        /// 软件卸载后留在 Program Files / ProgramData / AppData 里的目录：
        /// 一个是彻底空的（不含任何文件），一个是只剩配置和日志、连 exe/dll 都没有的。
        /// 前者默认勾选（空目录删了不丢数据），后者只登记、默认不勾选。
        /// </summary>
        private static OrphanGroup ScanProgramLeftovers(List<Installed> apps, Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "leftover";
            g.Name = Lang.T("软件空壳目录");
            g.Desc = Lang.T("已卸载软件在 Program Files、ProgramData、AppData、公共组件以及用户主目录下留下的空目录与只剩配置的目录（空目录默认勾选）");
            g.AdminOnly = true;
            R(report, Lang.T("扫描软件卸载后留下的空壳目录..."));
            _dirDeadline = DateTime.Now.AddSeconds(22);

            List<string> roots = ProgramRoots();
            for (int r = 0; r < roots.Count; r++)
            {
                if (OutOfBudget() || g.Items.Count >= 150) break;
                string root = roots[r];
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); }
                catch (Exception) { continue; }
                for (int i = 0; i < dirs.Length && g.Items.Count < 150; i++)
                {
                    if (OutOfBudget()) break;
                    string dir = dirs[i];
                    string name = Path.GetFileName(dir);
                    if (SkipLeftover(name)) continue;
                    if (Guard.IsWhitelisted(dir)) continue;
                    if (RunningFrom(dir)) continue;
                    string owner;
                    if (RefStrength(dir, apps, out owner) >= 1) continue;

                    bool empty = IsTrulyEmpty(dir);
                    if (empty)
                    {
                        AddLeftover(g, root, dir, name, 0, false, Lang.T("已卸载软件遗留的空目录，不含任何文件"));
                        continue;
                    }
                    // 非空但没有任何可执行文件：只剩配置、日志、缓存，判断为疑似残留
                    int budget = 400;
                    if (HasBinary(dir, 0, ref budget)) continue;
                    long size = 0;
                    try { size = FileUtil.SizeOf(dir); }
                    catch (Exception) { }
                    if (size < 64 * 1024 || size > 400L * 1024 * 1024) continue;
                    AddLeftover(g, root, dir, name, size, true, Lang.T("已卸载软件遗留目录，里面只剩配置/日志，没有程序文件，请确认后再删"));
                }
            }
            // 第二轮：Common Files 下的厂商目录。它在 Program Files 的下一层，上面按根目录只取一层的扫法碰不到。
            // 上一轮可能已经把 22 秒预算用光，这里单独再给一段，否则这一轮等于没跑。
            _dirDeadline = DateTime.Now.AddSeconds(8);
            List<string> common = CommonRoots();
            for (int c = 0; c < common.Count && g.Items.Count < 150; c++)
            {
                if (OutOfBudget()) break;
                string croot = common[c];
                string[] cdirs;
                try { cdirs = Directory.GetDirectories(croot); }
                catch (Exception) { continue; }
                for (int i = 0; i < cdirs.Length && g.Items.Count < 150; i++)
                {
                    if (OutOfBudget()) break;
                    string dir = cdirs[i];
                    string name = Path.GetFileName(dir);
                    if (IsCommonShared(name)) continue;     // Windows 自己的共享组件，永远不动
                    if (SkipLeftover(name)) continue;
                    if (Guard.IsWhitelisted(dir)) continue;
                    if (RunningFrom(dir)) continue;
                    string cowner;
                    if (RefStrength(dir, apps, out cowner) >= 1) continue;

                    if (IsTrulyEmpty(dir))
                    {
                        AddLeftover(g, croot, dir, name, 0, false, Lang.T("已卸载软件在公共组件目录里留下的空目录，不含任何文件"));
                        continue;
                    }
                    // 还有别的地方（服务、快捷方式、厂商键的安装路径）指向它，说明仍在用
                    if (LiveRefIn(dir) != null) continue;
                    long csize = 0;
                    try { csize = FileUtil.SizeOf(dir); }
                    catch (Exception) { }
                    if (csize <= 0) continue;

                    int cbudget = 600;
                    bool cbin = HasBinary(dir, 0, ref cbudget);
                    if (cbin)
                    {
                        // 目录里还有程序文件：只有“厂商在常规位置一个目录都不剩”才列为需确认，
                        // 说明主程序确实卸载了，这里只是卸载程序没回收的共享组件
                        if (!VendorDirsGone(name)) continue;
                        if (csize > 1500L * 1024 * 1024) continue;
                        AddLeftover(g, croot, dir, name, csize, true, Lang.T("软件已卸载，公共组件目录里的文件没有任何程序引用，请确认后再删"));
                    }
                    else
                    {
                        if (csize < 16 * 1024) continue;
                        AddLeftover(g, croot, dir, name, csize, true, Lang.T("已卸载软件在公共组件目录里留下的目录，只剩配置或日志，请确认后再删"));
                    }
                }
            }

            // 第三轮：厂商目录的下一层。SGAIAssistant\Browser 这类一百多兆的目录就藏在父目录里，
            // 父目录本身常常只有几 KB，按一级目录扫永远够不到阈值。
            _dirDeadline = DateTime.Now.AddSeconds(8);
            string vpd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string vla = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string vra = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            ScanVendorSubdirs(g, apps, vpd, 150);
            ScanVendorSubdirs(g, apps, vla, 150);
            ScanVendorSubdirs(g, apps, vra, 150);

            // 第四轮：用户主目录根下（C:\Users\<用户名>）。WPS Cloud Files、WPSDrive、.gemini、.dsh
            // 这类目录既不在 Program Files 也不在 AppData，前两轮永远扫不到，用户就会发现"卸载了还在"。
            // 这一轮全部只登记、默认不勾选：点目录可能是仍在用的工具的配置，必须由用户确认。
            _dirDeadline = DateTime.Now.AddSeconds(15);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (profile.Length > 0)
            {
                string[] pdirs = new string[0];
                try { pdirs = Directory.GetDirectories(profile); }
                catch (Exception) { }
                for (int i = 0; i < pdirs.Length && g.Items.Count < 150; i++)
                {
                    if (OutOfBudget()) break;
                    string dir = pdirs[i];
                    string name = Path.GetFileName(dir);
                    if (!IsProfileCandidate(name, apps)) continue;
                    if (Guard.IsWhitelisted(dir)) continue;
                    if (RunningFrom(dir)) continue;
                    try
                    {
                        FileAttributes pa = File.GetAttributes(dir);
                        if ((pa & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                    }
                    catch (Exception) { continue; }

                    bool ppartial = false;
                    long psize = ProfileSize(dir, out ppartial);
                    // 超过 4 GB 的当作用户自己的资料，一律不动
                    if (!ppartial && psize > 4L * 1024 * 1024 * 1024) continue;

                    string reason;
                    if (IsTrulyEmpty(dir)) reason = Lang.T("已卸载软件留在用户目录下的空目录，不含任何文件");
                    else if (HasProfileBinary(dir)) reason = Lang.T("用户目录下的软件目录，程序文件已不在安装列表里，请确认后再删");
                    else reason = Lang.T("用户目录下的软件配置/缓存目录，对应软件已不在安装列表里，请确认后再删");
                    if (ppartial) reason += "（" + Lang.T("目录太大，体积只统计了一部分") + "）";
                    DateTime pwrite = DateTime.MinValue;
                    try { pwrite = Directory.GetLastWriteTime(dir); }
                    catch (Exception) { }
                    if (pwrite != DateTime.MinValue) reason += "（" + Lang.T("最后修改 ") + pwrite.ToString("yyyy-MM-dd") + "）";
                    AddLeftover(g, profile, dir, name, psize, true, reason);
                }
            }

            R(report, Lang.T("软件空壳目录：") + g.Items.Count + Lang.T(" 项"));
            return g;
        }

        /// <summary>厂商父目录已经没有任何已装程序引用时，往里看一层：子目录里只剩数据/缓存的就是残留。</summary>
        private static void ScanVendorSubdirs(OrphanGroup g, List<Installed> apps, string root, int maxItems)
        {
            string[] parents;
            try { parents = Directory.GetDirectories(root); }
            catch (Exception) { return; }
            for (int i = 0; i < parents.Length && g.Items.Count < maxItems; i++)
            {
                if (OutOfBudget()) return;
                string par = parents[i];
                string pname = Path.GetFileName(par);
                if (SkipLeftover(pname)) continue;
                if (Guard.IsWhitelisted(par)) continue;
                if (RunningFrom(par)) continue;
                string owner;
                if (RefStrength(par, apps, out owner) >= 1) continue;   // 厂商还在装，里面都算它的
                string[] subs;
                try { subs = Directory.GetDirectories(par); }
                catch (Exception) { continue; }
                for (int j = 0; j < subs.Length && g.Items.Count < maxItems; j++)
                {
                    if (OutOfBudget()) return;
                    string sub = subs[j];
                    string sname = Path.GetFileName(sub);
                    if (SkipLeftover(sname)) continue;
                    if (Guard.IsWhitelisted(sub)) continue;
                    if (RunningFrom(sub)) continue;
                    string o2;
                    if (RefStrength(sub, apps, out o2) >= 1) continue;
                    if (LiveRefIn(sub) != null) continue;
                    long size = 0;
                    try { size = FileUtil.SizeOf(sub); }
                    catch (Exception) { }
                    if (size < 8L * 1024 * 1024) continue;
                    int budget = 400;
                    if (HasBinary(sub, 0, ref budget)) continue;        // 还有程序文件的不动
                    AddLeftover(g, par, sub, sname, size, true, Lang.T("软件已不在安装列表，这个子目录里只剩数据/缓存，请确认后再删"));
                }
            }
        }

        /// <summary>
        /// 盘根（C:\ 这类）下的一级目录。带卸载程序的厂商目录由“孤儿安装目录”负责，
        /// 这里补上 360Rec 这类不带卸载程序、却是软件自己留下的目录。
        /// </summary>
        private static OrphanGroup ScanRootLeftovers(List<Installed> apps, Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "rootleft";
            g.Name = Lang.T("盘根遗留目录");
            g.Desc = Lang.T("磁盘根目录下软件留下的目录（如 360Rec 这类备份区）；默认不勾选，逐个确认");
            g.AdminOnly = true;
            R(report, Lang.T("扫描盘根目录下遗留的软件目录..."));
            _dirDeadline = DateTime.Now.AddSeconds(8);
            string[] roots = DriveRoots();
            for (int r = 0; r < roots.Length; r++)
            {
                if (OutOfBudget() || g.Items.Count >= 60) break;
                string root = roots[r];
                if (!DriveAllowed(root)) continue;
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); }
                catch (Exception) { continue; }
                for (int i = 0; i < dirs.Length && g.Items.Count < 60; i++)
                {
                    if (OutOfBudget()) break;
                    string dir = dirs[i];
                    string name = Path.GetFileName(dir);
                    if (name.Length < 3) continue;                        // C:\d 这种多半是用户自己建的
                    if (name[0] == '$') continue;                         // $RECYCLE.BIN、$360Section
                    if (IsCommonUserDir(name)) continue;
                    if (SkipLeftover(name)) continue;
                    if (HasUninstaller(dir)) continue;                    // 已在“孤儿安装目录”里管
                    if (Guard.IsWhitelisted(dir)) continue;
                    if (RunningFrom(dir)) continue;
                    try
                    {
                        FileAttributes ra = File.GetAttributes(dir);
                        if ((ra & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                    }
                    catch (Exception) { continue; }
                    string owner;
                    if (RefStrength(dir, apps, out owner) >= 1) continue;
                    if (LiveRefIn(dir) != null) continue;

                    bool empty = IsTrulyEmpty(dir);
                    long size = 0;
                    try { size = FileUtil.SizeOf(dir); }
                    catch (Exception) { }
                    if (!empty)
                    {
                        DateTime w = DateTime.MinValue;
                        try { w = Directory.GetLastWriteTime(dir); }
                        catch (Exception) { }
                        if (w != DateTime.MinValue && (DateTime.Now - w).TotalDays < 90) continue;
                        if (size < 10L * 1024 * 1024) continue;
                    }
                    string reason = empty
                        ? Lang.T("磁盘根目录下已卸载软件留下的空目录，不含任何文件")
                        : Lang.T("磁盘根目录下 90 天没有写入、也没有任何已装程序引用的目录，请确认后再删");
                    DateTime lw = DateTime.MinValue;
                    try { lw = Directory.GetLastWriteTime(dir); }
                    catch (Exception) { }
                    if (lw != DateTime.MinValue) reason += "（" + Lang.T("最后修改 ") + lw.ToString("yyyy-MM-dd") + "）";
                    AddLeftover(g, root, dir, name, size, true, reason);
                }
            }
            R(report, Lang.T("盘根遗留目录：") + g.Items.Count + Lang.T(" 项"));
            return g;
        }

        /// <summary>用户主目录下这些名字是系统/用户自己的，永远不列。</summary>
        private static readonly string[] ProfileSkipNames = new string[]
        {
            "appdata", "application data", "local settings", "cookies", "nethood", "printhood", "recent",
            "sendto", "templates", "my documents", "desktop", "documents", "downloads", "favorites", "links",
            "music", "pictures", "videos", "saved games", "searches", "contacts", "onedrive", "3d objects",
            "「开始」菜单", "开始菜单", "桌面", "文档", "下载", "音乐", "图片", "视频", "收藏夹", "我的文档",
            "temp", "tmp", "source", "sources", "repos", "projects", "workspace", "workspaces"
        };

        /// <summary>凭据、密钥、版本库、XDG 通用目录：删了可能丢密钥或影响多个工具，永远不列。</summary>
        private static readonly string[] ProfileSkipPrefix = new string[]
        {
            ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".docker", ".gitconfig", ".git",
            ".config", ".local", ".cache", ".trash", ".dbus"
        };

        /// <summary>目录名前缀 → 这些工具还装着就说明目录仍在使用，不算残留。多个关键词用 | 分开。</summary>
        private static readonly string[,] ProfileToolDirs = new string[,]
        {
            { ".npm", "node" }, { ".gradle", "gradle" }, { ".android", "android" },
            { ".vscode", "vscode|visual studio code" }, { ".workbuddy", "workbuddy" }
        };

        /// <summary>正在运行的进程名（去掉 .exe，保留字母数字）。目录名对得上就说明它还在被用。</summary>
        private static System.Collections.Generic.HashSet<string> _procTokens;

        private static System.Collections.Generic.HashSet<string> ProcTokens()
        {
            if (_procTokens != null) return _procTokens;
            System.Collections.Generic.HashSet<string> set = new System.Collections.Generic.HashSet<string>();
            try
            {
                System.Diagnostics.Process[] ps = System.Diagnostics.Process.GetProcesses();
                for (int i = 0; i < ps.Length; i++)
                {
                    try
                    {
                        string n = ps[i].ProcessName;
                        if (n != null && n.Length > 0) set.Add(NameToken(n));
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            _procTokens = set;
            return set;
        }

        private static bool AppKeywordInstalled(List<Installed> apps, string keyword)
        {
            string[] keys = keyword.Split('|');
            for (int k = 0; k < keys.Length; k++)
            {
                string kw = keys[k].Trim().ToLowerInvariant();
                if (kw.Length == 0) continue;
                for (int i = 0; i < apps.Count; i++)
                {
                    Installed a = apps[i];
                    if (a.Name != null && a.Name.ToLowerInvariant().Contains(kw)) return true;
                    if (a.Location != null && a.Location.ToLowerInvariant().Contains(kw)) return true;
                    if (a.Uninstall != null && a.Uninstall.ToLowerInvariant().Contains(kw)) return true;
                }
            }
            return false;
        }

        /// <summary>目录名和某个已装程序的名字同源（WorkBuddy 5.11.3 / WPS Office 这类），说明目录属于它。</summary>
        private static bool SameOriginName(List<Installed> apps, string token)
        {
            if (token.Length < 4) return false;
            for (int i = 0; i < apps.Count; i++)
            {
                string at = NameToken(apps[i].Name);
                if (at.Length < 4) continue;
                if (at == token) return true;
                if (at.StartsWith(token)) return true;
                if (token.StartsWith(at)) return true;
            }
            return false;
        }

        private static bool HasUpperLetter(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] >= 'A' && s[i] <= 'Z') return true;
            }
            return false;
        }

        /// <summary>用户主目录根下的某个目录，是否值得列为“疑似残留”。</summary>
        private static bool IsProfileCandidate(string name, List<Installed> apps)
        {
            if (name == null) return false;
            string low = name.ToLowerInvariant();
            if (low.Length == 0) return false;
            for (int i = 0; i < ProfileSkipNames.Length; i++)
            {
                if (low == ProfileSkipNames[i]) return false;
            }
            for (int i = 0; i < ProfileSkipPrefix.Length; i++)
            {
                if (low.StartsWith(ProfileSkipPrefix[i])) return false;
            }
            if (SkipLeftover(name)) return false;
            for (int i = 0; i < ProfileToolDirs.GetLength(0); i++)
            {
                if (low.StartsWith(ProfileToolDirs[i, 0]) && AppKeywordInstalled(apps, ProfileToolDirs[i, 1])) return false;
            }
            // 目录名和正在跑的进程同名（Doubao、WorkBuddy 这类不一定登记卸载信息的程序），说明它还在用
            string token = NameToken(name);
            if (token.Length >= 3 && ProcTokens().Contains(token)) return false;
            // 同名（含前缀同源）的已装程序还在，目录就是它的配置，不算残留
            if (SameOriginName(apps, token)) return false;
            // 非点开头的目录里混着用户自己的文件夹，只认名字带大写字母的产品型目录（WPS Cloud Files / WPSDrive），
            // “data”“logs”“4573”“新建文件夹”这类一律不碰
            if (low[0] != '.' && !HasUpperLetter(name)) return false;
            return true;
        }

        /// <summary>用户目录里的残留判断用：只看前两层有没有 exe/dll，比 HasBinary 更省。</summary>
        private static bool HasProfileBinary(string dir)
        {
            int budget = 600;
            return HasBinary(dir, 0, ref budget);
        }

        /// <summary>
        /// 用户目录里的大目录可能有几十万个文件，逐个 Stat 会把扫描拖到十几秒。
        /// 这里给每个目录 700 毫秒，量到哪儿算哪儿；没量完置 partial，说明里会写明“只统计了一部分”。
        /// </summary>
        private static long ProfileSize(string dir, out bool partial)
        {
            partial = false;
            long total = 0;
            DateTime stop = DateTime.Now.AddMilliseconds(700);
            System.Collections.Generic.Stack<System.Collections.Generic.KeyValuePair<string, int>> stack =
                new System.Collections.Generic.Stack<System.Collections.Generic.KeyValuePair<string, int>>();
            stack.Push(new System.Collections.Generic.KeyValuePair<string, int>(dir, 0));
            while (stack.Count > 0)
            {
                if (DateTime.Now > stop) { partial = true; return total; }
                System.Collections.Generic.KeyValuePair<string, int> kv = stack.Pop();
                string cur = kv.Key;
                int depth = kv.Value;
                if (depth <= 10)
                {
                    string[] subs;
                    try { subs = Directory.GetDirectories(cur); }
                    catch (Exception) { subs = new string[0]; }
                    for (int i = 0; i < subs.Length; i++)
                    {
                        try
                        {
                            FileAttributes sa = File.GetAttributes(subs[i]);
                            if ((sa & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) continue;
                        }
                        catch (Exception) { continue; }
                        stack.Push(new System.Collections.Generic.KeyValuePair<string, int>(subs[i], depth + 1));
                    }
                }
                string[] fs;
                try { fs = Directory.GetFiles(cur); }
                catch (Exception) { continue; }
                for (int i = 0; i < fs.Length; i++)
                {
                    try { total += new FileInfo(fs[i]).Length; }
                    catch (Exception) { }
                }
            }
            return total;
        }

        private static void AddLeftover(OrphanGroup g, string root, string dir, string name, long bytes, bool weak, string reason)
        {
            string norm = Guard.Norm(dir);
            for (int i = 0; i < g.Items.Count; i++)
            {
                if (Guard.Norm(g.Items[i].Target) == norm) return;
            }
            OrphanItem it = new OrphanItem();
            it.GroupId = g.Id;
            it.Kind = weak ? "dir" : "emptyProgDir";
            it.Name = Path.GetFileName(root) + "\\" + name;
            it.Target = dir;
            it.Weak = weak;
            it.Bytes = bytes;
            it.Detail = reason + Lang.T(" · ") + dir;
            it.AdminNeeded = !Native.IsAdmin();
            g.Items.Add(it);
        }

        private static readonly string[] ClassSkipPrefix = new string[]
        {
            "appx", "clsid", "interface", "typelib", "wow6432node", "virtualstore", "installer",
            "mime", "protocols", "systemfileassociations", "applications", "directory", "drive",
            "folder", "network", "printers", "package", "local settings", "media type", "unknown",
            "licenses", "activatableclasses", "extensions", "appid", "component categories"
        };

        private static bool IsClassSkip(string name)
        {
            string low = name.ToLowerInvariant();
            for (int i = 0; i < ClassSkipPrefix.Length; i++) if (low.StartsWith(ClassSkipPrefix[i])) return true;
            return false;
        }

        /// <summary>读键的默认值，取出里的 exe 路径；文件存在返回空串，不存在返回该路径。</summary>
        private static string DeadCommand(RegistryKey root, string keyPath)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(keyPath))
                {
                    if (k == null) return "";
                    object v = k.GetValue("");
                    if (v == null) return "";
                    string cmd = v.ToString();
                    if (cmd.Length < 4) return "";
                    string exe = ExtractExe(cmd);
                    if (exe.Length == 0) return "";
                    if (File.Exists(exe)) return "";
                    return exe;
                }
            }
            catch (Exception) { return ""; }
        }

        /// <summary>产品名里能找到这个关键字，说明对应软件还在装，只登记不默认勾选。</summary>
        private static bool NameLikelyInstalled(string token, List<Installed> apps)
        {
            if (token.Length < 3) return true;
            string t = NameToken(token);
            if (t.Length < 3) return true;
            for (int i = 0; i < apps.Count; i++)
            {
                string n = NameToken(apps[i].Name);
                if (n.Length >= 3 && n.Contains(t)) return true;
            }
            return false;
        }

        private static void AddClassKey(OrphanGroup g, string keyPath, string label, string deadExe, bool weak)
        {
            OrphanItem it = new OrphanItem();
            it.GroupId = g.Id;
            it.Kind = "reg";
            it.Name = label;
            it.Hive = "HKCR";
            it.KeyPath = keyPath;
            it.Target = "HKCR\\" + keyPath;
            it.Weak = weak;
            it.AdminNeeded = !Native.IsAdmin();
            it.Detail = Lang.T("指向已不存在的程序：") + deadExe;
            g.Items.Add(it);
        }

        /// <summary>扩展名下挂着的“打开方式”：OpenWithProgids 的值、OpenWithList 的子键。</summary>
        private static void ScanExtKey(OrphanGroup g, string ext, List<Installed> apps)
        {
            if (g.Items.Count >= 500) return;
            string owp = ext + "\\OpenWithProgids";
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(owp))
                {
                    if (k != null)
                    {
                        string[] vals = k.GetValueNames();
                        for (int i = 0; i < vals.Length && g.Items.Count < 500; i++)
                        {
                            string progid = vals[i];
                            if (progid.Length < 3) continue;
                            using (RegistryKey p = Registry.ClassesRoot.OpenSubKey(progid))
                            {
                                if (p != null) continue;
                            }
                            OrphanItem it = new OrphanItem();
                            it.GroupId = g.Id;
                            it.Kind = "regval";
                            it.Name = ext + " · " + progid;
                            it.Hive = "HKCR";
                            it.KeyPath = owp;
                            it.ValueName = progid;
                            it.Target = "HKCR\\" + owp + " · " + progid;
                            it.AdminNeeded = !Native.IsAdmin();
                            // 登记里面带着还在装的软件名（Acrobat、WPS），先标成需确认
                            int dot = progid.IndexOf('.');
                            it.Weak = NameLikelyInstalled(dot > 0 ? progid.Substring(0, dot) : progid, apps);
                            it.Detail = Lang.T("登记的程序类型已不存在，只剩这个空登记");
                            g.Items.Add(it);
                        }
                    }
                }
            }
            catch (Exception) { }

            string owl = ext + "\\OpenWithList";
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(owl))
                {
                    if (k == null) return;
                    string[] subs = k.GetSubKeyNames();
                    for (int i = 0; i < subs.Length && g.Items.Count < 500; i++)
                    {
                        string exeName = subs[i];
                        if (exeName == "MRUList") continue;
                        string dead = DeadCommand(Registry.ClassesRoot, owl + "\\" + exeName + "\\shell\\open\\command");
                        if (dead.Length == 0) dead = DeadCommand(Registry.ClassesRoot, owl + "\\" + exeName + "\\shell\\edit\\command");
                        if (dead.Length == 0) continue;
                        bool weak = NameLikelyInstalled(Path.GetFileNameWithoutExtension(exeName), apps);
                        AddClassKey(g, owl + "\\" + exeName, ext + " · " + exeName, dead, weak);
                    }
                }
            }
            catch (Exception) { }
        }

        /// <summary>
        /// 文件关联残留：HKEY_CLASSES_ROOT 里仍指向已卸载程序的键。
        /// 上一版完全不看 HKCR，Office、ACDSee 卸载后留下的右键菜单与打开方式就永远清不掉。
        /// </summary>
        private static OrphanGroup ScanClassesResidue(Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "classes";
            g.Name = Lang.T("文件关联残留");
            g.Desc = Lang.T("注册表里还指向已卸载程序的右键“打开方式”与文件关联（直接删除，不留备份）");
            R(report, Lang.T("扫描文件关联残留..."));
            List<Installed> apps = ReadInstalled();
            string[] tops;
            try
            {
                using (RegistryKey hk = Registry.ClassesRoot) tops = hk.GetSubKeyNames();
            }
            catch (Exception) { return g; }
            for (int i = 0; i < tops.Length && g.Items.Count < 500; i++)
            {
                string t = tops[i];
                if (t.Length == 0) continue;
                if (t.StartsWith("."))
                {
                    ScanExtKey(g, t, apps);
                    continue;
                }
                // 只看带点的 ProgID（ACDSee.jpg、Excel.Sheet.12 这种）
                if (t.IndexOf('.') < 0) continue;
                if (IsClassSkip(t)) continue;
                string dead = DeadCommand(Registry.ClassesRoot, t + "\\shell\\open\\command");
                if (dead.Length == 0) dead = DeadCommand(Registry.ClassesRoot, t + "\\shell\\edit\\command");
                if (dead.Length == 0) continue;
                bool weak = NameLikelyInstalled(t.Substring(0, t.IndexOf('.')), apps);
                AddClassKey(g, t, t, dead, weak);
            }
            R(report, Lang.T("文件关联残留：") + g.Items.Count + Lang.T(" 项"));
            return g;
        }

        // ---------- 执行 ----------

        // ---------- 厂商残留键 / 应用商店残留 ----------

        /// <summary>
        /// 厂商残留键：软件卸载后 HKLM\SOFTWARE\厂商 这层还挂着，但整根子树里一个值都没有。
        /// 必须有旁证才报：同一厂商这次还在磁盘上留下了目录（例如 Common Files\厂商），
        /// 否则系统自己的键（Volatile、Partner 这类）也会被算进来。
        /// </summary>
        private static OrphanGroup ScanVendorKeys(List<Installed> apps, OrphanGroup leftovers, Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "regvendor";
            g.Name = Lang.T("厂商残留键");
            g.Desc = Lang.T("软件已卸载，注册表 SOFTWARE 下留下的空厂商键（整根子树没有任何值、磁盘上还留着该厂商的目录）");
            R(report, Lang.T("扫描厂商残留键..."));

            HashSet<string> evidence = new HashSet<string>();
            if (leftovers != null)
            {
                for (int i = 0; i < leftovers.Items.Count; i++)
                {
                    try
                    {
                        string t = NameToken(Path.GetFileName(leftovers.Items[i].Target.TrimEnd('\\')));
                        if (t.Length >= 3) evidence.Add(t);
                    }
                    catch (Exception) { }
                }
            }
            ScanVendorHive(Registry.LocalMachine, "HKLM", @"SOFTWARE", apps, evidence, g);
            ScanVendorHive(Registry.LocalMachine, "HKLM", @"SOFTWARE\WOW6432Node", apps, evidence, g);
            R(report, Lang.T("厂商残留键：") + g.Items.Count + Lang.T(" 项"));
            return g;
        }

        private static void ScanVendorHive(RegistryKey hive, string hiveName, string rootPath, List<Installed> apps, HashSet<string> evidence, OrphanGroup g)
        {
            try
            {
                using (RegistryKey root = hive.OpenSubKey(rootPath))
                {
                    if (root == null) return;
                    string[] vendors;
                    try { vendors = root.GetSubKeyNames(); }
                    catch (Exception) { return; }
                    for (int i = 0; i < vendors.Length && g.Items.Count < 40; i++)
                    {
                        string v = vendors[i];
                        if (v.Length < 3) continue;
                        if (IsSoftSkip(v)) continue;
                        if (evidence.Count > 0 && !evidence.Contains(NameToken(v))) continue;   // 没有磁盘旁证，不报
                        if (NameLikelyInstalled(v, apps)) continue;
                        if (!VendorDirsGone(v)) continue;
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(v))
                            {
                                if (k == null) continue;
                                if (ValueCountDeep(k, 0) > 0) continue;
                                OrphanItem it = new OrphanItem();
                                it.GroupId = g.Id;
                                it.Kind = "reg";
                                it.Name = v;
                                it.Target = hiveName + "\\" + rootPath + "\\" + v;
                                it.Detail = Lang.T("整根子树里没有任何值，软件已卸载，属于空壳厂商键；请确认后再删");
                                it.Hive = hiveName;
                                it.KeyPath = rootPath + "\\" + v;
                                it.Weak = true;
                                it.AdminNeeded = !Native.IsAdmin();
                                g.Items.Add(it);
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
        }

        /// <summary>
        /// 应用商店（MSIX）旧版本：同一应用在 WindowsApps 里往往留着好几个版本目录。
        /// 判据是“这份包名已经不在系统注册列表里”，而不是只看版本号——同一应用可能同时注册了两个版本。
        /// </summary>
        public static OrphanGroup ScanAppx(Action<string> report)
        {
            return ScanAppxLeftovers(report, null);
        }

        public static OrphanGroup ScanAppx(Action<string> report, StepProgress prog)
        {
            return ScanAppxLeftovers(report, prog);
        }

        private static void P(StepProgress prog, int percent, string msg)
        {
            if (prog != null) prog(percent, msg);
        }

        private static OrphanGroup ScanAppxLeftovers(Action<string> report, StepProgress prog)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "appxver";
            g.Name = Lang.T("应用商店残留");
            g.Desc = Lang.T("WindowsApps 里当前账户已经卸载、只剩目录的应用包；删除要接管系统目录权限，删掉后要从商店重新安装");
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                if (!Directory.Exists(root)) return g;
                R(report, Lang.T("扫描应用商店残留目录..."));
                P(prog, 4, Lang.T("正在读 WindowsApps 目录..."));

                string[] dirs = null;
                try { dirs = Directory.GetDirectories(root); }
                catch (Exception) { return g; }
                if (dirs == null || dirs.Length == 0) return g;

                P(prog, 10, Lang.T("正在读已注册的应用列表..."));
                AppxState axst = AppxStateCached();

                // 先按“包名 + 发布者”分组，记下每组里最高的版本（注册列表取不到时用它兜底）
                Dictionary<string, long> best = new Dictionary<string, long>();
                Dictionary<string, string> bestLeaf = new Dictionary<string, string>();
                for (int i = 0; i < dirs.Length; i++)
                {
                    if ((i & 63) == 0) P(prog, 10 + (int)(18.0 * i / Math.Max(1, dirs.Length)), Lang.T("正在整理版本信息..."));
                    string leaf = Path.GetFileName(dirs[i]);
                    string fam;
                    long ver;
                    if (!SplitAppxName(leaf, out fam, out ver)) continue;
                    if (!best.ContainsKey(fam) || ver > best[fam])
                    {
                        best[fam] = ver;
                        bestLeaf[fam] = leaf;
                    }
                }

                DateTime deadline = DateTime.Now.AddSeconds(10);
                List<OrphanItem> found = new List<OrphanItem>();
                for (int i = 0; i < dirs.Length; i++)
                {
                    if (DateTime.Now > deadline) break;
                    if ((i & 15) == 0) P(prog, 28 + (int)(68.0 * i / Math.Max(1, dirs.Length)), Lang.T("正在核对旧版本目录..."));
                    string leaf = Path.GetFileName(dirs[i]);
                    string fam;
                    long ver;
                    if (!SplitAppxName(leaf, out fam, out ver)) continue;
                    if (!best.ContainsKey(fam)) continue;
                    if (axst != null)
                    {
                        string skipWhy;
                        if (AppxInUse(axst, leaf, out skipWhy)) continue;   // 当前账户在用 / 更新修复中 / 别的账户在用
                    }
                    else
                    {
                        if (ver >= best[fam]) continue;                    // 拿不到注册列表时，只认更老的版本
                    }
                    string why = axst != null ? Lang.T("当前账户已卸载，目录只剩空壳") : Lang.T("比当前版本 ") + bestLeaf[fam] + Lang.T(" 更老");
                    // 语言/缩放这类 split 资源包不是完整应用版本，删了系统还会重建，列出来只会搅乱清单
                    if (leaf.IndexOf("_neutral_", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        leaf.IndexOf("split", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    long size = DirSizeSafe(dirs[i], deadline);
                    if (size < 1024 * 1024) continue;      // 小于 1 MB 的碎渣不列，删了也没收益
                    OrphanItem it = new OrphanItem();
                    it.GroupId = g.Id;
                    it.Kind = "appxver";
                    it.Name = leaf;
                    it.Target = dirs[i];
                    it.Bytes = size;
                    it.Weak = AppxIsSystemish(leaf);
                    it.Detail = why + (it.Weak ? Lang.T("；系统组件，删掉后对应功能要从商店重装") : "") + Lang.T("；删除需接管系统目录权限，删掉后不能恢复");
                    it.AdminNeeded = !Native.IsAdmin();
                    found.Add(it);
                }
                // 普通应用残留排前面，系统组件（商店、解码扩展、Xbox 框架）排后面
                found.Sort(delegate (OrphanItem a, OrphanItem b)
                {
                    if (a.Weak != b.Weak) return a.Weak ? 1 : -1;
                    return b.Bytes.CompareTo(a.Bytes);
                });
                for (int i = 0; i < found.Count && i < 30; i++) g.Items.Add(found[i]);
                R(report, Lang.T("应用商店残留：") + g.Items.Count + Lang.T(" 项"));
                P(prog, 100, Lang.T("扫描完成"));
            }
            catch (Exception) { }
            return g;
        }

        // ---------- 应用商店（MSIX）包到底算不算“还在用” ----------
        //
        // 早期版本拿 Get-AppxPackage -AllUsers 当“注册列表”，这其实是错的：
        // 它列的是“这台机器上存有该包”，包含已卸载应用留下的目录，也包含注册表里过期的账户索引。
        // 于是 Claude 明明已经从设置里卸载、0.55 GB 目录还在，工具却因为它在 -AllUsers 里而永久保留。
        // 现在的口径是三条任一成立才算在用，否则一律按“已卸载、只剩目录”列出来。

        private sealed class AppxState
        {
            public HashSet<string> Current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 当前账户已安装
            public HashSet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase);       // 全机器存有该包
            public Dictionary<string, string> Status = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<string> OtherUser = new List<string>();                                        // 登记在本机其他真实账户下
            public HashSet<string> Framework = new HashSet<string>(StringComparer.OrdinalIgnoreCase);  // 应用运行时框架
            public HashSet<string> Depended = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 被已安装的应用依赖
        }

        private static AppxState _appxState;
        private static DateTime _appxLiveAt = DateTime.MinValue;
        private static readonly object _appxLock = new object();

        /// <summary>当前账户真正装着的包名（PackageFullName）。取不到返回 null。</summary>
        public static HashSet<string> AppxRegistered()
        {
            AppxState st = AppxStateCached();
            return st == null ? null : st.Current;
        }

        /// <summary>读一次包状态，5 分钟内复用。连一个包都读不到就返回 null，调用方走版本号兜底。</summary>
        private static AppxState AppxStateCached()
        {
            lock (_appxLock)
            {
                if (_appxState != null && (DateTime.Now - _appxLiveAt).TotalSeconds < 300) return _appxState;
                AppxState st = ProbeAppxState();
                if (st != null)
                {
                    _appxState = st;
                    _appxLiveAt = DateTime.Now;
                }
                return _appxState;
            }
        }

        /// <summary>
        /// 一个包版本目录是否仍在使用。三条任一成立就算在用：当前账户已安装；状态不是 Ok（更新/修复中）；
        /// 登记在本机另一个真实存在的账户下。三条都不成立，就是已卸载应用的残留目录。
        /// </summary>
        private static bool AppxInUse(AppxState st, string leaf, out string why)
        {
            why = "";
            if (st == null) { why = Lang.T("拿不到系统注册列表"); return true; }
            if (st.Current.Contains(leaf)) { why = Lang.T("当前账户仍在使用"); return true; }
            if (st.Framework.Contains(leaf)) { why = Lang.T("这是应用运行时框架，别的应用还要用它"); return true; }
            if (st.Depended.Contains(leaf)) { why = Lang.T("已安装的应用依赖它"); return true; }
            string s;
            if (st.Status.TryGetValue(leaf, out s) && s.Length > 0 && !s.Equals("Ok", StringComparison.OrdinalIgnoreCase))
            {
                why = Lang.T("正在更新或修复（") + s + Lang.T("）");
                return true;
            }
            for (int i = 0; i < st.OtherUser.Count; i++)
            {
                string k = st.OtherUser[i];
                if (k.Equals(leaf, StringComparison.OrdinalIgnoreCase) || k.StartsWith(leaf + "-", StringComparison.OrdinalIgnoreCase))
                {
                    why = Lang.T("本机另一个账户仍在使用");
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 系统自带的运行时、商店、解码扩展这类包：就算当前账户没注册，删掉也会让别的功能坏掉
        /// （视频放不了、商店打不开、Xbox 相关应用起不来）。这类列出来但排到最后，并注明风险。
        /// </summary>
        private static readonly string[] AppxSystemish =
        {
            "Microsoft.WindowsStore_", "Microsoft.StorePurchaseApp_", "Microsoft.DesktopAppInstaller_",
            "Microsoft.VP9VideoExtensions_", "Microsoft.WebMediaExtensions_", "Microsoft.MPEG2VideoExtension_",
            "Microsoft.HEIFImageExtension_", "Microsoft.HEVCVideoExtension", "Microsoft.AV1VideoExtension_",
            "Microsoft.RawImageExtension_", "Microsoft.WebpImageExtension_",
            "Microsoft.XboxIdentityProvider_", "Microsoft.Xbox.TCUI_", "Microsoft.XboxGameOverlay_", "Microsoft.XboxGamingOverlay_",
            "Microsoft.UI.Xaml", "Microsoft.NET.Native", "Microsoft.VCLibs", "Microsoft.WindowsAppRuntime",
            "Microsoft.Services.Store.Engagement_", "Microsoft.Advertising.Xaml_",
            "Microsoft.Windows.ShellExperienceHost_", "Microsoft.Windows.StartMenuExperienceHost_",
            "Microsoft.LockApp_", "Microsoft.Windows.CloudExperienceHost_", "Microsoft.AAD.BrokerPlugin_",
            "Microsoft.AccountsControl_", "Microsoft.CredDialogHost_"
        };

        private static bool AppxIsSystemish(string leaf)
        {
            if (leaf == null) return false;
            for (int i = 0; i < AppxSystemish.Length; i++)
            {
                if (leaf.StartsWith(AppxSystemish[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>给自检用：判断某个包版本目录是否仍在使用。</summary>
        public static bool AppxInUseForTest(string leaf, out string why)
        {
            return AppxInUse(AppxStateCached(), leaf, out why);
        }

        private static AppxState ProbeAppxState()
        {
            try
            {
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(ps)) return null;

                // 用 -EncodedCommand 传脚本，避开命令行引号与 $ 展开的坑
                string script =
                    "$me=[System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value\n" +
                    "$cur=@{}\n" +
                    "Get-AppxPackage -ErrorAction SilentlyContinue | ForEach-Object { $cur[$_.PackageFullName]=1; 'CUR|' + $_.PackageFullName }\n" +
                    "Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue | ForEach-Object { 'ALL|' + $_.PackageFullName + '|' + $_.Status + '|' + $_.IsFramework }\n" +
                    "Get-AppxPackage -ErrorAction SilentlyContinue | ForEach-Object { foreach($d in $_.Dependencies){ 'DEP|' + $d.PackageFullName } }\n" +
                    "$live=@{}\n" +
                    "Get-ChildItem 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\ProfileList' -ErrorAction SilentlyContinue | ForEach-Object { $live[$_.PSChildName]=1 }\n" +
                    "$base='HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Appx\\AppxAllUserStore'\n" +
                    "Get-ChildItem $base -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -like 'S-1-5-21*' -and $_.PSChildName -ne $me -and $live.ContainsKey($_.PSChildName) } | ForEach-Object { $s=$_.PSChildName; Get-ChildItem $_.PSPath -ErrorAction SilentlyContinue | ForEach-Object { 'U|' + $s + '|' + $_.PSChildName } }\n";
                string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = ps;
                psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + b64;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return null;
                    string text = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(30000))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        return null;
                    }
                    if (text == null || text.Length == 0) return null;

                    AppxState st = new AppxState();
                    string[] lines = text.Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string s = lines[i].Trim();
                        if (s.Length < 5) continue;
                        if (s.StartsWith("CUR|", StringComparison.Ordinal))
                        {
                            string full = s.Substring(4);
                            if (full.Length > 8 && full.IndexOf('_') > 0) st.Current.Add(full);
                        }
                        else if (s.StartsWith("ALL|", StringComparison.Ordinal))
                        {
                            string rest = s.Substring(4);
                            string[] f = rest.Split('|');
                            string full = f.Length > 0 ? f[0].Trim() : "";
                            string stat = f.Length > 1 ? f[1].Trim() : "";
                            bool fw = f.Length > 2 && f[2].Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
                            if (full.Length > 8 && full.IndexOf('_') > 0)
                            {
                                st.All.Add(full);
                                st.Status[full] = stat;
                                if (fw) st.Framework.Add(full);
                            }
                        }
                        else if (s.StartsWith("DEP|", StringComparison.Ordinal))
                        {
                            string full = s.Substring(4).Trim();
                            if (full.Length > 8 && full.IndexOf('_') > 0) st.Depended.Add(full);
                        }
                        else if (s.StartsWith("U|", StringComparison.Ordinal))
                        {
                            string rest = s.Substring(2);
                            int bar = rest.IndexOf('|');
                            string full = bar > 0 ? rest.Substring(bar + 1).Trim() : rest.Trim();
                            if (full.Length > 8 && full.IndexOf('_') > 0) st.OtherUser.Add(full);
                        }
                    }
                    if (st.Current.Count == 0 && st.All.Count == 0) return null;
                    return st;
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>把 Claude_1.20186.1.0_x64__pzs8sxrjxfjjc 拆成 包族 + 版本号；拆不出来返回 false。</summary>
        private static bool SplitAppxName(string leaf, out string family, out long version)
        {
            family = "";
            version = 0;
            if (leaf == null) return false;
            string[] parts = leaf.Split('_');
            if (parts.Length < 5) return false;
            if (leaf.Equals("Deleted", StringComparison.OrdinalIgnoreCase)) return false;
            if (leaf.Equals("DeletedAllUserPackages", StringComparison.OrdinalIgnoreCase)) return false;
            string ver = parts[parts.Length - 4];
            if (ver.IndexOf("neutral", StringComparison.OrdinalIgnoreCase) >= 0) return false;   // 语言/缩放资源包，跟主包同版本
            System.Version v;
            if (!System.Version.TryParse(ver, out v)) return false;
            try { version = v.Major * 1000000000L + (long)v.Minor * 1000000L + (long)v.Build * 1000L + v.Revision; }
            catch (Exception) { version = 0; }
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                if (i == parts.Length - 4) continue;
                if (sb.Length > 0) sb.Append('_');
                sb.Append(parts[i]);
            }
            family = sb.ToString();
            return family.Length > 0;
        }

        /// <summary>统计目录体积；遇到无权限的条目就跳过，不抛异常。</summary>
        private static long DirSizeSafe(string dir, DateTime deadline)
        {
            long total = 0;
            List<string> pending = new List<string>();
            pending.Add(dir);
            while (pending.Count > 0)
            {
                if (DateTime.Now > deadline) break;
                string cur = pending[pending.Count - 1];
                pending.RemoveAt(pending.Count - 1);
                string[] files;
                try { files = Directory.GetFiles(cur); }
                catch (Exception) { files = null; }
                if (files != null)
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        try { total += new FileInfo(files[i]).Length; }
                        catch (Exception) { }
                    }
                }
                string[] subs;
                try { subs = Directory.GetDirectories(cur); }
                catch (Exception) { subs = null; }
                if (subs != null)
                {
                    for (int i = 0; i < subs.Length; i++) pending.Add(subs[i]);
                }
            }
            return total;
        }

        public static long Execute(List<OrphanItem> items, out List<string> log, out int errors)
        {
            return Execute(items, out log, out errors, null);
        }

        public static long Execute(List<OrphanItem> items, out List<string> log, out int errors, StepProgress prog)
        {
            log = new List<string>();
            errors = 0;
            long freed = 0;
            for (int i = 0; i < items.Count; i++)
            {
                OrphanItem it = items[i];
                if (prog != null) prog(i * 100 / Math.Max(1, items.Count), Lang.T("正在处理 ") + (i + 1) + "/" + items.Count + " · " + it.Name);
                try
                {
                    if (it.Kind == "dir")
                    {
                        if (!CanRemoveDir(it.Target)) { errors++; log.Add(Lang.T("跳过（层级过浅或属系统目录）：") + it.Target); continue; }
                        long size = FileUtil.SizeOf(it.Target);
                        List<string> one = new List<string>();
                        one.Add(it.Target);
                        int rcode;
                        bool rok = Native.RecycleEx(one, out rcode);
                        // 回收站说成功也要复核目录真的没了，避免“报成功、其实还在”
                        if (rok && !Directory.Exists(it.Target))
                        {
                            freed += size;
                            log.Add(Lang.T("已移入回收站：") + it.Target);
                            OpLog.Write("orphan", Lang.T("回收孤儿目录 ") + it.Target, size);
                        }
                        else
                        {
                            errors++;
                            log.Add(Lang.T("回收站拒绝（错误码 ") + rcode + Lang.T("，目录可能被占用）：") + it.Target);
                        }
                    }
                    else if (it.Kind == "emptyProgDir")
                    {
                        // 空壳目录：删除前再确认一次它确实不含任何文件，避免误删正常软件目录
                        if (!CanRemoveProgDir(it.Target)) { errors++; log.Add(Lang.T("跳过（层级过浅或属系统目录）：") + it.Target); continue; }
                        if (!IsTrulyEmpty(it.Target)) { errors++; log.Add(Lang.T("跳过（目录里已有文件）：") + it.Target); continue; }
                        try
                        {
                            Directory.Delete(it.Target, true);
                            if (Directory.Exists(it.Target)) { errors++; log.Add(Lang.T("目录仍存在：") + it.Target); continue; }
                            log.Add(Lang.T("已删除空壳目录：") + it.Target);
                            OpLog.Write("orphan", Lang.T("删除软件空壳目录 ") + it.Target, 0);
                        }
                        catch (Exception ex) { errors++; log.Add(Lang.T("删除失败：") + it.Target + " · " + ex.Message); }
                    }
                    else if (it.Kind == "emptyDir")
                    {
                        if (!Guard.CanDelete(it.Target, true)) { errors++; log.Add(Lang.T("跳过（受保护）：") + it.Target); continue; }
                        if (!IsTrulyEmpty(it.Target)) { errors++; log.Add(Lang.T("跳过（目录里已有文件）：") + it.Target); continue; }
                        try
                        {
                            Directory.Delete(it.Target, true);
                            if (Directory.Exists(it.Target)) { errors++; log.Add(Lang.T("目录仍存在：") + it.Target); continue; }
                            log.Add(Lang.T("已删除空目录：") + it.Target);
                            OpLog.Write("orphan", Lang.T("删除空目录 ") + it.Target, 0);
                        }
                        catch (Exception ex) { errors++; log.Add(Lang.T("删除失败：") + it.Target + " · " + ex.Message); }
                    }
                    else if (it.Kind == "emptyFile")
                    {
                        try
                        {
                            File.Delete(it.Target);
                            if (File.Exists(it.Target)) { errors++; log.Add(Lang.T("文件仍存在：") + it.Target); continue; }
                            log.Add(Lang.T("已删除空文件：") + it.Target);
                            OpLog.Write("orphan", Lang.T("删除空文件 ") + it.Target, 0);
                        }
                        catch (Exception ex) { errors++; log.Add(Lang.T("删除失败：") + it.Target + " · " + ex.Message); }
                    }
                    else if (it.Kind == "appxver")
                    {
                        long before = it.Bytes;
                        string why;
                        if (!DeleteAppxDir(it.Target, out why)) { errors++; log.Add(Lang.T("跳过（") + why + Lang.T("）：") + it.Target); continue; }
                        freed += before;
                        log.Add(Lang.T("已删除应用商店残留：") + it.Target);
                        OpLog.Write("orphan", Lang.T("删除应用商店残留 ") + it.Target, before);
                    }
                    else if (it.Kind == "reg")
                    {
                        if (!DeleteRegKey(it, log)) { errors++; continue; }
                        log.Add(Lang.T("已删除注册表项：") + it.Target);
                        OpLog.Write("orphan", Lang.T("删除无效注册表项 ") + it.Target, 0);
                    }
                    else if (it.Kind == "regval")
                    {
                        if (!DeleteRegValue(it, log)) { errors++; continue; }
                        log.Add(Lang.T("已删除注册表值：") + it.Target);
                        OpLog.Write("orphan", Lang.T("删除失效文件关联值 ") + it.Target, 0);
                    }
                    else if (it.Kind == "lnk")
                    {
                        List<string> one = new List<string>();
                        one.Add(it.Target);
                        bool ok = Native.Recycle(one);
                        if (!ok)
                        {
                            try { File.Delete(it.Target); ok = !File.Exists(it.Target); }
                            catch (Exception) { ok = false; }
                        }
                        if (!ok) { errors++; log.Add(Lang.T("删除失败：") + it.Target); continue; }
                        log.Add(Lang.T("已删除快捷方式：") + it.Target);
                        OpLog.Write("orphan", Lang.T("删除失效快捷方式 ") + it.Target, 0);
                    }
                    else if (it.Kind == "startup")
                    {
                        StartupItem s = it.Data as StartupItem;
                        if (s == null) { errors++; continue; }
                        string msg;
                        if (!Startup.Disable(s, out msg)) { errors++; log.Add(Lang.T("禁用失败：") + it.Name + " · " + msg); continue; }
                        log.Add(Lang.T("已禁用启动项：") + it.Name);
                    }
                }
                catch (Exception ex)
                {
                    errors++;
                    log.Add(Lang.T("异常：") + it.Name + " · " + ex.Message);
                }
            }
            if (prog != null) prog(100, Lang.T("处理完成"));
            return freed;
        }

        /// <summary>
        /// 删除一份应用商店残留目录。WindowsApps 归 TrustedInstaller 所有，
        /// 必须先接管所有权并给管理员写权限，删完再确认目录真的没了。
        /// 三道闸：路径必须在 WindowsApps 下、目录名必须是包版本目录、包名不能还在系统注册列表里。
        /// </summary>
        private static bool DeleteAppxDir(string dir, out string why)
        {
            why = "";
            if (dir == null || dir.Length < 12) { why = Lang.T("路径异常"); return false; }
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            string norm = Guard.Norm(dir).TrimEnd('\\');
            string rootNorm = Guard.Norm(root).TrimEnd('\\');
            if (!norm.StartsWith(rootNorm + "\\", StringComparison.OrdinalIgnoreCase)) { why = Lang.T("不在应用安装目录下"); return false; }
            if (norm.Length <= rootNorm.Length + 1) { why = Lang.T("不允许删根目录"); return false; }
            if (!Directory.Exists(dir)) { why = Lang.T("目录已不存在"); return false; }

            string leaf = Path.GetFileName(norm);
            string fam;
            long ver;
            if (!SplitAppxName(leaf, out fam, out ver)) { why = Lang.T("目录名不像应用包版本目录"); return false; }

            AppxState st = AppxStateCached();
            if (st == null) { why = Lang.T("拿不到系统注册列表，无法确认它已卸载"); return false; }
            string usedWhy;
            if (AppxInUse(st, leaf, out usedWhy)) { why = Lang.T("判断仍在使用的依据：") + usedWhy; return false; }

            if (!Native.IsAdmin()) { why = Lang.T("需要管理员权限"); return false; }

            // 接管所有权（只针对这一个目录树）
            RunTool("takeown.exe", "/f \"" + dir + "\" /r /d y", 90000);
            RunTool("icacls.exe", "\"" + dir + "\" /grant *S-1-5-32-544:(OI)(CI)F /t /c /q", 90000);
            try
            {
                Directory.Delete(dir, true);
            }
            catch (Exception ex) { why = ex.Message; return false; }
            if (Directory.Exists(dir)) { why = Lang.T("目录仍存在（可能被占用）"); return false; }
            return true;
        }

        private static void RunTool(string exe, string args, int waitMs)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = args;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return;
                    p.WaitForExit(waitMs);
                }
            }
            catch (Exception) { }
        }

        private static bool CanRemoveDir(string path)
        {
            string p = Guard.Norm(path);
            if (Guard.IsProtected(path)) return false;
            string[] parts = p.Split('\\');
            if (parts.Length < 3) return false;
            string name = parts[parts.Length - 1];
            if (Skip(name)) return false;
            string pf = Guard.Norm(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            string pf86 = Guard.Norm(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            string pd = Guard.Norm(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            string la = Guard.Norm(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            string ra = Guard.Norm(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            string lap = Guard.Norm(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
            if (p == pf || p == pf86 || p == pd || p == la || p == ra || p == lap) return false;
            if (p.Contains("\\windows\\")) return false;
            return true;
        }

        private static bool CanRemoveProgDir(string path)
        {
            string p = Guard.Norm(path);
            if (Guard.IsProtected(path)) return false;
            string[] parts = p.Split('\\');
            if (parts.Length < 3) return false;
            string name = parts[parts.Length - 1];
            if (Skip(name)) return false;
            if (p.Contains("\\windows\\") || p.EndsWith("\\windows")) return false;
            if (p.Contains("\\windows defender")) return false;
            // 只允许在软件根目录的子层动手，根目录本身绝不删
            List<string> roots = ProgramRoots();
            List<string> common = CommonRoots();
            for (int i = 0; i < common.Count; i++) if (!roots.Contains(common[i])) roots.Add(common[i]);
            for (int i = 0; i < roots.Count; i++)
            {
                string r = Guard.Norm(roots[i]);
                if (p == r) return false;
                if (p.StartsWith(r + "\\")) return true;
            }
            return false;
        }

        private static bool DeleteRegValue(OrphanItem it, List<string> log)
        {
            try
            {
                RegistryKey hive = it.Hive == "HKCU" ? Registry.CurrentUser : (it.Hive == "HKCR" ? Registry.ClassesRoot : Registry.LocalMachine);
                using (RegistryKey k = hive.OpenSubKey(it.KeyPath, true))
                {
                    if (k == null) { log.Add(Lang.T("注册表键不存在：") + it.Target); return false; }
                    k.DeleteValue(it.ValueName, false);
                    object left = k.GetValue(it.ValueName);
                    if (left != null) { log.Add(Lang.T("注册表值仍在，可能权限不足：") + it.Target); return false; }
                }
                return true;
            }
            catch (Exception ex)
            {
                log.Add(Lang.T("注册表删除失败：") + it.Name + " · " + ex.Message);
                return false;
            }
        }

        private static bool DeleteRegKey(OrphanItem it, List<string> log)
        {
            try
            {
                // 残留项直接删除，不做备份——备份本身就是新的垃圾

                RegistryKey hive = it.Hive == "HKCU" ? Registry.CurrentUser : (it.Hive == "HKCR" ? Registry.ClassesRoot : Registry.LocalMachine);
                hive.DeleteSubKeyTree(it.KeyPath, false);
                if (hive.OpenSubKey(it.KeyPath) != null) { log.Add(Lang.T("注册表项仍在，可能权限不足：") + it.Target); return false; }
                return true;
            }
            catch (Exception ex)
            {
                log.Add(Lang.T("注册表删除失败：") + it.Name + " · " + ex.Message);
                return false;
            }
        }

        private static string RegexSafe(string s)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length && i < 40; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            }
            if (sb.Length == 0) sb.Append("key");
            return sb.ToString();
        }

        private static void RunReg(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "reg.exe";
                psi.Arguments = args;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit(8000);
                }
            }
            catch (Exception) { }
        }
    }
}
