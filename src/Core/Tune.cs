using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace AGCleaner.Core
{
    /// <summary>一条“零风险”系统调优：只改注册表开关或禁用某个上报用的计划任务，
    /// 不删任何文件、不动服务与驱动，随时可以恢复系统默认。</summary>
    public class TuneItem
    {
        public string Id = "";
        public string Name = "";
        public string Desc = "";
        public bool NeedAdmin = false;
        public bool Applied = false;
    }

    public static class Tune
    {
        private const string CDM = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
        private const string TASKS = @"Microsoft\Windows\Customer Experience Improvement Program\";

        private static readonly string[] CeipTasks = new string[]
        {
            @"Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
            @"Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
            @"Microsoft\Windows\Feedback\Siuf\DmClient"
        };

        public static List<TuneItem> Items()
        {
            List<TuneItem> list = new List<TuneItem>();

            // 这几项依赖 Win10/11 的“内容分发/推荐”机制；Win7/8 上既没有对应开关，也没有对应效果，直接不列
            if (Os.IsWin10OrNewer)
            {
                TuneItem tc = new TuneItem();
                tc.Id = "suggest";
                tc.Name = Lang.T("关闭推荐内容与建议应用");
                tc.Desc = Lang.T("关掉开始菜单和设置里推送的应用建议，并停止应用在后台被静默安装；随时可恢复");
                tc.Applied = ReadInt(Registry.CurrentUser, CDM, "SilentInstalledAppsEnabled", 1) == 0;
                list.Add(tc);

                TuneItem ai = new TuneItem();
                ai.Id = "adid";
                ai.Name = Lang.T("关闭应用广告标识");
                ai.Desc = Lang.T("不再向应用提供广告用的设备标识，不影响任何软件正常使用");
                ai.Applied = ReadInt(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 1) == 0;
                list.Add(ai);

                TuneItem sw = new TuneItem();
                sw.Id = "searchweb";
                sw.Name = Lang.T("关闭搜索框的网页建议");
                sw.Desc = Lang.T("本地搜索只查本机内容，不再向网络发请求；搜索本身照常可用");
                sw.Applied = ReadInt(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\Windows Search", "ConnectedSearchUseWeb", 1) == 0;
                list.Add(sw);
            }

            TuneItem ce = new TuneItem();
            ce.Id = "ceip";
            ce.Name = Lang.T("禁用体验改进上报任务");
            ce.Desc = Lang.T("只做数据上报的计划任务设为禁用，不删任务本身，随时可以改回");
            ce.Applied = CeipApplied();
            list.Add(ce);

            // 传递优化只在 Win10/11 存在
            if (Os.HasDeliveryOptimization)
            {
                TuneItem dou = new TuneItem();
                dou.Id = "doupload";
                dou.Name = Lang.T("停止向别人上传更新包");
                dou.Desc = Lang.T("传递优化只在本机复用，不再把更新包分发给外网和局域网其他电脑（需要管理员）");
                dou.NeedAdmin = true;
                dou.Applied = ReadInt(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\DeliveryOptimization\Config", "DODownloadMode", 3) == 1;
                list.Add(dou);
            }

            return list;
        }

        /// <summary>应用全部尚未生效的项，返回成功条数与失败条数。</summary>
        public static void ApplyAll(Action<string> log, out int ok, out int fail)
        {
            ok = 0; fail = 0;
            List<TuneItem> items = Items();
            for (int i = 0; i < items.Count; i++)
            {
                TuneItem t = items[i];
                if (t.Applied) { log(Lang.T("跳过（已是目标状态）：") + t.Name); ok++; continue; }
                if (t.NeedAdmin && !Native.IsAdmin()) { log(Lang.T("跳过（需要管理员）：") + t.Name); fail++; continue; }
                try
                {
                    if (Apply(t)) { ok++; log("✔ " + t.Name); }
                    else { fail++; log("✖ " + t.Name); }
                }
                catch (Exception ex) { fail++; log("✖ " + t.Name + " · " + ex.Message); }
            }
        }

        /// <summary>把全部项改回系统默认值（删掉我们写的开关 / 重新启用任务）。</summary>
        public static void RevertAll(Action<string> log, out int ok, out int fail)
        {
            ok = 0; fail = 0;
            try
            {
                DeleteValue(Registry.CurrentUser, CDM, "SilentInstalledAppsEnabled");
                DeleteValue(Registry.CurrentUser, CDM, "SubscribedContent-338388Enabled");
                DeleteValue(Registry.CurrentUser, CDM, "SubscribedContent-338389Enabled");
                DeleteValue(Registry.CurrentUser, CDM, "SubscribedContent-310093Enabled");
                DeleteValue(Registry.CurrentUser, CDM, "SystemPaneSuggestionsEnabled");
                ok++;
                log(Lang.T("已恢复：推荐内容与应用建议"));
            }
            catch (Exception ex) { fail++; log("✖ " + ex.Message); }

            try { DeleteValue(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled"); ok++; log(Lang.T("已恢复：广告标识")); }
            catch (Exception ex) { fail++; log("✖ " + ex.Message); }

            try { DeleteValue(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\Windows Search", "ConnectedSearchUseWeb"); ok++; log(Lang.T("已恢复：搜索网页建议")); }
            catch (Exception ex) { fail++; log("✖ " + ex.Message); }

            for (int i = 0; i < CeipTasks.Length; i++)
            {
                try { if (TaskState(CeipTasks[i]) == 0) continue; SetTask(CeipTasks[i], false); ok++; } catch (Exception ex) { fail++; log("✖ " + ex.Message); }
            }
            log(Lang.T("已恢复：体验改进上报任务"));

            if (Native.IsAdmin())
            {
                try { DeleteValue(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\DeliveryOptimization\Config", "DODownloadMode"); ok++; log(Lang.T("已恢复：传递优化上传")); }
                catch (Exception ex) { fail++; log("✖ " + ex.Message); }
            }
        }

        private static bool Apply(TuneItem t)
        {
            if (t.Id == "suggest")
            {
                WriteInt(Registry.CurrentUser, CDM, "SilentInstalledAppsEnabled", 0);
                WriteInt(Registry.CurrentUser, CDM, "SubscribedContent-338388Enabled", 0);
                WriteInt(Registry.CurrentUser, CDM, "SubscribedContent-338389Enabled", 0);
                WriteInt(Registry.CurrentUser, CDM, "SubscribedContent-310093Enabled", 0);
                WriteInt(Registry.CurrentUser, CDM, "SystemPaneSuggestionsEnabled", 0);
                return true;
            }
            if (t.Id == "adid") { WriteInt(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0); return true; }
            if (t.Id == "searchweb") { WriteInt(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\Windows Search", "ConnectedSearchUseWeb", 0); return true; }
            if (t.Id == "ceip")
            {
                int touched = 0;
                for (int i = 0; i < CeipTasks.Length; i++)
                {
                    if (TaskState(CeipTasks[i]) == 0) continue;   // 本机根本没有这个任务，跳过
                    SetTask(CeipTasks[i], true);
                    if (TaskState(CeipTasks[i]) != 2) throw new Exception(Lang.T("任务仍是启用状态：") + CeipTasks[i]);
                    touched++;
                }
                return true;   // 没有对应任务时也算完成
            }
            if (t.Id == "doupload") { WriteInt(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\DeliveryOptimization\Config", "DODownloadMode", 1); return true; }
            return false;
        }

        // ---------- 诊断：哪些东西在拖慢开机与日常响应 ----------

        /// <summary>返回若干条诊断结论，第一条是汇总数字。</summary>
        public static List<string> Diagnose()
        {
            List<string> lines = new List<string>();
            int startup = StartupCount();
            int svc = ThirdPartyAutoServices();
            int tasks = ThirdPartyTasks();
            int filters = FilterDrivers();
            double freeGb = 0, totalGb = 0;
            int freePct = 0;
            try
            {
                string sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                DriveInfo di = new DriveInfo(sys);
                totalGb = di.TotalSize / 1024.0 / 1024.0 / 1024.0;
                freeGb = di.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0;
                freePct = totalGb > 0 ? (int)(freeGb / totalGb * 100) : 0;
            }
            catch (Exception) { }

            lines.Add(Os.Class + Lang.T(" · 启动项 ") + startup + Lang.T(" 项 · 第三方自动服务 ") + svc + Lang.T(" 个 · 第三方计划任务 ") + tasks +
                Lang.T(" 个 · 文件过滤驱动 ") + filters + Lang.T(" 个 · 系统盘剩余 ") + freeGb.ToString("0.0") + " GB（" + freePct + "%）");
            if (Os.IsLegacy)
                lines.Add(Lang.T("当前是 ") + Os.Class + Lang.T("：传递优化、UWP 应用缓存、存储感知等 Win10/11 才有的项已自动跳过"));

            if (freePct > 0 && freePct < 10) lines.Add(Lang.T("系统盘剩余不足 10%，空间不够会让系统和软件都变慢，先清深度清理"));
            if (startup >= 20) lines.Add(Lang.T("启动项 ") + startup + Lang.T(" 项偏多，开机时同时启动的程序越多，进入桌面后越卡"));
            if (svc >= 8) lines.Add(Lang.T("第三方自动服务 ") + svc + Lang.T(" 个，多数属于更新器和托盘助手，可考虑改为手动"));
            if (tasks >= 10) lines.Add(Lang.T("第三方计划任务 ") + tasks + Lang.T(" 个，部分会定时唤醒磁盘"));
            if (filters >= 10) lines.Add(Lang.T("文件过滤驱动 ") + filters + Lang.T(" 个，每个都要拦截一次文件读写；杀软、同步盘、加密盘常装这类驱动，卸载不用的软件能明显减轻"));
            return lines;
        }

        private static int StartupCount()
        {
            int n = 0;
            n += CountValues(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run");
            n += CountValues(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce");
            n += CountValues(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
            n += CountValues(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce");
            n += CountValues(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run");
            try
            {
                string[] dirs = new string[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
                };
                for (int i = 0; i < dirs.Length; i++)
                {
                    if (dirs[i].Length == 0 || !Directory.Exists(dirs[i])) continue;
                    n += Directory.GetFiles(dirs[i], "*.lnk").Length;
                }
            }
            catch (Exception) { }
            return n;
        }

        private static int CountValues(RegistryKey root, string path)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(path))
                {
                    if (k == null) return 0;
                    return k.GetValueNames().Length;
                }
            }
            catch (Exception) { return 0; }
        }

        /// <summary>自动启动、但程序不在 Windows 目录里的服务：多为第三方更新器/托盘助手。</summary>
        private static int ThirdPartyAutoServices()
        {
            int n = 0;
            try
            {
                using (RegistryKey svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                {
                    if (svc == null) return 0;
                    string[] names = svc.GetSubKeyNames();
                    string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant();
                    for (int i = 0; i < names.Length; i++)
                    {
                        try
                        {
                            using (RegistryKey k = svc.OpenSubKey(names[i]))
                            {
                                if (k == null) continue;
                                object start = k.GetValue("Start");
                                if (start == null || Convert.ToInt32(start) != 2) continue;
                                object img = k.GetValue("ImagePath");
                                string ip = img == null ? "" : img.ToString().ToLowerInvariant();
                                if (ip.Length == 0) continue;
                                ip = Environment.ExpandEnvironmentVariables(ip).Replace("\"", "");
                                if (ip.Contains(win + "\\system32") || ip.Contains(win + "\\syswow64")) continue;
                                n++;
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
            return n;
        }

        /// <summary>不在 \Microsoft\Windows\ 下的计划任务：第三方软件装的。</summary>
        private static int ThirdPartyTasks()
        {
            int n = 0;
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks");
                n = CountTaskFiles(root, 0);
            }
            catch (Exception) { }
            return n;
        }

        private static int CountTaskFiles(string dir, int depth)
        {
            int n = 0;
            if (depth > 3) return 0;
            try
            {
                string[] subs = Directory.GetDirectories(dir);
                for (int i = 0; i < subs.Length; i++)
                {
                    string nm = Path.GetFileName(subs[i]);
                    if (depth == 0 && nm.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
                    n += 1 + CountTaskFiles(subs[i], depth + 1);
                }
            }
            catch (Exception) { }
            return n;
        }

        /// <summary>文件系统过滤驱动（杀软、同步盘、加密盘挂在这层），按组名认。</summary>
        private static int FilterDrivers()
        {
            int n = 0;
            try
            {
                using (RegistryKey svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                {
                    if (svc == null) return 0;
                    string[] names = svc.GetSubKeyNames();
                    for (int i = 0; i < names.Length; i++)
                    {
                        try
                        {
                            using (RegistryKey k = svc.OpenSubKey(names[i]))
                            {
                                if (k == null) continue;
                                object g = k.GetValue("Group");
                                if (g == null) continue;
                                string gs = g.ToString().ToLowerInvariant();
                                if (!gs.StartsWith("fsfilter")) continue;
                                object start = k.GetValue("Start");
                                int st = start == null ? 3 : Convert.ToInt32(start);
                                if (st <= 1) n++;
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
            return n;
        }

        // ---------- 注册表与计划任务的小工具 ----------

        private static int ReadInt(RegistryKey root, string path, string name, int def)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(path))
                {
                    if (k == null) return def;
                    object v = k.GetValue(name);
                    if (v == null) return def;
                    return Convert.ToInt32(v);
                }
            }
            catch (Exception) { return def; }
        }

        private static void WriteInt(RegistryKey root, string path, string name, int val)
        {
            using (RegistryKey k = root.CreateSubKey(path))
            {
                if (k == null) throw new Exception(Lang.T("无法写入注册表：") + path);
                k.SetValue(name, val, RegistryValueKind.DWord);
            }
        }

        private static void DeleteValue(RegistryKey root, string path, string name)
        {
            using (RegistryKey k = root.OpenSubKey(path, true))
            {
                if (k == null) return;
                k.DeleteValue(name, false);
            }
        }

        /// <summary>0=本机不存在 1=启用 2=禁用。</summary>
        private static int TaskState(string name)
        {
            string xml = TaskXml(name);
            if (xml.Length == 0) return 0;
            return xml.Contains("<Enabled>false</Enabled>") ? 2 : 1;
        }

        /// <summary>存在且全部已禁用，才算这条优化已经生效。</summary>
        private static bool CeipApplied()
        {
            int exist = 0;
            for (int i = 0; i < CeipTasks.Length; i++)
            {
                int st = TaskState(CeipTasks[i]);
                if (st == 0) continue;
                exist++;
                if (st != 2) return false;
            }
            return true;   // 本机一个都没有 = 没什么可禁的，不算未生效
        }

        /// <summary>直接问任务计划服务：32 位进程下 Tasks 目录会被重定向到 SysWOW64，读文件不可靠。</summary>
        private static string TaskXml(string name)
        {
            try
            {
                string sys = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                // 32 位程序访问 System32 会被重定向到 SysWOW64，用 Sysnative 别名拿到真正的 schtasks
                string dir = (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess) ? "Sysnative" : "System32";
                string exe = Path.Combine(sys, dir, "schtasks.exe");
                if (!File.Exists(exe)) exe = Path.Combine(sys, "SysWOW64", "schtasks.exe");
                ProcessStartInfo psi = new ProcessStartInfo(exe, "/Query /TN \"" + @"\" + name + "\" /XML");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string outp = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(8000);
                    return outp;
                }
            }
            catch (Exception) { return ""; }
        }

        private static void SetTask(string name, bool disable)
        {
            string tn = @"\" + name;
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe",
                "/Change /TN \"" + tn + "\" " + (disable ? "/Disable" : "/Enable"));
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                p.WaitForExit(15000);
                if (p.ExitCode != 0) throw new Exception(Lang.T("计划任务修改失败：") + name);
            }
        }
    }
}
