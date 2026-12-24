using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using AGCleaner.Core;

namespace AGCleaner
{
    public class StartupPage : PageBase
    {
        public override string PageTitle { get { return Lang.T("启动项管理"); } }
        public override string PageSubtitle { get { return Lang.T("用户启动项、计划任务、自动插件、应用软件服务、系统关键服务；禁用前自动备份，可一键还原"); } }

        private VList _list;
        private ActionBar _bar;
        private Btn _refresh;
        private Btn _tune;
        private List<StartupItem> _items = new List<StartupItem>();
        private List<Chip> _chips = new List<Chip>();
        private bool _busy;
        private string _pendingStatus = "";
        private string _filter = "all";
        private string _status = Lang.T("读取启动项...");
        private Spinner _spinner;
        private ProgressBar2 _prog;
        private CheckBox2 _hide;
        private bool _hideOff = true;
        /// <summary>截图自检用：指定初始筛选分类（all/user/task/plugin/appsvc/syssvc/disabled）。</summary>
        public static string PendingFilter = "";

        public StartupPage()
        {
            _refresh = new Btn();
            _refresh.Kind = ButtonKind.Subtle;
            _refresh.Text = Lang.T("刷新");
            _refresh.Size = new Size(80, 32);
            _refresh.Click += delegate { Load(); };
            Controls.Add(_refresh);

            _tune = new Btn();
            _tune.Kind = ButtonKind.Accent;
            _tune.Text = Lang.T("一键优化");
            _tune.Size = new Size(104, 32);
            _tune.Click += delegate { OptimizeAll(); };
            Controls.Add(_tune);

            _hide = new CheckBox2();
            _hide.Text = Lang.T("隐藏已禁用项");
            _hideOff = Settings.Load().HideDisabledStartup;
            _hide.Checked = _hideOff;
            _hide.Size = new Size(148, 30);
            _hide.Changed += delegate
            {
                _hideOff = _hide.Checked;
                Settings st = Settings.Load();
                st.HideDisabledStartup = _hideOff;
                st.Save();
                Fill();
            };
            Controls.Add(_hide);

            _list = new VList();
            _list.ShowCheck = false;
            _list.RightHeader = Lang.T("状态");
            _list.IconSlot = true;
            _list.RowHeight = 86;
            _list.EmptyText = Lang.T("没有启动项");
            _list.EmptyHint = Lang.T("当前分类下没有项目");
            _list.ActionClicked += delegate { ToggleSelected(); };
            Controls.Add(_list);

            _bar = new ActionBar();
            _bar.Paint += BarPaint;
            Controls.Add(_bar);

            _spinner = new Spinner();
            _spinner.BackColor = Theme.Bg;
            _spinner.Visible = false;
            Controls.Add(_spinner);

            _prog = new ProgressBar2();
            _prog.Visible = false;
            Controls.Add(_prog);

            LayoutChildren();
        }

        public void LayoutChildren()
        {
            int w = Width;
            int y = HeaderH + Theme.X(2);
            _refresh.SetBounds(0, y, Theme.X(80), Theme.X(32));
            _tune.SetBounds(Theme.X(88), y, Theme.X(104), Theme.X(32));
            _hide.SetBounds(w - Theme.X(168), y + 1, Theme.X(148), Theme.X(30));
            int cx = Theme.X(204);
            int cy = y + Theme.X(2);
            int rows = 1;
            for (int i = 0; i < _chips.Count; i++)
            {
                Graphics g = CreateGraphics();
                int cw = _chips[i].FitWidth(g);
                g.Dispose();
                // 右侧要给“隐藏已禁用项”勾选框留位置，放不下就换行，避免压字
                if (cx + cw > w - Theme.X(176) && cx > Theme.X(204))
                {
                    cx = Theme.X(204);
                    cy += Theme.X(34);
                    rows++;
                }
                _chips[i].SetBounds(cx, cy, cw, Theme.X(28));
                cx += cw + Theme.X(8);
            }
            _bar.SetBounds(0, Height - Theme.X(58), w, Theme.X(58));
            int top = y + Theme.X(44) + (rows - 1) * Theme.X(34);
            if (_prog != null && _prog.Visible)
            {
                _prog.SetBounds(0, top, w, Theme.X(44));
                top += Theme.X(52);
            }
            _list.SetBounds(0, top, w, Height - top - Theme.X(72));
            _spinner.SetBounds(w - Theme.X(56), y, Theme.X(44), Theme.X(44));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        public override void OnEnter()
        {
            Load();
        }

        public void Load()
        {
            if (_busy) return;
            _busy = true;
            _spinner.Spin(false); // 加载提示统一放在列表正中
            _prog.Visible = false;
            _list.SetLoading(true, Lang.T("正在检查启动项..."), Lang.T("正在读取注册表、启动文件夹与计划任务"));
            _status = Lang.T("正在读取注册表与服务列表...");
            _bar.Invalidate();
            LayoutChildren();
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<StartupItem> on = null;
                try { on = Startup.List(); }
                catch (Exception) { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        _spinner.Spin(false);
                        _prog.Visible = false;
                        _list.SetLoading(false, null);
                        LayoutChildren();
                        _items = on == null ? new List<StartupItem>() : on;
                        BuildChips();
                        Fill();
                    });
                }
                catch (Exception) { }
            });
        }

        private void BuildChips()
        {
            for (int i = 0; i < _chips.Count; i++) Controls.Remove(_chips[i]);
            _chips.Clear();
            _filter = PendingFilter.Length > 0 ? PendingFilter : "all";
            PendingFilter = "";

            int user = 0, sys = 0, task = 0, plugin = 0, appsvc = 0, syssvc = 0, off = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                StartupItem it = _items[i];
                if (!it.Enabled) off++;
                if (it.Group == "user") user++;
                else if (it.Group == "sys") sys++;
                else if (it.Group == "task") task++;
                else if (it.Group == "plugin") plugin++;
                else if (it.Group == "appsvc") appsvc++;
                else if (it.Group == "syssvc") syssvc++;
            }

            MakeChip(Lang.T("全部"), _items.Count, "all", _filter == "all");
            MakeChip(Lang.T("用户启动项"), user, "user", _filter == "user");
            MakeChip(Lang.T("计划任务"), task, "task", _filter == "task");
            MakeChip(Lang.T("自动插件"), plugin, "plugin", _filter == "plugin");
            MakeChip(Lang.T("应用软件服务"), appsvc, "appsvc", _filter == "appsvc");
            MakeChip(Lang.T("系统关键服务"), syssvc, "syssvc", _filter == "syssvc");
            MakeChip(Lang.T("已禁用"), off, "disabled", _filter == "disabled");
            LayoutChildren();
        }

        private Chip MakeChip(string name, int count, string id, bool active)
        {
            Chip chip = new Chip();
            chip.Text = name;
            chip.Count = count;
            chip.Active = active;
            chip.Click += delegate
            {
                _filter = id;
                for (int i = 0; i < _chips.Count; i++)
                {
                    _chips[i].Active = _chips[i] == chip;
                    _chips[i].Invalidate();
                }
                Fill();
            };
            Controls.Add(chip);
            _chips.Add(chip);
            chip.BringToFront();
            return chip;
        }

        private void Fill()
        {
            List<VRow> rows = new List<VRow>();
            int shown = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                StartupItem it = _items[i];
                if (!Match(it)) continue;
                shown++;
                VRow r = new VRow();
                r.Title = it.Name;
                int grade = ApplyAdvice(it, r);
                r.Note = Lang.T("命令：") + Theme.ShortPath(it.Command, 110);
                // 一次性配置项常常挂在系统区下，标签写“系统组件”会跟“可以关”打架，单独标出来
                bool oneShot = grade == G_OFF && (it.Group == "sys" || it.Group == "syssvc");
                r.Tag = oneShot ? Lang.T("一次性项") : it.GroupText;
                r.TagColor = oneShot ? Theme.Accent : GroupColor(it.Group);
                r.Right = it.Enabled ? Lang.T("已启用") : Lang.T("已禁用");
                r.Alarm = !it.Enabled;
                r.Icon = Icons.FromCommand(it.Command);
                if (r.Icon == null)
                {
                    // 计划任务本身就只登记一个动作，取不到程序图标时用任务计划程序那枚时钟；服务用齿轮；其余用通用程序图标
                    if (it.Group == "task") r.Icon = Icons.TaskDefault();
                    else if (it.IsService || it.Group == "syssvc" || it.Group == "appsvc" || it.Group == "service") r.Icon = Icons.ServiceDefault();
                    else r.Icon = Icons.Placeholder();
                }
                r.Data = it;
                if (it.Kind.Length == 0 && it.IsService)
                {
                    r.Action = "";
                    r.Disabled = false;
                }
                else
                {
                    r.Action = it.Enabled ? Lang.T("禁用") : Lang.T("启用");
                    r.ActionColor = it.Enabled ? Theme.Warn : Theme.Accent;
                }
                rows.Add(r);
            }
            _list.SetRows(rows);
            int off = 0;
            for (int i = 0; i < _items.Count; i++) if (!_items[i].Enabled) off++;
            _status = Lang.T("当前显示 ") + shown + Lang.T(" 项 · 共 ") + _items.Count + Lang.T(" 项，其中已禁用 ") + off + Lang.T(" 项；停用服务与插件需管理员权限");
            if (_pendingStatus.Length > 0) { _status = _pendingStatus; _pendingStatus = ""; }
            _bar.Invalidate();
        }

        private bool Match(StartupItem it)
        {
            if (_filter == "disabled") return !it.Enabled;
            if (_hideOff && !it.Enabled) return false;
            if (_filter == "all") return true;
            return it.Group == _filter;
        }

        /// <summary>给每项写一句用途说明与“禁用的影响”，只在命中已知特征时下结论，其余给出通用结论。</summary>
        /// <summary>0=必须保留 1=建议保留 2=可以关。</summary>
        private const int G_MUST = 0, G_KEEP = 1, G_OFF = 2;

        private int ApplyAdvice(StartupItem it, VRow r)
        {
            string text;
            Color color;
            int g = AdviceOf(it, out text, out color);
            string prefix = g == G_MUST ? Lang.T("必须保留") : (g == G_KEEP ? Lang.T("建议保留") : Lang.T("可以关"));
            r.Sub = prefix + " · " + text;
            r.SubColor = color;
            return g;
        }

        private int AdviceOf(StartupItem it, out string text, out Color color)
        {
            string n = (it.Name ?? "").ToLowerInvariant();
            string c = (it.Command ?? "").ToLowerInvariant();
            string tp = (it.TaskPath ?? "").ToLowerInvariant();
            bool isUpdater = Has(n, c, "update", "updater", "upgrade", Lang.T("自动更新"))
                || Has(n, c, "googleupdate", "gupdate", "edgeupdate", "adobeupdater", "ccxprocess", "sunjava")
                || Has(n, c, "updatechecker", "wuauclt", "softwareupdate");
            bool isSecurity = Has(n, c, "defender", "msmpeng", "securityhealth", "antivirus", "360", "huorong", Lang.T("火绒"), Lang.T("安全"))
                || Has(n, c, "kaspersky", "avast", "avg", "nod32", "eset", "qqpcmgr", "qqpctray", "ksafe", "kxetray", "rising", "ravmon");
            bool isSync = Has(n, c, "onedrive", "dropbox", "baidunetdisk", Lang.T("百度网盘"), Lang.T("阿里云盘"), Lang.T("坚果云"), "sync");
            bool isIme = Has(n, c, "sogou", Lang.T("搜狗"), Lang.T("qq拼音"), "ime", "input");
            bool isAudio = Has(n, c, "audio", "realtek", "wave", "sound");
            bool isGpu = Has(n, c, "amd", "nvidia", "nvsvc", "\\ati\\", "catalyst", "igfx", "intel graphics", Lang.T("显卡"));
            bool isChat = Has(n, c, "wechat", Lang.T("微信"), "qq", "dingtalk", Lang.T("钉钉"), "wxwork", Lang.T("企业微信"), "telegram", "feishu", Lang.T("飞书"));
            // 系统输入框架宿主（ctfmon、TextServices 计划任务、触摸键盘/手写面板）：禁用后无法调出输入法、候选窗不出现，必须保留
            bool isCtf = Has(n, c, "ctfmon", "msctfmonitor", "textservices", "msctf", "tabletinput", "textinput", "inputapp", "touchkeyboard")
                || tp.Contains("textservices") || tp.Contains("textinput");
            bool isMsTask = it.IsTask && (c.Contains("\\microsoft\\windows\\") || c.Contains("microsoft\\windows\\")
                || n.Contains("microsoft") || c.Contains("\\windows\\")
                || tp.Contains("\\microsoft\\windows\\"));

            bool isActiveSetup = (it.Source ?? "").Contains("Active Setup") || Has(n, c, "chrmstp", "--configure-user-settings", "/firstlogon");

            text = "";
            color = Theme.Accent;

            if (it.Group == "syssvc" || it.Group == "sys")
            {
                text = Lang.T("系统组件：禁用可能导致系统功能异常，不建议在此关闭");
                color = Theme.Danger;
                return G_MUST;
            }
            if (isCtf)
            {
                text = Lang.T("系统输入框架（输入法宿主）：禁用后无法打字、候选窗不出现，必须保留");
                color = Theme.Danger;
                return G_MUST;
            }
            if (isSecurity)
            {
                text = Lang.T("安全防护组件：禁用会降低实时防护能力，不影响其他程序运行，但不建议禁用");
                color = Theme.Danger;
                return G_MUST;
            }
            if (isActiveSetup)
            {
                text = Lang.T("首次登录的一次性配置项：只在新建用户首次登录时执行，禁用不影响浏览器或程序正常使用");
                color = Theme.Accent;
                return G_OFF;
            }
            if (isGpu || isAudio)
            {
                text = Lang.T("驱动相关服务：禁用可能影响显示效果或声音输出，不建议禁用，可保留默认");
                color = Theme.Warn;
                return G_KEEP;
            }
            if (isMsTask)
            {
                text = Lang.T("Windows 自带维护任务：禁用会停止自动更新或诊断维护，一般建议保留");
                color = Theme.Warn;
                return G_KEEP;
            }
            if (isUpdater)
            {
                text = Lang.T("只负责自动更新：禁用后程序仍可正常手动使用，只是不再自动升级，可放心禁用");
                color = Theme.Accent;
                return G_OFF;
            }
            if (isSync)
            {
                text = Lang.T("只负责同步与备份：禁用后不再开机自动同步，手动打开程序仍可正常使用");
                color = Theme.Accent;
                return G_OFF;
            }
            if (isIme)
            {
                text = Lang.T("输入法组件：建议保留，避免影响打字与候选窗切换");
                color = Theme.Warn;
                return G_KEEP;
            }
            if (isChat)
            {
                text = Lang.T("通讯软件启动项：禁用后不会开机自动登录，手动打开仍可正常收发消息");
                color = Theme.Accent;
                return G_OFF;
            }
            if (it.Group == "plugin" && IsSystemShellExt(it))
            {
                text = Lang.T("系统自带的右键菜单项：禁用后系统功能会整块消失（例如右键里的“打开方式”），建议保留");
                color = Theme.Warn;
                return G_KEEP;
            }
            if (it.Group == "plugin")
            {
                text = Lang.T("插件/右键菜单入口：禁用后对应菜单项消失，不影响程序主体功能");
                color = Theme.Accent;
                return G_OFF;
            }
            if (it.IsService)
            {
                text = Lang.T("应用后台服务：禁用后该软件的自动更新或托盘功能可能失效，程序主体一般仍可用，按需决定");
                color = Theme.Warn;
                return G_KEEP;
            }
            if (it.IsTask)
            {
                text = Lang.T("计划任务：禁用后不再按计划自动执行，手动使用不受影响");
                color = Theme.Accent;
                return G_OFF;
            }
            text = Lang.T("开机启动项：禁用后不会开机自动运行，程序仍可手动打开，不影响正常使用");
            color = Theme.Accent;
            return G_OFF;
        }

        private bool Has(string name, string command, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                string k = keys[i];
                if (k.Length == 0) continue;
                if (name.Contains(k) || command.Contains(k)) return true;
            }
            return false;
        }

        /// <summary>
        /// 是否 Windows 自带的右键扩展。系统自带项一旦被“一键优化”顺手关掉，系统功能会整块消失
        /// （最典型的就是右键里的“打开方式”，此前被反复关掉过多次）。
        /// 判据两条：名字/CLSID 命中关键系统菜单项，或实现 DLL 落在系统目录里。
        /// </summary>
        private static bool IsSystemShellExt(StartupItem it)
        {
            string key = (it.SubKey ?? "").Trim();
            string low = key.ToLowerInvariant();
            string compact = low.Replace(" ", "");
            string[] protect = new string[]
            {
                "openwith", "sharing", "modernsharing", "encryptionmenu", "offlinefiles",
                "workfolders", "previousversions", "enhancedstorageshell", "sendto", "copyaspathmenu",
                "09799afb-ad67-11d1-abcd-00c04fc30936",   // 打开方式
                "a470f8cf-a1e8-4f65-8335-227475aa5c46",   // 加密菜单
                "f81e9010-6ea4-11ce-a7ff-00aa003ca9f6",   // 共享
                "e2bf9676-5f8f-435c-97eb-11607a5bedf7",   // 就近共享
                "a2a9545d-a0c2-42b4-9708-a0b2badd77c8",   // 固定到开始屏幕
                "90aa3a4e-1cba-4233-b8bb-535773d48449",   // 固定到任务栏
                "596ab062-b4d2-4215-9f74-e9109b0a8153",   // 以前的版本
                "474c98ee-cf3d-41f5-80e3-4aab0ab04301",   // 脱机文件
                "b4fb3f98-c1ea-428d-a78a-d1f5659cba93"    // 固定到快速访问
            };
            for (int i = 0; i < protect.Length; i++)
            {
                if (compact == protect[i]) return true;
            }

            if (it.KeyHive == "HKCR" && low.StartsWith("{"))
            {
                try
                {
                    using (RegistryKey k = Registry.ClassesRoot.OpenSubKey("CLSID\\" + key + "\\InprocServer32"))
                    {
                        if (k != null)
                        {
                            object v = k.GetValue("");
                            string dll = v == null ? "" : v.ToString().Trim().Trim('"').ToLowerInvariant();
                            if (dll.IndexOf("\\windows\\system32\\") >= 0) return true;
                            if (dll.IndexOf("\\windows\\syswow64\\") >= 0) return true;
                        }
                    }
                }
                catch (Exception) { }
            }
            return false;
        }

        private Color GroupColor(string g)
        {
            if (g == "sys") return Theme.Danger;
            if (g == "task") return Theme.Warn;
            if (g == "plugin") return Theme.C(Theme.IsLight ? "#0E7490" : "#38BDF8");
            if (g == "appsvc") return Theme.C(Theme.IsLight ? "#8B5CF6" : "#8B7CF6");
            if (g == "syssvc") return Theme.C(Theme.IsLight ? "#B45309" : "#F59E0B");
            if (g == "service") return Theme.C(Theme.IsLight ? "#8B5CF6" : "#8B7CF6");
            return Theme.Accent;
        }

        private void BarPaint(object sender, PaintEventArgs e)
        {
            Theme.Smooth(e.Graphics);
            Theme.Txt(e.Graphics, Lang.T("禁用只影响开机自启，不会删除程序；注册表项与文件均先备份"), Theme.F(8.5f), Theme.TextDim, Theme.X(26), Theme.X(12));
            Theme.Txt(e.Graphics, _status, Theme.F(8f), Theme.Muted, Theme.X(26), Theme.X(34));
        }

        private void ToggleSelected()
        {
            VRow r = _list.SelectedRow;
            if (r == null) return;
            StartupItem it = r.Data as StartupItem;
            if (it == null) return;
            if (it.Kind.Length == 0 && it.IsService)
            {
                Dlg.Info(FindForm(), Lang.T("系统服务仅展示"), Lang.T("服务项涉及系统组件，AG Windows Cleaner 不在此处启停。\n如需调整，请在“服务”管理器中操作，或使用系统配置工具。"));
                return;
            }
            string message = "";
            bool ok;
            if (it.Enabled)
            {
                // 必须保留的系统关键组件（含输入框架宿主 ctfmon）不允许在本工具禁用
                string gText; Color gColor;
                if (AdviceOf(it, out gText, out gColor) == G_MUST)
                {
                    Dlg.Info(FindForm(), Lang.T("系统关键组件"), Lang.T("该项属于系统关键组件，禁用会导致相关功能异常，本工具不对其禁用。"));
                    return;
                }
                string mode;
                string warn;
                if (it.Kind == "svc")
                {
                    mode = it.Group == "syssvc" ? Lang.T("系统关键服务") : Lang.T("应用软件服务");
                    warn = Lang.T("停用后该服务不再随系统自动启动，依赖它的功能可能失效。\n原始启动方式已记录，可在此页随时还原。");
                }
                else if (it.Kind == "plugin")
                {
                    mode = Lang.T("自动插件");
                    warn = Lang.T("停用后对应的浏览器插件、图标叠加或右键菜单项会消失，不影响程序主体。\n注册表项会先导出备份，可在此页随时还原。");
                }
                else if (it.IsTask)
                {
                    mode = Lang.T("计划任务");
                    warn = Lang.T("禁用只阻止它开机自动运行，不会删除程序本身。原始数据会自动备份，可在此页随时“启用”还原。");
                }
                else if (it.IsFile)
                {
                    mode = Lang.T("启动文件夹项");
                    warn = Lang.T("禁用只阻止它开机自动运行，不会删除程序本身。原始数据会自动备份，可在此页随时“启用”还原。");
                }
                else
                {
                    mode = Lang.T("注册表启动项");
                    warn = Lang.T("禁用只阻止它开机自动运行，不会删除程序本身。原始数据会自动备份，可在此页随时“启用”还原。");
                }
                bool confirm = Dlg.Confirm(FindForm(), Lang.T("禁用") + mode + " " + it.Name + "？",
                    Lang.T("命令：") + Theme.ShortPath(it.Command, 90) + "\n\n" + warn,
                    Lang.T("禁用"), false);
                if (!confirm) return;
                ok = Startup.Disable(it, out message);
            }
            else
            {
                ok = Startup.Enable(it, out message);
            }
            _status = message;
            _bar.Invalidate();
            Load();
        }

        /// <summary>按“必须保留/建议保留/可以关”三档规则，一次关掉“可以关”的启动项，其余一律不动。</summary>
        private void OptimizeAll()
        {
            OptimizeAll(false);
        }

        /// <summary>截图诊断用：只把确认框弹出来看版式，点了确定也不会真去禁用。</summary>
        public void DebugOptimize()
        {
            OptimizeAll(true);
        }

        private void OptimizeAll(bool dryRun)
        {
            if (_busy) return;
            List<StartupItem> targets = new List<StartupItem>();
            int must = 0, keep = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                StartupItem it = _items[i];
                string t;
                Color c;
                int g = AdviceOf(it, out t, out c);
                if (it.Kind.Length == 0 && it.IsService) continue;   // 系统服务只展示，不在这里动
                if (!it.Enabled) continue;
                if (g == G_MUST) { must++; continue; }
                if (g == G_KEEP) { keep++; continue; }
                targets.Add(it);
            }
            if (targets.Count == 0)
            {
                Dlg.Info(FindForm(), Lang.T("不需要优化"),
                    Lang.T("已启用的启动项里没有属于「可以关」这一档的。必须保留 ") + must
                    + Lang.T(" 项、建议保留 ") + keep + Lang.T(" 项都保持原样。"));
                return;
            }

            string names = "";
            for (int i = 0; i < targets.Count && i < 4; i++) names += (names.Length > 0 ? "、" : "") + targets[i].Name;
            if (targets.Count > 4) names += Lang.T(" 等");

            int taskN = 0;
            for (int i = 0; i < targets.Count; i++) if (targets[i].IsTask) taskN++;
            string split = taskN > 0
                ? Lang.T("其中计划任务 ") + taskN + Lang.T(" 项，其余 ") + (targets.Count - taskN) + Lang.T(" 项是开机启动、插件或服务。")
                : "";

            string msg = Lang.T("将关闭 ") + targets.Count + Lang.T(" 项「可以关」的：") + names
                + (split.Length > 0 ? "\n" + split : "")
                + "\n\n" + Lang.T("只影响自动运行，程序本身还在，需要时手动打开即可；注册表项与计划任务会先备份，可随时还原。")
                + "\n" + Lang.T("必须保留 ") + must + Lang.T(" 项、建议保留 ") + keep + Lang.T(" 项不动。");
            if (!Dlg.Confirm(FindForm(), Lang.T("一键优化启动项"), msg, Lang.T("关闭这些"), false, 520, 300)) return;
            if (dryRun) return;

            _busy = true;
            _tune.Enabled = false;
            _status = Lang.T("正在按规则关闭启动项...");
            _bar.Invalidate();
            ThreadPool.QueueUserWorkItem(delegate
            {
                int okCount = 0, fail = 0;
                for (int i = 0; i < targets.Count; i++)
                {
                    string m;
                    try
                    {
                        if (Startup.Disable(targets[i], out m)) okCount++;
                        else fail++;
                    }
                    catch (Exception) { fail++; }
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        _tune.Enabled = true;
                        _pendingStatus = Lang.T("已关闭 ") + okCount + Lang.T(" 项非必须启动项")
                            + (fail > 0 ? Lang.T("，") + fail + Lang.T(" 项没成功") : "")
                            + Lang.T("；必须保留 ") + must + Lang.T(" 项、建议保留 ") + keep + Lang.T(" 项没动");
                        Load();
                    });
                }
                catch (Exception) { }
            });
        }
    }
}

