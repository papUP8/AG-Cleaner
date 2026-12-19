using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AGCleaner
{
    /// <summary>列表里显示软件自己的图标：按 exe/dll/ico 路径取系统关联图标，取过的缓存起来。</summary>
    public static class Icons
    {
        private static Dictionary<string, Image> _cache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private static Image _phLight, _phDark;

        [DllImport("msi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint MsiGetProductInfo(string szProduct, string szProperty, StringBuilder lpValueBuf, ref int pcchValueBuf);

        /// <summary>从卸载命令或注册表键名里抠出 MSI 的 ProductCode（形如 {GUID}）。</summary>
        public static string ProductCode(string uninstall, string keyName)
        {
            string k = keyName == null ? "" : keyName.Trim();
            if (k.Length == 38 && k[0] == '{' && k[37] == '}') return k;
            string s = uninstall == null ? "" : uninstall;
            int a = s.IndexOf('{');
            int b = s.IndexOf('}');
            if (a >= 0 && b > a && b - a == 37) return s.Substring(a, 38);
            return "";
        }

        /// <summary>MSI 装的东西注册表里常常不写 DisplayIcon，但安装包里记了 ProductIcon，问 Windows Installer 要。</summary>
        public static Image GetMsi(string productCode)
        {
            if (productCode == null || productCode.Length != 38) return null;
            string key = "msi|" + productCode;
            Image hit;
            if (_cache.TryGetValue(key, out hit)) return hit;

            Image img = null;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int len = 1024;
                uint rc = MsiGetProductInfo(productCode, "ProductIcon", sb, ref len);
                string p = rc == 0 ? sb.ToString() : "";
                if (p.Length > 0) img = Get(p);
            }
            catch (Exception) { img = null; }
            _cache[key] = img;
            return img;
        }

        /// <summary>把 "C:\x\app.exe,0" 这类注册表写法收拾成真实文件路径。</summary>
        public static string Clean(string path)
        {
            if (path == null) return "";
            string s = path.Trim();
            if (s.Length == 0) return "";
            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int q = s.IndexOf('"', 1);
                if (q > 1) return Environment.ExpandEnvironmentVariables(s.Substring(1, q - 1));
            }
            int comma = s.LastIndexOf(',');
            if (comma > 2)
            {
                string tail = s.Substring(comma + 1).Trim();
                int n;
                if (tail.Length > 0 && tail.Length <= 3 && int.TryParse(tail, out n)) s = s.Substring(0, comma).Trim();
            }
            return Environment.ExpandEnvironmentVariables(s);
        }

        /// <summary>取某个文件自己的图标，取不到返回 null（行里就不画图）。</summary>
        public static Image Get(string path)
        {
            string p = Clean(path);
            if (p.Length == 0) return null;
            bool exists;
            try { exists = File.Exists(p); }
            catch (Exception) { exists = false; }
            if (!exists) return null;

            Image hit;
            if (_cache.TryGetValue(p, out hit)) return hit;

            Image img = null;
            try
            {
                using (Icon ic = Icon.ExtractAssociatedIcon(p))
                {
                    if (ic != null) img = ic.ToBitmap();
                }
            }
            catch (Exception) { img = null; }
            _cache[p] = img;
            return img;
        }

        /// <summary>从命令行里抠出 exe 路径。</summary>
        public static string ExeOf(string cmd)
        {
            if (cmd == null) return "";
            string s = cmd.Trim();
            if (s.Length == 0) return "";
            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int q = s.IndexOf('"', 1);
                return q > 1 ? s.Substring(1, q - 1) : "";
            }
            int exeAt = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeAt > 0) return s.Substring(0, exeAt + 4);
            int sp = s.IndexOf(' ');
            return sp > 0 ? s.Substring(0, sp) : s;
        }

        /// <summary>命令行里指向的程序图标。</summary>
        public static Image FromCommand(string cmd)
        {
            string exe = ExeOf(cmd);
            return exe.Length > 0 ? Get(exe) : null;
        }

        /// <summary>只知道目录时，取目录里第一个像样的 exe 的图标（最多看 40 个文件）。</summary>
        public static Image GetFromDir(string dir)
        {
            if (dir == null) return null;
            string d = Clean(dir);
            if (d.Length == 0) return null;
            Image hit;
            if (_cache.TryGetValue("dir|" + d, out hit)) return hit;

            Image img = null;
            try
            {
                if (Directory.Exists(d))
                {
                    string[] files = Directory.GetFiles(d, "*.exe");
                    for (int i = 0; i < files.Length && i < 40; i++)
                    {
                        img = Get(files[i]);
                        if (img != null) break;
                    }
                    // 顶层只有卸载器、主程序在下一层子目录里的情况很常见（Acrobat、Office 系都这样）
                    if (img == null)
                    {
                        string[] subs = Directory.GetDirectories(d);
                        for (int s = 0; s < subs.Length && s < 8 && img == null; s++)
                        {
                            string[] sub2 = Directory.GetFiles(subs[s], "*.exe");
                            for (int i = 0; i < sub2.Length && i < 20; i++)
                            {
                                img = Get(sub2[i]);
                                if (img != null) break;
                            }
                        }
                    }
                }
            }
            catch (Exception) { img = null; }
            _cache["dir|" + d] = img;
            return img;
        }

        /// <summary>从 UWP/MSIX 包目录找应用 Logo png：商店包的真实图标不在 exe 里，而在 Assets 资源中。读不到返回 null。</summary>
        public static Image GetAppxLogo(string dir)
        {
            string d = Clean(dir);
            if (d.Length == 0) return null;
            if (!Directory.Exists(d)) return null;
            string key = "appx|" + d;
            Image hit;
            if (_cache.TryGetValue(key, out hit)) return hit;

            string best = null;
            int bestScore = -1;
            try
            {
                ScanLogoPng(d, 0, ref best, ref bestScore);
                if (best != null)
                {
                    byte[] bytes = File.ReadAllBytes(best);
                    using (MemoryStream ms = new MemoryStream(bytes))
                    using (Image tmp = Image.FromStream(ms))
                    {
                        hit = new Bitmap(tmp);
                    }
                }
            }
            catch (Exception) { hit = null; }
            _cache[key] = hit;
            return hit;
        }

        private static void ScanLogoPng(string dir, int depth, ref string best, ref int bestScore)
        {
            if (depth > 3) return;
            string[] files = null;
            try { files = Directory.GetFiles(dir); } catch (Exception) { files = null; }
            if (files != null)
            {
                for (int i = 0; i < files.Length; i++)
                {
                    string f = files[i];
                    if (!f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
                    string fn = Path.GetFileName(f).ToLowerInvariant();
                    if (fn.IndexOf("badge", StringComparison.Ordinal) >= 0) continue;
                    if (fn.IndexOf("splash", StringComparison.Ordinal) >= 0) continue;
                    if (fn.IndexOf("tile", StringComparison.Ordinal) >= 0) continue;
                    int score = 0;
                    bool logo = fn.IndexOf("logo", StringComparison.Ordinal) >= 0;
                    if (logo && fn.IndexOf("scale-100", StringComparison.Ordinal) >= 0) score = 100;
                    else if (logo) score = 80;
                    else if (fn.IndexOf("targetsize-48", StringComparison.Ordinal) >= 0 || fn.IndexOf("targetsize-32", StringComparison.Ordinal) >= 0) score = 60;
                    else if (fn.IndexOf("scale-100", StringComparison.Ordinal) >= 0) score = 50;
                    if (score > 0 && score > bestScore) { bestScore = score; best = f; }
                }
            }
            string[] subs = null;
            try { subs = Directory.GetDirectories(dir); } catch (Exception) { subs = null; }
            if (subs != null)
            {
                for (int i = 0; i < subs.Length; i++)
                {
                    string sn = Path.GetFileName(subs[i]).ToLowerInvariant();
                    if (sn.IndexOf("contrast", StringComparison.Ordinal) >= 0) continue;
                    ScanLogoPng(subs[i], depth + 1, ref best, ref bestScore);
                }
            }
        }

        private static Image _msi, _task, _service, _reg;

        /// <summary>MSI 装的程序自己没登记图标时，Windows 的“应用和功能”显示的就是安装程序那枚图标。</summary>
        public static Image MsiDefault()
        {
            if (_msi == null) _msi = Get(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe"));
            return _msi != null ? _msi : Placeholder();
        }

        /// <summary>计划任务：动作里常写着“见任务计划程序”，取不到程序图标时用任务计划程序这枚时钟。</summary>
        public static Image TaskDefault()
        {
            if (_task == null) _task = Get(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskschd.msc"));
            return _task != null ? _task : Placeholder();
        }

        /// <summary>服务项用服务管理器那枚齿轮。</summary>
        public static Image ServiceDefault()
        {
            if (_service == null) _service = Get(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "services.msc"));
            return _service != null ? _service : Placeholder();
        }

        /// <summary>注册表项用注册表编辑器那枚图标。</summary>
        public static Image RegDefault()
        {
            if (_reg == null) _reg = Get(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"));
            return _reg != null ? _reg : Placeholder();
        }

        /// <summary>实在取不到图标的程序，用一枚中性的占位图，别让整列空一块。</summary>
        public static Image Placeholder()
        {
            bool light = Theme.IsLight;
            if (light && _phLight != null) return _phLight;
            if (!light && _phDark != null) return _phDark;

            Bitmap b = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color bg = light ? Color.FromArgb(228, 231, 235) : Color.FromArgb(48, 52, 58);
                Color fg = light ? Color.FromArgb(132, 139, 150) : Color.FromArgb(150, 157, 168);
                using (GraphicsPath p = RoundRect(new Rectangle(1, 1, 30, 30), 7))
                using (SolidBrush br = new SolidBrush(bg))
                {
                    g.FillPath(br, p);
                }
                using (GraphicsPath p2 = RoundRect(new Rectangle(10, 9, 12, 14), 2))
                using (Pen pen = new Pen(fg, 2f))
                {
                    g.DrawPath(pen, p2);
                }
                using (Pen pen = new Pen(fg, 2f))
                {
                    g.DrawLine(pen, 10, 24, 22, 24);
                }
            }
            if (light) _phLight = b; else _phDark = b;
            return b;
        }

        private static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}