using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AGCleaner.Core
{
    /// <summary>
    /// 文件粉碎：先把文件内容整段覆写成随机数据并强制落盘，再删掉目录项。
    ///
    /// 普通删除只是把文件名从目录里摘掉，数据块还原样躺在盘上，恢复工具扫一遍就能捞回来；
    /// 粉碎是把每一块内容都盖掉，再释放。
    /// 两个局限必须写在界面上，不能含糊：
    /// 一是固态盘的磨损均衡会把这次写入落到别的物理块，原块未必被覆盖，单靠软件无法保证物理擦除；
    /// 二是带驱动级自我保护的程序（部分安全软件）会拦住写入，这种情况只能登记成重启后删除。
    /// </summary>
    public static class Shred
    {
        public class ShredResult
        {
            public long Files = 0;
            public long Bytes = 0;
            public long Dirs = 0;
            public long FailedFiles = 0;
            public List<string> Failed = new List<string>();
            public List<string> Notes = new List<string>();
        }

        private const int BlockSize = 64 * 1024;

        /// <summary>能不能粉碎这个路径。系统目录只挡根，不挡它下面的具体条目。</summary>
        public static bool Forbidden(string path, out string why)
        {
            why = "";
            string p;
            try { p = Path.GetFullPath(path).TrimEnd('\\'); }
            catch (Exception) { why = Lang.T("路径无效"); return true; }
            if (p.Length < 3) { why = Lang.T("不能对盘符根目录操作"); return true; }
            string low = p.ToLowerInvariant();

            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (win != null && win.Length > 0)
            {
                string w = Path.GetFullPath(win).TrimEnd('\\').ToLowerInvariant();
                if (low == w || low.StartsWith(w + "\\"))
                {
                    why = Lang.T("Windows 系统目录不参与粉碎，避免误伤系统文件");
                    return true;
                }
            }

            string[] roots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads",
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Desktop",
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Documents"
            };
            for (int i = 0; i < roots.Length; i++)
            {
                string r = roots[i];
                if (r == null || r.Length < 3) continue;
                try { r = Path.GetFullPath(r).TrimEnd('\\').ToLowerInvariant(); }
                catch (Exception) { continue; }
                if (low == r)
                {
                    why = Lang.T("这是系统或用户目录的根本身，只能对它里面的具体文件操作");
                    return true;
                }
            }
            if (p.IndexOf(':') == 1 && p.Length == 2) { why = Lang.T("不能对盘符根目录操作"); return true; }
            return false;
        }

        /// <summary>对一批文件/目录执行粉碎。prog 回调参数是已处理字节数与当前文件名。</summary>
        public static ShredResult Run(IList<string> targets, int passes, Action<long, string> prog)
        {
            ShredResult r = new ShredResult();
            if (passes < 1) passes = 1;
            foreach (string t in targets)
            {
                if (string.IsNullOrEmpty(t)) continue;
                string why;
                if (Forbidden(t, out why))
                {
                    r.FailedFiles++;
                    r.Failed.Add(t + " · " + why);
                    continue;
                }
                try
                {
                    if (File.Exists(t))
                    {
                        if (!WipeOne(t, passes, r, prog)) { r.FailedFiles++; }
                    }
                    else if (Directory.Exists(t))
                    {
                        DoDir(t, passes, r, prog, 0);
                    }
                    else
                    {
                        r.Failed.Add(t + " · " + Lang.T("已经不在了"));
                    }
                }
                catch (Exception ex)
                {
                    r.FailedFiles++;
                    r.Failed.Add(t + " · " + ex.Message);
                }
            }
            return r;
        }

        private static bool DoDir(string dir, int passes, ShredResult r, Action<long, string> prog, int depth)
        {
            if (depth > 40) return false;
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(dir); }
            catch (Exception)
            {
                FixAcl(dir, true);
                try { entries = Directory.GetFileSystemEntries(dir); }
                catch (Exception) { entries = new string[0]; }
            }
            for (int i = 0; i < entries.Length; i++)
            {
                string e = entries[i];
                try
                {
                    FileAttributes attr = File.GetAttributes(e);
                    bool link = (attr & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint;
                    if (link)
                    {
                        // 联接点与符号链接只删链接本身，绝不跟进去，否则会顺着链接把别的目录清空
                        try
                        {
                            if ((attr & FileAttributes.Directory) == FileAttributes.Directory) Directory.Delete(e, false);
                            else File.Delete(e);
                            r.Dirs++;
                        }
                        catch (Exception ex) { r.Failed.Add(e + " · " + Lang.T("链接删除失败 ") + ex.Message); }
                        continue;
                    }
                    if ((attr & FileAttributes.Directory) == FileAttributes.Directory)
                    {
                        DoDir(e, passes, r, prog, depth + 1);
                    }
                    else
                    {
                        if (!WipeOne(e, passes, r, prog)) r.FailedFiles++;
                    }
                }
                catch (Exception ex)
                {
                    r.FailedFiles++;
                    r.Failed.Add(e + " · " + ex.Message);
                }
            }

            try
            {
                Directory.Delete(dir, false);
                if (!Directory.Exists(dir)) { r.Dirs++; return true; }
            }
            catch (Exception) { }
            // 权限不够或被占用：接管一次权限再试
            FixAcl(dir, true);
            try { Directory.Delete(dir, true); }
            catch (Exception) { }
            if (!Directory.Exists(dir)) { r.Dirs++; return true; }
            // 目录本身被占用：试一次“以删除权限打开并设置关闭即删”，空目录通常能成
            if (Unlock.DeleteOnClose(dir)) { r.Dirs++; return true; }
            r.Failed.Add(dir + " · " + Lang.T("目录删不掉，多数是里面有文件正被程序打开"));
            return false;
        }

        private static bool WipeOne(string file, int passes, ShredResult r, Action<long, string> prog)
        {
            long len = 0;
            try { len = new FileInfo(file).Length; } catch (Exception) { }
            try { File.SetAttributes(file, FileAttributes.Normal); } catch (Exception) { }

            if (prog != null) prog(len, Path.GetFileName(file));
            bool wiped = false;
            for (int p = 0; p < passes && len > 0; p++)
            {
                try
                {
                    using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Write,
                        FileShare.ReadWrite | FileShare.Delete, BlockSize, FileOptions.WriteThrough))
                    {
                        byte[] buf = new byte[BlockSize];
                        long left = len;
                        while (left > 0)
                        {
                            int n = (int)Math.Min(buf.Length, left);
                            FillRandom(buf, n);
                            fs.Write(buf, 0, n);
                            left -= n;
                        }
                        fs.Flush(true);
                        fs.SetLength(0);
                        fs.Flush(true);
                    }
                    wiped = true;
                }
                catch (Exception)
                {
                    wiped = false;
                    break;
                }
            }
            // 覆写失败（被独占打开）也继续尝试删除：能删掉就是好事，只是达不到“覆写”这一层
            try { File.Delete(file); }
            catch (Exception) { }

            if (!File.Exists(file))
            {
                r.Files++;
                r.Bytes += len;
                if (!wiped && len > 0) r.Notes.Add(Lang.T("未能覆写（被程序占用），已直接删除：") + file);
                return true;
            }

            FixAcl(file, false);
            try { File.Delete(file); }
            catch (Exception) { }
            if (!File.Exists(file))
            {
                r.Files++;
                r.Bytes += len;
                r.Notes.Add(Lang.T("接管权限后删除：") + file);
                return true;
            }

            // 还删不掉：依次试用户态的四条解锁手段，每条之后都重试一次删除
            List<string> apps, svcs;
            Locker.Inspect(new string[] { file }, out apps, out svcs);
            if (svcs != null && svcs.Count > 0)
            {
                List<string> svcNotes;
                List<string> stopped = Unlock.StopServices(svcs, out svcNotes);
                for (int i = 0; i < svcNotes.Count; i++) r.Notes.Add(svcNotes[i]);
                if (stopped.Count > 0)
                {
                    System.Threading.Thread.Sleep(700);
                    try { File.Delete(file); }
                    catch (Exception) { }
                    if (!File.Exists(file))
                    {
                        r.Files++;
                        r.Bytes += len;
                        r.Notes.Add(Lang.T("已停服务后删除：") + string.Join("、", stopped.ToArray()) + " · " + file);
                        return true;
                    }
                }
            }

            if (apps != null && apps.Count > 0)
            {
                int closed = Locker.Close(new string[] { file });
                if (closed > 0)
                {
                    System.Threading.Thread.Sleep(700);
                    try { File.Delete(file); }
                    catch (Exception) { }
                    if (!File.Exists(file))
                    {
                        r.Files++;
                        r.Bytes += len;
                        r.Notes.Add(Lang.T("已让占用程序退出后删除：") + string.Join("、", apps.ToArray()) + " · " + file);
                        return true;
                    }
                }
            }

            if (Unlock.RenameThenDelete(file))
            {
                r.Files++;
                r.Bytes += len;
                r.Notes.Add(Lang.T("改名后删除：") + file);
                return true;
            }

            if (Unlock.DeleteOnClose(file))
            {
                r.Files++;
                r.Bytes += len;
                r.Notes.Add(Lang.T("以删除权限打开后删除：") + file);
                return true;
            }

            // 四条都没成：登记重启后删除，但这次不能算成功
            Native.DelayDelete(file);
            r.Failed.Add(file + " · " + Lang.T("被占用，已登记重启后删除"));
            return false;
        }

        private static void FillRandom(byte[] buf, int count)
        {
            try
            {
                using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
                {
                    rng.GetBytes(buf);
                }
            }
            catch (Exception)
            {
                Random rnd = new Random(Environment.TickCount);
                for (int i = 0; i < buf.Length; i++) buf[i] = (byte)rnd.Next(256);
            }
        }

        /// <summary>把所有权收到管理员组，并给出完全控制。只在正常删除失败后才调用。</summary>
        private static void FixAcl(string path, bool recursive)
        {
            if (!Native.IsAdmin()) return;
            string q = "\"" + path + "\"";
            RunTool("takeown.exe", "/F " + q + " /A" + (recursive ? " /R /D Y" : ""), 60000);
            RunTool("icacls.exe", q + " /grant *S-1-5-32-544:F" + (recursive ? " /T" : "") + " /C /Q", 60000);
        }

        private static void RunTool(string exe, string args, int timeoutMs)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit(timeoutMs);
                }
            }
            catch (Exception) { }
        }

        /// <summary>谁占着这个路径（给界面用，不自动结束进程）。</summary>
        public static List<string> Holders(string path, int max)
        {
            try { return Locker.WhoForPath(path, 12); }
            catch (Exception) { return new List<string>(); }
        }

        public static string Bytes(long b)
        {
            if (b < 1024) return b + " B";
            double k = b / 1024.0;
            if (k < 1024) return k.ToString("0.0") + " KB";
            double m = k / 1024.0;
            if (m < 1024) return m.ToString("0.0") + " MB";
            return (m / 1024.0).ToString("0.00") + " GB";
        }
    }
}