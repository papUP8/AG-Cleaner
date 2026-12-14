using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace AGCleaner.Core
{
    /// <summary>
    /// 粉碎时的用户态解锁手段：停占用服务、同目录改名后再删、以删除权限打开并设置关闭即删。
    /// 温和关闭占用程序放在 Locker.Close（走系统重启管理器）。
    ///
    /// 这几条都不需要内核驱动，能补掉相当一部分“文件被占用”的失败，
    /// 但补不掉驱动独占那一类——那必须有自己的文件系统过滤驱动，本程序不装。
    /// </summary>
    public static class Unlock
    {
        /// <summary>这些服务停了会连带影响系统运行，一律不碰。</summary>
        private static readonly string[] NeverStop = new string[]
        {
            "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "SamSs", "EventLog", "PlugPlay", "Power",
            "ProfSvc", "CryptSvc", "Winmgmt", "WinDefend", "WdNisSvc", "Sense", "SecurityHealthService",
            "wuauserv", "TrustedInstaller", "msiserver", "gpsvc", "SystemEventsBroker", "Schedule",
            "Themes", "AudioSrv", "Audiosrv", "BFE", "MpsSvc", "Dnscache", "Dhcp", "nsi", "netprofm",
            "LanmanServer", "LanmanWorkstation", "NlaSvc", "TermService", "Winlogon", "StateRepository",
            "ComSysApp", "ClipSVC", "LicenseManager", "WpnService", "TokenBroker", "camsvc", "ShellHWDetection"
        };

        public static bool ServiceProtected(string name)
        {
            for (int i = 0; i < NeverStop.Length; i++)
            {
                if (string.Equals(NeverStop[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 停掉占用文件的厂商服务，返回真正停下的服务名；notes 里记下跳过的理由。
        /// 系统自带的服务（可执行文件在 System32 / SysWOW64 下）不动。
        /// </summary>
        public static List<string> StopServices(IList<string> names, out List<string> notes)
        {
            List<string> stopped = new List<string>();
            notes = new List<string>();
            if (names == null) return stopped;
            for (int i = 0; i < names.Count; i++)
            {
                string n = names[i];
                if (string.IsNullOrEmpty(n)) continue;
                if (ServiceProtected(n))
                {
                    notes.Add(Lang.T("跳过系统服务：") + n);
                    continue;
                }
                string bin = ServiceBinary(n);
                if (bin == null)
                {
                    continue;
                }
                if (IsSystemBinary(bin))
                {
                    notes.Add(Lang.T("跳过系统自带服务：") + n);
                    continue;
                }
                string outp;
                if (RunCapture("sc.exe", "stop \"" + n + "\"", 20000, out outp))
                {
                    if (!stopped.Contains(n)) stopped.Add(n);
                }
            }
            return stopped;
        }

        /// <summary>用 sc qc 取服务的可执行文件路径；取不到返回 null。</summary>
        private static string ServiceBinary(string name)
        {
            string outp;
            if (!RunCapture("sc.exe", "qc \"" + name + "\"", 8000, out outp)) return null;
            string[] lines = outp.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string s = lines[i];
                int cut = s.IndexOf("BINARY_PATH_NAME", StringComparison.OrdinalIgnoreCase);
                if (cut < 0) continue;
                int colon = s.IndexOf(':', cut);
                if (colon < 0) continue;
                string v = s.Substring(colon + 1).Trim();
                if (v.Length == 0) continue;
                if (v.StartsWith("\""))
                {
                    int end = v.IndexOf('"', 1);
                    if (end > 1) v = v.Substring(1, end - 1);
                }
                else
                {
                    int sp = v.IndexOf(' ');
                    if (sp > 0) v = v.Substring(0, sp);
                }
                return v;
            }
            return null;
        }

        private static bool IsSystemBinary(string path)
        {
            if (path == null) return false;
            string p = path.ToLowerInvariant();
            return p.IndexOf("\\windows\\system32\\", StringComparison.Ordinal) >= 0
                || p.IndexOf("\\windows\\syswow64\\", StringComparison.Ordinal) >= 0
                || p.IndexOf("\\windows\\winsxs\\", StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// 同目录改成一个临时名字再删：断掉原来的占用路径，对一部分共享冲突有效。
        /// 改名后仍删不掉就把名字改回去，不留怪名字。
        /// </summary>
        public static bool RenameThenDelete(string file)
        {
            string dir;
            try { dir = Path.GetDirectoryName(file); } catch (Exception) { return false; }
            if (string.IsNullOrEmpty(dir)) return false;
            string tmp = Path.Combine(dir, "~agdel_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                if ((File.GetAttributes(file) & FileAttributes.Directory) == FileAttributes.Directory) return false;
            }
            catch (Exception) { return false; }
            try { File.Move(file, tmp); }
            catch (Exception) { return false; }
            try { File.Delete(tmp); }
            catch (Exception) { }
            if (!File.Exists(tmp)) return true;
            try { File.Move(tmp, file); }
            catch (Exception) { }
            return false;
        }

        /// <summary>
        /// 以删除权限打开文件并设置关闭即删，关掉句柄时由系统删除。
        /// 对只在“读共享”下被打开的文件有效，比直接删除更容易成功。
        /// </summary>
        public static bool DeleteOnClose(string file)
        {
            const uint DELETE = 0x00010000;
            const uint FILE_SHARE_ALL = 0x7;
            const uint OPEN_EXISTING = 3;
            const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
            const uint FILE_FLAG_DELETE_ON_CLOSE = 0x04000000;
            const uint FILE_FLAG_POSIX_SEMANTICS = 0x00100000;
            IntPtr h = IntPtr.Zero;
            try
            {
                h = CreateFileW(file, DELETE, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
                    FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_DELETE_ON_CLOSE | FILE_FLAG_POSIX_SEMANTICS, IntPtr.Zero);
                if (h == IntPtr.Zero || h == new IntPtr(-1)) return false;
                CloseHandle(h);
                h = IntPtr.Zero;
                return !File.Exists(file);
            }
            catch (Exception) { return false; }
            finally
            {
                if (h != IntPtr.Zero && h != new IntPtr(-1)) { try { CloseHandle(h); } catch (Exception) { } }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr h);

        private static bool RunCapture(string exe, string args, int timeoutMs, out string output)
        {
            output = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = System.Text.Encoding.Default;
                psi.StandardErrorEncoding = System.Text.Encoding.Default;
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
    }
}