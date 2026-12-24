using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace AGCleaner.Core
{
    /// <summary>
    /// 注册表里“东西已经不在了、登记项还留着”的那一类残留。
    ///
    /// 孤儿目录、无效卸载项这些老规则只能看见明面上的卸载登记；
    /// 流氓软件真正难清的是另一批位置：浏览器插件（BHO）、资源管理器图标覆盖、
    /// App Paths、调试劫持（IFEO）、共享 DLL 计数。它们不占空间，但会让“已卸载”的软件
    /// 继续出现在右键菜单、浏览器工具栏、进程劫持列表里，也是杀软互相报“检测到对方”的来源之一。
    ///
    /// 判据统一成一条：登记项指向的文件已经不存在。文件还在的一律不列，避免误删。
    /// </summary>
    public static class RegClean
    {
        private const int MaxItems = 200;

        public static OrphanGroup Scan(Action<string> report)
        {
            OrphanGroup g = new OrphanGroup();
            g.Id = "regleft";
            g.Name = Lang.T("浏览器插件与外壳扩展残留");
            g.Desc = Lang.T("浏览器插件、图标覆盖、App Paths、调试劫持、共享 DLL 计数里指向已不存在文件的登记项；只删这些登记项，不动任何文件");
            if (report != null) report(Lang.T("扫描浏览器插件与外壳扩展残留..."));

            ScanBho(g);
            ScanOverlay(g);
            ScanAppPaths(g);
            ScanIfeo(g);
            ScanSharedDlls(g);
            ScanDeadServices(g);
            return g;
        }

        private static void Add(OrphanGroup g, string hive, string keyPath, string valueName, string target, string name, string detail, bool weak)
        {
            if (g.Items.Count >= MaxItems) return;
            for (int i = 0; i < g.Items.Count; i++)
            {
                OrphanItem o = g.Items[i];
                if (o.Hive == hive && o.KeyPath == keyPath && o.ValueName == valueName) return;
            }
            OrphanItem it = new OrphanItem();
            it.GroupId = g.Id;
            it.Kind = valueName.Length == 0 ? "reg" : "regval";
            it.Hive = hive;
            it.KeyPath = keyPath;
            it.ValueName = valueName;
            it.Target = target;
            it.Name = name;
            it.Detail = detail;
            it.Weak = weak;
            g.Items.Add(it);
        }

        // ---------- 浏览器插件（BHO） ----------

        private static void ScanBho(OrphanGroup g)
        {
            string sub = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Browser Helper Objects";
            ScanBhoIn(g, RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM", sub);
            ScanBhoIn(g, RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM", sub);
            ScanBhoIn(g, RegistryHive.CurrentUser, RegistryView.Default, "HKCU", sub);
        }

        private static void ScanBhoIn(OrphanGroup g, RegistryHive hive, RegistryView view, string hiveName, string sub)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey root = baseKey.OpenSubKey(sub))
                {
                    if (root == null) return;
                    string[] names = root.GetSubKeyNames();
                    for (int i = 0; i < names.Length; i++)
                    {
                        string id = names[i];
                        if (id.Length < 10) continue;
                        string dll = ClsidDll(id);
                        if (dll == null) continue;        // 查不到就当它是正常的，不动
                        if (File.Exists(dll)) continue;    // 文件还在 = 插件还在用
                        Add(g, hiveName, sub + "\\" + id, "", id, Lang.T("浏览器插件 ") + id,
                            Lang.T("插件文件已不存在：") + dll, false);
                    }
                }
            }
            catch (Exception) { }
        }

        /// <summary>顺着 CLSID 找 InprocServer32 的 DLL 路径；找不到返回 null。</summary>
        private static string ClsidDll(string id)
        {
            string[] roots = new string[]
            {
                @"SOFTWARE\Classes\CLSID\" + id + @"\InprocServer32",
                @"SOFTWARE\WOW6432Node\Classes\CLSID\" + id + @"\InprocServer32"
            };
            for (int i = 0; i < roots.Length; i++)
            {
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(roots[i]))
                    {
                        if (k != null)
                        {
                            string v = k.GetValue("") as string;
                            if (v != null && v.Trim().Length > 0) return Expand(v);
                        }
                    }
                }
                catch (Exception) { }
            }
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Classes\CLSID\" + id + @"\InprocServer32"))
                {
                    if (k != null)
                    {
                        string v = k.GetValue("") as string;
                        if (v != null && v.Trim().Length > 0) return Expand(v);
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        // ---------- 资源管理器图标覆盖 ----------

        private static void ScanOverlay(OrphanGroup g)
        {
            string sub = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers";
            ScanOverlayIn(g, RegistryView.Registry64, sub);
            ScanOverlayIn(g, RegistryView.Registry32, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers");
        }

        private static void ScanOverlayIn(OrphanGroup g, RegistryView view, string sub)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey root = baseKey.OpenSubKey(sub))
                {
                    if (root == null) return;
                    string[] names = root.GetSubKeyNames();
                    for (int i = 0; i < names.Length; i++)
                    {
                        string id = null;
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(names[i]))
                            {
                                if (k != null) id = k.GetValue("") as string;
                            }
                        }
                        catch (Exception) { }
                        if (id == null || id.Trim().Length < 10) continue;
                        string dll = ClsidDll(id.Trim());
                        if (dll == null || File.Exists(dll)) continue;
                        Add(g, "HKLM", sub + "\\" + names[i], "", names[i].Trim(),
                            Lang.T("图标覆盖 ") + names[i].Trim(),
                            Lang.T("覆盖图标程序已不存在：") + dll, false);
                    }
                }
            }
            catch (Exception) { }
        }

        // ---------- App Paths ----------

        private static void ScanAppPaths(OrphanGroup g)
        {
            string[] subs = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths"
            };
            for (int s = 0; s < subs.Length; s++)
            {
                try
                {
                    using (RegistryKey root = Registry.LocalMachine.OpenSubKey(subs[s]))
                    {
                        if (root == null) continue;
                        string[] names = root.GetSubKeyNames();
                        for (int i = 0; i < names.Length; i++)
                        {
                            string exe = null;
                            try
                            {
                                using (RegistryKey k = root.OpenSubKey(names[i]))
                                {
                                    if (k != null) exe = k.GetValue("") as string;
                                }
                            }
                            catch (Exception) { }
                            if (exe == null) continue;
                            string p = Extract(exe, new string[] { ".exe" });
                            if (p == null || File.Exists(p)) continue;
                            Add(g, "HKLM", subs[s] + "\\" + names[i], "", names[i],
                                Lang.T("App Paths ") + names[i],
                                Lang.T("登记的程序已不存在：") + p, false);
                        }
                    }
                }
                catch (Exception) { }
            }
        }

        // ---------- 调试劫持（IFEO） ----------

        private static void ScanIfeo(OrphanGroup g)
        {
            string sub = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
            try
            {
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(sub))
                {
                    if (root == null) return;
                    string[] names = root.GetSubKeyNames();
                    for (int i = 0; i < names.Length; i++)
                    {
                        string dbg = null;
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(names[i]))
                            {
                                if (k != null) dbg = k.GetValue("Debugger") as string;
                            }
                        }
                        catch (Exception) { }
                        if (dbg == null || dbg.Trim().Length == 0) continue;
                        string p = Extract(dbg, new string[] { ".exe" });
                        if (p == null || File.Exists(p)) continue;
                        Add(g, "HKLM", sub + "\\" + names[i], "Debugger", names[i],
                            Lang.T("调试劫持 ") + names[i],
                            Lang.T("劫持程序已不存在：") + p, true);
                    }
                }
            }
            catch (Exception) { }
        }

        // ---------- 共享 DLL 引用计数 ----------

        private static void ScanSharedDlls(OrphanGroup g)
        {
            string[] subs = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs"
            };
            for (int s = 0; s < subs.Length; s++)
            {
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(subs[s]))
                    {
                        if (k == null) continue;
                        string[] names = k.GetValueNames();
                        int seen = 0;
                        for (int i = 0; i < names.Length && seen < 60; i++)
                        {
                            string file = names[i];
                            if (file == null || file.Length < 4) continue;
                            string p = Expand(file);
                            if (p == null || p.Length < 4) continue;
                            if (File.Exists(p)) continue;
                            // 系统目录里的运行库/组件登记不动：文件缺失属于系统组件损坏，应走修复安装，
                            // 把它的登记删掉只会让系统更乱（VC++ 运行库这类曾被当成“失效计数”清掉）
                            if (IsSystemComponent(p)) continue;
                            seen++;
                            Add(g, "HKLM", subs[s], file, file,
                                Lang.T("共享 DLL 计数 ") + Path.GetFileName(p),
                                Lang.T("登记的文件已不存在：") + p, true);
                        }
                    }
                }
                catch (Exception) { }
            }
        }

        /// <summary>路径是否落在系统组件目录（System32、SysWOW64、WinSxS、Installer）。</summary>
        private static bool IsSystemComponent(string path)
        {
            if (path == null) return false;
            string p = path.ToLowerInvariant().Replace('/', '\\');
            if (p.IndexOf("\\windows\\system32\\") >= 0) return true;
            if (p.IndexOf("\\windows\\syswow64\\") >= 0) return true;
            if (p.IndexOf("\\windows\\winsxs\\") >= 0) return true;
            if (p.IndexOf("\\windows\\installer\\") >= 0) return true;
            return false;
        }

        // ---------- 指向已不存在程序的服务 ----------

        private static void ScanDeadServices(OrphanGroup g)
        {
            string sub = @"SYSTEM\CurrentControlSet\Services";
            try
            {
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(sub))
                {
                    if (root == null) return;
                    string[] names = root.GetSubKeyNames();
                    int seen = 0;
                    for (int i = 0; i < names.Length && seen < 40; i++)
                    {
                        string img = null;
                        int type = -1, start = -1;
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(names[i]))
                            {
                                if (k == null) continue;
                                img = k.GetValue("ImagePath") as string;
                                object t = k.GetValue("Type");
                                object st = k.GetValue("Start");
                                if (t != null) type = Convert.ToInt32(t);
                                if (st != null) start = Convert.ToInt32(st);
                            }
                        }
                        catch (Exception) { continue; }
                        if (img == null || img.Trim().Length == 0) continue;
                        // 只看普通服务（0x10 / 0x20），引导与系统启动驱动（Start 0/1）一律不碰
                        if (type != 0x10 && type != 0x20 && type != 0x110) continue;
                        if (start == 0 || start == 1) continue;
                        string p = Extract(img, new string[] { ".exe", ".sys" });
                        if (p == null || File.Exists(p)) continue;
                        seen++;
                        Add(g, "HKLM", sub + "\\" + names[i], "", names[i],
                            Lang.T("失效服务 ") + names[i],
                            Lang.T("服务程序已不存在：") + p + Lang.T("（删除后服务列表里不再有它）"), true);
                    }
                }
            }
            catch (Exception) { }
        }

        // ---------- 工具 ----------

        private static string Expand(string raw)
        {
            try
            {
                string s = Environment.ExpandEnvironmentVariables(raw.Trim());
                return s.Trim();
            }
            catch (Exception) { return raw; }
        }

        /// <summary>从注册表值里摘出文件路径：去引号、去参数、去环境变量；拿不到就返回 null。</summary>
        private static string Extract(string raw, string[] exts)
        {
            if (raw == null) return null;
            string s = raw.Trim();
            if (s.Length == 0 || s.Length > 500) return null;
            if (s.StartsWith("\\??\\")) s = s.Substring(4);
            else if (s.StartsWith("\\SystemRoot\\"))
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                s = Path.Combine(win, s.Substring("\\SystemRoot\\".Length));
            }
            try { s = Environment.ExpandEnvironmentVariables(s); } catch (Exception) { }
            if (s.StartsWith("\""))
            {
                int q = s.IndexOf('"', 1);
                if (q > 1) s = s.Substring(1, q - 1);
                else s = s.Substring(1);
            }
            else
            {
                int best = -1;
                for (int i = 0; i < exts.Length; i++)
                {
                    int at = s.IndexOf(exts[i], StringComparison.OrdinalIgnoreCase);
                    if (at > 0)
                    {
                        int end = at + exts[i].Length;
                        if (end > best) best = end;
                    }
                }
                if (best > 0) s = s.Substring(0, best);
            }
            s = s.Replace('/', '\\').Trim();
            if (s.Length < 4) return null;
            // 没有盘符的（比如 \SystemRoot 或裸文件名）不做判断，宁可漏也不误删
            if (s.Length < 2 || s[1] != ':') return null;
            return s;
        }
    }
}