using System;
using Microsoft.Win32;

namespace AGCleaner.Core
{
    /// <summary>
    /// 系统版本识别。Win7 / Win8.x / Win10 / Win11 的缓存位置、自带功能与可调优项并不相同，
    /// 引擎据此决定哪些规则适用，避免在不存在的路径上白扫，也避免把新版才有的项当成“没扫到”。
    /// </summary>
    public static class Os
    {
        private static bool _ready;
        private static int _major, _minor, _build;
        private static string _product = "";
        private static string _rev = "";

        private static void Init()
        {
            if (_ready) return;
            _ready = true;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey k = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        _product = Str(k, "ProductName");
                        string b = Str(k, "CurrentBuildNumber");
                        if (b.Length == 0) b = Str(k, "CurrentBuild");
                        int.TryParse(b, out _build);
                        // Win8.1 之后 CurrentMajor/MinorVersionNumber 才存在；Win7 靠 ProductName 与 build 判
                        object maj = k.GetValue("CurrentMajorVersionNumber");
                        if (maj != null) _major = Convert.ToInt32(maj);
                        object min = k.GetValue("CurrentMinorVersionNumber");
                        if (min != null) _minor = Convert.ToInt32(min);
                        _rev = Str(k, "DisplayVersion");
                        if (_rev.Length == 0) _rev = Str(k, "ReleaseId");
                    }
                }
            }
            catch (Exception) { }

            if (_build == 0 || _major == 0)
            {
                Version v = Environment.OSVersion.Version;
                _major = v.Major; _minor = v.Minor; _build = v.Build;
            }
            // 老机器上 ProductName 可能带 "Windows 7 Ultimate" 这类后缀，保留原样用于展示
            if (_product.Length == 0) _product = "Windows";
        }

        public static int Major { get { Init(); return _major; } }
        public static int Minor { get { Init(); return _minor; } }
        public static int Build { get { Init(); return _build; } }

        /// <summary>Windows 7（含 7600/7601）。</summary>
        public static bool IsWin7 { get { return Build > 0 && Build < 8100; } }
        /// <summary>Windows 8 / 8.1。</summary>
        public static bool IsWin8x { get { return Build >= 8100 && Build < 10240; } }
        /// <summary>Windows 10（10240 起，22000 之前）。</summary>
        public static bool IsWin10 { get { return Build >= 10240 && Build < 22000; } }
        /// <summary>Windows 11（22000 起）。</summary>
        public static bool IsWin11 { get { return Build >= 22000; } }
        public static bool IsWin10OrNewer { get { return Build >= 10240; } }
        public static bool IsLegacy { get { return Build > 0 && Build < 10240; } }

        /// <summary>Win7/8 有自己的旧版缓存位置（IE Temporary Internet Files 等）。</summary>
        public static bool HasLegacyIeCache { get { return IsLegacy; } }
        /// <summary>传递优化（Delivery Optimization）从 Win10 10240 才有。</summary>
        public static bool HasDeliveryOptimization { get { return IsWin10OrNewer; } }
        /// <summary>UWP / Microsoft Store 应用，Win10 起才有 Packages 目录结构。</summary>
        public static bool HasUwp { get { return IsWin10OrNewer; } }
        /// <summary>C:\Windows\SystemTemp 自 Win10 1809（17763）起提供。</summary>
        public static bool HasSystemTemp { get { return Build >= 17763; } }
        /// <summary>C:\$WinREAgent（WinRE 升级残留）自 Win10 起出现。</summary>
        public static bool HasWinReAgent { get { return IsWin10OrNewer; } }
        /// <summary>存储感知自 Win10 1703（15063）起提供。</summary>
        public static bool HasStorageSense { get { return Build >= 15063; } }
        /// <summary>内存压缩自 Win10 1511（10586）起提供。</summary>
        public static bool HasMemoryCompression { get { return Build >= 10586; } }
        /// <summary>小组件面板自 Win11 22000 起提供。</summary>
        public static bool HasWidgets { get { return IsWin11; } }
        /// <summary>Appx/UWP 的 TempState 目录自 Win10 起存在。</summary>
        public static bool HasTempState { get { return IsWin10OrNewer; } }

        /// <summary>给人看的系统名，Win11 的 ProductName 在注册表里仍写作 Windows 10，这里改正。</summary>
        public static string Name
        {
            get
            {
                Init();
                string p = _product;
                if (IsWin11 && p.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
                    p = "Windows 11" + p.Substring(10);
                else if (IsWin7 && p.IndexOf("Windows 7", StringComparison.OrdinalIgnoreCase) < 0)
                    p = "Windows 7";
                return p;
            }
        }

        /// <summary>展示用的完整名称：产品名 + 版本号/内部版本。</summary>
        public static string Detail
        {
            get
            {
                Init();
                string s = Name;
                if (_rev.Length > 0) s += " " + _rev;
                s += " (" + _build + ")";
                return s;
            }
        }

        /// <summary>策略档位：Win7 / Win8 / Win10 / Win11，用于界面上标出当前采用的清理策略。</summary>
        public static string Class
        {
            get
            {
                if (IsWin7) return "Win7";
                if (IsWin8x) return "Win8";
                if (IsWin11) return "Win11";
                if (IsWin10) return "Win10";
                return "Unknown";
            }
        }

        private static string Str(RegistryKey k, string name)
        {
            try
            {
                object o = k.GetValue(name);
                return o == null ? "" : o.ToString().Trim();
            }
            catch (Exception) { return ""; }
        }

        /// <summary>
        /// 把写死的 C:\ 换到真正的系统盘。绝大多数机器系统盘就是 C，这里只是兜住少数把 Windows
        /// 装在别的盘符的情况，规则里的路径不用逐条改成变量。
        /// </summary>
        public static string OnSystemDrive(string path)
        {
            try
            {
                if (path == null || path.Length < 3) return path;
                if (path[0] != 'C' && path[0] != 'c') return path;
                if (path[1] != ':' || path[2] != '\\') return path;
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (win == null || win.Length < 3) return path;
                char drive = char.ToUpperInvariant(win[0]);
                if (drive == 'C' || win[1] != ':') return path;
                return drive + path.Substring(1);
            }
            catch (Exception) { return path; }
        }
    }
}
