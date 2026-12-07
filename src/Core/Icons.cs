using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace AGCleaner
{
    /// <summary>列表里显示软件自己的图标：按 exe/dll/ico 路径取系统关联图标，取过的缓存起来。</summary>
    public static class Icons
    {
        private static Dictionary<string, Image> _cache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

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
    }
}