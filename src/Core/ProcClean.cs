using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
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

        /// <summary>启动类型已达到建议目标即视为已优化：实例是否还在运行只在“当前”列标注，不再因此退回待建议。</summary>
        public bool IsTuned()
        {
            if (Suggest == "keep" || Risk == "high") return false;
            int target = Suggest == "disabled" ? 4 : 3;
            return Start == target;
        }
    }

    /// <summary>改之前的原始状态，用来一键还原。</summary>
    public class ProcBackup
    {
        public string Key = "";
        public int Start = -1;
        public bool Running = false;
        public string When = "";
        public string FailB64 = "";    // 失败自动重启的原始字节
        public string Tasks = "";      // 被禁用过的计划任务，多个用 | 分隔
    }

    public static class ProcClean
    {
        public const string GUpd = "upd";
        public const string GHw = "hw";
        public const string GGame = "game";
        public const string GThird = "third";

        private const string SVCKEY = @"SYSTEM\CurrentControlSet\Services\";

        /// <summary>无论如何都不碰的服务：停掉它们会直接让系统失去响应、断网断电、无法登录或无法输入。</summary>
        private static readonly string[] NeverTouch = new string[]
        {
            "RpcSs", "DcomLaunch", "RpcEptMapper", "PlugPlay", "Power", "EventLog", "Schedule",
            "Winmgmt", "ProfSvc", "UserManager", "StateRepository", "SystemEventsBroker",
            "BrokerInfrastructure", "CoreMessagingRegistrar", "gpsvc", "SamSs", "LanmanServer",
            "LanmanWorkstation", "Dhcp", "Dnscache", "NlaSvc", "netprofm", "Audiosrv",
            "AudioEndpointBuilder", "CryptSvc", "TrustedInstaller", "msiserver", "Themes",
            "SecurityHealthService", "WinDefend", "WdNisSvc", "Sense", "MpsSvc", "BFE",
            "KeyIso", "LsaSrv", "Nsi", "Tcpip", "NetBT", "iphlpsvc", "WinHttpAutoProxySvc",
            "Wcmsvc", "SENS", "wuauserv_backup_guard", "WinRM", "TermService",
            // 会话/登录/输入/联网/字体等基础能力
            "LSM", "TabletInputService", "TextInputManagementService", "WbioSrvc",
            "DeviceAssociationService", "WlanSvc", "FontCache", "FontCache3.0.0.0"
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
                if (IsProtected(sp.Key))
                {
                    it.Suggest = "keep";
                    it.Risk = "high";
                    it.Why = Lang.T("系统基础服务，受保护不建议改动");
                }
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
                                if (IsProtected(n)) continue;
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

        /// <summary>
        /// 改一个服务，按顺序做五件事：记原值、关掉失败自动重启、改启动类型（被 ACL 挡住就先提权）、
        /// 停实例（先停依赖方，停不掉再按可执行文件路径清守护进程）、禁用会拉起它的计划任务。
        /// </summary>
        public static bool Apply(ProcItem it, out string msg)
        {
            msg = "";
            if (IsProtected(it.Key)) { msg = Lang.T("系统核心服务，已跳过"); return false; }
            if (!Native.IsAdmin()) { msg = Lang.T("需要以管理员身份运行"); return false; }
            int old = ReadStart(it.Key);
            if (old < 0) { msg = Lang.T("服务不存在"); return false; }
            bool wasRunning = IsRunning(it.Key);
            int target = it.Suggest == "disabled" ? 4 : 3;

            // 1. 备份原值，含失败自动重启的原始字节
            string failB64 = PeekFailure(it.Key);
            SaveBackup(it.Key, old, wasRunning, failB64, "");

            // 2. 先关掉“崩溃或停止后自动重启”，否则刚停就被系统拉回来
            ClearFailure(it.Key);

            // 3. 写启动类型：必须让 SCM 当场认账，被锁时先提权；只写注册表系统不认，重启才生效
            StringBuilder note = new StringBuilder();
            string err;
            if (!SetStart(it.Key, target, note, out err))
            {
                RestoreFailure(it.Key, failB64);
                msg = Lang.T("写入失败：") + err;
                return false;
            }

            // 4. 停实例
            if (wasRunning)
            {
                StopWithDependents(it.Key, note);
                if (IsRunning(it.Key))
                {
                    int killed = KillByImage(it.Key);
                    if (killed > 0)
                    {
                        System.Threading.Thread.Sleep(1200);
                        StopWithDependents(it.Key, note);
                    }
                }
                if (IsRunning(it.Key))
                    note.Append(Lang.T("，当前仍在运行，自动重启已关闭，重启电脑后不会再起来"));
            }

            // 5. 计划任务也是常见的拉起手段，一并禁用，名字记进备份便于还原
            string exe = ImagePathOf(it.Key);
            if (exe != null && exe.Length > 0)
            {
                List<string> tf = TasksFor(exe);
                if (tf.Count > 0)
                {
                    List<string> done = new List<string>();
                    for (int i = 0; i < tf.Count; i++) if (DisableTask(tf[i])) done.Add(tf[i]);
                    if (done.Count > 0)
                    {
                        note.Append(Lang.T("，并禁用了 ") + done.Count + Lang.T(" 个会拉起它的计划任务"));
                        SaveBackup(it.Key, old, wasRunning, failB64, string.Join("|", done.ToArray()));
                    }
                }
            }

            it.Start = target;
            it.Running = IsRunning(it.Key);
            it.Extra = StartText(target);
            OpLog.Write("service", it.Name, 0);
            msg = Lang.T("已改为") + StartText(target) + note.ToString();
            return true;
        }

        /// <summary>只走 SCM 的 sc config：SCM 现认现生效，这条成功才算真的改了。</summary>
        private static bool ScConfig(string key, int target, out string outp)
        {
            string word = target == 4 ? "disabled" : (target == 2 ? "auto" : "demand");
            return Run("sc.exe", "config \"" + key + "\" start= " + word, 8000, out outp);
        }

        /// <summary>直写注册表：SCM 不会立刻重读，只能等重启，所以放在最后兜底。</summary>
        private static bool RegWrite(string key, int target, out string err)
        {
            err = "";
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY + key, true))
                {
                    if (k == null) { err = Lang.T("服务不存在"); return false; }
                    k.SetValue("Start", target, RegistryValueKind.DWord);
                    return true;
                }
            }
            catch (Exception ex) { err = ex.Message; return false; }
        }

        /// <summary>改启动类型：先试 SCM，再提权重试 SCM，最后才写注册表并说明要重启。</summary>
        private static bool SetStart(string key, int target, StringBuilder note, out string err)
        {
            err = "";
            string outp;
            if (ScConfig(key, target, out outp)) return true;
            if (GrantFull(key) && ScConfig(key, target, out outp)) return true;
            if (!RegWrite(key, target, out err)) return false;
            if (note != null) note.Append(Lang.T("，配置已写入但系统尚未确认，重启电脑后生效"));
            return true;
        }

        /// <summary>被锁住时两条路都试：服务对象的安全描述符，以及注册表键的访问控制。</summary>
        private static bool GrantFull(string key)
        {
            bool sd = GrantSvcSd(key);
            bool reg = GrantRegFull(key);
            return sd || reg;
        }

        /// <summary>给管理员补上服务的完全控制：先直接改描述符，改不动就接管所有权再改。</summary>
        private static bool GrantSvcSd(string key)
        {
            string sddl = SvcSddl(key);
            if (sddl == null || sddl.Length < 3) return false;
            if (HasAdminFull(sddl)) return true;
            string patched = "D:(A;;GA;;;BA)" + sddl.Substring(2);
            string outp;
            if (Run("sc.exe", "sdset \"" + key + "\" \"" + patched + "\"", 8000, out outp)) return true;
            // 连改权限的权限都没有：把这个服务对象的所有者接管到管理员组，所有者自带改权限的权力
            if (!EnableTakeOwnership()) return false;
            if (!TakeOwnership(key)) return false;
            return Run("sc.exe", "sdset \"" + key + "\" \"" + patched + "\"", 8000, out outp);
        }

        private static string SvcSddl(string key)
        {
            string outp;
            if (!Run("sc.exe", "sdshow \"" + key + "\"", 8000, out outp)) return null;
            string[] lines = outp.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string s = lines[i].Trim();
                if (s.StartsWith("D:", StringComparison.Ordinal)) return s;
            }
            return null;
        }

        /// <summary>看管理员组的 ACE 里有没有完全控制或改配置加改权限。</summary>
        private static bool HasAdminFull(string sddl)
        {
            int i = sddl.IndexOf(";;;BA)", StringComparison.OrdinalIgnoreCase);
            if (i <= 0) return false;
            int s = sddl.LastIndexOf('(', i);
            if (s < 0) return false;
            string ace = sddl.Substring(s, i - s);
            return ace.Contains("GA") || (ace.Contains("DC") && ace.Contains("WD"));
        }

        private static bool TakeOwnership(string key)
        {
            IntPtr sid = IntPtr.Zero;
            IntPtr scm = IntPtr.Zero;
            IntPtr svc = IntPtr.Zero;
            try
            {
                if (!ConvertStringSidToSidW("S-1-5-32-544", out sid)) return false;
                scm = OpenSCManagerW(null, null, 0x000F003F);   // SC_MANAGER_ALL_ACCESS
                if (scm == IntPtr.Zero) return false;
                svc = OpenServiceW(scm, key, 0x00080000);   // WRITE_OWNER
                if (svc == IntPtr.Zero) return false;
                int r = SetSecurityInfo(svc, 2, 0x00000001, sid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);   // SE_SERVICE
                return r == 0;
            }
            catch (Exception) { return false; }
            finally
            {
                if (svc != IntPtr.Zero) { try { CloseServiceHandle(svc); } catch (Exception) { } }
                if (scm != IntPtr.Zero) { try { CloseServiceHandle(scm); } catch (Exception) { } }
                if (sid != IntPtr.Zero) { try { LocalFree(sid); } catch (Exception) { } }
            }
        }

        private static bool EnableTakeOwnership()
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out token)) return false;
                LUID luid;
                if (!LookupPrivilegeValueW(null, "SeTakeOwnershipPrivilege", out luid)) return false;
                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                tp.Count = 1;
                tp.Luid = luid;
                tp.Attr = 0x00000002;   // SE_PRIVILEGE_ENABLED
                return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception) { return false; }
            finally
            {
                if (token != IntPtr.Zero) { try { CloseHandle(token); } catch (Exception) { } }
            }
        }

        /// <summary>服务项注册表键的 ACL 单独处理：给它加上管理员完全控制。</summary>
        private static bool GrantRegFull(string key)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY + key,
                    RegistryKeyPermissionCheck.ReadWriteSubTree,
                    RegistryRights.ChangePermissions | RegistryRights.ReadPermissions))
                {
                    if (k == null) return false;
                    RegistrySecurity sec = k.GetAccessControl(AccessControlSections.Access);
                    SecurityIdentifier admin = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                    sec.AddAccessRule(new RegistryAccessRule(admin, RegistryRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None, AccessControlType.Allow));
                    k.SetAccessControl(sec);
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        /// <summary>停服务；若被别的服务依赖，先把依赖方停掉。</summary>
        private static void StopWithDependents(string key, StringBuilder note)
        {
            try
            {
                using (ServiceController sc = new ServiceController(key))
                {
                    sc.Refresh();
                    if (sc.Status == ServiceControllerStatus.Stopped) return;
                    ServiceController[] deps = sc.DependentServices;
                    for (int i = 0; i < deps.Length; i++)
                    {
                        try
                        {
                            if (deps[i].Status != ServiceControllerStatus.Stopped &&
                                deps[i].Status != ServiceControllerStatus.StopPending)
                            {
                                deps[i].Stop();
                                deps[i].WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(6));
                                if (note != null) note.Append(Lang.T("，先停了依赖它的服务 ") + deps[i].ServiceName);
                            }
                        }
                        catch (Exception) { }
                        finally { try { deps[i].Dispose(); } catch (Exception) { } }
                    }
                    sc.Refresh();
                    if (sc.Status != ServiceControllerStatus.Stopped &&
                        sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                    }
                }
            }
            catch (Exception) { }
        }

        /// <summary>读服务指向的可执行文件（不含参数）。</summary>
        public static string ImagePathOf(string key)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY + key))
                {
                    if (k == null) return null;
                    object v = k.GetValue("ImagePath");
                    if (v == null) return null;
                    string p = Expand(v.ToString());
                    if (p.Length == 0) return null;
                    return p;
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>按可执行文件全路径精确匹配并结束进程，避免按名字误伤同名的系统进程。</summary>
        private static int KillByImage(string key)
        {
            string img = ImagePathOf(key);
            if (img == null) return 0;
            string full;
            try { full = Path.GetFullPath(img).ToLowerInvariant(); }
            catch (Exception) { return 0; }
            int n = 0;
            Process[] ps = Process.GetProcesses();
            for (int i = 0; i < ps.Length; i++)
            {
                Process p = ps[i];
                try
                {
                    if (p.Id <= 4) continue;
                    string f = null;
                    try { f = p.MainModule.FileName; }
                    catch (Exception) { }
                    if (f == null) continue;
                    if (!string.Equals(f.ToLowerInvariant(), full, StringComparison.Ordinal)) continue;
                    p.Kill();
                    n++;
                }
                catch (Exception) { }
                finally { try { p.Dispose(); } catch (Exception) { } }
            }
            return n;
        }

        /// <summary>在计划任务库的 XML 里找动作指向这个可执行文件的任务。</summary>
        private static List<string> TasksFor(string exe)
        {
            List<string> l = new List<string>();
            string root;
            try { root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks"); }
            catch (Exception) { return l; }
            if (!Directory.Exists(root)) return l;
            string[] files;
            try { files = Directory.GetFiles(root, "*", SearchOption.AllDirectories); }
            catch (Exception) { return l; }
            for (int i = 0; i < files.Length; i++)
            {
                try
                {
                    string t = File.ReadAllText(files[i]);
                    if (t.IndexOf(exe, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    l.Add(files[i].Substring(root.Length + 1));
                }
                catch (Exception) { }
            }
            return l;
        }

        private static bool DisableTask(string rel)
        {
            string outp;
            return Run("schtasks.exe", "/Change /TN \"" + rel + "\" /DISABLE", 12000, out outp);
        }

        private static bool EnableTask(string rel)
        {
            string outp;
            return Run("schtasks.exe", "/Change /TN \"" + rel + "\" /ENABLE", 12000, out outp);
        }

        private static string PeekFailure(string key)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY + key))
                {
                    if (k == null) return "";
                    byte[] b = k.GetValue("FailureActions") as byte[];
                    if (b == null || b.Length == 0) return "";
                    return Convert.ToBase64String(b);
                }
            }
            catch (Exception) { return ""; }
        }

        /// <summary>清空失败后的动作；sc failure 立即对当前 SCM 生效，原始字节已另行备份。</summary>
        private static void ClearFailure(string key)
        {
            string outp;
            Run("sc.exe", "failure \"" + key + "\" reset= 0 actions= \"\"", 8000, out outp);
        }

        private static void RestoreFailure(string key, string b64)
        {
            if (b64 == null || b64.Length == 0) return;
            try
            {
                byte[] b = Convert.FromBase64String(b64);
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SVCKEY + key, true))
                {
                    if (k == null) return;
                    k.SetValue("FailureActions", b, RegistryValueKind.Binary);
                }
            }
            catch (Exception) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES { public uint Count; public LUID Luid; public uint Attr; }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManagerW(string machine, string database, uint access);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenServiceW(IntPtr scm, string name, uint access);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr h);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern int SetSecurityInfo(IntPtr handle, int type, uint info,
            IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ConvertStringSidToSidW(string sid, out IntPtr ptr);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr p);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValueW(string system, string name, out LUID luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll,
            ref TOKEN_PRIVILEGES newState, int bufferLength, IntPtr prevState, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr h);

        private static bool Run(string exe, string args, int timeoutMs, out string output)
        {
            output = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.Default;
                psi.StandardErrorEncoding = Encoding.Default;
                using (Process p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    bool ok = p.WaitForExit(timeoutMs);
                    output = o + e;
                    if (!ok) return false;
                    return p.ExitCode == 0;
                }
            }
            catch (Exception) { return false; }
        }

        private static void SaveBackup(string key, int start, bool running)
        {
            SaveBackup(key, start, running, "", "");
        }

        private static void SaveBackup(string key, int start, bool running, string failB64, string tasks)
        {
            string f = BackupFile;
            if (f == null || f.Length == 0) return;
            try
            {
                string line = key + "\t" + start + "\t" + (running ? 1 : 0) + "\t" +
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" +
                    (failB64 == null ? "" : failB64) + "\t" + (tasks == null ? "" : tasks) + "\r\n";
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
                    if (p.Length > 4) b.FailB64 = p[4];
                    if (p.Length > 5) b.Tasks = p[5];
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
                    string err;
                    if (!SetStart(key, last.Start, null, out err)) { fail++; continue; }
                    RestoreFailure(key, last.FailB64);
                    if (last.Tasks != null && last.Tasks.Length > 0)
                    {
                        string[] ts = last.Tasks.Split('|');
                        for (int t = 0; t < ts.Length; t++) if (ts[t].Length > 0) EnableTask(ts[t]);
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

        /// <summary>结束第三方更新器的常驻进程：按服务的可执行文件全路径精确匹配，不碰系统进程。</summary>
        public static int KillProcesses(List<ProcItem> items, Action<string> log)
        {
            int n = 0;
            for (int i = 0; i < items.Count; i++)
            {
                ProcItem it = items[i];
                if (it.Group != GThird) continue;
                if (IsProtected(it.Key)) continue;
                int k = KillByImage(it.Key);
                if (k > 0)
                {
                    n += k;
                    if (log != null) log(Lang.T("已结束进程：") + it.Name + " × " + k);
                }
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
                    (it.Running ? "running" : "stopped") + "\t" + it.Suggest + "\t" + it.Risk + "\t" +
                    (it.IsTuned() ? "tuned" : "") + "\t" + it.Why);
                sb.AppendLine();
            }
            return sb.ToString();
        }
    }
}