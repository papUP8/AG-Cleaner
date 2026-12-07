using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AGCleaner.Core
{
    public class App
    {
        public string Name = "";
        public string Version = "";
        public string Publisher = "";
        public string Location = "";
        public string UninstDir = "";
        public string Uninstall = "";
        public string Quiet = "";
        public string IconPath = "";
        public long Bytes = 0;
        public string Hive = "HKLM";
        public string KeyPath = "";
        public string KeyName = "";
        public bool Machine = true;

        public string SizeText { get { return Bytes > 0 ? Byt.Format(Bytes) : "—"; } }
    }

    public static class Apps
    {
        private static readonly string[] UninstallRoots = new string[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        public static List<App> List(Action<string> report)
        {
            List<App> apps = new List<App>();
            if (report != null) report(Lang.T("读取已安装程序..."));
            foreach (string root in UninstallRoots)
            {
                ReadHive(Registry.LocalMachine, root, true, apps);
            }
            ReadHive(Registry.CurrentUser, UninstallRoots[0], false, apps);

            // 去重（同名同版本）
            List<App> unique = new List<App>();
            Dictionary<string, bool> seen = new Dictionary<string, bool>();
            for (int i = 0; i < apps.Count; i++)
            {
                string k = apps[i].Name.ToLowerInvariant() + "|" + apps[i].Version;
                if (seen.ContainsKey(k)) continue;
                seen[k] = true;
                unique.Add(apps[i]);
            }

            if (report != null) report(Lang.T("统计安装体积（约 8 秒）..."));
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < unique.Count; i++)
            {
                if (unique[i].Bytes > 0) continue;
                if (sw.Elapsed.TotalSeconds > 9) break;
                string loc = unique[i].Location;
                if (loc.Length == 0 || !Directory.Exists(loc)) continue;
                if (loc.Length < 10) continue;
                unique[i].Bytes = FileUtil.SizeOf(loc);
            }
            unique.Sort(delegate (App a, App b) { return b.Bytes.CompareTo(a.Bytes); });
            return unique;
        }

        private static void ReadHive(RegistryKey hive, string rootPath, bool machine, List<App> apps)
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
                                if (ToInt(k.GetValue("SystemComponent")) == 1) continue;
                                if (Str(k.GetValue("ParentKeyName")).Length > 0) continue;
                                string release = Str(k.GetValue("ReleaseType"));
                                if (release.ToLowerInvariant().Contains("update")) continue;

                                App a = new App();
                                a.Name = display;
                                a.Version = Str(k.GetValue("DisplayVersion"));
                                a.Publisher = Str(k.GetValue("Publisher"));
                                a.Location = Str(k.GetValue("InstallLocation")).Trim('"');
                                a.Uninstall = Str(k.GetValue("UninstallString"));
                                a.Quiet = Str(k.GetValue("QuietUninstallString"));
                                // 很多程序（火绒就是）不写 InstallLocation，卸载命令里才带着安装目录，从那里补
                                if (a.Location.Length == 0 && a.Uninstall.Length > 0)
                                {
                                    string uargs = "";
                                    string uexe = SplitCommand(a.Uninstall, out uargs);
                                    if (uexe.Length > 0)
                                    {
                                        string udir = Path.GetDirectoryName(uexe);
                                        // 只作为“卸载器所在目录”参考（取图标、找残留），
                                        // 不冒充 InstallLocation，免得占用体积按卸载器那点大小算
                                        if (!string.IsNullOrEmpty(udir) && Directory.Exists(udir) && !IsSystemDir(udir)) a.UninstDir = udir;
                                    }
                                }
                                a.Machine = machine;
                                a.KeyPath = rootPath + "\\" + names[i];
                                a.KeyName = names[i];
                                a.Hive = machine ? "HKLM" : "HKCU";
                                object size = k.GetValue("EstimatedSize");
                                long kb = 0;
                                if (size != null) { long.TryParse(size.ToString(), out kb); }
                                a.Bytes = kb * 1024L;
                                string icon = Str(k.GetValue("DisplayIcon"));
                                a.IconPath = CleanIconPath(icon);
                                if (a.Uninstall.Length == 0) continue;
                                apps.Add(a);
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
        }

        /// <summary>系统目录（Windows、System32 等）不能拿来当某个程序的安装目录。</summary>
        private static bool IsSystemDir(string dir)
        {
            try
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (win.Length == 0) return false;
                string d = Path.GetFullPath(dir).TrimEnd('\\');
                string w = Path.GetFullPath(win).TrimEnd('\\');
                if (string.Equals(d, w, StringComparison.OrdinalIgnoreCase)) return true;
                if (d.StartsWith(w + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                // 盘符根目录也不能算安装目录
                if (d.Length <= 3) return true;
            }
            catch (Exception) { }
            return false;
        }

        private static string CleanIconPath(string icon)
        {
            if (icon.Length == 0) return "";
            string p = icon.Trim();
            int comma = p.LastIndexOf(',');
            if (comma > 0) p = p.Substring(0, comma);
            return p.Trim('"');
        }

        private static string Str(object o)
        {
            if (o == null) return "";
            return o.ToString();
        }

        private static int ToInt(object o)
        {
            if (o == null) return 0;
            int v = 0;
            int.TryParse(o.ToString(), out v);
            return v;
        }

        /// <summary>把卸载命令拆成“程序 + 参数”。带空格的路径按 .exe 结尾切开，不靠 cmd 去猜。</summary>
        public static string SplitCommand(string cmd, out string args)
        {
            args = "";
            if (cmd == null) return "";
            string s = cmd.Trim();
            if (s.Length == 0) return "";
            if (s[0] == '"')
            {
                int q = s.IndexOf('"', 1);
                if (q > 1)
                {
                    args = s.Substring(q + 1).Trim();
                    return s.Substring(1, q - 1);
                }
                return s.Trim('"');
            }
            int exeAt = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeAt > 0)
            {
                args = s.Substring(exeAt + 4).Trim();
                return s.Substring(0, exeAt + 4).Trim();
            }
            int sp = s.IndexOf(' ');
            if (sp > 0) { args = s.Substring(sp + 1).Trim(); return s.Substring(0, sp); }
            return s;
        }

        /// <summary>卸载登记项是否还在：Windows「应用和功能」也是看这个，比进程更可靠。</summary>
        public static bool StillInstalled(App app)
        {
            if (app.KeyPath.Length > 0 && RegExists(app.Hive, app.KeyPath)) return true;
            return false;
        }

        /// <summary>调用应用自带卸载器。返回 true 表示**核实过程序确实不在了**，不只是"窗口关掉了"。</summary>
        public static bool RunUninstaller(App app, bool silent, out string message)
        {
            message = "";
            string cmd = silent && app.Quiet.Length > 0 ? app.Quiet : app.Uninstall;
            if (cmd.Length == 0) { message = Lang.T("找不到卸载命令"); return false; }

            string lower = cmd.ToLowerInvariant();
            if ((lower.Contains("msiexec") || lower.Contains("msi")) && lower.Contains("/i"))
            {
                int idx = lower.IndexOf("/i");
                cmd = cmd.Substring(0, idx) + "/X" + cmd.Substring(idx + 2);
                if (silent)
                {
                    cmd = cmd.Replace("/qn", "").Replace("/QN", "");
                    if (!cmd.ToLowerInvariant().Contains("/q")) cmd += " /qn";
                }
            }

            string args = "";
            string exe = SplitCommand(cmd, out args);
            if (exe.Length == 0) { message = Lang.T("找不到卸载命令"); return false; }
            // msiexec 写成裸名时补全路径，免得受 PATH 影响
            if (string.Equals(exe, "msiexec.exe", StringComparison.OrdinalIgnoreCase) || string.Equals(exe, "msiexec", StringComparison.OrdinalIgnoreCase))
            {
                string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
                string full = Path.Combine(sys, "msiexec.exe");
                if (File.Exists(full)) exe = full;
            }
            if (!File.Exists(exe) && exe.IndexOf('\\') < 0)
            {
                string sys2 = Environment.GetFolderPath(Environment.SpecialFolder.System);
                string alt = Path.Combine(sys2, exe);
                if (File.Exists(alt)) exe = alt;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                // 以前是 cmd.exe /c 一整个命令行：路径带空格又没加引号时（火绒就是这样），
                // cmd 会把 "d:\Program" 当命令，当场失败，程序却当成"卸载器已结束"报成功。
                psi.FileName = exe;
                psi.Arguments = args;
                psi.UseShellExecute = true;
                psi.WindowStyle = ProcessWindowStyle.Normal;
                if (app.Machine && !Native.IsAdmin()) psi.Verb = "runas";
                Process p = Process.Start(psi);
                if (p == null) { message = Lang.T("无法启动卸载器"); return false; }
                p.WaitForExit();
                int code = p.ExitCode;

                // 卸载器退出 != 卸掉了。给它几秒收尾，再按卸载登记项核实。
                bool gone = false;
                for (int i = 0; i < 12; i++)
                {
                    if (!StillInstalled(app)) { gone = true; break; }
                    System.Threading.Thread.Sleep(500);
                }
                if (gone)
                {
                    message = Lang.T("卸载器已结束 (exit ") + code + Lang.T(")，已核实程序不在列表里");
                    OpLog.Write("uninstall", app.Name, 0);
                    return true;
                }
                message = Lang.T("卸载没有执行成功：程序仍登记在系统里 (exit ") + code + Lang.T(")");
                if (code != 0) message += Lang.T("，卸载器本身报错");
                return false;
            }
            catch (Exception ex)
            {
                message = Lang.T("卸载失败：") + ex.Message;
                return false;
            }
        }

        private static string Sanitize(string name)
        {
            string s = Regex.Replace(name, @"[\\/:*?""<>|]", "");
            s = s.Trim();
            return s;
        }

        /// <summary>卸载后扫描可能的残留目录。</summary>
        public static List<CleanItem> FindLeftovers(App app, Action<string> report)
        {
            List<CleanItem> items = new List<CleanItem>();
            // 程序还登记在系统里就是没卸掉，这时候它的任何目录都不是"残留"
            if (StillInstalled(app)) return items;
            List<string> candidates = new List<string>();
            if (app.Location.Length > 0 && Directory.Exists(app.Location)) candidates.Add(app.Location);
            // 没写 InstallLocation 的程序（火绒、360 这类），卸载器目录就是它的安装目录，卸载后要一起找出来
            if (app.UninstDir.Length > 0 && Directory.Exists(app.UninstDir) && !app.UninstDir.Equals(app.Location, StringComparison.OrdinalIgnoreCase)) candidates.Add(app.UninstDir);

            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string ra = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

            string name = Sanitize(app.Name);
            string pub = Sanitize(app.Publisher);
            if (name.Length > 1)
            {
                candidates.Add(Path.Combine(la, name));
                candidates.Add(Path.Combine(ra, name));
                candidates.Add(Path.Combine(la, "Programs", name));
                candidates.Add(Path.Combine(pd, name));
            }
            if (pub.Length > 1 && pub.Length < 20)
            {
                candidates.Add(Path.Combine(la, pub));
                candidates.Add(Path.Combine(ra, pub));
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                string c = candidates[i];
                if (!Directory.Exists(c)) continue;
                if (!Guard.CanDelete(c, false)) continue;
                // 卸载器没跑成功、程序还挂在列表里：它的安装目录不能当残留
                if (app.Location.Length > 0 && c.Equals(app.Location, StringComparison.OrdinalIgnoreCase) && RegExists(app.Hive, app.KeyPath)) continue;
                // 还有快捷方式/服务/任务/注册表指着它，说明没真成孤儿，别动
                if (Orphans.LiveRefIn(c) != null) continue;
                bool dup = false;
                for (int j = 0; j < items.Count; j++) if (items[j].Path == c) dup = true;
                if (dup) continue;
                long size = FileUtil.SizeOf(c);
                CleanItem it = new CleanItem();
                it.Name = app.Name + Lang.T(" 残留");
                it.Path = c;
                it.Kind = CleanKind.DirItself;
                it.Bytes = size;
                it.Recycle = true;
                it.Exists = true;
                // 空的、只剩几个配置文件的目录也照样列出来，只在实际删除前再判一次空
                if (size < 1024 && !Orphans.IsTrulyEmpty(c)) it.Note = Lang.T("只剩少量文件，需确认");
                items.Add(it);
            }
            if (report != null) report(Lang.T("残留扫描完成：") + items.Count + Lang.T(" 项"));
            return items;
        }

        /// <summary>卸载后按这个程序本身去找注册表残留：它自己的卸载登记项、厂商键、App Paths。</summary>
        public static List<OrphanItem> FindRegLeftovers(App app, Action<string> report)
        {
            List<OrphanItem> items = new List<OrphanItem>();
            if (app == null) return items;
            bool locDead = app.Location.Length == 0 || !Directory.Exists(app.Location);
            string nm = Token(app.Name);
            string pub = Sanitize(app.Publisher);

            // 1) 它自己的卸载登记项还挂着，但程序已经不在了：软件列表里会一直留一条卸不掉的
            if (app.KeyPath.Length > 0 && locDead && RegExists(app.Hive, app.KeyPath))
            {
                items.Add(RegItem(app.Hive, app.KeyPath, Lang.T("卸载登记项"), Lang.T("程序已不在，列表里仍留着这一条")));
            }

            // 2) 厂商键：SOFTWARE\<发行商>\<产品>，只在里面已经没有可用的 exe 时才认
            if (pub.Length > 1 && pub.Length < 24)
            {
                string[] roots = new string[]
                {
                    @"SOFTWARE\" + pub,
                    @"SOFTWARE\WOW6432Node\" + pub
                };
                for (int r = 0; r < roots.Length; r++)
                {
                    AddVendorKey(items, Registry.LocalMachine, "HKLM", roots[r], nm, locDead);
                    if (r == 0) AddVendorKey(items, Registry.CurrentUser, "HKCU", @"SOFTWARE\" + pub, nm, locDead);
                }
            }

            // 3) App Paths：登记的程序路径已经不在了
            string[] apRoots = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths"
            };
            for (int r = 0; r < apRoots.Length; r++)
            {
                AddAppPaths(items, Registry.LocalMachine, "HKLM", apRoots[r], app, nm);
                if (r == 0) AddAppPaths(items, Registry.CurrentUser, "HKCU", apRoots[r], app, nm);
            }

            if (report != null) report(Lang.T("注册表残留扫描完成：") + items.Count + Lang.T(" 项"));
            return items;
        }

        private static void AddVendorKey(List<OrphanItem> items, RegistryKey hive, string hiveName, string rootPath, string nm, bool locDead)
        {
            if (!locDead) return;
            try
            {
                using (RegistryKey root = hive.OpenSubKey(rootPath))
                {
                    if (root == null) return;
                    string[] kids = root.GetSubKeyNames();
                    for (int i = 0; i < kids.Length; i++)
                    {
                        if (!TokenMatch(kids[i], nm)) continue;
                        string sub = rootPath + "\\" + kids[i];
                        if (!NoLiveExe(hive, sub, 0)) continue;
                        items.Add(RegItem(hiveName, sub, Lang.T("厂商注册表键"), Lang.T("软件已卸载，键里指向的程序都不在了")));
                    }
                }
            }
            catch (Exception) { }
        }

        private static void AddAppPaths(List<OrphanItem> items, RegistryKey hive, string hiveName, string rootPath, App app, string nm)
        {
            try
            {
                using (RegistryKey root = hive.OpenSubKey(rootPath))
                {
                    if (root == null) return;
                    string[] kids = root.GetSubKeyNames();
                    for (int i = 0; i < kids.Length; i++)
                    {
                        string exe = Str(root.OpenSubKey(kids[i]).GetValue("")).Trim('"');
                        if (exe.Length == 0 || File.Exists(exe)) continue;
                        // 只认跟这个程序有关的：落在它的安装目录里，或者名字对得上
                        bool mine = false;
                        if (app.Location.Length > 0 && exe.StartsWith(app.Location.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) mine = true;
                        if (!mine && TokenMatch(Path.GetFileNameWithoutExtension(kids[i]), nm)) mine = true;
                        if (!mine) continue;
                        items.Add(RegItem(hiveName, rootPath + "\\" + kids[i], Lang.T("程序路径登记"), Lang.T("登记的程序路径已不存在：") + exe));
                    }
                }
            }
            catch (Exception) { }
        }

        private static bool NoLiveExe(RegistryKey hive, string path, int depth)
        {
            if (depth > 2) return true;
            try
            {
                using (RegistryKey k = hive.OpenSubKey(path))
                {
                    if (k == null) return true;
                    foreach (string vn in k.GetValueNames())
                    {
                        string v = Str(k.GetValue(vn));
                        if (v.Length < 8 || v.IndexOf('\\') < 0) continue;
                        string low = v.ToLowerInvariant();
                        if (!(low.EndsWith(".exe") || low.EndsWith(".dll") || low.EndsWith(".sys"))) continue;
                        if (File.Exists(v.Trim('"'))) return false;
                    }
                    string[] kids = k.GetSubKeyNames();
                    for (int i = 0; i < kids.Length; i++)
                    {
                        if (!NoLiveExe(hive, path + "\\" + kids[i], depth + 1)) return false;
                    }
                }
            }
            catch (Exception) { }
            return true;
        }

        private static bool RegExists(string hive, string path)
        {
            try
            {
                RegistryKey k = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                using (RegistryKey r = k.OpenSubKey(path)) { return r != null; }
            }
            catch (Exception) { return false; }
        }

        private static OrphanItem RegItem(string hive, string path, string label, string detail)
        {
            OrphanItem it = new OrphanItem();
            it.Kind = "reg";
            it.Hive = hive;
            it.KeyPath = path;
            it.Target = hive + "\\" + path;
            it.Name = label;
            it.Detail = detail;
            it.AdminNeeded = hive != "HKCU";
            return it;
        }

        private static string Token(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = char.ToLowerInvariant(s[i]);
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool TokenMatch(string a, string b)
        {
            string x = Token(a), y = Token(b);
            if (x.Length < 3 || y.Length < 3) return false;
            return x == y || x.Contains(y) || y.Contains(x);
        }
    }
}
