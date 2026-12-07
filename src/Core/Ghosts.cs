using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace AGCleaner.Core
{
    /// <summary>一个"看得见、找不着"的程序：还在挂右键、开机启动或常驻服务，但应用列表里没有它的卸载入口。</summary>
    public class GhostItem
    {
        public string Name = "";
        public string Root = "";                 // 程序所在目录，空表示文件已经不在了
        public string Sample = "";               // 代表性文件
        public long Size = -1;                   // 目录体积，-1 表示没算
        public bool Gone = false;                // 文件没了，只剩注册表登记
        public int Ctx = 0;                      // 挂在多少处右键上
        public int Svc = 0;                      // 有几个服务
        public int Run = 0;                      // 有几个开机启动
        public List<string> Leftovers = new List<string>();   // 可清的失效登记（完整注册表路径）
        public List<string> CtxNames = new List<string>();    // 右键上显示的名字

        /// <summary>证据：它凭什么还在系统里露面。</summary>
        public string Marks()
        {
            List<string> m = new List<string>();
            if (Ctx > 0) m.Add(Lang.T("右键 ") + Ctx + Lang.T(" 处"));
            if (Svc > 0) m.Add(Lang.T("服务 ") + Svc + Lang.T(" 个"));
            if (Run > 0) m.Add(Lang.T("开机启动 ") + Run + Lang.T(" 项"));
            if (m.Count == 0) return Lang.T("只在注册表里有登记");
            return string.Join(" · ", m.ToArray());
        }
    }

    /// <summary>
    /// 隐形软件：把"注册表里有名字、应用列表里找不到"的程序摊出来。
    /// 三个来源——右键菜单指向的程序、开机启动指向的程序、服务指向的程序；
    /// 再拿"已安装程序"的登记目录去比，比不上的就是没卸载入口的。
    /// 只读扫描，任何东西都不动；清登记也只清已经失效的卸载条目。
    /// </summary>
    public static class Ghosts
    {
        private static readonly string[] RunSubKeys = new string[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce"
        };

        public static string BackupRoot()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"AGCleaner\ghost-backup");
        }

        public static List<GhostItem> Scan(Action<string> report)
        {
            return Scan(report, null);
        }

        public static List<GhostItem> Scan(Action<string> report, StepProgress prog)
        {
            List<GhostItem> list = new List<GhostItem>();
            Dictionary<string, GhostItem> byRoot = new Dictionary<string, GhostItem>(StringComparer.OrdinalIgnoreCase);
            List<string> registered = new List<string>();

            if (report != null) report(Lang.T("正在读已安装程序列表..."));
            if (prog != null) prog(6, Lang.T("正在读已安装程序列表..."));
            ScanUninstall(registered, list);

            if (report != null) report(Lang.T("正在看开机启动..."));
            if (prog != null) prog(22, Lang.T("正在看开机启动..."));
            ScanRun(byRoot, registered, list);

            if (report != null) report(Lang.T("正在看系统服务..."));
            if (prog != null) prog(38, Lang.T("正在看系统服务..."));
            ScanServices(byRoot, registered, list);

            if (report != null) report(Lang.T("正在看右键菜单挂靠的程序..."));
            if (prog != null) prog(52, Lang.T("正在看右键菜单挂靠的程序..."));
            ScanContext(byRoot, registered, list);

            if (report != null) report(Lang.T("正在算这些程序占了多少地方..."));
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Root.Length > 0) list[i].Size = DirSize(list[i].Root);
                if (prog != null) prog(56 + (int)(42.0 * (i + 1) / Math.Max(1, list.Count)), Lang.T("正在算这些程序占了多少地方..."));
            }
            if (prog != null) prog(100, Lang.T("扫描完成"));

            list.Sort(delegate (GhostItem a, GhostItem b)
            {
                if (a.Gone != b.Gone) return a.Gone ? 1 : -1;
                return b.Size.CompareTo(a.Size);
            });
            return list;
        }

        // ---------------- 已安装程序登记 ----------------

        private static void ScanUninstall(List<string> registered, List<GhostItem> list)
        {
            string[] subs = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            RegistryKey[] hives = new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser };
            string[] hiveName = new string[] { "HKLM", "HKCU" };

            for (int h = 0; h < hives.Length; h++)
            {
                for (int s = 0; s < subs.Length; s++)
                {
                    string full = subs[s];
                    using (RegistryKey rk = OpenBase(hives[h], full))
                    {
                        if (rk == null) continue;
                        string[] names = null;
                        try { names = rk.GetSubKeyNames(); }
                        catch (Exception) { continue; }
                        for (int i = 0; i < names.Length; i++)
                        {
                            using (RegistryKey sk = rk.OpenSubKey(names[i]))
                            {
                                if (sk == null) continue;
                                string display = Str(sk, "DisplayName");
                                if (display.Length == 0) continue;
                                if (Str(sk, "SystemComponent") == "1") continue;
                                if (Str(sk, "ParentKeyName").Length > 0) continue;
                                if (Str(sk, "ReleaseType").IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                if (Str(sk, "WindowsInstaller") == "1") continue;   // MSI 装的由 Windows Installer 自己管

                                string icon = Str(sk, "DisplayIcon");
                                string un = Str(sk, "UninstallString");
                                string loc = Str(sk, "InstallLocation");

                                string iconExe = PathOf(icon);
                                string unExe = PathOf(un);
                                string locDir = CleanDir(loc);

                                bool hasFile = false;
                                if (iconExe.Length > 0 && SafeFile(iconExe)) { registered.Add(Path.GetDirectoryName(iconExe)); hasFile = true; }
                                if (unExe.Length > 0 && SafeFile(unExe)) { registered.Add(Path.GetDirectoryName(unExe)); hasFile = true; }
                                if (locDir.Length > 0 && SafeDir(locDir)) { registered.Add(locDir); hasFile = true; }

                                // MSI 装的走 Windows Installer 自己的卸载入口，不在这里判空壳
                                if (un.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0) hasFile = true;

                                if (!hasFile)
                                {
                                    GhostItem g = new GhostItem();
                                    g.Name = display;
                                    g.Gone = true;
                                    g.Sample = iconExe.Length > 0 ? iconExe : unExe;
                                    g.Leftovers.Add(hiveName[h] + @"\" + full + @"\" + names[i]);
                                    list.Add(g);
                                }
                            }
                        }
                    }
                }
            }
        }

        private static RegistryKey OpenBase(RegistryKey hive, string sub)
        {
            try { return hive.OpenSubKey(sub); }
            catch (Exception) { return null; }
        }

        // ---------------- 开机启动 ----------------

        private static void ScanRun(Dictionary<string, GhostItem> byRoot, List<string> registered, List<GhostItem> list)
        {
            for (int i = 0; i < RunSubKeys.Length; i++)
            {
                AddRunFrom(Registry.CurrentUser, "HKCU", RunSubKeys[i], byRoot, registered, list);
                AddRunFrom(Registry.LocalMachine, "HKLM", RunSubKeys[i], byRoot, registered, list);
            }
        }

        private static void AddRunFrom(RegistryKey hive, string hiveName, string sub, Dictionary<string, GhostItem> byRoot, List<string> registered, List<GhostItem> list)
        {
            using (RegistryKey k = OpenBase(hive, sub))
            {
                if (k == null) return;
                string[] names = null;
                try { names = k.GetValueNames(); }
                catch (Exception) { return; }
                for (int i = 0; i < names.Length; i++)
                {
                    string v = "";
                    try
                    {
                        object o = k.GetValue(names[i]);
                        if (o is string) v = (string)o;
                    }
                    catch (Exception) { }
                    if (v.Length == 0) continue;
                    string exe = ExeOf(v);
                    if (exe.Length == 0) continue;
                    if (IsSystemPath(exe)) continue;
                    if (!SafeFile(exe)) continue;
                    GhostItem g = Ensure(byRoot, registered, list, exe);
                    if (g != null) g.Run++;
                }
            }
        }

        // ---------------- 服务 ----------------

        private static void ScanServices(Dictionary<string, GhostItem> byRoot, List<string> registered, List<GhostItem> list)
        {
            using (RegistryKey rk = OpenBase(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services"))
            {
                if (rk == null) return;
                string[] names = null;
                try { names = rk.GetSubKeyNames(); }
                catch (Exception) { return; }
                for (int i = 0; i < names.Length; i++)
                {
                    using (RegistryKey sk = rk.OpenSubKey(names[i]))
                    {
                        if (sk == null) continue;
                        string img = Str(sk, "ImagePath");
                        if (img.Length == 0) continue;
                        if (img.IndexOf(".sys", StringComparison.OrdinalIgnoreCase) >= 0) continue;   // 驱动单说
                        string exe = ExeOf(img);
                        if (exe.Length == 0) continue;
                        if (IsSystemPath(exe)) continue;
                        if (!SafeFile(exe)) continue;
                        GhostItem g = Ensure(byRoot, registered, list, exe);
                        if (g != null) g.Svc++;
                    }
                }
            }
        }

        // ---------------- 右键菜单 ----------------

        private static void ScanContext(Dictionary<string, GhostItem> byRoot, List<string> registered, List<GhostItem> list)
        {
            List<CtxItem> items = null;
            try { items = CtxMenu.Scan(null); }
            catch (Exception) { return; }
            if (items == null) return;
            for (int i = 0; i < items.Count; i++)
            {
                CtxItem it = items[i];
                if (it.Broken) continue;                  // 已经失效的由右键清理页管
                if (it.Target.Length == 0) continue;
                if (!it.Target.StartsWith("\\", StringComparison.Ordinal) && it.Target.IndexOf(":", StringComparison.Ordinal) < 0) continue;
                if (IsSystemPath(it.Target)) continue;
                GhostItem g = Ensure(byRoot, registered, list, it.Target);
                if (g == null) continue;
                g.Ctx += it.AreaCount <= 0 ? 1 : it.AreaCount;
                if (g.CtxNames.Count < 4 && it.Name.Length > 0) g.CtxNames.Add(it.Name);
            }
        }

        // ---------------- 归并到"程序目录" ----------------

        private static GhostItem Ensure(Dictionary<string, GhostItem> byRoot, List<string> registered, List<GhostItem> list, string file)
        {
            string root = RootOf(file);
            if (root.Length == 0) return null;
            if (IsRegistered(root, registered)) return null;
            GhostItem g;
            if (byRoot.TryGetValue(root, out g)) return g;
            g = new GhostItem();
            g.Root = root;
            g.Sample = file;
            g.Name = NameOf(root, file);
            byRoot[root] = g;
            list.Add(g);
            return g;
        }

        /// <summary>从文件路径倒推出"这个程序装在哪"，bin/bin64 这类子目录要往上收一层。</summary>
        private static string RootOf(string file)
        {
            string dir = null;
            try { dir = Path.GetDirectoryName(file); }
            catch (Exception) { return ""; }
            if (dir == null) return "";
            if (dir.Length < 4) return "";                  // 盘根不算
            string leaf = "";
            try { leaf = Path.GetFileName(dir); }
            catch (Exception) { }
            leaf = leaf == null ? "" : leaf.ToLowerInvariant();
            if (leaf == "bin" || leaf == "bin32" || leaf == "bin64" || leaf == "x86" || leaf == "x64" || leaf == "32" || leaf == "64" || leaf == "app" || leaf == "application")
            {
                try
                {
                    string up = Path.GetDirectoryName(dir);
                    if (up != null && up.Length > 3) dir = up;
                }
                catch (Exception) { }
            }
            if (dir.Length <= 3) return "";
            if (IsSystemPath(dir)) return "";
            if (!SafeDir(dir)) return "";
            return dir;
        }

        private static bool IsRegistered(string root, List<string> registered)
        {
            for (int i = 0; i < registered.Count; i++)
            {
                string d = registered[i];
                if (d == null || d.Length < 4) continue;
                if (IsUnder(root, d)) return true;
                if (IsUnder(d, root)) return true;
            }
            return false;
        }

        private static string NameOf(string root, string file)
        {
            try
            {
                FileVersionInfo vi = FileVersionInfo.GetVersionInfo(file);
                if (vi != null)
                {
                    if (!string.IsNullOrEmpty(vi.ProductName) && vi.ProductName.Trim().Length > 0) return vi.ProductName.Trim();
                    if (!string.IsNullOrEmpty(vi.FileDescription) && vi.FileDescription.Trim().Length > 0) return vi.FileDescription.Trim();
                }
            }
            catch (Exception) { }
            try
            {
                string n = Path.GetFileName(root);
                if (!string.IsNullOrEmpty(n)) return n;
            }
            catch (Exception) { }
            return file;
        }

        // ---------------- 路径工具 ----------------

        private static string Str(RegistryKey k, string name)
        {
            try
            {
                object o = k.GetValue(name);
                if (o is string) return ((string)o).Trim();
            }
            catch (Exception) { }
            return "";
        }

        /// <summary>把命令行或图标字段里的第一个可执行文件路径抠出来。</summary>
        private static string PathOf(string s)
        {
            if (s == null) return "";
            s = s.Trim();
            if (s.Length == 0) return "";
            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int e = s.IndexOf('"', 1);
                if (e > 1) return Environment.ExpandEnvironmentVariables(s.Substring(1, e - 1));
                return "";
            }
            int dot = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (dot > 0) return Environment.ExpandEnvironmentVariables(s.Substring(0, dot + 4).Trim());
            return "";
        }

        private static string CleanDir(string s)
        {
            if (s == null) return "";
            s = s.Trim().Trim('"');
            if (s.Length == 0) return "";
            s = Environment.ExpandEnvironmentVariables(s);
            if (s.IndexOf(":", StringComparison.Ordinal) < 0) return "";
            return s.TrimEnd('\\');
        }

        /// <summary>命令行里第一个 exe，处理相对路径与 System32 这类写法。</summary>
        private static string ExeOf(string cmd)
        {
            if (cmd == null) return "";
            string s = cmd.Trim();
            if (s.Length == 0) return "";
            string p = "";
            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int e = s.IndexOf('"', 1);
                if (e > 1) p = s.Substring(1, e - 1);
            }
            if (p.Length == 0)
            {
                int sp = s.IndexOf(' ');
                p = sp > 0 ? s.Substring(0, sp) : s;
                if (p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    int dot = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                    if (dot > 0) p = s.Substring(0, dot + 4);
                }
            }
            p = p.Trim().Trim('"');
            if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = p.Substring(4);
            if (p.Length == 0) return "";
            p = Environment.ExpandEnvironmentVariables(p);
            if (p.StartsWith("\\", StringComparison.Ordinal)) return "";             // UNC 不判
            if (p.IndexOf(":", StringComparison.Ordinal) < 0)
            {
                // System32\xxx.exe / system32\drivers\xxx 这类相对写法
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string rel = p.Replace('/', '\\');
                if (rel.StartsWith("System32", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("SysWOW64", StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(win, rel);
                return "";
            }
            return p.Replace('/', '\\');
        }

        private static bool SafeFile(string p)
        {
            try { return p.Length > 0 && File.Exists(p); }
            catch (Exception) { return false; }
        }

        private static bool SafeDir(string p)
        {
            try { return p.Length > 0 && Directory.Exists(p); }
            catch (Exception) { return false; }
        }

        private static bool IsUnder(string path, string dir)
        {
            if (path == null || dir == null) return false;
            string a = path.TrimEnd('\\');
            string b = dir.TrimEnd('\\');
            if (a.Length == 0 || b.Length == 0) return false;
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            return a.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSystemPath(string path)
        {
            if (path == null || path.Length == 0) return false;
            string s = path.Replace('/', '\\');
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (win.Length > 0 && IsUnder(s, win)) return true;
            if (s.IndexOf("\\Windows Defender", StringComparison.OrdinalIgnoreCase) >= 0) return true;

            string[] rel =
            {
                @"Windows Photo Viewer",
                @"Windows Defender",
                @"Windows Media Player",
                @"Windows Mail",
                @"Windows Sidebar",
                @"WindowsApps",
                @"Windows NT",
                @"WSL",
                @"Microsoft",
                @"Google",
                @"Internet Explorer",
                @"Common Files\microsoft shared",
                @"Common Files\System",
                @"Common Files\Adobe\Installers"
            };
            string[] roots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            for (int i = 0; i < roots.Length; i++)
            {
                if (roots[i] == null || roots[i].Length == 0) continue;
                for (int j = 0; j < rel.Length; j++)
                {
                    if (IsUnder(s, Path.Combine(roots[i], rel[j]))) return true;
                }
            }

            // ProgramData 下的 Microsoft 目录也是系统和 Defender 自己的地盘
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (pd.Length > 0 && IsUnder(s, Path.Combine(pd, "Microsoft"))) return true;
            return false;
        }

        private static long DirSize(string dir)
        {
            long total = 0;
            int count = 0;
            try
            {
                Stack<string> stack = new Stack<string>();
                stack.Push(dir);
                while (stack.Count > 0)
                {
                    string d = stack.Pop();
                    string[] files = null;
                    try { files = Directory.GetFiles(d); }
                    catch (Exception) { files = null; }
                    if (files != null)
                    {
                        for (int i = 0; i < files.Length; i++)
                        {
                            try
                            {
                                total += new FileInfo(files[i]).Length;
                                count++;
                            }
                            catch (Exception) { }
                            if (count > 60000) return total;
                        }
                    }
                    string[] subs = null;
                    try { subs = Directory.GetDirectories(d); }
                    catch (Exception) { subs = null; }
                    if (subs == null) continue;
                    for (int i = 0; i < subs.Length; i++)
                    {
                        try
                        {
                            FileAttributes at = File.GetAttributes(subs[i]);
                            if ((at & FileAttributes.ReparsePoint) != 0) continue;
                        }
                        catch (Exception) { continue; }
                        stack.Push(subs[i]);
                    }
                }
            }
            catch (Exception) { }
            return total;
        }

        // ---------------- 清理失效登记 ----------------

        /// <summary>只清"文件已经不在、只剩注册表登记"的那些条目：先导出 .reg，再删键。</summary>
        public static int Purge(List<GhostItem> items, out List<string> log, out int errors)
        {
            log = new List<string>();
            errors = 0;
            int done = 0;
            if (items == null) return 0;

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string dir = Path.Combine(BackupRoot(), stamp);
            try { Directory.CreateDirectory(dir); }
            catch (Exception) { }

            int seq = 0;
            for (int i = 0; i < items.Count; i++)
            {
                GhostItem g = items[i];
                for (int j = 0; j < g.Leftovers.Count; j++)
                {
                    string full = g.Leftovers[j];
                    seq++;
                    string safe = SafeName(g.Name);
                    string reg = Path.Combine(dir, seq.ToString("00") + "-" + safe + ".reg");
                    if (Export(full, reg)) log.Add(Lang.T("已备份：") + reg);
                    else log.Add(Lang.T("备份失败：") + full);

                    if (DeleteKey(full))
                    {
                        done++;
                        log.Add(Lang.T("已删除登记：") + full);
                    }
                    else
                    {
                        errors++;
                        log.Add(Lang.T("删不掉（权限不足）：") + full);
                    }
                }
            }
            return done;
        }

        private static bool Export(string fullRegPath, string regFile)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("reg.exe", "export \"" + fullRegPath + "\" \"" + regFile + "\" /y");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    return p.HasExited && p.ExitCode == 0;
                }
            }
            catch (Exception) { return false; }
        }

        private static bool DeleteKey(string fullRegPath)
        {
            try
            {
                string hive = "";
                string sub = "";
                int p = fullRegPath.IndexOf('\\');
                if (p <= 0) return false;
                hive = fullRegPath.Substring(0, p);
                sub = fullRegPath.Substring(p + 1);
                RegistryKey root = null;
                if (hive == "HKLM") root = Registry.LocalMachine;
                else if (hive == "HKCU") root = Registry.CurrentUser;
                if (root == null) return false;
                root.DeleteSubKeyTree(sub, false);
                using (RegistryKey k = root.OpenSubKey(sub))
                {
                    return k == null;
                }
            }
            catch (Exception) { return false; }
        }

        private static string SafeName(string s)
        {
            if (s == null || s.Length == 0) return "item";
            char[] bad = Path.GetInvalidFileNameChars();
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < s.Length && sb.Length < 40; i++)
            {
                char c = s[i];
                bool ok = true;
                for (int j = 0; j < bad.Length; j++) { if (c == bad[j]) { ok = false; break; } }
                if (ok) sb.Append(c);
            }
            string r = sb.ToString().Trim();
            return r.Length == 0 ? "item" : r;
        }
    }
}