using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AGCleaner
{
    public static class Program
    {
        public static string Version = "1.9.42";

        private static Icon _appIcon;

        /// <summary>窗口与任务栏用的图标：优先取编译进 exe 的多尺寸 ico，取不到再退回 exe 自身图标。</summary>
        public static Icon AppIcon()
        {
            if (_appIcon != null) return _appIcon;
            try
            {
                using (System.IO.Stream s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                {
                    if (s != null) _appIcon = new Icon(s);
                }
            }
            catch (Exception) { }
            if (_appIcon == null)
            {
                try { _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
                catch (Exception) { }
            }
            if (_appIcon == null) _appIcon = SystemIcons.Application;
            return _appIcon;
        }

        /// <summary>截图诊断用：在控件树里找第一个列表控件。</summary>
        private static VList FindList(Control c)
        {
            if (c == null) return null;
            VList v = c as VList;
            if (v != null) return v;
            for (int i = 0; i < c.Controls.Count; i++)
            {
                v = FindList(c.Controls[i]);
                if (v != null) return v;
            }
            return null;
        }

        [STAThread]
        public static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.AddMessageFilter(new WheelRouter());

            Core.Settings startSettings = Core.Settings.Load();
            Lang.Set(startSettings.Language);
            Theme.ApplyMode(startSettings.ThemeMode, Theme.SystemLight());

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
            {
                ReportCrash(e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                ReportCrash(e.ExceptionObject as Exception);
            };

            // 语言自检：--langdump 导出中文词表及各语言覆盖情况；--langcheck 按外部清单核对缺失
            if (args.Length >= 2 && args[0] == "--langdump")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                string[] langs = new string[] { "en", "zhhant", "de", "fr", "ru", "es" };
                sb.AppendLine("key\t" + string.Join("\t", langs));
                foreach (string key in Lang.Dict("en").Keys)
                {
                    sb.Append(Esc(key));
                    for (int li = 0; li < langs.Length; li++)
                    {
                        string v = Lang.Dict(langs[li]) != null && Lang.Has(langs[li], key) ? Lang.Dict(langs[li])[key] : "";
                        sb.Append("\t" + Esc(v));
                    }
                    sb.AppendLine();
                }
                System.IO.File.WriteAllText(args[1], sb.ToString(), new System.Text.UTF8Encoding(true));
                return;
            }
            if (args.Length >= 2 && args[0] == "--langcheck")
            {
                string[] langs = new string[] { "en", "zhhant", "de", "fr", "ru", "es" };
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                string[] keys = System.IO.File.ReadAllLines(args[1], System.Text.Encoding.UTF8);
                int miss = 0, total = 0;
                for (int ki = 0; ki < keys.Length; ki++)
                {
                    string k = Unesc(keys[ki]);
                    if (k == null || k.Length == 0) continue;
                    total++;
                    string lacks = "";
                    for (int li = 0; li < langs.Length; li++)
                    {
                        if (!Lang.Has(langs[li], k)) lacks += (lacks.Length > 0 ? "," : "") + langs[li];
                    }
                    if (lacks.Length > 0) { miss++; sb.AppendLine(lacks + "\t" + Esc(k)); }
                }
                sb.AppendLine("TOTAL=" + total + " MISSING=" + miss);
                System.IO.File.WriteAllText(args[1] + ".out.txt", sb.ToString(), new System.Text.UTF8Encoding(true));
                return;
            }
            if (args.Length >= 2 && args[0] == "--rules")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                try
                {
                    Core.Settings st = Core.Settings.Load();
                    System.Collections.Generic.List<Core.CleanCategory> cats =
                        Core.CleanEngine.Scan(st, (System.Action<string>)null);
                    sb.AppendLine("cat\tname\tpath\tbytes\tfiles\toptin\thighrisk");
                    for (int i = 0; i < cats.Count; i++)
                    {
                        Core.CleanCategory c = cats[i];
                        for (int j = 0; j < c.Items.Count; j++)
                        {
                            Core.CleanItem it = c.Items[j];
                            sb.AppendLine(c.Id + "\t" + it.Name + "\t" + it.Path + "\t" + it.Bytes + "\t" +
                                it.Files + "\t" + it.OptIn + "\t" + it.HighRisk);
                        }
                    }
                    sb.AppendLine("RESULT=OK");
                }
                catch (Exception ex) { sb.AppendLine("RESULT=FAIL " + ex.Message); }
                System.IO.File.WriteAllText(args[1], sb.ToString(), new System.Text.UTF8Encoding(true));
                return;
            }
            if (args.Length >= 2 && args[0] == "--proc")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                try
                {
                    System.Collections.Generic.List<Core.ProcItem> got = Core.ProcClean.Scan(null);
                    sb.Append(Core.ProcClean.Dump(got));
                    sb.AppendLine("COUNT=" + got.Count);
                    sb.AppendLine("ADMIN=" + Core.Native.IsAdmin());
                    sb.AppendLine("RESULT=OK");
                }
                catch (Exception ex) { sb.AppendLine("RESULT=FAIL " + ex.Message); }
                System.IO.File.WriteAllText(args[1], sb.ToString(), new System.Text.UTF8Encoding(true));
                return;
            }
            if (args.Length >= 3 && args[0] == "--stopsvc")
            {
                System.Text.StringBuilder sv = new System.Text.StringBuilder();
                try
                {
                    string name = args[2];
                    string mode = "manual";
                    for (int i = 3; i < args.Length; i++)
                        if (args[i] == "disabled" || args[i] == "manual") mode = args[i];
                    Core.ProcItem it = new Core.ProcItem();
                    it.Key = name; it.Name = name; it.Group = Core.ProcClean.GThird; it.Suggest = mode;
                    sv.AppendLine("BEFORE start=" + Core.ProcClean.StartText(Core.ProcClean.ReadStart(name)) +
                        " running=" + Core.ProcClean.IsRunning(name) +
                        " image=" + Core.ProcClean.ImagePathOf(name));
                    string smsg;
                    bool sok = Core.ProcClean.Apply(it, out smsg);
                    sv.AppendLine("APPLY ok=" + sok + " msg=" + smsg);
                    sv.AppendLine("NOW start=" + Core.ProcClean.StartText(Core.ProcClean.ReadStart(name)) +
                        " running=" + Core.ProcClean.IsRunning(name));
                    System.Threading.Thread.Sleep(6000);
                    sv.AppendLine("T+6s running=" + Core.ProcClean.IsRunning(name));
                    System.Threading.Thread.Sleep(6000);
                    sv.AppendLine("T+12s running=" + Core.ProcClean.IsRunning(name));
                    int sfail;
                    sv.AppendLine("BACKUP=" + (System.IO.File.Exists(Core.ProcClean.BackupFile) ? System.IO.File.ReadAllText(Core.ProcClean.BackupFile).Trim().Replace("\t", " | ") : "(none)"));
                    int sres = Core.ProcClean.Restore(null, out sfail);
                    sv.AppendLine("RESTORE restored=" + sres + " fail=" + sfail);
                    sv.AppendLine("AFTER start=" + Core.ProcClean.StartText(Core.ProcClean.ReadStart(name)) +
                        " running=" + Core.ProcClean.IsRunning(name));
                    sv.AppendLine("RESULT=" + ((sok && sres > 0) ? "OK" : "PART"));
                }
                catch (Exception ex) { sv.AppendLine("RESULT=FAIL " + ex.Message); }
                System.IO.File.WriteAllText(args[1], sv.ToString(), new System.Text.UTF8Encoding(true));
                return;
            }
            if (args.Length >= 1 && args[0] == "--selftest")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                string outFile = args.Length >= 2 ? args[1] : "selftest.txt";
                try
                {
                    string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    string temp = Environment.GetEnvironmentVariable("TEMP");
                    sb.AppendLine("guard windows=" + Core.Guard.CanDelete("C:\\Windows\\System32", true));
                    sb.AppendLine("guard profile=" + Core.Guard.CanDelete(profile, true));
                    sb.AppendLine("guard ssh=" + Core.Guard.CanDelete(profile + "\\.ssh\\id_rsa", true));
                    sb.AppendLine("guard cred=" + Core.Guard.CanDelete(profile + "\\AppData\\Roaming\\Microsoft\\Credentials\\x", true));
                    sb.AppendLine("guard whitelist-hit=" + Core.Guard.CanDelete(Environment.GetEnvironmentVariable("USERPROFILE") + "\\.vscode\\extensions\\x", true));
                    sb.AppendLine("guard temp=" + Core.Guard.CanDelete(temp, true));
                    sb.AppendLine("guard win-temp=" + Core.Guard.CanDelete("C:\\Windows\\Temp", true));
                    sb.AppendLine("guard win-system32=" + Core.Guard.CanDelete("C:\\Windows\\System32\\drivers", true));
                    sb.AppendLine("guard update-cache=" + Core.Guard.CanDelete("C:\\Windows\\SoftwareDistribution\\Download", true));
                    sb.AppendLine("guard winsxs=" + Core.Guard.CanDelete("C:\\Windows\\WinSxS", true));

                    string sandbox = System.IO.Path.Combine(temp, "agcleaner_selftest_" + DateTime.Now.Ticks);
                    System.IO.Directory.CreateDirectory(sandbox);
                    for (int i = 0; i < 3; i++)
                    {
                        byte[] data = new byte[1024 * 1024];
                        System.IO.File.WriteAllBytes(System.IO.Path.Combine(sandbox, "f" + i + ".bin"), data);
                    }
                    long before = Core.FileUtil.SizeOf(sandbox);
                    sb.AppendLine("sandbox size=" + before);

                    Core.CleanItem it = new Core.CleanItem();
                    it.Path = sandbox;
                    it.Kind = Core.CleanKind.DirItself;
                    it.Bytes = before;
                    it.Recycle = false;
                    it.Exists = true;
                    System.Collections.Generic.List<Core.CleanItem> items = new System.Collections.Generic.List<Core.CleanItem>();
                    items.Add(it);
                    int errors = 0;
                    System.Collections.Generic.List<string> log = null;
                    long freed = Core.CleanEngine.Execute(items, out log, out errors);
                    sb.AppendLine("permanent delete freed=" + freed + " errors=" + errors + " gone=" + (!System.IO.Directory.Exists(sandbox)));

                    System.IO.Directory.CreateDirectory(sandbox);
                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(sandbox, "g.bin"), new byte[512 * 1024]);
                    Core.CleanItem it2 = new Core.CleanItem();
                    it2.Path = sandbox;
                    it2.Kind = Core.CleanKind.DirItself;
                    it2.Bytes = 512 * 1024;
                    it2.Recycle = true;
                    it2.Exists = true;
                    items.Clear();
                    items.Add(it2);
                    freed = Core.CleanEngine.Execute(items, out log, out errors);
                    sb.AppendLine("recycle delete freed=" + freed + " errors=" + errors + " gone=" + (!System.IO.Directory.Exists(sandbox)));

                    // 占用文件测试：目录里两个文件，其中一个被打开占用。
                    // 期望：能删的那个真被删掉、体积计入释放；被占用的那个保留并计入 errors，
                    // 不能像以前那样登记“重启后删除”就当作已释放（那会造成重扫又出现）
                    System.IO.Directory.CreateDirectory(sandbox);
                    string freeFile = System.IO.Path.Combine(sandbox, "free.bin");
                    string lockedFile = System.IO.Path.Combine(sandbox, "locked.bin");
                    System.IO.File.WriteAllBytes(freeFile, new byte[1024 * 1024]);
                    System.IO.File.WriteAllBytes(lockedFile, new byte[1024 * 1024]);
                    long freeSize = new System.IO.FileInfo(freeFile).Length;
                    using (System.IO.FileStream hold = new System.IO.FileStream(lockedFile, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                    {
                        int err3 = 0;
                        long got = Core.FileUtil.DeleteContents(sandbox, false, ref err3);
                        sb.AppendLine("locked-file delete freed=" + got + " errors=" + err3 + " lockedStill=" + System.IO.File.Exists(lockedFile) + " freeGone=" + (!System.IO.File.Exists(freeFile)));
                        if (got < freeSize * 0.9 || !System.IO.File.Exists(lockedFile) || System.IO.File.Exists(freeFile))
                            throw new Exception("locked-file delete behaviour wrong");
                    }
                    System.IO.File.Delete(lockedFile);
                    System.IO.Directory.Delete(sandbox, true);

                    // 占用清单测试：另一个进程独占打开文件，清理该目录，期望引擎既记下“没删干净”，
                    // 也通过重启管理器查到占用它的进程名（自己的进程不会被列出来）
                    System.IO.Directory.CreateDirectory(sandbox);
                    string held = System.IO.Path.Combine(sandbox, "held.bin");
                    System.IO.File.WriteAllBytes(held, new byte[2 * 1024 * 1024]);
                    string holdCmd = "$f=[System.IO.File]::Open('" + held + "','Open','ReadWrite','None'); Start-Sleep -Seconds 12; $f.Close()";
                    // 有些机器把 WindowsPowerShell 目录从 PATH 里删了，直接搜 powershell.exe 会找不到，用绝对路径兜住
                    string psExe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                    if (!System.IO.File.Exists(psExe)) psExe = "powershell.exe";
                    System.Diagnostics.Process holder = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        psExe, "-NoLogo -NoProfile -Command \"" + holdCmd + "\"")
                    { UseShellExecute = false, CreateNoWindow = true });
                    try
                    {
                        // powershell.exe 冷启动有时要好几秒，等到文件真的被独占打开再测，避免假失败
                        for (int w = 0; w < 40; w++)
                        {
                            System.Threading.Thread.Sleep(250);
                            bool lockedNow = false;
                            try
                            {
                                using (System.IO.FileStream probe = new System.IO.FileStream(held, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None)) { }
                            }
                            catch (Exception) { lockedNow = true; }
                            if (lockedNow) break;
                        }
                        Core.CleanItem it3 = new Core.CleanItem();
                        it3.Name = "selftest-held";
                        it3.Path = sandbox;
                        it3.Kind = Core.CleanKind.DirContents;
                        it3.Bytes = 2 * 1024 * 1024;
                        it3.Exists = true;
                        items.Clear();
                        items.Add(it3);
                        long got3 = Core.CleanEngine.Execute(items, out log, out errors);
                        string who3 = Core.CleanEngine.LastSkips.Count > 0 ? Core.CleanEngine.LastSkips[0].Who : "-";
                        sb.AppendLine("skip list count=" + Core.CleanEngine.LastSkips.Count + " left=" +
                            (Core.CleanEngine.LastSkips.Count > 0 ? Core.CleanEngine.LastSkips[0].Left : 0) + " who=" + who3 +
                            " got=" + got3 + " heldStill=" + System.IO.File.Exists(held));
                        if (Core.CleanEngine.LastSkips.Count != 1 || got3 != 0 || who3.Length == 0)
                            throw new Exception("skip list not recorded");
                    }
                    finally
                    {
                        try { if (holder != null && !holder.HasExited) holder.Kill(); } catch (Exception) { }
                        try { if (holder != null) holder.WaitForExit(3000); } catch (Exception) { }
                    }
                    for (int rt = 0; rt < 10 && System.IO.File.Exists(held); rt++)
                    {
                        try { System.IO.File.Delete(held); } catch (Exception) { System.Threading.Thread.Sleep(150); }
                    }
                    System.IO.Directory.Delete(sandbox, true);

                    // 软件空壳目录：真的空的才删；一旦有文件就必须拒绝
                    string emptyTest = System.IO.Path.Combine(Core.CleanEngine.LocalAppData, "agselftest_empty_" + DateTime.Now.Ticks);
                    System.IO.Directory.CreateDirectory(System.IO.Path.Combine(emptyTest, "sub"));
                    System.Collections.Generic.List<Core.OrphanItem> oitems = new System.Collections.Generic.List<Core.OrphanItem>();
                    Core.OrphanItem oi = new Core.OrphanItem();
                    oi.Kind = "emptyProgDir";
                    oi.Target = emptyTest;
                    oi.Name = "selftest-empty";
                    oitems.Add(oi);
                    int oerr = 0;
                    System.Collections.Generic.List<string> olog = null;
                    Core.Orphans.Execute(oitems, out olog, out oerr);
                    bool gone1 = !System.IO.Directory.Exists(emptyTest);
                    sb.AppendLine("empty program dir deleted=" + gone1 + " errors=" + oerr + " log=" + (olog != null && olog.Count > 0 ? olog[0] : "-"));
                    if (!gone1) throw new Exception("empty program dir not deleted");

                    System.IO.Directory.CreateDirectory(emptyTest);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(emptyTest, "keep.txt"), "keep");
                    oitems.Clear();
                    Core.OrphanItem oi2 = new Core.OrphanItem();
                    oi2.Kind = "emptyProgDir";
                    oi2.Target = emptyTest;
                    oi2.Name = "selftest-notempty";
                    oitems.Add(oi2);
                    Core.Orphans.Execute(oitems, out olog, out oerr);
                    bool kept = System.IO.Directory.Exists(emptyTest) && System.IO.File.Exists(System.IO.Path.Combine(emptyTest, "keep.txt"));
                    sb.AppendLine("non-empty refused=" + kept);
                    if (!kept) throw new Exception("non-empty program dir was deleted");
                    System.IO.Directory.Delete(emptyTest, true);

                    // 应用商店旧版本：路径不在 WindowsApps 下必须拒绝，目录原样保留（更不能去接管权限）
                    string repTest = System.IO.Path.Combine(Core.CleanEngine.LocalAppData, "agselftest_appx_" + DateTime.Now.Ticks);
                    System.IO.Directory.CreateDirectory(repTest);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(repTest, "keep.txt"), "keep");
                    oitems.Clear();
                    Core.OrphanItem oi3 = new Core.OrphanItem();
                    oi3.Kind = "appxver";
                    oi3.Target = repTest;
                    oi3.Name = "selftest-appx-outside";
                    oitems.Add(oi3);
                    oerr = 0;
                    Core.Orphans.Execute(oitems, out olog, out oerr);
                    bool repKept = System.IO.File.Exists(System.IO.Path.Combine(repTest, "keep.txt"));
                    sb.AppendLine("appx outside refused=" + repKept + " errors=" + oerr + " log=" + (olog != null && olog.Count > 0 ? olog[0] : "-"));
                    System.IO.Directory.Delete(repTest, true);
                    if (!repKept || oerr < 1) throw new Exception("appx item outside WindowsApps was not refused");

                    // 应用商店包：当前账户装着的必须判为“在用”，已卸载只剩目录的必须能被列出来
                    System.Collections.Generic.HashSet<string> liveAppx = Core.Orphans.AppxRegistered();
                    if (liveAppx != null && liveAppx.Count > 0)
                    {
                        string one = null;
                        foreach (string s in liveAppx) { one = s; break; }
                        string iw;
                        bool inUse = Core.Orphans.AppxInUseForTest(one, out iw);
                        sb.AppendLine("appx in-use probe=" + inUse + " why=" + iw + " live=" + liveAppx.Count);
                        if (!inUse) throw new Exception("installed appx package was judged as leftover");

                        Core.OrphanGroup ag = Core.Orphans.ScanAppx(null);
                        int liveHit = 0;
                        for (int i = 0; i < ag.Items.Count; i++)
                        {
                            string lf = System.IO.Path.GetFileName(ag.Items[i].Target);
                            if (liveAppx.Contains(lf)) liveHit++;
                        }
                        sb.AppendLine("appx listed=" + ag.Items.Count + " live-in-list=" + liveHit);
                        if (liveHit > 0) throw new Exception("installed appx package listed as leftover");
                    }
                    else sb.AppendLine("appx live=null (skipped)");

                    // WindowsApps 下的真删链路：接管权限 → 删除 → 复核目录确实不在
                    string waRoot = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                    if (System.IO.Directory.Exists(waRoot))
                    {
                        string waProbe = System.IO.Path.Combine(waRoot, "AGCleanerProbe_9.9.9.9_x64__agprobe");
                        bool canProbe = true;
                        try
                        {
                            if (System.IO.Directory.Exists(waProbe)) { try { System.IO.Directory.Delete(waProbe, true); } catch (Exception) { } }
                            System.IO.Directory.CreateDirectory(waProbe);
                            System.IO.File.WriteAllText(System.IO.Path.Combine(waProbe, "keep.txt"), "keep");
                        }
                        catch (Exception)
                        {
                            canProbe = false;
                            sb.AppendLine("appx delete probe=skipped (WindowsApps 不允许建测试点)");
                        }
                        if (canProbe)
                        {
                            oitems.Clear();
                            Core.OrphanItem oiProbe = new Core.OrphanItem();
                            oiProbe.Kind = "appxver";
                            oiProbe.Target = waProbe;
                            oiProbe.Name = "AGCleanerProbe_9.9.9.9_x64__agprobe";
                            oiProbe.Bytes = 1;
                            oitems.Add(oiProbe);
                            oerr = 0;
                            Core.Orphans.Execute(oitems, out olog, out oerr);
                            bool waGone = !System.IO.Directory.Exists(waProbe);
                            sb.AppendLine("appx delete probe=" + waGone + " errors=" + oerr + " log=" + (olog != null && olog.Count > 0 ? olog[0] : "-"));
                            if (!waGone)
                            {
                                try { System.IO.Directory.Delete(waProbe, true); } catch (Exception) { }
                                throw new Exception("appx leftover under WindowsApps was not deleted");
                            }
                        }

                        // 反向守卫：当前账户在用的包目录必须被拒绝，且原样保留
                        string liveLeaf = null;
                        if (liveAppx != null)
                        {
                            foreach (string s in liveAppx)
                            {
                                if (System.IO.Directory.Exists(System.IO.Path.Combine(waRoot, s))) { liveLeaf = s; break; }
                            }
                        }
                        if (liveLeaf != null)
                        {
                            oitems.Clear();
                            Core.OrphanItem oiLive = new Core.OrphanItem();
                            oiLive.Kind = "appxver";
                            oiLive.Target = System.IO.Path.Combine(waRoot, liveLeaf);
                            oiLive.Name = liveLeaf;
                            oiLive.Bytes = 1;
                            oitems.Add(oiLive);
                            oerr = 0;
                            Core.Orphans.Execute(oitems, out olog, out oerr);
                            bool liveKept = System.IO.Directory.Exists(System.IO.Path.Combine(waRoot, liveLeaf));
                            sb.AppendLine("appx live-refused kept=" + liveKept + " errors=" + oerr);
                            if (!liveKept || oerr < 1) throw new Exception("in-use appx dir was deleted");
                        }
                    }

                    // 注册表只删一个值：扩展名下那条失效的“打开方式”
                    string testKey = "Software\\AGCleanerSelftest";
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testKey))
                    {
                        k.SetValue("DeadProg", "stale");
                        k.SetValue("KeepProg", "keep");
                    }
                    oitems.Clear();
                    Core.OrphanItem rv = new Core.OrphanItem();
                    rv.Kind = "regval";
                    rv.Hive = "HKCU";
                    rv.KeyPath = testKey;
                    rv.ValueName = "DeadProg";
                    rv.Name = "selftest-regval";
                    oitems.Add(rv);
                    Core.Orphans.Execute(oitems, out olog, out oerr);
                    bool valGone, valKept;
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testKey))
                    {
                        valGone = k != null && k.GetValue("DeadProg") == null;
                        valKept = k != null && k.GetValue("KeepProg") != null;
                    }
                    Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
                    sb.AppendLine("reg value deleted=" + valGone + " sibling kept=" + valKept);
                    if (!valGone || !valKept) throw new Exception("reg value delete wrong");

                    // 卸载残留：空目录也要扫得到；指向已消失程序的注册表项要能认出来并删掉
                    string ltName = "agselftest_left_" + (DateTime.Now.Ticks % 1000000);
                    string ltVendor = "agselftestvendor";
                    string ltDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ltName);
                    System.IO.Directory.CreateDirectory(ltDir);
                    Core.App ltApp = new Core.App();
                    ltApp.Name = ltName;
                    ltApp.Publisher = ltVendor;
                    ltApp.Machine = false;
                    System.Collections.Generic.List<Core.CleanItem> ltd = Core.Apps.FindLeftovers(ltApp, null);
                    bool emptyDirFound = false;
                    for (int i = 0; i < ltd.Count; i++) if (ltd[i].Path.Equals(ltDir, StringComparison.OrdinalIgnoreCase)) emptyDirFound = true;
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Software\\" + ltVendor + "\\" + ltName))
                    {
                        k.SetValue("Exe", "C:\\AGCleanerSelftest\\gone\\x.exe");
                    }
                    System.Collections.Generic.List<Core.OrphanItem> ltr = Core.Apps.FindRegLeftovers(ltApp, null);
                    bool vendorFound = false;
                    for (int i = 0; i < ltr.Count; i++) if (ltr[i].KeyPath.ToLowerInvariant().Contains(ltName.ToLowerInvariant())) vendorFound = true;
                    int lterr = 0;
                    System.Collections.Generic.List<string> ltlog = null;
                    Core.Orphans.Execute(ltr, out ltlog, out lterr);
                    bool vendorGone;
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software\\" + ltVendor))
                    {
                        vendorGone = k == null || k.OpenSubKey(ltName) == null;
                    }
                    Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree("Software\\" + ltVendor, false);
                    System.IO.Directory.Delete(ltDir, true);
                    sb.AppendLine("leftover empty dir found=" + emptyDirFound + " vendor reg found=" + vendorFound + " removed=" + vendorGone);
                    if (!emptyDirFound || !vendorFound || !vendorGone) throw new Exception("leftover scan/clean wrong");

                    // 白名单增删
                    Core.Guard.AddWhitelist("%USERPROFILE%\\selftest-wl");
                    bool hit = Core.Guard.IsWhitelisted(profile + "\\selftest-wl\\x");
                    Core.Guard.RemoveWhitelist("%USERPROFILE%\\selftest-wl");
                    sb.AppendLine("whitelist add/hit/remove=" + hit + "/" + (!Core.Guard.IsWhitelisted(profile + "\\selftest-wl\\x")));

                    Core.OpLog.Write("selftest", sandbox, 1024);
                    sb.AppendLine("oplog entries=" + Core.OpLog.Read(10).Count);
                    sb.AppendLine("admin=" + Core.Native.IsAdmin());
                    sb.AppendLine("RESULT=OK");
                }
                catch (Exception ex) { sb.AppendLine("RESULT=FAIL " + ex.ToString()); }
                System.IO.File.WriteAllText(outFile, sb.ToString(), System.Text.Encoding.UTF8);
                return;
            }

            if (args.Length >= 1 && args[0] == "--confirmtext")
            {
                // 诊断用：把清理确认框的三种组合文案写出来，核对文案与设置里的回收站开关是否一致
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.AppendLine("[永久删除 / 设置关闭回收站]");
                sb.AppendLine(CleanPage.ConfirmBody(3, 0, 664L * 1024 * 1024, false));
                sb.AppendLine("[全部回收站]");
                sb.AppendLine(CleanPage.ConfirmBody(3, 3, 0, false));
                sb.AppendLine("[混合 2 回收站 + 1 永久]");
                sb.AppendLine(CleanPage.ConfirmBody(3, 2, 120L * 1024 * 1024, false));
                sb.AppendLine("[永久删除 + 含 Cookie]");
                sb.AppendLine(CleanPage.ConfirmBody(3, 0, 664L * 1024 * 1024, true));
                System.IO.File.WriteAllText(args.Length >= 2 ? args[1] : "confirm.txt", sb.ToString(), System.Text.Encoding.UTF8);
                return;
            }

            if (args.Length >= 1 && args[0] == "--progtrace")
            {
                // 诊断用：把扫描过程中每一次进度回调连时间戳写出来，核对是否有长时间停滞或大跳
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                long t0 = System.Environment.TickCount;
                object lk = new object();
                try
                {
                    Core.Settings st = Core.Settings.Load();
                    Core.CleanEngine.Scan(st, delegate (int pc, string msg)
                    {
                        lock (lk) { sb.AppendLine((System.Environment.TickCount - t0) + "ms\t" + pc + "%\t" + msg); }
                    });
                }
                catch (Exception ex) { sb.AppendLine("EX " + ex.Message); }
                System.IO.File.WriteAllText(args.Length >= 2 ? args[1] : "progtrace.txt", sb.ToString(), System.Text.Encoding.UTF8);
                return;
            }

            if (args.Length >= 1 && args[0] == "--scan")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                try
                {
                    string temp = System.Environment.GetEnvironmentVariable("TEMP");
                    sb.AppendLine("TEMP=" + (temp == null ? "<null>" : temp));
                    sb.AppendLine("LAD=" + Core.CleanEngine.LocalAppData);
                    sb.AppendLine("WL count=" + Core.Guard.WhiteList().Count);
                    sb.AppendLine("CAN(deletable)=" + Core.Guard.CanDelete(temp, true));
                    long tb = 0; int tf = 0;
                    Core.FileUtil.SizeOfOld(temp, System.DateTime.Now.AddDays(-7), ref tb, ref tf, 0);
                    sb.AppendLine("SIZEOLD=" + tb + " bytes / " + tf + " files");
                }
                catch (Exception ex) { sb.AppendLine("STEP1 EX " + ex.ToString()); }
                try
                {
                    Core.Settings st = Core.Settings.Load();
                    System.Collections.Generic.List<Core.CleanCategory> cats = Core.CleanEngine.Scan(st, (Action<string>)null);
                    for (int i = 0; i < cats.Count; i++)
                    {
                        sb.AppendLine(cats[i].Name + " -> " + cats[i].Items.Count + " items, " + Core.Byt.Format(cats[i].TotalBytes()) + " | DefaultOn=" + cats[i].DefaultOn);
                        for (int j = 0; j < cats[i].Items.Count && j < 8; j++)
                        {
                            sb.AppendLine("    " + cats[i].Items[j].Name + " | " + Core.Byt.Format(cats[i].Items[j].Bytes) + " | " + cats[i].Items[j].Path);
                        }
                    }
                    sb.AppendLine("TEMP=" + System.Environment.GetEnvironmentVariable("TEMP"));
                    sb.AppendLine("CAN=" + Core.Guard.CanDelete(System.Environment.GetEnvironmentVariable("TEMP"), true));
                }
                catch (Exception ex) { sb.AppendLine("EX " + ex.ToString()); }
                sb.AppendLine("--- 各步耗时 ---");
                for (int i = 0; i < Core.CleanEngine.Timings.Count; i++) sb.AppendLine(Core.CleanEngine.Timings[i]);
                System.IO.File.WriteAllText(args.Length >= 2 ? args[1] : "scan.txt", sb.ToString());
                return;
            }

            if (args.Length >= 1 && args[0] == "--emptyrb")
            {
                // 诊断用：真正清空回收站并复核结果
                long beforeSize = 0; int beforeItems = 0;
                Core.Shell.RecycleBinInfo(ref beforeSize, ref beforeItems);
                System.IO.File.WriteAllText("emptyrb.txt", "stage=before " + beforeSize + "/" + beforeItems + "\r\n");
                bool ok = Core.Shell.EmptyRecycleBin();
                System.IO.File.AppendAllText("emptyrb.txt", "stage=after-call " + ok + "\r\n");
                long afterSize = 0; int afterItems = 0;
                Core.Shell.RecycleBinInfo(ref afterSize, ref afterItems);
                System.IO.File.WriteAllText("emptyrb.txt",
                    "before=" + beforeSize + "/" + beforeItems + " after=" + afterSize + "/" + afterItems + " ok=" + ok,
                    System.Text.Encoding.UTF8);
                return;
            }

            if (args.Length >= 2 && args[0] == "--ctxdel")
            {
                // 诊断用：按名字关键词删一条，验证“备份 + 删除”整条链路
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                try
                {
                    System.Collections.Generic.List<Core.CtxItem> all = Core.CtxMenu.Scan(null);
                    System.Collections.Generic.List<Core.CtxItem> pick = new System.Collections.Generic.List<Core.CtxItem>();
                    for (int i = 0; i < all.Count; i++)
                    {
                        if (all[i].Name.IndexOf(args[1], StringComparison.OrdinalIgnoreCase) >= 0 &&
                            all[i].KeyPath.IndexOf(args[1], StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            pick.Add(all[i]);
                            break;
                        }
                    }
                    if (pick.Count == 0)
                    {
                        for (int i = 0; i < all.Count; i++)
                        {
                            if (all[i].Name.IndexOf(args[1], StringComparison.OrdinalIgnoreCase) >= 0 || all[i].KeyPath.IndexOf(args[1], StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                pick.Add(all[i]);
                                break;
                            }
                        }
                    }
                    if (pick.Count == 0) sb.AppendLine("NOT FOUND " + args[1]);
                    else
                    {
                        sb.AppendLine("PICK " + pick[0].Name + " | " + pick[0].RegPath);
                        System.Collections.Generic.List<string> log = null;
                        int err = 0;
                        Core.CtxMenu.Execute(pick, out log, out err);
                        if (log != null) for (int j = 0; j < log.Count; j++) sb.AppendLine("    " + log[j]);
                        sb.AppendLine("errors=" + err);
                    }
                }
                catch (Exception ex) { sb.AppendLine("EX " + ex.ToString()); }
                System.IO.File.WriteAllText(args.Length >= 3 ? args[2] : "ctxdel.txt", sb.ToString());
                return;
            }

            if (args.Length >= 1 && args[0] == "--ghost")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                try
                {
                    System.Collections.Generic.List<Core.GhostItem> gs = Core.Ghosts.Scan(null);
                    sb.AppendLine("[隐形软件] " + gs.Count + " 个");
                    for (int i = 0; i < gs.Count; i++)
                    {
                        sb.AppendLine("    " + gs[i].Name + " | " + (gs[i].Gone ? "只剩登记" : "无卸载入口") + " | " + gs[i].Root);
                        sb.AppendLine("        marks=" + gs[i].Marks() + "  size=" + gs[i].Size + "  sample=" + gs[i].Sample);
                        if (gs[i].CtxNames.Count > 0) sb.AppendLine("        ctx=" + string.Join(" / ", gs[i].CtxNames.ToArray()));
                        for (int j = 0; j < gs[i].Leftovers.Count; j++) sb.AppendLine("        leftover=" + gs[i].Leftovers[j]);
                    }
                }
                catch (Exception ex) { sb.AppendLine("EX " + ex.ToString()); }
                System.IO.File.WriteAllText(args.Length >= 2 ? args[1] : "ghost.txt", sb.ToString());
                return;
            }

            if (args.Length >= 1 && args[0] == "--uninsttest")
            {
                // 诊断：拿一个已装程序当样本，把卸载命令换成"什么都不做"的 cmd /c exit 0，
                // 验证卸载器退出后是否会去核实"程序是否真的不在了"，而不是直接报成功
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                try
                {
                    System.Collections.Generic.List<Core.App> apps0 = Core.Apps.List(null);
                    if (apps0.Count == 0) sb.AppendLine("no apps");
                    else
                    {
                        Core.App a0 = apps0[0];
                        sb.AppendLine("sample=" + a0.Name + " key=" + a0.Hive + "\\" + a0.KeyPath);
                        a0.Machine = false;
                        a0.Uninstall = "C:\\Windows\\System32\\cmd.exe /c exit 0";
                        string msg0 = "";
                        bool ok0 = Core.Apps.RunUninstaller(a0, false, out msg0);
                        sb.AppendLine("returned=" + ok0);
                        sb.AppendLine("message=" + msg0);
                        sb.AppendLine("stillInstalled=" + Core.Apps.StillInstalled(a0));
                    }
                }
                catch (Exception ex) { sb.AppendLine("EX " + ex.ToString()); }
                System.IO.File.WriteAllText(args.Length >= 2 ? args[1] : "uninsttest.txt", sb.ToString(), System.Text.Encoding.UTF8);
                return;
            }

            if (args.Length >= 1 && args[0] == "--unpack")
            {
                // 诊断：把卸载命令按新规则拆一遍，看程序路径与参数、文件在不在，不启动任何东西
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                try
                {
                    System.Collections.Generic.List<Core.App> apps = Core.Apps.List(null);
                    sb.AppendLine("[卸载命令解析] 共 " + apps.Count + " 个程序");
                    for (int i = 0; i < apps.Count; i++)
                    {
                        string a = "";
                        string exe = Core.Apps.SplitCommand(apps[i].Uninstall, out a);
                        bool ok = exe.Length > 0 && System.IO.File.Exists(exe);
                        sb.AppendLine(apps[i].Name + " | uninst=" + apps[i].Uninstall);
                        sb.AppendLine("    exe=" + exe + " exists=" + ok + " args=" + a);
                    }
                }
                catch (Exception ex) { sb.AppendLine("EX " + ex.ToString()); }
                System.IO.File.WriteAllText(args.Length >= 2 ? args[1] : "unpack.txt", sb.ToString(), System.Text.Encoding.UTF8);
                return;
            }

            if (args.Length >= 1 && args[0] == "--ctx")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                try
                {
                    System.Collections.Generic.List<Core.CtxItem> cs = Core.CtxMenu.Scan(null);
                    sb.AppendLine("[右键清理] " + cs.Count + Lang.T(" 项"));
                    for (int i = 0; i < cs.Count; i++)
                    {
                        sb.AppendLine("    " + cs[i].Area + " | " + (cs[i].Broken ? "失效" : "第三方") + " | " + cs[i].Name + " | " + cs[i].Hive + " | " + cs[i].KeyPath);
                        sb.AppendLine("        cmd=" + cs[i].Command);
                        sb.AppendLine("        vendor=" + cs[i].Vendor + "  detail=" + cs[i].Detail);
                    }
                }
                catch (Exception ex) { sb.AppendLine("EX " + ex.ToString()); }
                System.IO.File.WriteAllText(args.Length >= 2 ? args[1] : "ctx.txt", sb.ToString());
                return;
            }

            if (args.Length >= 2 && args[0] == "--recycle")
            {
                System.Text.StringBuilder sb2 = new System.Text.StringBuilder();
                System.Collections.Generic.List<string> ps = new System.Collections.Generic.List<string>();
                for (int i = 2; i < args.Length; i++) ps.Add(args[i]);
                bool ok2 = Core.Native.Recycle(ps);
                sb2.AppendLine("recycle=" + ok2);
                for (int i = 0; i < ps.Count; i++)
                {
                    sb2.AppendLine("exists " + System.IO.Directory.Exists(ps[i]) + " " + ps[i]);
                }
                System.IO.File.WriteAllText(args[1], sb2.ToString());
                return;
            }

            if (args.Length >= 3 && args[0] == "--shred")
            {
                System.Text.StringBuilder sb3 = new System.Text.StringBuilder();
                System.Collections.Generic.List<string> ps3 = new System.Collections.Generic.List<string>();
                for (int i = 2; i < args.Length; i++) ps3.Add(args[i]);
                Core.Shred.ShredResult r3 = Core.Shred.Run(ps3, 1, null);
                sb3.AppendLine("files=" + r3.Files + " dirs=" + r3.Dirs + " bytes=" + r3.Bytes + " failed=" + r3.Failed.Count);
                for (int i = 0; i < r3.Failed.Count; i++) sb3.AppendLine("  fail " + r3.Failed[i]);
                for (int i = 0; i < r3.Notes.Count; i++) sb3.AppendLine("  note " + r3.Notes[i]);
                for (int i = 2; i < args.Length; i++)
                {
                    sb3.AppendLine("exists=" + (System.IO.File.Exists(args[i]) || System.IO.Directory.Exists(args[i])) + " " + args[i]);
                }
                System.IO.File.WriteAllText(args[1], sb3.ToString());
                return;
            }

            if (args.Length >= 1 && args[0] == "--orphans")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                try
                {
                    System.Collections.Generic.List<Core.OrphanGroup> gs = Core.Orphans.Scan(null);
                    for (int i = 0; i < gs.Count; i++)
                    {
                        sb.AppendLine("[" + gs[i].Name + "] " + gs[i].Items.Count + Lang.T(" 项"));
                        for (int j = 0; j < gs[i].Items.Count && j < 200; j++)
                        {
                            sb.AppendLine("    " + gs[i].Items[j].Kind + " | " + Core.Byt.Format(gs[i].Items[j].Bytes) + " | " + gs[i].Items[j].Name + " | " + gs[i].Items[j].Target);
                        }
                    }
                    // 应用商店旧版本已经从扫描主链里独立出来，单独打一份，诊断时别漏
                    Core.OrphanGroup apx = Core.Orphans.ScanAppx(null);
                    if (apx != null && apx.Items.Count > 0)
                    {
                        sb.AppendLine("[" + apx.Name + "] " + apx.Items.Count + Lang.T(" 项"));
                        for (int j = 0; j < apx.Items.Count; j++)
                        {
                            sb.AppendLine("    " + apx.Items[j].Kind + " | " + Core.Byt.Format(apx.Items[j].Bytes) + " | " + apx.Items[j].Name + " | " + apx.Items[j].Target);
                        }
                    }
                }
                catch (Exception ex) { sb.AppendLine("EX " + ex.ToString()); }
                System.IO.File.WriteAllText(args.Length >= 2 ? args[1] : "orphans.txt", sb.ToString());
                return;
            }

            if (args.Length >= 2 && args[0] == "--guard")
            {
                // 诊断单条路径的判定结果，便于核对为什么某项被跳过
                System.Text.StringBuilder g = new System.Text.StringBuilder();
                for (int i = 1; i < args.Length; i++)
                {
                    string path = args[i];
                    g.AppendLine(path);
                    g.AppendLine("  can-delete = " + Core.Guard.CanDelete(path, true));
                    g.AppendLine("  protected  = " + Core.Guard.IsProtected(path));
                    g.AppendLine("  whitelist  = " + Core.Guard.IsWhitelisted(path));
                    g.AppendLine("  sensitive  = " + Core.Guard.IsSensitiveSegment(path));
                    g.AppendLine("  trusted    = " + Core.Guard.IsTrustedForClean(path));
                    g.AppendLine("  exists     = " + System.IO.Directory.Exists(path));
                }
                System.IO.File.WriteAllText("guard.txt", g.ToString(), System.Text.Encoding.UTF8);
                return;
            }

            if (args.Length >= 2 && args[0] == "--startup")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                System.Collections.Generic.List<AGCleaner.Core.StartupItem> list = AGCleaner.Core.Startup.List();
                for (int i = 0; i < list.Count; i++)
                {
                    AGCleaner.Core.StartupItem it = list[i];
                    sb.Append(it.GroupText).Append(" | ").Append(it.Enabled ? "on " : "off").Append(" | ");
                    sb.Append(it.Name).Append(" | ").Append(it.Command).Append(" | ").Append(it.Source);
                    sb.Append(" | chars=");
                    for (int c = 0; c < it.Name.Length; c++) sb.Append(((int)it.Name[c]).ToString("X4")).Append(' ');
                    sb.AppendLine();
                }
                System.IO.File.WriteAllText(args[1], sb.ToString(), System.Text.Encoding.UTF8);
                return;
            }

            if (args.Length >= 3 && args[0] == "--startup-toggle")
            {
                // 诊断用：--startup-toggle <名称片段> off|on
                bool wantOff = args[2] == "off";
                System.Text.StringBuilder log = new System.Text.StringBuilder();
                System.Collections.Generic.List<AGCleaner.Core.StartupItem> list = AGCleaner.Core.Startup.List();
                for (int i = 0; i < list.Count; i++)
                {
                    AGCleaner.Core.StartupItem it = list[i];
                    if (args.Length < 4)
                    {
                        if (!it.Name.Equals(args[1], StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    else
                    {
                        if (it.Name.IndexOf(args[1], StringComparison.OrdinalIgnoreCase) < 0) continue;
                    }
                    if (it.Enabled == wantOff)
                    {
                        string msg;
                        bool ok = wantOff ? AGCleaner.Core.Startup.Disable(it, out msg) : AGCleaner.Core.Startup.Enable(it, out msg);
                        log.AppendLine((ok ? "OK   " : "FAIL ") + it.GroupText + " | " + it.Name + " | " + msg);
                        if (!ok) Environment.ExitCode = 1;
                    }
                }
                System.IO.File.WriteAllText("startup-toggle.txt", log.ToString(), System.Text.Encoding.UTF8);
                return;
            }

            if (args.Length >= 2 && args[0] == "--dlgshot")
            {
                // 离屏渲染“清理完成”报告框，用于自检排版
                ReportForm f = new ReportForm();
                f.Headline = Lang.T("清理完成");
                f.Summary = Lang.T("释放空间 1.73 GB · 处理 42 项 · 明细 42 条");
                f.Hint = Lang.T("全部处理完成；来源路径与体积已写入操作日志，可在历史记录页导出 CSV");
                f.ClientSize = new System.Drawing.Size(660, 500);
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new System.Drawing.Point(-4000, 0);
                f.ShowInTaskbar = false;
                AGCleaner.VList list = new AGCleaner.VList();
                list.ShowCheck = false;
                list.RightHeader = "";
                list.RowHeight = 28;
                list.SetBounds(20, 76, 620, 300);
                System.Collections.Generic.List<AGCleaner.VRow> rows = new System.Collections.Generic.List<AGCleaner.VRow>();
                string[] demo = new string[]
                {
                    Lang.T("用户临时目录  55.4 MB"), Lang.T("Windows 更新下载缓存  346 MB"), Lang.T("事件日志  172 MB"),
                    Lang.T("字体缓存  48.8 MB"), Lang.T("搜索索引数据库  454 MB"), Lang.T("安装包缓存 Package Cache  493 MB"),
                    "Chrome · Profile 5\\Cache  67.3 MB", "Chrome · Profile 5\\Code Cache  844 KB",
                    "Edge · Default\\Cache  22.6 MB", Lang.T("系统日志 Logs  13 MB"), Lang.T("交付优化缓存  6.27 MB")
                };
                for (int i = 0; i < demo.Length; i++)
                {
                    AGCleaner.VRow r = new AGCleaner.VRow();
                    r.Title = demo[i];
                    rows.Add(r);
                }
                list.SetRows(rows);
                f.Controls.Add(list);
                AGCleaner.Btn b1 = new AGCleaner.Btn();
                b1.Kind = AGCleaner.ButtonKind.Subtle;
                b1.Text = Lang.T("打开操作日志");
                b1.Size = new System.Drawing.Size(112, 34);
                b1.Location = new System.Drawing.Point(20, 448);
                f.Controls.Add(b1);
                AGCleaner.Btn b2 = new AGCleaner.Btn();
                b2.Kind = AGCleaner.ButtonKind.Accent;
                b2.Text = Lang.T("完成");
                b2.Size = new System.Drawing.Size(96, 34);
                b2.Location = new System.Drawing.Point(540, 448);
                f.Controls.Add(b2);
                f.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(200);
                Application.DoEvents();
                System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                bmp.Dispose();
                f.Close();
                return;
            }
            if (args.Length >= 2 && args[0] == "--detshot")
            {
                // 离屏渲染“详情”对话框，确认残留分组清单排版
                AGCleaner.Core.CleanItem item = new AGCleaner.Core.CleanItem();
                item.Name = Lang.T("孤儿安装目录") + "（3" + Lang.T(" 项）");
                item.Path = Lang.T("已卸载软件留下、且没有被任何已安装程序引用的目录（默认不勾选，逐个确认）");
                item.Bytes = 1436549120;
                item.Kind = AGCleaner.Core.CleanKind.OrphanGroup;
                AGCleaner.Core.OrphanGroup g = new AGCleaner.Core.OrphanGroup();
                g.Name = Lang.T("孤儿安装目录");
                for (int gi = 0; gi < 3; gi++)
                {
                    AGCleaner.Core.OrphanItem oi = new AGCleaner.Core.OrphanItem();
                    oi.Name = "CNIPAClient-" + gi;
                    oi.Target = @"C:\Program Files (x86)\CNIPAClient" + gi;
                    oi.Detail = Lang.T("应用列表中查不到任何安装记录");
                    oi.Bytes = 400000000;
                    g.Items.Add(oi);
                }
                item.Data = g;
                AGCleaner.DetailForm dlf = new AGCleaner.DetailForm(item);
                dlf.StartPosition = FormStartPosition.Manual;
                dlf.Location = new System.Drawing.Point(-4000, 0);
                dlf.ShowInTaskbar = false;
                dlf.Show();
                dlf.PerformLayout();
                System.Threading.Thread.Sleep(300);
                System.Drawing.Bitmap bmp2 = new System.Drawing.Bitmap(dlf.Width, dlf.Height);
                dlf.DrawToBitmap(bmp2, new System.Drawing.Rectangle(0, 0, dlf.Width, dlf.Height));
                bmp2.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                bmp2.Dispose();
                dlf.Close();
                return;
            }


            if (args.Length >= 2 && args[0] == "--langshot")
            {
                // 离屏渲染语言选择弹窗，检查关闭按钮与排版
                LangPicker f = new LangPicker();
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new System.Drawing.Point(-4000, 0);
                f.ShowInTaskbar = false;
                f.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(200);
                Application.DoEvents();
                System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                bmp.Dispose();
                f.Close();
                return;
            }

            if (args.Length >= 2 && args[0] == "--docshot")
            {
                // 离屏渲染内置文档窗口，用于自检嵌入资源是否读得到
                DocForm f = new DocForm();
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new System.Drawing.Point(-4000, 0);
                f.ShowInTaskbar = false;
                f.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(300);
                Application.DoEvents();
                System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                bmp.Dispose();
                f.Close();
                return;
            }

            if (args.Length >= 2 && args[0] == "--progresshot")
            {
                // 扫描进行中截图：验证进度圆环与百分比是否落在内容区正中、进度条在其下方
                int holdMs = 4000;
                if (args.Length >= 3) int.TryParse(args[2], out holdMs);
                MainForm f = new MainForm();
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-4000, 0);
                f.ShowInTaskbar = false;
                f.Show();
                f.SelectPage(0);
                Application.DoEvents();
                CleanPage cp = f.PageAt(0) as CleanPage;
                if (cp != null) cp.StartScan();
                int waited = 0;
                while (waited < holdMs)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(50);
                    waited += 50;
                }
                Application.DoEvents();
                f.ExportShot(args[1]);
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                DumpControls(cp, sb, 0);
                System.IO.File.WriteAllText(args[1] + ".txt", sb.ToString(), System.Text.Encoding.UTF8);
                Environment.Exit(0);
                return;
            }

            if (args.Length >= 2 && args[0] == "--cleanshot")
            {
                // 先真扫一遍再离屏渲染清理清单：验证排序按钮、默认勾选规则与“打开”动作的排版
                int waitMs = 120000;
                if (args.Length >= 3) int.TryParse(args[2], out waitMs);
                int sortMode = 0;
                if (args.Length >= 4) int.TryParse(args[3], out sortMode);
                int scrollRow = 0;
                if (args.Length >= 5) int.TryParse(args[4], out scrollRow);
                string filterId = null;
                if (args.Length >= 6) filterId = args[5];
                MainForm f = new MainForm();
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-4000, 0);
                f.ShowInTaskbar = false;
                f.Show();
                f.SelectPage(0);
                Application.DoEvents();
                CleanPage cp = f.PageAt(0) as CleanPage;
                if (cp != null) cp.StartScan();
                int waited = 0;
                while (waited < waitMs)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(50);
                    waited += 50;
                    if (cp != null && cp.ScanDone) break;
                }
                Application.DoEvents();
                if (cp != null && sortMode > 0) { cp.SetSort(sortMode); Application.DoEvents(); }
                if (cp != null && scrollRow > 0) { cp.ScrollListTo(scrollRow); Application.DoEvents(); }
                if (cp != null && filterId != null) { cp.FilterTo(filterId); Application.DoEvents(); }
                // 扫描刚结束时进度环/进度条才收起，等一帧让界面把收起后的区域重画干净再截图
                int settle = 0;
                while (settle < 800)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(50);
                    settle += 50;
                }
                f.ExportShot(args[1]);
                // 诊断：额外把详情弹窗离屏渲染出来，检查换行、滚动条与右下角按钮是否完整
                if (cp != null && filterId != null && filterId.Length > 0)
                {
                    Core.CleanItem it = cp.RowItem(0);
                    if (it != null)
                    {
                        using (DetailForm df = new DetailForm(it))
                        {
                            df.StartPosition = FormStartPosition.Manual;
                            df.Location = new Point(-5000, 0);
                            df.Show();
                            Application.DoEvents();
                            df.Refresh();
                            Application.DoEvents();
                            Bitmap bmp = new Bitmap(df.Width, df.Height);
                            df.DrawToBitmap(bmp, new Rectangle(0, 0, df.Width, df.Height));
                            bmp.Save(args[1].Replace(".png", "") + "-detail.png", System.Drawing.Imaging.ImageFormat.Png);
                            bmp.Dispose();
                            df.Close();
                        }
                    }
                }
                // 诊断：把页面上的控件可见性与坐标一并写出，便于核对进度环是否真的收起来了
                try
                {
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    DumpControls(cp, sb, 0);
                    if (cp != null)
                    {
                        sb.AppendLine("--- 未勾选项 ---");
                        for (int i = 0; i < cp.Categories.Count; i++)
                        {
                            Core.CleanCategory cat = cp.Categories[i];
                            for (int j = 0; j < cat.Items.Count; j++)
                            {
                                if (!cat.Items[j].Checked)
                                    sb.AppendLine("  [" + cat.Name + "] " + cat.Items[j].Name + " | " + cat.Items[j].Path);
                            }
                        }
                    }
                    System.IO.File.WriteAllText(args[1] + ".txt", sb.ToString(), System.Text.Encoding.UTF8);
                }
                catch (Exception) { }
                return;
            }

            if (args.Length >= 2 && args[0] == "--procform")
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "light" || args[i] == "dark" || args[i] == "system") Theme.ApplyMode(args[i], Theme.SystemLight());
                    if (args[i] == "en" || args[i] == "zh") Lang.Set(args[i]);
                }
                ProcForm pf = new ProcForm();
                pf.StartPosition = FormStartPosition.Manual;
                pf.Location = new Point(-4000, 0);
                pf.ShowInTaskbar = false;
                pf.Show();
                Application.DoEvents();
                int waitedP = 0;
                while (waitedP < 9000) { Application.DoEvents(); System.Threading.Thread.Sleep(50); waitedP += 50; }
                using (Bitmap bmp = new Bitmap(pf.Width, pf.Height))
                {
                    pf.DrawToBitmap(bmp, new Rectangle(0, 0, pf.Width, pf.Height));
                    bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                }
                pf.Close();
                return;
            }

            if (args.Length >= 2 && args[0] == "--shredform")
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "light" || args[i] == "dark" || args[i] == "system") Theme.ApplyMode(args[i], Theme.SystemLight());
                    if (args[i] == "en" || args[i] == "zh") Lang.Set(args[i]);
                }
                ShredForm sf = new ShredForm();
                sf.StartPosition = FormStartPosition.Manual;
                sf.Location = new Point(-4000, 0);
                sf.ShowInTaskbar = false;
                sf.Show();
                Application.DoEvents();
                int waitedS = 0;
                while (waitedS < 800) { Application.DoEvents(); System.Threading.Thread.Sleep(50); waitedS += 50; }
                using (Bitmap bmp = new Bitmap(sf.Width, sf.Height))
                {
                    sf.DrawToBitmap(bmp, new Rectangle(0, 0, sf.Width, sf.Height));
                    bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                }
                sf.Close();
                return;
            }

            if (args.Length >= 2 && args[0] == "--shot")
            {
                int page = 0;
                if (args.Length >= 3) int.TryParse(args[2], out page);
                string themeMode = "";
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "light" || args[i] == "dark" || args[i] == "system") themeMode = args[i];
                }
                if (themeMode.Length > 0) Theme.ApplyMode(themeMode, Theme.SystemLight());
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "en" || args[i] == "zh" || args[i] == "de" || args[i] == "fr" || args[i] == "ru" || args[i] == "es" || args[i] == "zhhant" || args[i] == "zh-tw") Lang.Set(args[i]);
                }
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i].StartsWith("filter:")) StartupPage.PendingFilter = args[i].Substring(7);
                }
                MainForm f = new MainForm();
                if (themeMode.Length > 0) f.SyncThemeVisualMode(themeMode);
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i].StartsWith("win:"))
                    {
                        string[] wh = args[i].Substring(4).Split('x');
                        int ww = 0, hh = 0;
                        if (wh.Length == 2 && int.TryParse(wh[0], out ww) && int.TryParse(wh[1], out hh))
                            f.ClientSize = new Size(ww, hh);
                    }
                }
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-4000, 0);
                f.ShowInTaskbar = false;
                f.Show();
                f.SelectPage(page);
                Application.DoEvents();
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "scanprog")
                    {
                        CleanPage cp0 = f.PageAt(page) as CleanPage;
                        if (cp0 != null) cp0.StartScan();
                        Application.DoEvents();
                    }
                    if (args[i].StartsWith("lscroll:"))
                    {
                        int lr = 0;
                        if (int.TryParse(args[i].Substring(8), out lr))
                        {
                            VList vl3 = FindList(f.PageAt(page) as Control);
                            if (vl3 != null) { vl3.SetScroll(lr * vl3.RowHeight); Application.DoEvents(); }
                        }
                    }
                    if (args[i].StartsWith("prog:"))
                    {
                        int pv = 0;
                        if (int.TryParse(args[i].Substring(5), out pv))
                        {
                            VList vl = FindList(f.PageAt(page) as Control);
                            if (vl != null) vl.SetProgress(pv, Lang.T("正在检查..."));
                        }
                        Application.DoEvents();
                    }
                    if (args[i].StartsWith("scroll:"))
                    {
                        CleanPage cs = f.PageAt(page) as CleanPage;
                        int row = -1;
                        if (cs != null && args[i].Substring(7) == "last") row = int.MaxValue;
                        else if (cs != null) int.TryParse(args[i].Substring(7), out row);
                        if (cs != null && row >= 0) { cs.ScrollListTo(row); Application.DoEvents(); }
                    }
                    if (args[i] == "appxdone" || args[i].StartsWith("appxdone:"))
                    {
                        AppxPage apx = f.PageAt(page) as AppxPage;
                        if (apx != null) apx.SimulateDoneForShot(args[i].IndexOf("fail") >= 0);
                        Application.DoEvents();
                    }
                    if (args[i] == "ctxdone" || args[i].StartsWith("ctxdone:"))
                    {
                        ContextPage cpx = f.PageAt(page) as ContextPage;
                        if (cpx != null) cpx.SimulateDoneForShot(args[i].IndexOf("fail") >= 0);
                        Application.DoEvents();
                    }
                    if (args[i].StartsWith("done:"))
                    {
                        string spec = args[i].Substring(5);
                        long[] nums = new long[2];
                        string[] pp = spec.Split(':');
                        for (int k = 0; k < pp.Length && k < 2; k++) long.TryParse(pp[k], out nums[k]);
                        if (nums[1] <= 0) nums[1] = nums[0];
                        CleanPage cp = f.PageAt(page) as CleanPage;
                        if (cp != null) cp.SimulateDoneForShot(nums[0], nums[1]);
                        Application.DoEvents();
                    }
                }
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "reload") { f.ReloadPages(page); Application.DoEvents(); }
                }
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "toggle") { Theme.ApplySkin(Theme.Skin.SystemLight); f.ApplyTheme(); }
                }
                Application.DoEvents();
                int waitMs = 600;
                if (args.Length >= 4) int.TryParse(args[3], out waitMs);
                int waited = 0;
                while (waited < waitMs)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(50);
                    waited += 50;
                }
                // 诊断：走一遍“一键优化”的确认框，先拍下框，再当作取消，不会真去禁用
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] != "tunedlg") continue;
                    StartupPage sp0 = f.PageAt(page) as StartupPage;
                    if (sp0 == null) continue;
                    string dlgShot = "";
                    for (int k = 0; k < args.Length; k++)
                        if (args[k].EndsWith(".png", StringComparison.OrdinalIgnoreCase)) dlgShot = args[k].Replace(".png", "_tunedlg.png");
                    System.Windows.Forms.Timer tt = new System.Windows.Forms.Timer();
                    tt.Interval = 900;
                    tt.Tick += delegate
                    {
                        tt.Stop();
                        foreach (Form f2 in Application.OpenForms)
                        {
                            DlgForm df = f2 as DlgForm;
                            if (df == null) continue;
                            if (dlgShot.Length > 0)
                            {
                                try
                                {
                                    Bitmap bmp = new Bitmap(df.Width, df.Height);
                                    df.DrawToBitmap(bmp, new Rectangle(0, 0, df.Width, df.Height));
                                    bmp.Save(dlgShot, System.Drawing.Imaging.ImageFormat.Png);
                                    bmp.Dispose();
                                }
                                catch (Exception) { }
                            }
                            df.Result = false;
                            df.Close();
                        }
                    };
                    tt.Start();
                    sp0.DebugOptimize();
                    Application.DoEvents();
                }
                // 诊断：走一遍“全选前确认框”，由定时器代点确定/取消，之后把勾选数写进旁注文件
                for (int i = 0; i < args.Length; i++)
                {
                    if (!args[i].StartsWith("prog:")) continue;
                    int pv2 = 0;
                    if (!int.TryParse(args[i].Substring(5), out pv2)) continue;
                    VList vl2 = FindList(f.PageAt(page) as Control);
                    if (vl2 != null) { vl2.SetProgress(pv2, Lang.T("正在检查...")); Application.DoEvents(); }
                }
                for (int i = 0; i < args.Length; i++)
                {
                    if (!args[i].StartsWith("lscroll:")) continue;
                    int lr2 = 0;
                    if (!int.TryParse(args[i].Substring(8), out lr2)) continue;
                    VList vl4 = FindList(f.PageAt(page) as Control);
                    if (vl4 != null) { vl4.SetScroll(lr2 * vl4.RowHeight); Application.DoEvents(); }
                }
                for (int i = 0; i < args.Length; i++)
                {
                    if (!args[i].StartsWith("allbtn:")) continue;
                    string mode = args[i].Substring(7);
                    CleanPage cs2 = f.PageAt(page) as CleanPage;
                    AppxPage ap2 = f.PageAt(page) as AppxPage;
                    if (cs2 == null && ap2 == null) continue;
                    System.Windows.Forms.Timer t2 = new System.Windows.Forms.Timer();
                    t2.Interval = 700;
                    string dlgDump = "no-dialog";
                    t2.Tick += delegate
                    {
                        t2.Stop();
                        foreach (Form f2 in Application.OpenForms)
                        {
                            DlgForm df = f2 as DlgForm;
                            if (df == null) continue;
                            System.Text.StringBuilder db = new System.Text.StringBuilder();
                            db.Append("size=" + df.Width + "x" + df.Height + " controls=" + df.Controls.Count);
                            for (int ci = 0; ci < df.Controls.Count; ci++)
                            {
                                Btn bb = df.Controls[ci] as Btn;
                                if (bb != null) db.Append(" | " + bb.Text + "@" + bb.Left + "," + bb.Top + " " + bb.Width + "x" + bb.Height + (bb.Visible ? "" : " hidden"));
                            }
                            dlgDump = db.ToString();
                            df.Code = mode == "exceptcookie" ? 1 : (mode == "ok" ? 2 : 0);
                            df.Result = (mode == "ok");
                            df.Close();
                            break;
                        }
                    };
                    t2.Start();
                    if (cs2 != null) cs2.ClickSelectAll(); else ap2.ClickSelectAll();
                    t2.Stop();
                    Application.DoEvents();
                    int picked = cs2 != null ? cs2.CheckedCount() : ap2.CheckedCount();
                    System.IO.File.WriteAllText(args[1] + ".all.txt", "mode=" + mode + " checked=" + picked + " | dlg " + dlgDump, System.Text.Encoding.UTF8);
                }
                Application.DoEvents();
                // 扫描完成后按分类过滤清单：cfilter:appx 只看应用商店那一栏
                for (int i = 0; i < args.Length; i++)
                {
                    if (!args[i].StartsWith("cfilter:")) continue;
                    CleanPage csf = f.PageAt(page) as CleanPage;
                    if (csf != null) { csf.FilterTo(args[i].Substring(8)); Application.DoEvents(); }
                }
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i].StartsWith("scroll:"))
                    {
                        CleanPage cs = f.PageAt(page) as CleanPage;
                        int row = -1;
                        string val = args[i].Substring(7);
                        if (cs != null && val == "last") row = 100000;
                        else if (cs != null) int.TryParse(val, out row);
                        if (cs != null && row >= 0) { cs.ScrollListTo(row); Application.DoEvents(); }
                    }
                }
                f.ExportShot(args[1]);
                try
                {
                    System.Text.StringBuilder sb2 = new System.Text.StringBuilder();
                    DumpControls(f, sb2, 0);
                    System.IO.File.WriteAllText(args[1] + ".txt", sb2.ToString(), System.Text.Encoding.UTF8);
                }
                catch (Exception) { }
                return;
            }

            if (args.Length >= 2 && args[0] == "--sysinfo")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.AppendLine("Name     " + Core.Os.Name);
                sb.AppendLine("Detail   " + Core.Os.Detail);
                sb.AppendLine("Class    " + Core.Os.Class);
                sb.AppendLine("Build    " + Core.Os.Build + "  (major " + Core.Os.Major + "." + Core.Os.Minor + ")");
                sb.AppendLine("Win7=" + Core.Os.IsWin7 + " Win8x=" + Core.Os.IsWin8x + " Win10=" + Core.Os.IsWin10 + " Win11=" + Core.Os.IsWin11);
                sb.AppendLine("DO=" + Core.Os.HasDeliveryOptimization + " UWP=" + Core.Os.HasUwp + " SystemTemp=" + Core.Os.HasSystemTemp +
                    " WinREAgent=" + Core.Os.HasWinReAgent + " StorageSense=" + Core.Os.HasStorageSense +
                    " MemCompress=" + Core.Os.HasMemoryCompression + " Widgets=" + Core.Os.HasWidgets + " LegacyIE=" + Core.Os.HasLegacyIeCache);
                sb.AppendLine("TuneItems " + Core.Tune.Items().Count);
                System.Collections.Generic.List<string> dg = Core.Tune.Diagnose();
                for (int i = 0; i < dg.Count; i++) sb.AppendLine("DIAG " + dg[i]);
                System.IO.File.WriteAllText(args[1], sb.ToString(), new System.Text.UTF8Encoding(true));
                return;
            }
            if (args.Length >= 2 && args[0] == "--riskdlg")
            {
                // 诊断用：把“全选前的高风险确认框”按真实文案与尺寸画出来，核对有没有被裁掉
                string th = "dark";
                for (int i = 2; i < args.Length; i++) if (args[i] == "light") th = "light";
                Theme.ApplyMode(th, Theme.SystemLight());
                Lang.Set("zh");
                DlgForm d = new DlgForm();
                d.Headline = Lang.T("Cookie 与应用商店需要谨慎操作");
                string riskMsg = CleanPage.RiskSelectAllBody(2, 11200000000L, 20, 4100000000L);
                d.Message = riskMsg;
                int dh = CleanPage.DlgHeightFor(riskMsg, 520);
                d.ClientSize = new Size(520, dh);

                Btn bCancel = new Btn();
                bCancel.Kind = ButtonKind.Subtle;
                bCancel.Text = Lang.T("取消");
                bCancel.Size = new Size(84, 34);
                bCancel.Location = new Point(520 - 24 - 84, dh - 58);
                d.Controls.Add(bCancel);

                Btn bAlt = new Btn();
                bAlt.Kind = ButtonKind.Subtle;
                bAlt.Text = Lang.T("不清理 Cookie");
                bAlt.Size = new Size(132, 34);
                bAlt.Location = new Point(520 - 24 - 84 - 12 - 132, dh - 58);
                d.Controls.Add(bAlt);

                Btn bOk = new Btn();
                bOk.Kind = ButtonKind.Danger;
                bOk.Text = Lang.T("仍然全选");
                bOk.Size = new Size(112, 34);
                bOk.Location = new Point(520 - 24 - 84 - 12 - 132 - 12 - 112, dh - 58);
                d.Controls.Add(bOk);
                d.StartPosition = FormStartPosition.Manual;
                d.Location = new Point(-4000, 0);
                d.ShowInTaskbar = false;
                d.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(300);
                Application.DoEvents();
                Bitmap bmp = new Bitmap(d.Width, d.Height);
                d.DrawToBitmap(bmp, new Rectangle(0, 0, d.Width, d.Height));
                bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                bmp.Dispose();
                d.Dispose();
                return;
            }

            if (args.Length >= 2 && args[0] == "--uninstdlg")
            {
                // 诊断用：把「卸载未完成」提示框按真实文案与尺寸画出来，核对有没有截断
                string th2 = "dark";
                for (int i = 2; i < args.Length; i++) if (args[i] == "light") th2 = "light";
                Theme.ApplyMode(th2, Theme.SystemLight());
                Lang.Set("zh");
                DlgForm d = new DlgForm();
                d.Headline = Lang.T("卸载未完成");
                d.Message = Lang.T("卸载没有执行成功：程序仍登记在系统里 (exit 1)，卸载器本身报错")
                    + Lang.T("\n\n程序仍然登记在系统里，等于没卸掉。常见原因是卸载窗口被关掉、需要卸载密码，或被安全软件拦住。\n可以再试一次；如果它的卸载器本身有问题，就到 Windows「设置 → 应用」里卸载。");
                d.ClientSize = new Size(540, 260);
                Btn okb = new Btn();
                okb.Kind = ButtonKind.Accent;
                okb.Text = Lang.T("知道了");
                okb.Size = new Size(96, 34);
                okb.Location = new Point(540 - 24 - 96, 260 - 58);
                d.Controls.Add(okb);
                d.StartPosition = FormStartPosition.Manual;
                d.Location = new Point(-4000, 0);
                d.ShowInTaskbar = false;
                d.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(300);
                Application.DoEvents();
                Bitmap bmpd = new Bitmap(d.Width, d.Height);
                d.DrawToBitmap(bmpd, new Rectangle(0, 0, d.Width, d.Height));
                bmpd.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                bmpd.Dispose();
                d.Dispose();
                return;
            }

            if (args.Length >= 2 && args[0] == "--btnshot")
            {
                // 调试用：把按钮的常态/悬停态画出来，核对字色与底色不会撞在一起
                string th = args.Length >= 3 ? args[2] : "dark";
                Theme.ApplyMode(th, Theme.SystemLight());
                Form f = new Form();
                f.ClientSize = new Size(380, 56);
                f.BackColor = Theme.Card;
                Panel host = new Panel();
                host.BackColor = Theme.Card;
                host.SetBounds(0, 0, 380, 56);
                f.Controls.Add(host);
                Btn b1 = new Btn(); b1.Kind = ButtonKind.Danger; b1.Text = Lang.T("开始卸载"); b1.SetBounds(6, 10, 112, 34);
                Btn b2 = new Btn(); b2.Kind = ButtonKind.Danger; b2.Text = Lang.T("开始卸载"); b2.SetBounds(126, 10, 112, 34);
                Btn b3 = new Btn(); b3.Kind = ButtonKind.Subtle; b3.Text = Lang.T("取消"); b3.SetBounds(246, 10, 84, 34);
                host.Controls.Add(b1); host.Controls.Add(b2); host.Controls.Add(b3);
                f.CreateControl();
                host.CreateControl();
                f.Show();
                Application.DoEvents();
                System.Reflection.BindingFlags bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                typeof(Btn).GetMethod("OnMouseEnter", bf).Invoke(b2, new object[] { EventArgs.Empty });
                Bitmap bmp = new Bitmap(380, 56);
                host.DrawToBitmap(bmp, new Rectangle(0, 0, 380, 56));
                bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                host.Dispose();
                f.Dispose();
                return;
            }
            if (args.Length >= 2 && args[0] == "--appleft")
            {
                // 调试用：按名字找已装程序，列出卸载后会扫到的残留（可选 apply 真删）
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                string want = args[2].ToLowerInvariant();
                Core.App app = null;
                System.Collections.Generic.List<Core.App> all = Core.Apps.List(null);
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i].Name.ToLowerInvariant().Contains(want)) { app = all[i]; break; }
                }
                if (app == null) sb.AppendLine("APP not found: " + args[2]);
                else
                {
                    sb.AppendLine("APP " + app.Name + " | " + app.Location + " | " + app.Hive + "\\" + app.KeyPath);
                    System.Collections.Generic.List<Core.CleanItem> dirs = Core.Apps.FindLeftovers(app, null);
                    for (int i = 0; i < dirs.Count; i++)
                        sb.AppendLine("DIR  " + dirs[i].Path + " | " + dirs[i].Bytes + " B | " + (dirs[i].Note.Length > 0 ? dirs[i].Note : "-"));
                    System.Collections.Generic.List<Core.OrphanItem> regs = Core.Apps.FindRegLeftovers(app, null);
                    for (int i = 0; i < regs.Count; i++)
                        sb.AppendLine("REG  " + regs[i].Target + " | " + regs[i].Detail);
                    sb.AppendLine("COUNT dir=" + dirs.Count + " reg=" + regs.Count);
                    if (args.Length >= 4 && args[3] == "apply")
                    {
                        int err = 0;
                        System.Collections.Generic.List<string> lg = null;
                        long freed = Core.CleanEngine.Execute(dirs, out lg, out err);
                        int rerr = 0;
                        System.Collections.Generic.List<string> rlg = null;
                        Core.Orphans.Execute(regs, out rlg, out rerr);
                        sb.AppendLine("APPLY freed=" + freed + " dirErr=" + err + " regErr=" + rerr);
                        if (lg != null) for (int i = 0; i < lg.Count; i++) sb.AppendLine("  " + lg[i]);
                        if (rlg != null) for (int i = 0; i < rlg.Count; i++) sb.AppendLine("  " + rlg[i]);
                    }
                }
                System.IO.File.WriteAllText(args[1], sb.ToString(), new System.Text.UTF8Encoding(true));
                return;
            }
            if (args.Length >= 2 && args[0] == "--tune")
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                string mode = args.Length >= 3 ? args[2] : "diag";
                if (mode == "apply")
                {
                    int ok = 0, fail = 0;
                    Core.Tune.ApplyAll(delegate (string line) { sb.AppendLine(line); }, out ok, out fail);
                    sb.AppendLine("APPLY ok=" + ok + " fail=" + fail);
                }
                else if (mode == "revert")
                {
                    int ok = 0, fail = 0;
                    Core.Tune.RevertAll(delegate (string line) { sb.AppendLine(line); }, out ok, out fail);
                    sb.AppendLine("REVERT ok=" + ok + " fail=" + fail);
                }
                System.Collections.Generic.List<Core.TuneItem> ti = Core.Tune.Items();
                for (int i = 0; i < ti.Count; i++) sb.AppendLine((ti[i].Applied ? "ON  " : "OFF ") + ti[i].Id + " " + ti[i].Name);
                System.Collections.Generic.List<string> dg = Core.Tune.Diagnose();
                for (int i = 0; i < dg.Count; i++) sb.AppendLine("DIAG " + dg[i]);
                System.IO.File.WriteAllText(args[1], sb.ToString(), System.Text.Encoding.UTF8);
                return;
            }

            MainForm form = new MainForm();
            Application.Run(form);
        }

        private static void DumpLang(Control c, System.Text.StringBuilder sb)
        {
            Seg3 sg = c as Seg3;
            if (sg != null) sb.AppendLine("seg-in-form=" + string.Join("/", sg.Labels));
            if (c.Text != null && c.Text.Length > 0 && c.Text.Length <= 20) sb.AppendLine(c.GetType().Name + ": " + c.Text);
            for (int i = 0; i < c.Controls.Count; i++) DumpLang(c.Controls[i], sb);
        }

        /// <summary>把换行、制表符转义成可见占位，便于按行导出词表。</summary>
        private static string Esc(string s)
        {
            if (s == null) return "";
            return s.Replace("\r", "").Replace("\n", "\\n").Replace("\t", "\\t");
        }

        private static string Unesc(string s)
        {
            if (s == null) return "";
            return s.Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\\\", "\\");
        }

        /// <summary>离屏截图诊断用：递归列出控件的类型、可见性与位置。</summary>
        private static void DumpControls(System.Windows.Forms.Control c, System.Text.StringBuilder sb, int depth)
        {
            if (c == null || depth > 4) return;
            Seg3 sg = c as Seg3;
            string extra = sg != null ? " seg=" + string.Join("/", sg.Labels) : "";
            sb.AppendLine(new string(' ', depth * 2) + c.GetType().Name + " visible=" + c.Visible + " handle=" + (c.IsHandleCreated ? c.Handle.ToString() : "0") +
                          " idx=" + (c.Parent == null ? -1 : c.Parent.Controls.GetChildIndex(c)) + " of=" + (c.Parent == null ? 0 : c.Parent.Controls.Count) +
                          " bounds=" + c.Bounds + extra + " text=" + (c.Text == null ? "" : c.Text.Replace("\r", "").Replace("\n", " ")));
            for (int i = 0; i < c.Controls.Count; i++) DumpControls(c.Controls[i], sb, depth + 1);
        }

        /// <summary>把未处理异常写入 crash.log，并弹出可读提示，避免直接出现系统错误框。</summary>
        private static void ReportCrash(Exception ex)
        {
            if (ex == null) return;
            string path = "crash.log";
            try
            {
                string dir = Core.Store.RootDir;
                if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                path = System.IO.Path.Combine(dir, "crash.log");
                string text = "=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " lang=" + Lang.Cur + " ver=" + Version + "\r\n" +
                              ex.ToString() + "\r\n";
                System.IO.File.AppendAllText(path, text, System.Text.Encoding.UTF8);
            }
            catch (Exception) { }
            try
            {
                System.Windows.Forms.MessageBox.Show(
                    Lang.T("程序遇到一个内部错误，已记录到日志：") + "\r\n" + path + "\r\n\r\n" + ex.Message,
                    "AG Windows Cleaner", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
            }
            catch (Exception) { }
        }
    }

    /// <summary>把滚轮事件转给鼠标下的可滚动控件。</summary>
    public class WheelRouter : IMessageFilter
    {
        private const int WM_MOUSEWHEEL = 0x020A;

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL) return false;
            Core.Native.POINT pt = new Core.Native.POINT();
            pt.X = Cursor.Position.X;
            pt.Y = Cursor.Position.Y;
            IntPtr h = Core.Native.WindowFromPoint(pt);
            Control c = Control.FromHandle(h);
            if (c == null) return false;

            Control walk = c;
            int guard = 0;
            while (walk != null && guard++ < 20)
            {
                VList vl = walk as VList;
                if (vl != null)
                {
                    vl.ScrollBy(-(short)((long)m.WParam >> 16) / 120 * 30);
                    return true;
                }
                ScrollView sv = walk as ScrollView;
                if (sv != null)
                {
                    sv.ScrollBy(-(short)((long)m.WParam >> 16) / 120 * 60);
                    return true;
                }
                walk = walk.Parent;
            }
            return false;
        }
    }
}


