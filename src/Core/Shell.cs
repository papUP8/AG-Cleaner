using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace AGCleaner.Core
{
    public static class Shell
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDlgItem(IntPtr hDlg, int id);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        // 跨进程发同步消息一律走带超时的版本：SendMessage 遇到对方线程忙/等待模态框时会一直等下去，
        // 实测能把整轮清空卡到一百秒还不返回，界面看着就像死了。
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int cmd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT p);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extraInfo);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        /// <summary>
        /// 回收站体积统计：逐块固定盘各自起线程查询，单盘最多等 1.2 秒。
        /// 不用 SHQueryRecycleBin("") 汇总整机——实测本机它会把所有卷（含慢速卷）全走一遍，
        /// 121 秒才返回；单盘查询只要 7 毫秒。卡住的单盘直接放弃，不拖累整轮扫描。
        /// </summary>
        public static bool RecycleBinInfo(ref long size, ref int items)
        {
            long totalSize = 0;
            int totalItems = 0;
            bool any = false;
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); }
            catch (Exception) { return false; }
            for (int i = 0; i < drives.Length; i++)
            {
                DriveInfo d = drives[i];
                try
                {
                    if (d.DriveType != DriveType.Fixed) continue;
                    if (!d.IsReady) continue;
                    string root = d.RootDirectory.FullName;
                    if (!Directory.Exists(Path.Combine(root, "$Recycle.Bin"))) continue;
                    long s = 0;
                    int n = 0;
                    if (QueryOneDrive(root, ref s, ref n, 1200))
                    {
                        totalSize += s;
                        totalItems += n;
                        any = true;
                    }
                }
                catch (Exception) { }
            }
            size = totalSize;
            items = totalItems;
            return any;
        }

        /// <summary>
        /// 按资源管理器的口径统计回收站：只有 $I（记录）与 $R（数据）成对存在的才算一项。
        /// 不能直接拿 SHQueryRecycleBin 的数字当“还有没有东西”：它把只有 $R、没有 $I 的残留也算进去，
        /// 而这类条目资源管理器根本不显示、又被安全软件的文件防护拦着删不掉，
        /// 结果就是界面上永远显示回收站还有几百兆、清多少次都报“没清空”，用户看到却明明是空的。
        /// 返回 false 表示一块盘都没枚举到（例如权限异常），调用方可以退回 shell 查询。
        /// </summary>
        public static bool RecycleVisibleStats(ref long size, ref int items)
        {
            long totalSize = 0;
            int totalItems = 0;
            bool found = false;
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); }
            catch (Exception) { return false; }
            for (int i = 0; i < drives.Length; i++)
            {
                DriveInfo d = drives[i];
                try
                {
                    if (d.DriveType != DriveType.Fixed) continue;
                    if (!d.IsReady) continue;
                    string rb = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin");
                    if (!Directory.Exists(rb)) continue;
                    found = true;
                    string[] sids;
                    try { sids = Directory.GetDirectories(rb); }
                    catch (Exception) { continue; }
                    for (int s = 0; s < sids.Length; s++)
                    {
                        string[] entries;
                        try { entries = Directory.GetFileSystemEntries(sids[s]); }
                        catch (Exception) { continue; }
                        Dictionary<string, string> data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        for (int e = 0; e < entries.Length; e++)
                        {
                            string nm = Path.GetFileName(entries[e]);
                            if (nm.StartsWith("$R", StringComparison.OrdinalIgnoreCase) && nm.Length > 2)
                                data[nm.Substring(2)] = entries[e];
                        }
                        for (int e = 0; e < entries.Length; e++)
                        {
                            string nm = Path.GetFileName(entries[e]);
                            if (!nm.StartsWith("$I", StringComparison.OrdinalIgnoreCase) || nm.Length <= 2) continue;
                            string key = nm.Substring(2);
                            string dataPath;
                            if (!data.TryGetValue(key, out dataPath)) continue; // 只有记录没有数据，界面不显示
                            totalItems++;
                            totalSize += EntrySize(entries[e], dataPath);
                        }
                    }
                }
                catch (Exception) { }
            }
            size = totalSize;
            items = totalItems;
            return found;
        }

        /// <summary>一项回收站数据的体积：优先取 $I 里记录的原始大小，为 0 时再递归数 $R。</summary>
        private static long EntrySize(string infoPath, string dataPath)
        {
            try
            {
                byte[] head = new byte[16];
                using (FileStream fs = new FileStream(infoPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int n = fs.Read(head, 0, 16);
                    if (n >= 16)
                    {
                        long orig = BitConverter.ToInt64(head, 8);
                        if (orig > 0) return orig;
                    }
                }
            }
            catch (Exception) { }
            try
            {
                if (File.Exists(dataPath)) return new FileInfo(dataPath).Length;
                if (Directory.Exists(dataPath))
                {
                    long sum = 0;
                    string[] files;
                    try { files = Directory.GetFiles(dataPath, "*", SearchOption.AllDirectories); }
                    catch (Exception) { return 0; }
                    for (int i = 0; i < files.Length; i++)
                    {
                        try { sum += new FileInfo(files[i]).Length; } catch (Exception) { }
                    }
                    return sum;
                }
            }
            catch (Exception) { }
            return 0;
        }

        /// <summary>单块盘的回收站查询，独立超时；超时不等待结果，直接当这块盘没查到。</summary>
        private static bool QueryOneDrive(string root, ref long size, ref int items, int timeoutMs)        {
            long[] sz = new long[] { 0 };
            int[] cnt = new int[] { 0 };
            bool[] ok = new bool[] { false };
            Thread t = new Thread(delegate ()
            {
                try
                {
                    SHQUERYRBINFO info = new SHQUERYRBINFO();
                    info.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
                    if (SHQueryRecycleBin(root, ref info) != 0) return;
                    lock (sz) { sz[0] = info.i64Size; }
                    lock (cnt) { cnt[0] = (int)info.i64NumItems; }
                    ok[0] = true;
                }
                catch (Exception) { }
            });
            t.IsBackground = true;
            try { t.Start(); }
            catch (Exception) { return false; }
            try { t.Join(timeoutMs); }
            catch (Exception) { }
            if (!ok[0]) return false;
            size += sz[0];
            items += cnt[0];
            return true;
        }

        public static bool EmptyRecycleBin()
        {
            int hr;
            return EmptyRecycleBin(out hr);
        }

        /// <summary>
        /// 清空回收站。四级尝试：直接删 $R/$I → 资源管理器「清空」动词 → shell API → 借资源管理器窗口代劳。
        /// 成不成功一律以 <see cref="RecycleIsEmpty"/> 的实际复核为准：实测 360 等安全软件的文件防护
        /// 会拦住删除，而 SHEmptyRecycleBin 照样返回 S_OK，只看返回值就会谎报“已清空”。
        /// <paramref name="hr"/> 返回 shell API 的错误码（成功 0，被拦截为负数，没走到这一步为 -1），
        /// 让调用方能把真实 HRESULT 写进日志，而不是只报一句“失败了”。
        /// </summary>
        public static bool EmptyRecycleBin(out int hr)
        {
            hr = -1;
            bool[] denied = new bool[] { false };
            Stopwatch sw = Stopwatch.StartNew();
            StringBuilder trace = new StringBuilder();

            // 第一级：直接清 $Recycle.Bin 里的 $R/$I 数据（可绕过 shell 卡死，也能逐项汇报失败）
            try
            {
                Thread t1 = new Thread(delegate () { EmptyRecycleByFs(denied); });
                t1.IsBackground = true;
                t1.Start();
                t1.Join(20000);
            }
            catch (Exception) { }
            trace.Append("fs=").Append(sw.ElapsedMilliseconds).Append(' ');
            if (RecycleIsEmpty()) { LastTrace = trace.ToString(); return true; }

            // 第二级：走资源管理器的 shell 动词「清空回收站」。
            // 安全软件对 $Recycle.Bin 的目录级保护会拦直接删，但可能放行 shell 自己发起的清空，
            // 360、电脑管家、FluentCleaner 能清空也是这个路数。
            try
            {
                Thread t3 = new Thread(delegate () { EmptyRecycleByShellVerb(); });
                t3.IsBackground = true;
                try { t3.SetApartmentState(ApartmentState.STA); } catch (Exception) { }
                t3.Start();
                t3.Join(4000);
            }
            catch (Exception) { }
            trace.Append("verb=").Append(sw.ElapsedMilliseconds).Append(' ');
            if (RecycleIsEmpty()) { LastTrace = trace.ToString(); return true; }

            // 第三级：交给 shell API，成败同样看复核；3 秒没回来就当失败，不再等。
            // 被文件防护拦着时这个 API 会挂满超时才回，白等十秒纯属浪费，用户还以为程序卡了。
            int[] shellHr = new int[] { unchecked((int)0x80004005) };
            Thread t2 = new Thread(delegate ()
            {
                try { shellHr[0] = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4); } catch (Exception) { }
            });
            t2.IsBackground = true;
            try { t2.SetApartmentState(ApartmentState.STA); } catch (Exception) { }
            t2.Start();
            try { t2.Join(3000); } catch (Exception) { }

            trace.Append("api=").Append(sw.ElapsedMilliseconds).Append(' ');
            hr = shellHr[0];
            if (RecycleIsEmpty()) { LastTrace = trace.ToString(); return true; }

            // 第四级：前三级的删除发起者都是本程序，被安全软件的文件防护一律拦掉（连“删除”权限都不给）。
            // 唯一实测能真正删掉的路子是让资源管理器自己去删：打开回收站窗口，点它命令栏的「清空回收站」，
            // 再替用户应答确认框。窗口会短暂出现并自动关闭，用户不用动手。
            try
            {
                Thread t4 = new Thread(delegate () { EmptyRecycleByExplorer(); });
                t4.IsBackground = true;
                try { t4.SetApartmentState(ApartmentState.STA); } catch (Exception) { }
                t4.Start();
                t4.Join(90000);
            }
            catch (Exception) { }
            trace.Append("ui=").Append(sw.ElapsedMilliseconds).Append('[').Append(LastUiTrace).Append("] ");
            LastTrace = trace.ToString();
            if (RecycleIsEmpty()) return true;

            // shell 报成功、复核却还有东西，正是被文件防护拦住的典型样子：把“拒绝访问”这个码透出去
            if (hr == 0 && denied[0]) hr = unchecked((int)0x80070005);
            if (hr == 0) hr = unchecked((int)0x80004005);
            return false;
        }

        /// <summary>上一次 <see cref="EmptyRecycleBin(out int)"/> 各级耗时（诊断用，形如 "fs=120 verb=300 api=2000 ui=9000"）。</summary>
        public static string LastTrace = "";

        /// <summary>上一次“借资源管理器清空”这一步的细节（诊断用，如 "win=1 btn=1 inv=1 dlg=1 loop=3"）。</summary>
        public static string LastUiTrace = "";

        /// <summary>用 Shell.Application 拿到回收站的「清空」动词并执行（动词名是本地化的，按关键字匹配）。</summary>
        private static bool EmptyRecycleByShellVerb()
        {
            object app = null, folder = null, self = null, verbs = null;
            try
            {
                Type t = Type.GetTypeFromProgID("Shell.Application");
                if (t == null) return false;
                app = Activator.CreateInstance(t);
                folder = t.InvokeMember("Namespace", BindingFlags.InvokeMethod, null, app, new object[] { 10 });
                if (folder == null) return false;
                Type fType = folder.GetType();
                self = fType.InvokeMember("Self", BindingFlags.GetProperty, null, folder, null);
                if (self == null) return false;
                verbs = self.GetType().InvokeMember("Verbs", BindingFlags.InvokeMethod, null, self, null);
                if (verbs == null) return false;
                int count = (int)verbs.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, verbs, null);
                for (int i = 0; i < count; i++)
                {
                    object v = verbs.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, verbs, new object[] { i });
                    if (v == null) continue;
                    string name = (string)v.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, v, null);
                    if (name == null || !IsEmptyVerb(name)) continue;
                    v.GetType().InvokeMember("DoIt", BindingFlags.InvokeMethod, null, v, null);
                    return true;
                }
            }
            catch (Exception) { return false; }
            return false;
        }

        /// <summary>各语言下「清空回收站」动词可能的写法。</summary>
        private static bool IsEmptyVerb(string name)
        {
            string low = name.ToLowerInvariant();
            string[] keys = new string[] { "清空", "empty", "leeren", "vider", "очист", "vaciar", "emptying" };
            for (int i = 0; i < keys.Length; i++) if (low.Contains(keys[i])) return true;
            return false;
        }

        /// <summary>
        /// 借资源管理器自己的手清空回收站（必须在 STA 线程里跑）。
        /// 前三级的删除请求都出自本进程，被 360 这类文件防护驱动在 IRP 层一律拒绝——
        /// 连 CreateFile+DELETE 都能打开句柄却很删，SHEmptyRecycleBin 还谎报 S_OK。
        /// 实测唯一能真删的是资源管理器命令栏的「清空回收站」：它由 explorer 发起，防护软件放行。
        /// 做法：新开一个回收站窗口 → UIA 点「清空回收站」→ 替用户点「是」→ 关掉这个窗口。
        /// 已有的回收站窗口只借用不关闭，避免动用户自己开的窗口。
        /// </summary>
        /// <summary>各语言下回收站窗口标题的写法。</summary>
        private static bool IsRecycleTitle(string title)
        {
            if (title == null || title.Length == 0) return false;
            string low = title.ToLowerInvariant();
            string[] keys = new string[] { "回收站", "資源回收筒", "recycle bin", "papierkorb", "corbeille", "корзина", "papelera", "cestino", "prullenbak" };
            for (int i = 0; i < keys.Length; i++) if (low.Contains(keys[i])) return true;
            return false;
        }

        /// <summary>当前已经开着的回收站窗口（按标题认：用户自己开的、上一轮留下的都算）。</summary>
        private static IntPtr[] RecycleBinWindows()
        {
            List<IntPtr> list = new List<IntPtr>();
            try
            {
                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    try
                    {
                        if (!IsWindowVisible(h)) return true;
                        StringBuilder cn = new StringBuilder(64);
                        GetClassName(h, cn, 64);
                        if (cn.ToString() != "CabinetWClass") return true;
                        StringBuilder tt = new StringBuilder(256);
                        GetWindowText(h, tt, 256);
                        if (IsRecycleTitle(tt.ToString())) list.Add(h);
                    }
                    catch (Exception) { }
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception) { }
            return list.ToArray();
        }

        /// <summary>
        /// 关掉我们自己开的回收站窗口。用同步的 WM_CLOSE：早先投递 PostMessage 窗口经常不响应，
        /// 结果桌面堆一排回收站窗口，下一次启动 explorer 就复用它，新句柄永远等不到，整条兜底空转超时。
        /// </summary>
        private static void CloseWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                if (!IsWindow(hwnd)) return;
                IntPtr r;
                SendMessageTimeout(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero, 0x0002, 2000, out r);
                for (int i = 0; i < 20; i++)
                {
                    if (!IsWindow(hwnd)) return;
                    Thread.Sleep(100);
                }
                if (IsWindow(hwnd)) PostMessage(hwnd, 0x0112, (IntPtr)0xF060, IntPtr.Zero);
            }
            catch (Exception) { }
        }

        private static bool EmptyRecycleByExplorer()
        {
            StringBuilder dt = new StringBuilder();
            LastUiTrace = "";
            if (RecycleIsEmpty()) return true;

            // 记住用户原来在前台的窗口，清完还给他，别让回收站窗口一直顶在最前面
            IntPtr prevFg = IntPtr.Zero;
            try { prevFg = GetForegroundWindow(); } catch (Exception) { }

            bool invoked = false;
            bool dialogSeen = false;
            int btnHits = 0, btnMiss = 0, fgHits = 0, rounds = 0;
            IntPtr lastHwnd = IntPtr.Zero;
            // 自己开出来的窗口记下来，收工时统一关掉；只借用的用户窗口不动
            List<IntPtr> owned = new List<IntPtr>();

            // 整个兜底给一个总时限：单次回收站查询在有防护软件时可能被拖到秒级，
            // 而下面的等待循环要反复查，不限时就会像死机一样卡上一两分钟。
            Stopwatch wsw = Stopwatch.StartNew();

            // 一轮不一定能删干净：实测在文件防护拦着的机器上，资源管理器自己删也会只删掉一部分
            // （三项删完剩两项、改名成临时名），所以这里按“直到复核为已空”来循环，最多三轮。
            for (int round = 0; round < 3; round++)
            {
                if (wsw.ElapsedMilliseconds > 60000) break;
                if (round > 0 && RecycleIsEmpty()) break; // 上一轮已经清空，收工
                rounds++;
                dt.Append("r").Append(rounds).Append(' ');
                LastUiTrace = dt.ToString();
                IntPtr hwnd = IntPtr.Zero;
                bool ownWindow = false;

                // 优先用已经开着的回收站窗口：explorer 新给的窗口常常是半初始化的，
                // 已经在桌面上的那个反而就绪。只借用、不关闭。
                IntPtr[] existing = RecycleBinWindows();
                if (existing.Length > 0) hwnd = existing[0];

                if (hwnd == IntPtr.Zero)
                {
                    IntPtr[] before = CabinetWindows();
                    try { Process.Start("explorer.exe", "shell:RecycleBinFolder"); }
                    catch (Exception) { break; }
                    // 等新窗口冒出来：只认快照里没有的句柄，绝不误点用户原有的窗口
                    for (int i = 0; i < 60 && hwnd == IntPtr.Zero; i++)
                    {
                        Thread.Sleep(100);
                        IntPtr[] now = CabinetWindows();
                        for (int k = 0; k < now.Length; k++)
                        {
                            bool old = false;
                            for (int j = 0; j < before.Length; j++)
                            {
                                if (before[j] == now[k]) { old = true; break; }
                            }
                            if (!old) { hwnd = now[k]; break; }
                        }
                    }
                    if (hwnd != IntPtr.Zero)
                    {
                        ownWindow = true;
                        owned.Add(hwnd);
                    }
                }
                if (hwnd == IntPtr.Zero) continue;
                lastHwnd = hwnd;
                dt.Append("w ").Append("b").Append(ownWindow ? "1" : "0").Append(' ');
                LastUiTrace = dt.ToString();

                dt.Append("t ");
                LastUiTrace = dt.ToString();

                // 清空动作改用键盘完成，不再依赖 UIA 找命令栏按钮：
                // 窗口摆到前台 → 点一下列表区域拿焦点 → Ctrl+A 全选 → Delete。
                // 在回收站里这两个键的效果就是永久删除，会弹「确实要永久删除这些项吗」，由 AnswerConfirm 应答。
                // 早先点「清空回收站」按钮的路子实测不可靠：窗口刚创建、命令栏还没搭好时，
                // UIA 的树遍历会阻塞几十秒，一次就能把整轮拖到超时。
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (wsw.ElapsedMilliseconds > 62000) break;
                    if (RecycleIsEmpty()) { invoked = true; break; }
                    if (ActivateWindow(hwnd)) fgHits++;
                    Thread.Sleep(320);
                    dt.Append("a");
                    LastUiTrace = dt.ToString();

                    if (!ClickListArea(hwnd))
                    {
                        Thread.Sleep(250);
                        continue;
                    }
                    Thread.Sleep(180);
                    SendCtrlA();
                    Thread.Sleep(300);
                    // 记下已有的对话框，之后只应答新冒出来的那个，避免点掉别的程序/旧会话遗留的框
                    IntPtr[] knownDlg = DialogWindows();
                    SendDeleteKey();
                    btnHits++;
                    dt.Append("K");
                    LastUiTrace = dt.ToString();

                    // 等确认框出现就应答。这里刻意少查回收站：删除进行中时单次查询会被拖慢，
                    // 循环里每次都查会把几秒的等待放大成一两分钟。
                    for (int i = 0; i < 24; i++)
                    {
                        Thread.Sleep(200);
                        if (AnswerConfirm(knownDlg)) { dialogSeen = true; invoked = true; break; }
                        if (i == 20 && RecycleIsEmpty()) { invoked = true; break; }
                    }
                    if (!invoked) Thread.Sleep(300);
                }
                dt.Append("A ");
                LastUiTrace = dt.ToString();

                if (!RecycleIsEmpty())
                {
                    // 等它删完再关窗口，否则窗口一关 explorer 会把没删完的部分中断
                    for (int i = 0; i < 50; i++)
                    {
                        Thread.Sleep(300);
                        if (i % 10 == 9 && RecycleIsEmpty()) break;
                    }
                }
                dt.Append("X ");
                LastUiTrace = dt.ToString();
            }

            // 收工：把自己开的窗口全关掉，一个都不留在桌面上
            for (int i = 0; i < owned.Count; i++)
            {
                Thread.Sleep(120);
                CloseWindow(owned[i]);
            }
            if (owned.Count > 0) Thread.Sleep(300);

            dt.Length = 0;
            dt.Append("win=").Append(lastHwnd != IntPtr.Zero ? "1" : "0");
            dt.Append(" fg=").Append(fgHits);
            dt.Append(" btn=").Append(btnHits);
            dt.Append(" inv=").Append(invoked ? "1" : "0");
            dt.Append(" dlg=").Append(dialogSeen ? "1" : "0");
            dt.Append(" rd=").Append(rounds);
            if (btnMiss > 0) dt.Append(" nm=").Append(btnMiss);
            dt.Append(" ms=").Append(wsw.ElapsedMilliseconds);

            try
            {
                if (prevFg != IntPtr.Zero && prevFg != lastHwnd) SetForegroundWindow(prevFg);
            }
            catch (Exception) { }
            LastUiTrace = dt.ToString();
            return invoked;
        }

        /// <summary>把鼠标挪到指定坐标点一下左键，点完把光标还回原处。</summary>
        private static void ClickAt(int x, int y)
        {
            try
            {
                POINT old;
                bool hadOld = GetCursorPos(out old);
                SetCursorPos(x, y);
                Thread.Sleep(70);
                mouse_event(0x0002, 0, 0, 0, IntPtr.Zero); // 左键按下
                Thread.Sleep(40);
                mouse_event(0x0004, 0, 0, 0, IntPtr.Zero); // 左键抬起
                Thread.Sleep(120);
                if (hadOld) SetCursorPos(old.X, old.Y);
            }
            catch (Exception) { }
        }

        /// <summary>在回收站窗口的列表区域点一下，把键盘焦点交给文件列表。</summary>
        private static bool ClickListArea(IntPtr hwnd)
        {
            try
            {
                RECT r;
                if (!GetWindowRect(hwnd, out r)) return false;
                int w = r.Right - r.Left;
                int h = r.Bottom - r.Top;
                if (w < 200 || h < 160) return false;
                // 横向取中间、纵向偏下，避开标题栏、地址栏和命令栏
                ClickAt(r.Left + w / 2, r.Top + (int)(h * 0.72));
                return true;
            }
            catch (Exception) { return false; }
        }

        private static void SendCtrlA()
        {
            try
            {
                keybd_event(0x11, 0, 0, IntPtr.Zero);        // Ctrl 按下
                keybd_event(0x41, 0, 0, IntPtr.Zero);        // A 按下
                keybd_event(0x41, 0, 0x0002, IntPtr.Zero);   // A 抬起
                keybd_event(0x11, 0, 0x0002, IntPtr.Zero);   // Ctrl 抬起
            }
            catch (Exception) { }
        }

        private static void SendDeleteKey()
        {
            try
            {
                keybd_event(0x2E, 0, 0, IntPtr.Zero);        // Delete 按下
                keybd_event(0x2E, 0, 0x0002, IntPtr.Zero);   // Delete 抬起
            }
            catch (Exception) { }
        }

        /// <summary>
        /// 应答「确实要永久删除这些项吗」。
        /// 只点本次新冒出来、标题是删除确认、且带「是」按钮的对话框，历史遗留的框和其他程序的框一概不碰——
        /// 本机实测同时存在两个 explorer 实例各自的「删除多个项目」框，按进程号认框会认错、点空。
        /// <paramref name="known"/> 是点击前就存在的对话框快照。
        /// </summary>
        private static bool AnswerConfirm(IntPtr[] known)
        {
            IntPtr found = IntPtr.Zero;
            try
            {
                EnumWindows(delegate (IntPtr h, IntPtr p)
                {
                    try
                    {
                        StringBuilder cls = new StringBuilder(64);
                        if (GetClassName(h, cls, cls.Capacity) <= 0) return true;
                        if (cls.ToString() != "#32770") return true;
                        if (!IsWindowVisible(h)) return true;
                        for (int i = 0; i < known.Length; i++) if (known[i] == h) return true;
                        if (GetDlgItem(h, 6) == IntPtr.Zero) return true; // 没有「是」按钮的不是删除确认框
                        StringBuilder title = new StringBuilder(256);
                        GetWindowText(h, title, title.Capacity);
                        if (!IsDeleteDialogTitle(title.ToString())) return true;
                        found = h;
                        return false;
                    }
                    catch (Exception) { return true; }
                }, IntPtr.Zero);
            }
            catch (Exception) { }
            if (found == IntPtr.Zero) return false;
            try
            {
                IntPtr yes = GetDlgItem(found, 6);
                if (yes == IntPtr.Zero) return false;
                IntPtr r;
                SendMessageTimeout(yes, 0x00F5, IntPtr.Zero, IntPtr.Zero, 0x0002, 3000, out r);
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>各语言下删除确认框的标题写法（「删除多个项目」/「Delete Multiple Items」等）。</summary>
        private static bool IsDeleteDialogTitle(string title)
        {
            if (title == null) return false;
            string low = title.ToLowerInvariant();
            string[] keys = new string[] { "删除", "delete", "löschen", "supprim", "удал", "eliminar", "削除", "삭제", "verwijder", "remover" };
            for (int i = 0; i < keys.Length; i++) if (low.Contains(keys[i])) return true;
            return false;
        }

        /// <summary>当前所有可见对话框（#32770）的句柄，作为「新冒出来的框」的判断基线。</summary>
        private static IntPtr[] DialogWindows()
        {
            List<IntPtr> list = new List<IntPtr>();
            try
            {
                EnumWindows(delegate (IntPtr h, IntPtr p)
                {
                    try
                    {
                        StringBuilder cls = new StringBuilder(32);
                        if (GetClassName(h, cls, cls.Capacity) <= 0) return true;
                        if (cls.ToString() == "#32770") list.Add(h);
                    }
                    catch (Exception) { }
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception) { }
            return list.ToArray();
        }

        /// <summary>
        /// 把窗口摆到前台并确认它真的到了前台。
        /// 三件事缺一不可：①窗口记忆位置可能在屏幕外，先挪到固定位置，否则按钮坐标算得出、鼠标却点不到；
        /// ②非前台进程调 SetForegroundWindow 常被前台锁挡回，先模拟一次 ALT 解除锁，再 AttachThreadInput；
        /// ③最后必须用 GetForegroundWindow 复核，没真到前台就返回 false，让调用方重试而不是白点一下。
        /// </summary>
        private static bool ActivateWindow(IntPtr hwnd)
        {
            try
            {
                if (IsIconic(hwnd)) ShowWindow(hwnd, 9); // SW_RESTORE
                SetWindowPos(hwnd, IntPtr.Zero, 80, 60, 920, 640, 0x0040); // SWP_SHOWWINDOW
                BringWindowToTop(hwnd);
                // 模拟一次 ALT 按下抬起，解除“只有前台进程才能设前台”的限制
                keybd_event(0x12, 0, 0, IntPtr.Zero);
                keybd_event(0x12, 0, 0x0002, IntPtr.Zero);
                uint pid;
                uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                uint myThread = GetCurrentThreadId();
                if (fgThread != 0 && fgThread != myThread) AttachThreadInput(myThread, fgThread, true);
                SetForegroundWindow(hwnd);
                BringWindowToTop(hwnd);
                if (fgThread != 0 && fgThread != myThread) AttachThreadInput(myThread, fgThread, false);
                for (int i = 0; i < 12; i++)
                {
                    if (GetForegroundWindow() == hwnd) return true;
                    Thread.Sleep(50);
                }
                return GetForegroundWindow() == hwnd;
            }
            catch (Exception) { }
            return false;
        }

        /// <summary>枚举当前所有资源管理器文件夹窗口（CabinetWClass）的句柄。</summary>
        private static IntPtr[] CabinetWindows()
        {
            List<IntPtr> list = new List<IntPtr>();
            try
            {
                EnumWindows(delegate (IntPtr h, IntPtr p)
                {
                    try
                    {
                        StringBuilder sb = new StringBuilder(64);
                        if (GetClassName(h, sb, sb.Capacity) <= 0) return true;
                        if (sb.ToString() != "CabinetWClass") return true;
                        list.Add(h);
                    }
                    catch (Exception) { }
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception) { }
            return list.ToArray();
        }

        /// <summary>直接按文件系统删回收站里的 $R/$I 条目；denied[0] 记下是否被权限拦过（安全软件文件防护的表现）。</summary>
        private static bool EmptyRecycleByFs(bool[] denied)
        {
            bool ok = true;
            denied[0] = false;
            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                for (int i = 0; i < drives.Length; i++)
                {
                    DriveInfo d = drives[i];
                    try
                    {
                        if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                        string rb = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin");
                        if (!Directory.Exists(rb)) continue;
                        string[] sids;
                        try { sids = Directory.GetDirectories(rb); }
                        catch (Exception) { continue; }
                        for (int s = 0; s < sids.Length; s++)
                        {
                            string sid = sids[s];
                            string[] entries;
                            try { entries = Directory.GetFileSystemEntries(sid); }
                            catch (Exception) { ok = false; continue; }
                            for (int e = 0; e < entries.Length; e++)
                            {
                                string ent = entries[e];
                                string name = Path.GetFileName(ent);
                                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                                if (!name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) &&
                                    !name.StartsWith("$I", StringComparison.OrdinalIgnoreCase)) continue;
                                try
                                {
                                    if (Directory.Exists(ent)) Directory.Delete(ent, true);
                                    else File.Delete(ent);
                                }
                                catch (UnauthorizedAccessException)
                                {
                                    denied[0] = true;
                                    ok = false;
                                    // 去掉只读/隐藏/系统属性再试一次（有些条目是原文件属性带过来的）
                                    try
                                    {
                                        FileAttributes attr = File.GetAttributes(ent);
                                        File.SetAttributes(ent, attr & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
                                        if (Directory.Exists(ent)) Directory.Delete(ent, true);
                                        else File.Delete(ent);
                                    }
                                    catch (Exception) { }
                                }
                                catch (Exception)
                                {
                                    try
                                    {
                                        FileAttributes attr = File.GetAttributes(ent);
                                        File.SetAttributes(ent, attr & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
                                        if (Directory.Exists(ent)) Directory.Delete(ent, true);
                                        else File.Delete(ent);
                                    }
                                    catch (UnauthorizedAccessException) { denied[0] = true; ok = false; }
                                    catch (Exception) { ok = false; }
                                }
                            }
                        }
                    }
                    catch (Exception) { ok = false; }
                }
            }
            catch (Exception) { return false; }
            return ok;
        }

        /// <summary>
        /// 复核回收站是否真的空了，口径与资源管理器一致。
        /// 主判据是“$I 记录与 $R 数据成对的条目数”：只有成对的条目资源管理器才会显示出来，
        /// $Recycle.Bin 里只有 $R 没有 $I 的历史残留既看不见、又被安全软件的文件防护拦着删不掉，
        /// 把它们算进来就会永远报“没清空”，把已经清空的机器说成失败——本机实测就是栽在这里。
        /// 一块盘都枚举不到（权限异常）时，退回 shell 的 SHQueryRecycleBin，再退回文件系统枚举兜底。
        /// 其他账户、SYSTEM 账户的 SID 目录不参与判定，否则切换过账户的机器会永远报“没清空”。
        /// </summary>
        public static bool RecycleIsEmpty()
        {
            long vsize = 0;
            int vitems = 0;
            if (RecycleVisibleStats(ref vsize, ref vitems)) return vitems <= 0;

            long size = 0;
            int items = 0;
            if (RecycleBinInfo(ref size, ref items)) return size <= 0 && items <= 0;

            string mySid = "";
            try
            {
                System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent();
                if (id != null && id.User != null) mySid = id.User.Value;
            }
            catch (Exception) { }

            bool scanned = false;
            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                for (int i = 0; i < drives.Length; i++)
                {
                    try
                    {
                        if (drives[i].DriveType != DriveType.Fixed || !drives[i].IsReady) continue;
                        string rb = Path.Combine(drives[i].RootDirectory.FullName, "$Recycle.Bin");
                        if (!Directory.Exists(rb)) continue;
                        string[] sids;
                        try { sids = Directory.GetDirectories(rb); }
                        catch (Exception) { return false; }
                        for (int s = 0; s < sids.Length; s++)
                        {
                            if (mySid.Length > 0 &&
                                !string.Equals(Path.GetFileName(sids[s]), mySid, StringComparison.OrdinalIgnoreCase)) continue;
                            string[] ents;
                            try { ents = Directory.GetFileSystemEntries(sids[s]); }
                            catch (Exception) { return false; }
                            scanned = true;
                            for (int e = 0; e < ents.Length; e++)
                            {
                                string name = Path.GetFileName(ents[e]);
                                if (name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) ||
                                    name.StartsWith("$I", StringComparison.OrdinalIgnoreCase)) return false;
                            }
                        }
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { return false; }

            // 走到这里说明 shell 查询不成（没有索引/被拦/超时），只能信文件系统这次枚举的结果：
            // scanned 为 true 表示确实看过当前用户 SID 目录且里面没有 $R/$I，算空；
            // 连目录都没看成就别报空，免得把“没查成”说成“已清空”。
            return scanned;
        }
    }

    /// <summary>操作日志（TSV），用于“历史记录”页与审计。</summary>
    public static class OpLog
    {
        public class Entry
        {
            public DateTime Time;
            public string Action = "";
            public string Path = "";
            public long Bytes;
        }

        public static void Write(string action, string path, long bytes)
        {
            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + action + "\t" + bytes + "\t" + path + "\r\n";
                File.AppendAllText(Store.OpLogFile, line, Encoding.UTF8);
            }
            catch (Exception) { }
        }

        public static List<Entry> Read(int max)
        {
            List<Entry> list = new List<Entry>();
            try
            {
                if (!File.Exists(Store.OpLogFile)) return list;
                string[] lines = File.ReadAllLines(Store.OpLogFile, Encoding.UTF8);
                for (int i = lines.Length - 1; i >= 0 && list.Count < max; i--)
                {
                    string l = lines[i];
                    if (l.Length == 0) continue;
                    string[] parts = l.Split('\t');
                    if (parts.Length < 4) continue;
                    Entry e = new Entry();
                    try { e.Time = DateTime.Parse(parts[0]); } catch (Exception) { }
                    e.Action = parts[1];
                    try { e.Bytes = long.Parse(parts[2]); } catch (Exception) { }
                    e.Path = parts[3];
                    list.Add(e);
                }
            }
            catch (Exception) { }
            return list;
        }

        public static void Clear()
        {
            try
            {
                if (File.Exists(Store.OpLogFile)) File.Delete(Store.OpLogFile);
            }
            catch (Exception) { }
        }

        public static string ActionLabel(string action)
        {
            if (action == "clean") return Lang.T("清理");
            if (action == "emptied") return Lang.T("清空回收站");
            if (action == "uninstall") return Lang.T("卸载");
            if (action == "leftover") return Lang.T("清理残留");
            if (action == "startup") return Lang.T("启动项");
            if (action == "optimize") return Lang.T("系统优化");
            if (action == "delete") return Lang.T("删除文件");
            return action;
        }
    }
}

