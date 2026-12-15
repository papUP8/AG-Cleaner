using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;

namespace AGCleaner.Core
{
    /// <summary>一条可优化的后台项：系统服务或常驻更新进程。</summary>
    public class ProcItem
    {
        public string Key = "";        // 服务名 / 进程名
        public string Name = "";       // 显示名
        public string Desc = "";       // 做什么的
        public string Group = "";      // upd / hw / game / third
        public int Start = -1;         // 当前启动类型：2 自动 3 手动 4 禁用
        public bool Running = false;
        public bool Found = false;     // 本机是否存在
        public string Suggest = "";    // manual / disabled / keep
        public string Why = "";        // 建议理由
        public string Risk = "low";
        public bool Checked = false;
        public bool AdminNeeded = true;
        public string Extra = "";
    }

    /// <summary>改之前的原始状态，用来一键还原。</summary>
    public class ProcBackup
    {
        public string Key = "";
        public int Start = -1;
        public bool Running = false;
        public string When = "";
    }

    public static class ProcClean
    {
        public const string GUpd = "upd";
        public const string GHw = "hw";
        public const string GGame = "game";
        public const string GThird = "third";

        private const string SVCKEY = @"SYSTEM\CurrentControlSet\Services\";

        /// <summary>无论如何都不碰的服务：停掉它们会直接让系统失去响应或断网断电管理。</summary>
        private static readonly string[] NeverTouch = new string[]
        {
            "RpcSs", "DcomLaunch", "RpcEptMapper", "PlugPlay", "Power", "EventLog", "Schedule",
            "Winmgmt", "ProfSvc", "UserManager", "StateRepository", "SystemEventsBroker",
            "BrokerInfrastructure", "CoreMessagingRegistrar", "gpsvc", "SamSs", "LanmanServer",
            "LanmanWorkstation", "Dhcp", "Dnscache", "NlaSvc", "netprofm", "Audiosrv",
            "AudioEndpointBuilder", "CryptSvc", "TrustedInstaller", "msiserver", "Themes",
            "SecurityHealthService", "WinDefend", "WdNisSvc", "Sense", "MpsSvc", "BFE",
            "KeyIso", "LsaSrv", "Nsi", "Tcpip", "NetBT", "iphlpsvc", "WinHttpAutoProxySvc",
            "Wcmsvc", "SENS", "wuauserv_backup_guard", "WinRM", "TermService", "SystemEventsBroker"
        };

        public static bool IsProtected(string key)
        {
            for (int i = 0; i < NeverTouch.Length; i++)
                if (string.Equals(NeverTouch[i], key, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ---------------- 硬件探测 ----------------

        public class HwInfo
        {
            public bool Wifi = true;
            public bool Bluetooth = true;
            public bool Printer = true;
            public bool Touch = true;
            public bool Fingerprint = true;
            public bool Sensor = true;
            public bool Nfc = true;
            public bool AnyProbed = false;
        }

        /// <summary>用设备枚举判断本机到底有没有这类硬件；拿不到结果时一律按“有”处理，不给建议。</summary>
        public static HwInfo Probe()
        {
            HwInfo h = new HwInfo();
            bool ok = false;
            try
            {
                h.Bluetooth = PnpExists("Bluetooth");
                h.Touch = PnpExists("touch screen") || PnpExists("Touch Screen") || PnpExists("触摸屏");
                h.Fingerprint = PnpExists("Fingerprint") || PnpExists("指纹");
                h.Sensor = PnpExists("Sensor") || PnpExists("传感器");
                h.Nfc = PnpExists("NFC") || PnpExists("Near Field");
                h.Wifi = WifiExists();
                h.Printer = PrinterExists();
                ok = true;
            }
            catch (Exception) { ok = false; }
            h.AnyProbed = ok;
            return h;
        }

        private static bool PnpExists(string word)
        {
            try
            {
                using (System.Management.ManagementObjectSearcher q =
                    new System.Management.ManagementObjectSearcher(
                        "SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%" + word.Replace("'", "''") + "%'"))
                {
                    foreach (System.Management.ManagementObject o in q.Get())
                    {
                        object n = o["Name"];
                        if (n != null && n.ToString().Length > 0) return true;
                    }
                }
            }
            catch (Exception) { }
            return false;
        }

        private static bool WifiExists()
        {
            try
            {
                using (System.Management.ManagementObjectSearcher q =
                    new System.Management.ManagementObjectSearcher(
                        "SELECT Name, NetConnectionID FROM Win32_NetworkAdapter WHERE PhysicalAdapter=TRUE"))
                {
                    foreach (System.Management.ManagementObject o in q.Get())
                    {
                        object n = o["Name"];
                        if (n == null) continue;
                        string s = n.ToString().ToLowerInvariant();
                        if (s.Contains("wireless") || s.Contains("wi-fi") || s.Contains("wifi") ||
                            s.Contains("wlan") || s.Contains("802.11") || s.Contains("无线")) return true;
                    }
                }
            }
            catch (Exception) { }
            return false;
        }

        private static bool PrinterExists()
        {
            try
            {
                using (System.Management.ManagementObjectSearcher q =
                    new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_Printer WHERE Local=TRUE"))
                {
                    foreach (System.Management.ManagementObject o in q.Get())
                    {
                        object n = o["Name"];
                        if (n == null) continue;
                        string s = n.ToString().ToLowerInvariant();
                        if (s.Contains("microsoft print to pdf") || s.Contains("microsoft xps") ||
                            s.Contains("onenote") || s.Contains("fax") || s.Contains("send to")) continue;
                        return true;
                    }
                }
            }
            catch (Exception) { }
            return false;
        }

        // ---------------- 扫描 ----------------

        private class Spec
        {
            public string Key;
            public string Name;
            public string Desc;
            public string Group;
            public string Suggest;
            public string Risk;
        }

        private static Spec S(string key, string name, string desc, string group, string suggest, string risk)
        {
            Spec s = new Spec();
            s.Key = key; s.Name = name; s.Desc = desc; s.Group = group; s.Suggest = suggest; s.Risk = risk;
            return s;
        }

        private static List<Spec> Specs()
        {
            List<Spec> l = new List<Spec>();

            // 系统更新与遥测
            l.Add(S("wuauserv", "Windows Update", "自动下载并安装系统更新", GUpd, "manual", "medium"));
            l.Add(S("bits", "后台智能传输", "为更新与商店下载在后台传文件", GUpd, "manual", "medium"));
            l.Add(S("dosvc", "传递优化", "在局域网和互联网上分发更新包", GUpd, "manual", "medium"));
            l.Add(S("DiagTrack", "连接用户体验和遥测", "持续收集并上报使用数据", GUpd, "disabled", "low"));
            l.Add(S("dmwappushservice", "WAP 推送消息路由", "配合遥测的推送通道，普通电脑用不上", GUpd, "disabled", "low"));
            l.Add(S("WerSvc", "Windows 错误报告", "程序崩溃时收集转储并上报", GUpd, "manual", "low"));

            // 硬件相关
            l.Add(S("WlanSvc", "WLAN 自动配置", "管理无线网卡与无线网络连接", GHw, "manual", "medium"));
            l.Add(S("bthserv", "蓝牙支持服务", "管理蓝牙设备配对与连接", GHw, "disabled", "low"));
            l.Add(S("BTAGService", "蓝牙音频网关", "把音频转发到蓝牙耳机音箱", GHw, "disabled", "low"));
            l.Add(S("BthAvctpSvc", "蓝牙 AVCTP", "蓝牙音频控制的辅助服务", GHw, "manual", "low"));
            l.Add(S("Spooler", "打印队列", "管理打印任务，没有打印机就白占内存", GHw, "manual", "medium"));
            l.Add(S("Fax", "传真", "收发传真，现代电脑基本不用", GHw, "disabled", "low"));
            l.Add(S("TabletInputService", "触摸键盘与手写", "触摸屏和手写笔的输入面板", GHw, "manual", "low"));
            l.Add(S("WbioSrvc", "生物识别", "指纹与面部识别的统一入口", GHw, "manual", "medium"));
            l.Add(S("SensorService", "传感器服务", "管理重力感应、光线感应等传感器", GHw, "manual", "low"));
            l.Add(S("SensorSvc", "传感器数据服务", "为应用提供传感器读数", GHw, "manual", "low"));
            l.Add(S("SEMgrSvc", "NFC 与安全元件", "手机贴近感应、公交卡这类功能", GHw, "manual", "low"));

            // 游戏与 Xbox
            l.Add(S("XblAuthManager", "Xbox 身份验证", "登录 Xbox 账号时使用", GGame, "manual", "low"));
            l.Add(S("XblGameSave", "Xbox 游戏存档同步", "在云端同步游戏存档", GGame, "manual", "low"));
            l.Add(S("XboxGipSvc", "Xbox 配件管理", "连接 Xbox 手柄等配件", GGame, "manual", "low"));
            l.Add(S("XboxNetApiSvc", "Xbox 网络服务", "Xbox 联机对战与网络功能", GGame, "manual", "low"));
            l.Add(S("GamingServices", "游戏服务", "微软商店游戏的安装与启动支持", GGame, "manual", "low"));

            return l;
        }

        public static List<ProcItem> Scan(Action<string> report)
        {
            List<ProcItem> list = new List<ProcItem>();
            if (report != null) report(Lang.T("正在检查本机硬件..."));
            HwInfo hw = Probe();

            if (report != null) report(Lang.T("正在读取服务状态..."));
            List<Spec> specs = Specs();
            for (int i = 0; i < specs.Count; i++)
            {
                Spec sp = specs[i];
                ProcItem it = new ProcItem();
                it.Key = sp.Key;
                it.Name = Lang.T(sp.Name);
                it.Desc = Lang.T(sp.Desc);
                it.Group = sp.Group;
                it.Suggest = sp.Suggest;
                it.Risk = sp.Risk;
                it.Found = ServiceExists(sp.Key);
                if (!it.Found) continue;
                it.Start = ReadStart(sp.Key);
                it.Running = IsRunning(sp.Key);
                it.Extra = StartText(it.Start);
                CaseHw(it, hw);
                list.Add(it);
            }

            if (report != null) report(Lang.T("正在查找第三方更新器..."));
            List<ProcItem> third = FindThirdParty();
            for (int i = 0; i < third.Count; i++) list.Add(third[i]);

            return list;
        }

        /// <summary>按硬件有无给硬件类服务定建议：本机没有对应硬件才建议关。</summary>
        private static void CaseHw(ProcItem it, HwInfo hw)
        {
            if (it.Group != GHw) return;
            bool has = true;
            string what = "";
            switch (it.Key)
            {
                case "WlanSvc": has = hw.Wifi; what = Lang.T("无线网卡"); break;
                case "bthserv":
                case "BTAGService":
                case "BthAvctpSvc": has = hw.Bluetooth; what = Lang.T("蓝牙适配器"); break;
                case "Spooler":
                case "Fax": has = hw.Printer; what = Lang.T("打印机"); break;
                case "TabletInputService": has = hw.Touch; what = Lang.T("触摸屏"); break;
                case "WbioSrvc": has = hw.Fingerprint; what = Lang.T("指纹或人脸设备"); break;
                case "SensorService":
                case "SensorSvc": has = hw.Sensor; what = Lang.T("传感器"); break;
                case "SEMgrSvc": has = hw.Nfc; what = Lang.T("NFC 设备"); break;
            }
            if (!hw.AnyProbed)
            {
                it.Suggest = "keep";
                it.Why = Lang.T("没能读到设备信息，不建议改动这一项");
                it.Risk = "medium";
                return;
            }
            if (has)
            {
                it.Suggest = "keep";
                it.Why = Lang.T("检测到本机有") + what + Lang.T("，关了会影响正常使用");
                it.Risk = "high";
            }
            else
            {
                it.Suggest = "manual";
                it.Why = Lang.T("没有检测到") + what + Lang.T("，这一项平时不会用到");
                it.Risk = "low";
            }
        }

        /// <summary>第三方更新器：只认名字里带更新/升级/助手，且程序不在系统目录里的服务。</summary>
        private static List<ProcItem> FindThirdParty()
        {
            List<ProcItem> l = new List<ProcItem>();
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY))
                {
                    if (k == null) return l;
                    string[] names = k.GetSubKeyNames();
                    for (int i = 0; i < names.Length; i++)
                    {
                        string n = names[i];
                        try
                        {
                            using (RegistryKey s = k.OpenSubKey(n))
                            {
                                if (s == null) continue;
                                object img = s.GetValue("ImagePath");
                                if (img == null) continue;
                                string path = Expand(img.ToString());
                                if (path.Length == 0) continue;
                                string low = path.ToLowerInvariant();
                                // 系统自带的一律不管：WinSxS、System32、SysWOW64
                                if (low.Contains("\\windows\\system32\\") || low.Contains("\\windows\\syswow64\\") ||
                                    low.Contains("\\windows\\winsxs\\")) continue;
                                if (!LooksLikeUpdater(n, s.GetValue("DisplayName"))) continue;
                                ProcItem it = new ProcItem();
                                it.Key = n;
                                it.Name = n;
                                object dn = s.GetValue("DisplayName");
                                if (dn != null && dn.ToString().Trim().Length > 0) it.Name = dn.ToString().Trim();
                                it.Desc = Lang.T("随系统启动的第三方更新程序") + " · " + ShortPath(path);
                                it.Group = GThird;
                                it.Found = true;
                                it.Start = ReadStart(n);
                                it.Running = IsRunning(n);
                                it.Extra = StartText(it.Start);
                                it.Suggest = "manual";
                                it.Why = Lang.T("只在软件升级时才有用，平时可以按需启动");
                                it.Risk = "low";
                                l.Add(it);
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
            return l;
        }

        private static bool LooksLikeUpdater(string key, object display)
        {
            string s = (key + " " + (display == null ? "" : display.ToString())).ToLowerInvariant();
            string[] words = new string[] { "update", "updater", "upgrade", "upgrader", "更新", "升级", "助手", "update service" };
            for (int i = 0; i < words.Length; i++) if (s.Contains(words[i])) return true;
            return false;
        }

        private static string ShortPath(string p)
        {
            string s = p.Trim().Trim('"');
            if (s.Length > 64) s = s.Substring(0, 61) + "...";
            return s;
        }

        private static string Expand(string raw)
        {
            string s = raw.Trim();
            if (s.StartsWith("\""))
            {
                int e = s.IndexOf('"', 1);
                if (e > 1) return Environment.ExpandEnvironmentVariables(s.Substring(1, e - 1));
            }
            int sp = s.IndexOf(' ');
            if (sp > 0 && s.Substring(0, sp).Length > 3 && !s.Substring(0, 3).Contains("\\SystemRoot"))
            {
                // 无引号但带参数：把第一个空格前当路径
                string head = s.Substring(0, sp);
                if (File.Exists(Environment.ExpandEnvironmentVariables(head))) return Environment.ExpandEnvironmentVariables(head);
            }
            s = Environment.ExpandEnvironmentVariables(s);
            if (s.StartsWith("\\??\\")) s = s.Substring(4);
            return s;
        }

        private static bool ServiceExists(string key)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY + key)) return k != null;
            }
            catch (Exception) { return false; }
        }

        public static int ReadStart(string key)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY + key))
                {
                    if (k == null) return -1;
                    object v = k.GetValue("Start");
                    if (v == null) return -1;
                    return Convert.ToInt32(v);
                }
            }
            catch (Exception) { return -1; }
        }

        public static bool IsRunning(string key)
        {
            try
            {
                using (ServiceController sc = new ServiceController(key))
                {
                    return sc.Status == ServiceControllerStatus.Running ||
                           sc.Status == ServiceControllerStatus.StartPending;
                }
            }
            catch (Exception) { return false; }
        }

        public static string StartText(int start)
        {
            if (start == 0) return Lang.T("系统引导");
            if (start == 1) return Lang.T("系统启动");
            if (start == 2) return Lang.T("自动");
            if (start == 3) return Lang.T("手动");
            if (start == 4) return Lang.T("已禁用");
            return Lang.T("未知");
        }

        // ---------------- 执行 ----------------

        public static string BackupFile
        {
            get
            {
                try { return Path.Combine(Store.RootDir, "service-backup.txt"); }
                catch (Exception) { return ""; }
            }
        }

        /// <summary>改一个服务：先记原值，再改启动类型，需要时停止。</summary>
        public static bool Apply(ProcItem it, out string msg)
        {
            msg = "";
            if (IsProtected(it.Key)) { msg = Lang.T("系统核心服务，已跳过"); return false; }
            if (!Native.IsAdmin()) { msg = Lang.T("需要以管理员身份运行"); return false; }
            int old = ReadStart(it.Key);
            bool wasRunning = IsRunning(it.Key);
            SaveBackup(it.Key, old, wasRunning);
            int target = it.Suggest == "disabled" ? 4 : 3;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY + it.Key, true))
                {
                    if (k == null) { msg = Lang.T("服务不存在"); return false; }
                    k.SetValue("Start", target, RegistryValueKind.DWord);
                }
            }
            catch (Exception ex) { msg = Lang.T("写入失败：") + ex.Message; return false; }

            if (wasRunning)
            {
                try
                {
                    using (ServiceController sc = new ServiceController(it.Key))
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                    }
                }
                catch (Exception) { msg = Lang.T("已改为") + StartText(target) + Lang.T("，正在运行的部分重启后生效"); }
            }
            it.Start = target;
            it.Running = IsRunning(it.Key);
            it.Extra = StartText(target);
            OpLog.Write("service", it.Name, 0);
            if (msg.Length == 0) msg = Lang.T("已改为") + StartText(target);
            return true;
        }

        private static void SaveBackup(string key, int start, bool running)
        {
            string f = BackupFile;
            if (f == null || f.Length == 0) return;
            try
            {
                string line = key + "\t" + start + "\t" + (running ? 1 : 0) + "\t" +
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n";
                File.AppendAllText(f, line, Encoding.UTF8);
            }
            catch (Exception) { }
        }

        public static List<ProcBackup> LoadBackup()
        {
            List<ProcBackup> l = new List<ProcBackup>();
            string f = BackupFile;
            if (f == null || f.Length == 0 || !File.Exists(f)) return l;
            try
            {
                string[] lines = File.ReadAllLines(f, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string s = lines[i].Trim();
                    if (s.Length == 0) continue;
                    string[] p = s.Split('\t');
                    if (p.Length < 3) continue;
                    ProcBackup b = new ProcBackup();
                    b.Key = p[0];
                    try { b.Start = int.Parse(p[1]); } catch (Exception) { b.Start = -1; }
                    b.Running = p[2] == "1";
                    if (p.Length > 3) b.When = p[3];
                    l.Add(b);
                }
            }
            catch (Exception) { }
            return l;
        }

        /// <summary>把备份里的服务恢复成原来的启动类型；成功还原的从备份里去掉。</summary>
        public static int Restore(Action<string> log, out int fail)
        {
            fail = 0;
            List<ProcBackup> l = LoadBackup();
            if (l.Count == 0)
            {
                if (log != null) log(Lang.T("没有找到可还原的记录"));
                return 0;
            }
            if (!Native.IsAdmin())
            {
                if (log != null) log(Lang.T("需要以管理员身份运行"));
                fail = l.Count;
                return 0;
            }
            int ok = 0;
            StringBuilder rest = new StringBuilder();
            List<string> seen = new List<string>();
            for (int i = 0; i < l.Count; i++)
            {
                ProcBackup b = l[i];
                if (seen.Contains(b.Key)) { seen.Remove(b.Key); }
                seen.Add(b.Key);
            }
            // 同一个服务改过多次，按最后一次记录的原值还原
            for (int i = 0; i < seen.Count; i++)
            {
                string key = seen[i];
                ProcBackup last = null;
                for (int j = 0; j < l.Count; j++) if (l[j].Key == key) last = l[j];
                if (last == null || last.Start < 0) continue;
                if (IsProtected(key)) continue;
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY + key, true))
                    {
                        if (k == null) { fail++; continue; }
                        k.SetValue("Start", last.Start, RegistryValueKind.DWord);
                    }
                    ok++;
                    if (log != null) log("✔ " + key + Lang.T(" 已还原为 ") + StartText(last.Start));
                }
                catch (Exception ex)
                {
                    fail++;
                    if (log != null) log("✖ " + key + " · " + ex.Message);
                }
            }
            if (ok > 0)
            {
                try { File.Delete(BackupFile); } catch (Exception) { }
            }
            return ok;
        }

        /// <summary>结束第三方更新器的常驻进程（不碰系统进程）。</summary>
        public static int KillProcesses(List<ProcItem> items, Action<string> log)
        {
            int n = 0;
            for (int i = 0; i < items.Count; i++)
            {
                ProcItem it = items[i];
                if (it.Group != GThird) continue;
                try
                {
                    Process[] ps = Process.GetProcesses();
                    for (int j = 0; j < ps.Length; j++)
                    {
                        Process p = ps[j];
                        try
                        {
                            if (p.Id <= 4) continue;
                            string pn = p.ProcessName.ToLowerInvariant();
                            string key = it.Key.ToLowerInvariant().Replace(" ", "");
                            if (pn.Length == 0) continue;
                            if (!key.Contains(pn) && !pn.Contains(key)) continue;
                            p.Kill();
                            n++;
                            if (log != null) log(Lang.T("已结束进程：") + p.ProcessName);
                        }
                        catch (Exception) { }
                        finally { try { p.Dispose(); } catch (Exception) { } }
                    }
                }
                catch (Exception) { }
            }
            return n;
        }

        /// <summary>把扫描结果写成文本，供命令行自检使用。</summary>
        public static string Dump(List<ProcItem> list)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("groups\titems");
            for (int i = 0; i < list.Count; i++)
            {
                ProcItem it = list[i];
                sb.Append(it.Group + "\t" + it.Key + "\t" + it.Extra + "\t" +
                    (it.Running ? "running" : "stopped") + "\t" + it.Suggest + "\t" + it.Risk + "\t" + it.Why);
                sb.AppendLine();
            }
            return sb.ToString();
        }
    }
}