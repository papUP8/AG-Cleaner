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

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT p);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extraInfo);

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

        /// <summary>单块盘的回收站查询，独立超时；超时不等待结果，直接当这块盘没查到。</summary>
        private static bool QueryOneDrive(string root, ref long size, ref int items, int timeoutMs)
        {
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
                t3.Join(15000);
            }
            catch (Exception) { }
            trace.Append("verb=").Append(sw.ElapsedMilliseconds).Append(' ');
            if (RecycleIsEmpty()) { LastTrace = trace.ToString(); return true; }

            // 第三级：交给 shell API，成败同样看复核；10 秒没回来就当失败，不再等
            int[] shellHr = new int[] { unchecked((int)0x80004005) };
            Thread t2 = new Thread(delegate ()
            {
                try { shellHr[0] = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4); } catch (Exception) { }
            });
            t2.IsBackground = true;
            try { t2.SetApartmentState(ApartmentState.STA); } catch (Exception) { }
            t2.Start();
            try { t2.Join(10000); } catch (Exception) { }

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
                t4.Join(40000);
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
        private static bool EmptyRecycleByExplorer()
        {
            StringBuilder dt = new StringBuilder();
            LastUiTrace = "";
            if (RecycleIsEmpty()) return true;

            IntPtr[] before = CabinetWindows();
            IntPtr hwnd = IntPtr.Zero;
            try
            {
                Process.Start("explorer.exe", "shell:RecycleBinFolder");
            }
            catch (Exception) { return false; }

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
            if (hwnd == IntPtr.Zero) { LastUiTrace = "nowin"; return false; }

            // 记住用户原来在前台的窗口，清完还给他，别让回收站窗口一直顶在最前面
            IntPtr prevFg = IntPtr.Zero;
            try { prevFg = GetForegroundWindow(); } catch (Exception) { }

            bool invoked = false;
            int btnHits = 0;
            bool dialogSeen = false;
            try
            {
                AutomationElement win = null;
                Condition cls = new PropertyCondition(AutomationElement.ClassNameProperty, "CabinetWClass");
                // 窗口刚出来时 UIA 树可能还没建好，重试几轮
                for (int i = 0; i < 40 && win == null; i++)
                {
                    foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, cls))
                    {
                        try
                        {
                            if (w.Current.NativeWindowHandle == hwnd.ToInt32()) { win = w; break; }
                        }
                        catch (Exception) { }
                    }
                    if (win == null) Thread.Sleep(150);
                }
                dt.Append("win=").Append(win != null ? "1" : "0");

                if (win != null)
                {
                    // 命令栏按钮只在窗口真正位于前台/可见时才响应 Invoke：
                    // 实测透明化、移出屏幕、最小化三种做法按钮都点不动，只能把窗口摆到前面来。
                    // 还有一点：Invoke() 只是“请求”，explorer 忙或窗口没抢到前台时会直接丢弃，
                    // 所以点完必须看结果——既没弹确认框、回收站也没变空，就重新激活再点一次。
                    for (int attempt = 0; attempt < 3 && !invoked; attempt++)
                    {
                        ActivateWindow(hwnd);
                        Thread.Sleep(220);
                        AutomationElement btn = FindButtonByName(win, true);
                        if (btn == null) { Thread.Sleep(300); continue; }
                        btnHits++;
                        // 记下已有的对话框，之后只应答新冒出来的那个，避免点掉别的程序/旧会话遗留的框
                        IntPtr[] knownDlg = DialogWindows();
                        // 这里一定要用真实鼠标点击，不能用 InvokePattern：Invoke 是同步跨进程调用，
                        // 点「清空回收站」会弹出模态确认框，explorer 在框关掉之前不会返回，
                        // 于是点的人自己卡死在自己弹出的框上——实测能卡满 40 秒等到外层超时。
                        if (!ClickElement(btn)) { Thread.Sleep(300); continue; }

                        // 等确认框出现就应答，或者等它自己开始清
                        for (int i = 0; i < 30; i++)
                        {
                            Thread.Sleep(100);
                            if (AnswerConfirm(knownDlg)) { dialogSeen = true; invoked = true; break; }
                            if (RecycleIsEmpty()) { invoked = true; break; }
                        }
                        if (!invoked) Thread.Sleep(300);
                    }
                }
            }
            catch (Exception) { }
            dt.Append(" btn=").Append(btnHits).Append(" inv=").Append(invoked ? "1" : "0");

            if (invoked && !RecycleIsEmpty())
            {
                // 等它删完再关窗口，否则窗口一关 explorer 会把没删完的部分中断
                for (int i = 0; i < 60; i++)
                {
                    if (RecycleIsEmpty()) break;
                    Thread.Sleep(200);
                }
            }
            dt.Append(" dlg=").Append(dialogSeen ? "1" : "0");

            Thread.Sleep(200);
            try { PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); } catch (Exception) { }
            try
            {
                if (prevFg != IntPtr.Zero && prevFg != hwnd) SetForegroundWindow(prevFg);
            }
            catch (Exception) { }
            LastUiTrace = dt.ToString();
            return invoked;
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
                SendMessage(yes, 0x00F5, IntPtr.Zero, IntPtr.Zero);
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

        /// <summary>对控件做一次真实鼠标点击（按 UIA 给的位置），点完把鼠标挪回原处。
        /// 之所以不用 InvokePattern：它同步等目标处理完才返回，碰上会弹模态框的按钮就把自己卡住。</summary>
        private static bool ClickElement(AutomationElement e)
        {
            POINT old = new POINT();
            bool hadOld = false;
            try
            {
                System.Windows.Rect r = e.Current.BoundingRectangle;
                if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return false;
                int x = (int)(r.Left + r.Width / 2.0);
                int y = (int)(r.Top + r.Height / 2.0);
                hadOld = GetCursorPos(out old);
                SetCursorPos(x, y);
                Thread.Sleep(70);
                mouse_event(0x0002, 0, 0, 0, IntPtr.Zero); // 左键按下
                Thread.Sleep(40);
                mouse_event(0x0004, 0, 0, 0, IntPtr.Zero); // 左键抬起
                Thread.Sleep(120);
                if (hadOld) SetCursorPos(old.X, old.Y);
                return true;
            }
            catch (Exception) { }
            try { if (hadOld) SetCursorPos(old.X, old.Y); } catch (Exception) { }
            return false;
        }

        /// <summary>把窗口摆到前台（SetForegroundWindow 对非前台进程有限制，借 AttachThreadInput 提高成功率）。</summary>
        private static void ActivateWindow(IntPtr hwnd)
        {
            try
            {
                ShowWindow(hwnd, 9); // SW_RESTORE
                BringWindowToTop(hwnd);
                uint pid;
                uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                uint myThread = GetCurrentThreadId();
                if (fgThread != 0 && fgThread != myThread)
                {
                    AttachThreadInput(myThread, fgThread, true);
                    SetForegroundWindow(hwnd);
                    AttachThreadInput(myThread, fgThread, false);
                }
                SetForegroundWindow(hwnd);
            }
            catch (Exception) { }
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

        /// <summary>在窗口里找命令栏按钮；emptyOnly=false 时返回第一个按钮（调试用）。</summary>
        private static AutomationElement FindButtonByName(AutomationElement win, bool emptyOnly)
        {
            try
            {
                AutomationElementCollection all = win.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                for (int i = 0; i < all.Count; i++)
                {
                    AutomationElement e = all[i];
                    try
                    {
                        if (e.Current.ControlType != ControlType.Button) continue;
                        if (!emptyOnly) return e;
                        string n = e.Current.Name;
                        if (n != null && n.Length > 0 && IsEmptyVerb(n)) return e;
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            return null;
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
        /// 主判据用 shell 的 SHQueryRecycleBin：用户在回收站里看到的条目数就是它。
        /// 不能拿文件系统枚举当主判据——$Recycle.Bin 里常躺着配对不全的历史脏文件
        /// （没有 $I 的 $R、孤立的 $I*.tmp、非 $R/$I 前缀的残留），shell 根本不认、界面也不显示，
        /// 谁都没权限删；按文件系统判就会永远报“没清空”，把已经成功的清空说成失败。
        /// 只有 shell 查询本身失败（没有索引、被拦、超时）时，才退回文件系统枚举当前用户 SID 目录兜底。
        /// 其他账户、SYSTEM 账户的 SID 目录不参与判定，否则切换过账户的机器会永远报“没清空”。
        /// </summary>
        public static bool RecycleIsEmpty()
        {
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

