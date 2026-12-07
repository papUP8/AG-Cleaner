using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace AGCleaner.Core
{
    /// <summary>右键菜单里的一条扩展：第三方软件加的，或者目标程序已经不存在了。</summary>
    public class CtxItem
    {
        public string Area = "";        // 文件 / 文件夹 / 文件夹空白处 / 桌面 / 回收站 / 驱动器 / 发送到
        public string Name = "";        // 菜单上显示的文字
        public string Hive = "HKLM";    // HKCU 或 HKLM
        public string KeyPath = "";     // 相对 Software\Classes 的键路径
        public string Command = "";     // command 里的命令行
        public string Target = "";      // 这条菜单真正指向的 exe 或 dll
        public string Vendor = "";      // 从哪里来（程序名）
        public string Detail = "";
        public bool Broken = false;     // 目标程序已经不在了
        public bool IsHandler = false;  // shellex\ContextMenuHandlers 形式
        public int AreaCount = 1;       // 同一条菜单挂在多少个位置上
        /// <summary>这条菜单对应的所有注册表路径，一条菜单可能挂在几十个扩展名下。</summary>
        public List<string> AllPaths = new List<string>();

        public string RegPath
        {
            get
            {
                if (Hive == "HKCU") return @"HKCU\Software\Classes\" + KeyPath;
                return @"HKLM\Software\Classes\" + KeyPath;
            }
        }
    }

    /// <summary>
    /// 右键菜单清理：只认两类可以安全动的东西——
    /// 目标程序已经不存在的失效项，和明确由第三方程序（不在系统目录下）添加的项。
    /// 系统自带动词、系统组件（dll 在 Windows 目录下）一律不列、不动。
    /// 删除前把注册表项导出成 .reg 备份，放在本地备份目录里，随时能双击还原。
    /// </summary>
    public static class CtxMenu
    {
        private const string RecycleBinClsid = "CLSID\\{645FF040-5081-101B-9F08-00AA002F954E}";

        /// <summary>扫描全部右键位置，返回可以交给用户清理的条目。</summary>
        public static List<CtxItem> Scan(Action<string> report)
        {
            return Scan(report, null);
        }

        public static List<CtxItem> Scan(Action<string> report, StepProgress prog)
        {
            List<CtxItem> list = new List<CtxItem>();
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (win.EndsWith("\\")) win = win.Substring(0, win.Length - 1);

            if (report != null) report(Lang.T("正在读文件和文件夹的右键菜单..."));
            if (prog != null) prog(6, Lang.T("正在读文件和文件夹的右键菜单..."));

            ScanSpot("文件", "*\\shell", false, list, win);
            ScanSpot("文件", "*\\shellex\\ContextMenuHandlers", true, list, win);
            ScanSpot("文件和文件夹", "AllFilesystemObjects\\shell", false, list, win);
            ScanSpot("文件和文件夹", "AllFilesystemObjects\\shellex\\ContextMenuHandlers", true, list, win);

            if (report != null) report(Lang.T("正在读文件夹和桌面空白处的右键菜单..."));
            if (prog != null) prog(20, Lang.T("正在读文件夹和桌面空白处的右键菜单..."));
            ScanSpot("文件夹", "Directory\\shell", false, list, win);
            ScanSpot("文件夹", "Directory\\shellex\\ContextMenuHandlers", true, list, win);
            ScanSpot("文件夹空白处", "Directory\\Background\\shell", false, list, win);
            ScanSpot("文件夹空白处", "Directory\\Background\\shellex\\ContextMenuHandlers", true, list, win);

            if (report != null) report(Lang.T("正在读桌面和驱动器的右键菜单..."));
            if (prog != null) prog(34, Lang.T("正在读桌面和驱动器的右键菜单..."));
            ScanSpot("桌面空白处", "DesktopBackground\\shell", false, list, win);
            ScanSpot("桌面空白处", "DesktopBackground\\shellex\\ContextMenuHandlers", true, list, win);
            ScanSpot("驱动器", "Drive\\shell", false, list, win);
            ScanSpot("驱动器", "Drive\\shellex\\ContextMenuHandlers", true, list, win);

            if (report != null) report(Lang.T("正在读快捷方式的右键菜单..."));
            if (prog != null) prog(48, Lang.T("正在读快捷方式的右键菜单..."));
            // 快捷方式走 lnkfile 这个 ProgID，第三方（360、毒霸、看图王这些）都往这里单独挂一份，
            // 只扫 * 是扫不到的，快捷方式右键就会一直留着。
            ScanSpot("快捷方式", "lnkfile\\shell", false, list, win);
            ScanSpot("快捷方式", "lnkfile\\shellex\\ContextMenuHandlers", true, list, win);
            ScanSpot("快捷方式", "SystemFileAssociations\\.lnk\\shell", false, list, win);
            ScanSpot("快捷方式", "SystemFileAssociations\\.lnk\\shellex\\ContextMenuHandlers", true, list, win);

            if (report != null) report(Lang.T("正在读回收站的右键菜单..."));
            if (prog != null) prog(62, Lang.T("正在读回收站的右键菜单..."));
            ScanSpot("回收站", RecycleBinClsid + "\\shell", false, list, win);
            ScanSpot("回收站", RecycleBinClsid + "\\shellex\\ContextMenuHandlers", true, list, win);

            if (report != null) report(Lang.T("正在读图片、音视频和压缩包的右键菜单..."));
            if (prog != null) prog(72, Lang.T("正在读图片、音视频和压缩包的右键菜单..."));
            ScanTypeAssociations(list, win);

            if (report != null) report(Lang.T("正在读发送到菜单..."));
            if (prog != null) prog(86, Lang.T("正在读发送到菜单..."));
            ScanSendTo(list);

            if (prog != null) prog(94, Lang.T("正在合并重复项..."));
            List<CtxItem> merged = Merge(list);
            merged.Sort(delegate (CtxItem a, CtxItem b)
            {
                if (a.Broken != b.Broken) return a.Broken ? -1 : 1;
                return string.Compare(a.Area, b.Area, StringComparison.CurrentCulture);
            });
            if (prog != null) prog(100, Lang.T("扫描完成"));
            return merged;
        }

        /// <summary>同一个菜单项在多个位置出现时合成一条，区域拼起来。</summary>
        private static List<CtxItem> Merge(List<CtxItem> raw)
        {
            List<CtxItem> outList = new List<CtxItem>();
            Dictionary<string, CtxItem> seen = new Dictionary<string, CtxItem>();
            for (int i = 0; i < raw.Count; i++)
            {
                CtxItem it = raw[i];
                string key = it.Name + "|" + CmdKey(it) + "|" + it.Broken;
                CtxItem old;
                if (seen.TryGetValue(key, out old))
                {
                    // 同一条菜单可能挂在几十个扩展名下，每一条真实注册表路径都要记下来，否则只会删掉一条
                    if (it.AllPaths.Count > 0)
                    {
                        for (int j = 0; j < it.AllPaths.Count; j++)
                        {
                            if (!old.AllPaths.Contains(it.AllPaths[j])) old.AllPaths.Add(it.AllPaths[j]);
                        }
                    }
                    if (old.Area.IndexOf(it.Area, StringComparison.Ordinal) < 0)
                    {
                        old.AreaCount++;
                        string[] keep = old.Area.Split('、');
                        if (keep.Length < 2) old.Area = old.Area + "、" + it.Area;   // 只留两段，其余用计数表示
                    }
                    continue;
                }
                seen[key] = it;
                outList.Add(it);
            }
            return outList;
        }

        /// <summary>合并用的命令指纹：同一个程序的不同参数算同一条菜单。</summary>
        private static string CmdKey(CtxItem it)
        {
            if (it.IsHandler) return it.Command;
            string exe = ExeOf(it.Command);
            if (exe.Length == 0) return it.Command;
            return exe.ToLowerInvariant();
        }

        /// <summary>按类型注册的右键项：图片、音视频、文本和常见压缩包扩展名。</summary>
        private static void ScanTypeAssociations(List<CtxItem> list, string win)
        {
            string[] types = null;
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey("SystemFileAssociations"))
                {
                    if (k != null) types = k.GetSubKeyNames();
                }
            }
            catch (Exception) { types = null; }
            if (types == null) return;

            for (int i = 0; i < types.Length; i++)
            {
                string t = types[i];
                bool isExt = t.StartsWith(".", StringComparison.Ordinal);
                bool isKind = t == "image" || t == "audio" || t == "video" || t == "text";
                if (!isExt && !isKind) continue;          // ProgID 级别的量大且多是系统项，不碰
                string area = TypeLabel(t);
                ScanSpot(area, "SystemFileAssociations\\" + t + "\\shell", false, list, win);
                ScanSpot(area, "SystemFileAssociations\\" + t + "\\shellex\\ContextMenuHandlers", true, list, win);
            }
        }

        private static string TypeLabel(string t)
        {
            if (t == "image") return Lang.T("图片文件");
            if (t == "audio") return Lang.T("音频文件");
            if (t == "video") return Lang.T("视频文件");
            if (t == "text") return Lang.T("文本文件");
            if (t.StartsWith(".", StringComparison.Ordinal)) return t.Substring(1) + Lang.T(" 文件");
            return t;
        }

        private static void ScanSpot(string area, string spot, bool handler, List<CtxItem> list, string win)
        {
            RegistryKey root = null;
            string[] names = null;
            try
            {
                root = Registry.ClassesRoot.OpenSubKey(spot);
                if (root != null) names = root.GetSubKeyNames();
            }
            catch (Exception) { names = null; }
            if (root == null) return;
            if (names == null) { root.Close(); return; }

            for (int i = 0; i < names.Length; i++)
            {
                string nm = names[i];
                RegistryKey k = null;
                try { k = root.OpenSubKey(nm); }
                catch (Exception) { k = null; }
                if (k == null) continue;
                try
                {
                    if (handler) ReadHandler(area, spot, nm, k, list, win);
                    else ReadVerb(area, spot, nm, k, list, win);
                }
                catch (Exception) { }
                k.Close();
            }
            root.Close();
        }

        /// <summary>shell\&lt;名字&gt; 这种普通动词。</summary>
        private static void ReadVerb(string area, string spot, string nm, RegistryKey k, List<CtxItem> list, string win)
        {
            if (IsBuiltin(nm)) return;
            object ld = null;
            try { ld = k.GetValue("LegacyDisable"); }
            catch (Exception) { }
            if (ld != null) return;                       // 已被禁用，不用再管

            string display = "";
            try
            {
                object v = k.GetValue("");
                if (v is string) display = (string)v;
                if (display.Length == 0)
                {
                    object mu = k.GetValue("MUIVerb");
                    if (mu is string) display = (string)mu;
                }
            }
            catch (Exception) { }

            string cmd = "";
            try
            {
                using (RegistryKey c = k.OpenSubKey("command"))
                {
                    if (c != null)
                    {
                        object v = c.GetValue("");
                        if (v is string) cmd = (string)v;
                    }
                }
            }
            catch (Exception) { }
            if (cmd.Length == 0)
            {
                // Win11 的新式动词没有 command 子键，而是挂一个 COM 处理器（迅雷云盘这种就是）
                string ech = GetString(k, "ExplorerCommandHandler");
                if (ech.Length == 0) ech = GetString(k, "DelegateExecute");
                if (ech.Length == 0) return;              // 菜单容器、系统动态动词，不碰
                AddHandlerFromClsid(area, spot, nm, ech, display, list, win);
                return;
            }

            string exe = ExeOf(cmd);
            if (exe.Length == 0) return;                  // 解析不出来就保守跳过
            if (exe.IndexOf("\\", StringComparison.Ordinal) < 0) exe = FindInPath(exe);
            if (exe.Length == 0) return;
            bool exists = SafeExists(exe);
            if (exists && IsSystemPath(exe)) return;      // 系统程序自己的项，不动

            // 显示名是 "@shell32.dll,-8506" 这种资源引用，说明本来就是系统内置的菜单
            if (display.StartsWith("@", StringComparison.Ordinal))
            {
                string res = ResFile(display);
                if (res.Length == 0 || IsSystemPath(res)) return;
            }

            CtxItem it = new CtxItem();
            it.Area = area;
            it.Name = display.Length > 0 ? display : nm;
            it.Command = cmd;
            it.Target = exe;
            it.Broken = !exists;
            it.KeyPath = spot + "\\" + nm;
            it.Hive = HiveOf(it.KeyPath);
            it.Vendor = VendorOf(exe);
            it.Detail = it.Broken ? Lang.T("目标程序已不存在：") + exe : cmd;
            it.AllPaths.Add(it.RegPath);
            list.Add(it);
        }

        /// <summary>以 CLSID 形式挂上来的菜单处理器，统一按组件位置判断系统/第三方/失效。</summary>
        private static void AddHandlerFromClsid(string area, string spot, string nm, string clsid, string display, List<CtxItem> list, string win)
        {
            clsid = clsid.Trim();
            if (!clsid.StartsWith("{", StringComparison.Ordinal)) return;
            string dll = InprocDll(clsid);
            if (dll.Length == 0) return;
            bool exists = SafeExists(dll);
            if (exists && IsSystemPath(dll)) return;

            string name = display;
            if (name.Length == 0) name = ClsidName(clsid);
            if (name.Length == 0) name = nm;
            string prod = ProductOf(dll);
            if (prod.Length > 0) name = prod + " · " + name;

            CtxItem it = new CtxItem();
            it.Area = area;
            it.Name = name;
            it.IsHandler = true;
            it.Command = clsid;
            it.Target = dll;
            it.Broken = !exists;
            it.KeyPath = spot + "\\" + nm;
            it.Hive = HiveOf(it.KeyPath);
            it.Vendor = exists ? VendorOf(dll) : Lang.T("组件已不存在");
            it.Detail = it.Broken ? Lang.T("组件文件已不存在：") + dll : dll;
            it.AllPaths.Add(it.RegPath);
            list.Add(it);
        }

        private static string GetString(RegistryKey k, string valueName)
        {
            try
            {
                object v = k.GetValue(valueName);
                if (v is string) return ((string)v).Trim();
            }
            catch (Exception) { }
            return "";
        }

        /// <summary>把 "@某.dll,-123" 拆出 dll 路径。</summary>
        private static string ResFile(string display)
        {
            if (display == null || !display.StartsWith("@", StringComparison.Ordinal)) return "";
            string s = display.Substring(1);
            int comma = s.LastIndexOf(',');
            if (comma > 0) s = s.Substring(0, comma);
            s = s.Trim();
            if (s.Length == 0) return "";
            try { s = Environment.ExpandEnvironmentVariables(s); }
            catch (Exception) { }
            if (s.IndexOf("\\", StringComparison.Ordinal) < 0) s = FindInPath(s);
            return s;
        }

        /// <summary>只有文件名（cmd.exe 这种）时，去系统目录和 PATH 里找真实路径。</summary>
        private static string FindInPath(string file)
        {
            if (file == null || file.Length == 0) return "";
            if (file.IndexOf("\\", StringComparison.Ordinal) >= 0) return file;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string[] dirs = new string[]
            {
                Path.Combine(win, "System32"),
                Path.Combine(win, "SysWOW64"),
                win
            };
            for (int i = 0; i < dirs.Length; i++)
            {
                string p = Path.Combine(dirs[i], file);
                if (SafeExists(p)) return p;
            }
            string path = Environment.GetEnvironmentVariable("PATH");
            if (path != null)
            {
                string[] parts = path.Split(';');
                for (int i = 0; i < parts.Length; i++)
                {
                    string d = parts[i].Trim();
                    if (d.Length == 0) continue;
                    string p = Path.Combine(d, file);
                    if (SafeExists(p)) return p;
                }
            }
            return file;
        }

        /// <summary>从组件 dll 的文件信息里取产品名，列表上比英文类名好认。</summary>
        private static string ProductOf(string dll)
        {
            try
            {
                if (!File.Exists(dll)) return "";
                FileVersionInfo vi = FileVersionInfo.GetVersionInfo(dll);
                if (vi == null) return "";
                if (vi.ProductName != null && vi.ProductName.Trim().Length > 0) return vi.ProductName.Trim();
                if (vi.FileDescription != null && vi.FileDescription.Trim().Length > 0) return vi.FileDescription.Trim();
            }
            catch (Exception) { }
            return "";
        }

        /// <summary>shellex\ContextMenuHandlers\&lt;名字&gt; 这种 Shell 扩展。</summary>
        private static void ReadHandler(string area, string spot, string nm, RegistryKey k, List<CtxItem> list, string win)
        {
            string clsid = "";
            try
            {
                object v = k.GetValue("");
                if (v is string) clsid = (string)v;
            }
            catch (Exception) { }
            if (clsid.Length == 0) return;
            AddHandlerFromClsid(area, spot, nm, clsid, "", list, win);
        }

        /// <summary>“发送到”菜单里指向不存在文件的快捷方式。</summary>
        private static void ScanSendTo(List<CtxItem> list)
        {
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
                if (dir.Length == 0 || !Directory.Exists(dir)) return;
                string[] files = Directory.GetFiles(dir);
                for (int i = 0; i < files.Length; i++)
                {
                    string f = files[i];
                    if (!f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = LnkTarget(f);
                    if (target.Length == 0) continue;
                    if (SafeExists(target)) continue;
                    CtxItem it = new CtxItem();
                    it.Area = "发送到";
                    it.Name = Path.GetFileNameWithoutExtension(f);
                    it.Command = target;
                    it.Broken = true;
                    it.KeyPath = "";
                    it.Hive = "FILE";
                    it.Vendor = Lang.T("快捷方式失效");
                    it.Detail = Lang.T("指向的文件已不存在：") + target;
                    list.Add(it);
                }
            }
            catch (Exception) { }
        }

        private static string LnkTarget(string lnk)
        {
            try
            {
                // 只读文件头里的目标路径，取不到就当没有
                byte[] b = File.ReadAllBytes(lnk);
                string s = Encoding.Unicode.GetString(b, 0, b.Length);
                int i = s.IndexOf(":\\", StringComparison.Ordinal);
                if (i < 2) return "";
                int start = i - 1;
                while (start > 0) { char c = s[start]; if (c < 32 || c == '\0') break; start--; }
                string path = s.Substring(start + 1, i - start + 1);
                int end = i + 2;
                while (end < s.Length) { char c = s[end]; if (c < 32 || c == '\0' || c == '"') break; end++; }
                return s.Substring(start + 1, end - start - 1);
            }
            catch (Exception) { return ""; }
        }

        private static bool IsBuiltin(string nm)
        {
            string[] built =
            {
                "open", "opennew", "openwith", "edit", "print", "printto", "printtoa", "play", "enqueue",
                "find", "runas", "runasuser", "openas", "properties", "copy", "cut", "paste", "link",
                "delete", "rename", "sendto", "share", "giveaccess", "pintostart", "pin", "unpin",
                "windows.modernshare", "windows.share", "windows.print", "windows.printto", "windows.edit",
                "windows.view", "windows.rotateleft", "windows.rotateright", "rotateleft", "rotateright",
                "cast to device", "setdesktopbackground", "addtoplaylist", "troubleshootcompat",
                "previousversions", "restore", "undo", "new", "view", "sortby", "groupby", "refresh",
                "paste shortcut", "extract", "include in library", "pin to start", "pin to taskbar",
                "slide show", "gadgets", "personalize", "display settings"
            };
            for (int i = 0; i < built.Length; i++)
            {
                if (string.Equals(nm, built[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>从命令行里取出可执行文件路径。</summary>
        private static string ExeOf(string cmd)
        {
            if (cmd == null) return "";
            string s = cmd.Trim();
            string exe = "";
            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int e = s.IndexOf('"', 1);
                if (e > 1) exe = s.Substring(1, e - 1);
            }
            else
            {
                int e = s.ToLowerInvariant().IndexOf(".exe", StringComparison.Ordinal);
                if (e > 0) exe = s.Substring(0, e + 4);
            }
            if (exe.Length == 0) return "";
            try { exe = Environment.ExpandEnvironmentVariables(exe); }
            catch (Exception) { }
            return exe;
        }

        private static string InprocDll(string clsid)
        {
            string[] subs = { "\\InprocServer32", "\\LocalServer32" };
            for (int i = 0; i < subs.Length; i++)
            {
                try
                {
                    using (RegistryKey k = Registry.ClassesRoot.OpenSubKey("CLSID\\" + clsid + subs[i]))
                    {
                        if (k == null) continue;
                        object v = k.GetValue("");
                        if (v is string && ((string)v).Trim().Length > 0)
                        {
                            string s = ((string)v).Trim();
                            if (s.StartsWith("\"", StringComparison.Ordinal))
                            {
                                int e = s.IndexOf('"', 1);
                                if (e > 1) s = s.Substring(1, e - 1);
                            }
                            return Environment.ExpandEnvironmentVariables(s);
                        }
                    }
                }
                catch (Exception) { }
            }
            return "";
        }

        private static string ClsidName(string clsid)
        {
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey("CLSID\\" + clsid))
                {
                    if (k == null) return "";
                    object v = k.GetValue("");
                    if (v is string) return (string)v;
                }
            }
            catch (Exception) { }
            return "";
        }

        private static bool SafeExists(string path)
        {
            try
            {
                if (path == null || path.Length == 0) return false;
                if (path.StartsWith(@"\??\", StringComparison.Ordinal)) path = path.Substring(4);
                return File.Exists(path) || Directory.Exists(path);
            }
            catch (Exception) { return false; }
        }

        private static bool IsUnder(string path, string dir)
        {
            if (path == null || dir == null) return false;
            return path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 是不是系统自己的组件。除了 Windows 目录，还有几个系统组件装在 Program Files 下
        /// （比如“Windows 照片查看器”的 PhotoViewer.dll），这些同样不能碰。
        /// </summary>
        private static bool IsSystemPath(string path)
        {
            if (path == null || path.Length == 0) return false;
            string s = path.Replace('/', '\\');
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (win.Length > 0 && IsUnder(s, win)) return true;

            string[] rel =
            {
                @"Windows Photo Viewer",
                @"Windows Defender",
                @"Windows Media Player",
                @"Windows Mail",
                @"Windows Sidebar",
                @"WindowsApps",
                @"Internet Explorer",
                @"Common Files\microsoft shared",
                @"Common Files\System"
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
            return false;
        }

        private static string VendorOf(string path)
        {
            try
            {
                string file = Path.GetFileName(path);
                string dir = Path.GetDirectoryName(path);
                if (dir == null) return file;
                string leaf = Path.GetFileName(dir);
                if (leaf == null || leaf.Length == 0) return file;
                if (leaf.EndsWith("32", StringComparison.Ordinal) || leaf.EndsWith("64", StringComparison.Ordinal)) return file;
                return file + "（" + leaf + "）";
            }
            catch (Exception) { return ""; }
        }

        /// <summary>这条键到底落在 HKCU 还是 HKLM：HKCU 下先有就是 HKCU。</summary>
        private static string HiveOf(string keyPath)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + keyPath))
                {
                    if (k != null) return "HKCU";
                }
            }
            catch (Exception) { }
            return "HKLM";
        }

        public static string BackupRoot()
        {
            string b = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"AGCleaner\ctxmenu-backup");
            return b;
        }

        /// <summary>删除选中的项：先导出 .reg 备份，再删键。返回处理成功的条数。</summary>
        public static int Execute(List<CtxItem> items, out List<string> log, out int errors)
        {
            log = new List<string>();
            errors = 0;
            int done = 0;
            if (items == null) return 0;

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string dir = Path.Combine(BackupRoot(), stamp);
            bool backupOk = true;
            try { Directory.CreateDirectory(dir); }
            catch (Exception ex)
            {
                backupOk = false;
                log.Add(Lang.T("备份目录建不了，先不动注册表：") + ex.Message);
            }
            if (!backupOk)
            {
                errors = items.Count;
                return 0;
            }

            for (int i = 0; i < items.Count; i++)
            {
                CtxItem it = items[i];
                try
                {
                    if (it.Hive == "FILE")
                    {
                        string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), it.Name + ".lnk");
                        if (File.Exists(f))
                        {
                            File.Delete(f);
                            log.Add(it.Name + Lang.T("（发送到）：已删除失效的快捷方式"));
                            done++;
                        }
                        else log.Add(it.Name + Lang.T("（发送到）：文件已经不在，跳过"));
                        continue;
                    }

                    // 一条菜单可能挂在几十个扩展名下，每一个位置都要备份并删掉
                    int total = it.AllPaths.Count > 0 ? it.AllPaths.Count : 1;
                    int okCount = 0;
                    int missCount = 0;
                    for (int j = 0; j < total; j++)
                    {
                        string full = total == it.AllPaths.Count ? it.AllPaths[j] : it.RegPath;
                        string hive;
                        string sub;
                        if (!SplitRegPath(full, out hive, out sub)) continue;

                        string regFile = Path.Combine(dir, (i + 1).ToString("00") + "-" + (j + 1).ToString("00") + "-" + SafeName(it.Name) + ".reg");
                        RunTool("reg.exe", "export \"" + full + "\" \"" + regFile + "\" /y");

                        RegistryKey root = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                        bool found = false;
                        using (RegistryKey k = root.OpenSubKey(sub))
                        {
                            if (k != null) found = true;
                        }
                        if (!found) { missCount++; continue; }
                        root.DeleteSubKeyTree(sub, false);
                        okCount++;
                    }

                    if (okCount > 0)
                    {
                        string where = it.AreaCount > 2 ? Lang.T(" 等 ") + it.AreaCount + Lang.T(" 处") : "";
                        log.Add(it.Name + "（" + it.Area + where + "）：已移除，共 " + okCount + Lang.T(" 个位置"));
                        done++;
                    }
                    else
                    {
                        log.Add(it.Name + Lang.T("：注册表项已经不在，跳过"));
                    }
                    if (missCount > 0) log.Add(Lang.T("　其中有 ") + missCount + Lang.T(" 个位置已经不存在，跳过"));
                }
                catch (Exception ex)
                {
                    errors++;
                    log.Add(it.Name + "：" + ex.Message);
                }
            }
            if (done > 0) log.Add(Lang.T("备份在这里，双击 .reg 就能还原：") + dir);
            return done;
        }

        /// <summary>把 "HKCU\Software\Classes\..." 拆成 hive 和相对路径。</summary>
        private static bool SplitRegPath(string full, out string hive, out string sub)
        {
            hive = "HKLM";
            sub = "";
            if (full == null) return false;
            const string cu = @"HKCU\Software\Classes\";
            const string lm = @"HKLM\Software\Classes\";
            if (full.StartsWith(cu, StringComparison.OrdinalIgnoreCase))
            {
                hive = "HKCU";
                sub = @"Software\Classes\" + full.Substring(cu.Length);
                return sub.Length > 18;
            }
            if (full.StartsWith(lm, StringComparison.OrdinalIgnoreCase))
            {
                hive = "HKLM";
                sub = @"Software\Classes\" + full.Substring(lm.Length);
                return sub.Length > 18;
            }
            return false;
        }

        private static string SafeName(string s)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length && i < 40; i++)
            {
                char c = s[i];
                if (c < 32) continue;
                char[] bad = { '\\', '/', ':', '*', '?', '"', '<', '>', '|', ' ', '\t' };
                bool skip = false;
                for (int j = 0; j < bad.Length; j++) { if (c == bad[j]) { skip = true; break; } }
                if (!skip) sb.Append(c);
            }
            if (sb.Length == 0) sb.Append("item");
            return sb.ToString();
        }

        private static void RunTool(string exe, string args)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(exe, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                using (Process p = Process.Start(si))
                {
                    if (p != null) p.WaitForExit(20000);
                }
            }
            catch (Exception) { }
        }
    }
}