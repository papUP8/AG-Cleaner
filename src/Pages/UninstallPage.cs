using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    public class UninstallPage : PageBase
    {
        public override string PageTitle { get { return Lang.T("应用卸载"); } }
        public override string PageSubtitle { get { return Lang.T("按体积排序已安装程序，调用官方卸载器并清理残留目录与无效注册表项"); } }

        private SearchBox _search;
        private Btn _refresh;
        private VList _list;
        private ActionBar _bar;
        private List<App> _apps = new List<App>();
        private App _selected;
        private bool _busy;
        private string _status = Lang.T("点击“刷新列表”读取已安装程序");
        private string _lastUninstalled = "";
        private Spinner _spinner;

        public UninstallPage()
        {
            _search = new SearchBox();
            _search.Placeholder = Lang.T("搜索应用名称或发行商...");
            _search.Input.TextChanged += delegate { FillList(); };
            Controls.Add(_search);

            _refresh = new Btn();
            _refresh.Kind = ButtonKind.Subtle;
            _refresh.Text = Lang.T("刷新列表");
            _refresh.Size = new Size(96, 34);
            _refresh.Click += delegate { Load(); };
            Controls.Add(_refresh);

            _list = new VList();
            _list.ShowCheck = false;
            _list.RightHeader = Lang.T("占用");
            _list.IconSlot = true;
            _list.RowHeight = 72;
            _list.EmptyText = Lang.T("尚未读取应用列表");
            _list.EmptyHint = Lang.T("点击右上角“刷新列表”开始");
            _list.ActionClicked += delegate { UninstallSelected(); };
            _list.RowActivated += delegate { UninstallSelected(); };
            Controls.Add(_list);

            _bar = new ActionBar();
            _bar.Paint += BarPaint;
            Controls.Add(_bar);

            _spinner = new Spinner();
            _spinner.BackColor = Theme.Bg;
            _spinner.Visible = false;
            Controls.Add(_spinner);

            LayoutChildren();
        }

        public void LayoutChildren()
        {
            int w = Width;
            int y = HeaderH + Theme.X(2);
            _search.SetBounds(0, y, Theme.X(320), Theme.X(34));
            // 按钮宽度按当前语言实测文字，俄文/德文这类长词组不会被截断
            int bw = Theme.X(96);
            using (Graphics g = CreateGraphics())
            using (StringFormat sf = Theme.SF(StringAlignment.Center, StringAlignment.Center))
            {
                bw = Math.Max(Theme.X(96), (int)Math.Ceiling(g.MeasureString(_refresh.Text, _refresh.Font).Width) + Theme.X(28));
            }
            _refresh.SetBounds(w - bw, y, bw, Theme.X(34));
            _bar.SetBounds(0, Height - Theme.X(58), w, Theme.X(58));
            _list.SetBounds(0, y + Theme.X(46), w, Height - (y + Theme.X(46)) - Theme.X(72));
            _spinner.SetBounds(w - Theme.X(140), y - Theme.X(6), Theme.X(44), Theme.X(44));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        public override void OnEnter()
        {
            if (_apps.Count == 0) Load();
        }

        public void Load()
        {
            if (_busy) return;
            _busy = true;
            _spinner.Spin(false); // 加载提示统一放到列表正中，不再用右上角小转圈
            _list.SetLoading(true, Lang.T("正在获取应用列表..."), Lang.T("正在读取注册表中的已安装程序"));
            _status = Lang.T("正在读取注册表中的已安装程序...");
            _bar.Invalidate();
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<App> list = null;
                string error = null;
                try
                {
                    list = Apps.List(delegate (string msg)
                    {
                        try { BeginInvoke((MethodInvoker)delegate { _status = msg; _bar.Invalidate(); }); }
                        catch (Exception) { }
                    });
                }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        _spinner.Spin(false);
                        _list.SetLoading(false, null);
                        if (list != null)
                        {
                            _apps = list;
                            FillList();
                            if (_lastUninstalled.Length > 0)
                            {
                                // 卸载完要回到“首页”：搜索框已清空、列表重新铺满，并在底栏说清楚刚卸了什么
                                _status = Lang.T("卸载完成：") + _lastUninstalled + Lang.T(" · 共 ") + list.Count + Lang.T(" 个已安装程序");
                                _lastUninstalled = "";
                            }
                            else _status = Lang.T("共 ") + list.Count + Lang.T(" 个已安装程序");
                        }
                        else _status = Lang.T("读取失败：") + error;
                        _bar.Invalidate();
                    });
                }
                catch (Exception) { }
            });
        }

        private void FillList()
        {
            string q = _search.Text2.Trim().ToLowerInvariant();
            List<VRow> rows = new List<VRow>();
            for (int i = 0; i < _apps.Count; i++)
            {
                App a = _apps[i];
                if (q.Length > 0)
                {
                    if (!a.Name.ToLowerInvariant().Contains(q) && !a.Publisher.ToLowerInvariant().Contains(q)) continue;
                }
                VRow r = new VRow();
                r.Title = a.Name;
                string sub = a.Publisher.Length > 0 ? a.Publisher : Lang.T("未知发行商");
                if (a.Version.Length > 0) sub += "  ·  " + a.Version;
                if (a.Location.Length > 0) sub += "  ·  " + Theme.ShortPath(a.Location, 60);
                r.Sub = sub;
                r.Right = a.SizeText;
                r.Tag = a.Machine ? Lang.T("系统级") : Lang.T("用户级");
                r.TagColor = a.Machine ? Theme.Blue : Theme.Accent;
                r.Action = Lang.T("卸载");
                r.ActionColor = Theme.Danger;
                r.Icon = Icons.Get(a.IconPath);
                string pc = Icons.ProductCode(a.Uninstall, a.KeyName);
                if (r.Icon == null && pc.Length > 0) r.Icon = Icons.GetMsi(pc);
                if (r.Icon == null && a.Location.Length > 0) r.Icon = Icons.GetFromDir(a.Location);
                if (r.Icon == null && a.UninstDir.Length > 0) r.Icon = Icons.GetFromDir(a.UninstDir);
                if (r.Icon == null) r.Icon = Icons.FromCommand(a.Uninstall);
                // MSI 装的取不到就照 Windows“应用和功能”的样子显示安装程序图标，其余的用通用占位
                if (r.Icon == null) r.Icon = pc.Length > 0 ? Icons.MsiDefault() : Icons.Placeholder();
                r.Data = a;
                rows.Add(r);
            }
            _list.SetRows(rows);
        }

        private void BarPaint(object sender, PaintEventArgs e)
        {
            Theme.Smooth(e.Graphics);
            Theme.Txt(e.Graphics, _status, Theme.F(8.5f), Theme.Muted, Theme.X(4), Theme.X(20));
            if (_selected != null)
            {
                Theme.Txt(e.Graphics, Lang.T("已选择：") + _selected.Name, Theme.F(8.5f), Theme.TextDim, Theme.X(4), Theme.X(40));
            }
        }

        private void UninstallSelected()
        {
            VRow r = _list.SelectedRow;
            if (r == null) return;
            App a = r.Data as App;
            if (a == null) return;
            _selected = a;
            _bar.Invalidate();

            bool ok = Dlg.Confirm(FindForm(), Lang.T("卸载 ") + a.Name + "？",
                Lang.T("将调用该应用自带的卸载器：\n") + Theme.ShortPath(a.Uninstall, 120) +
                Lang.T("\n\n卸载器结束后，可继续扫描并清理残留目录与无效注册表项。") + (a.Machine && !Native.IsAdmin() ? Lang.T("\n\n系统级程序会请求管理员权限。") : ""),
                Lang.T("开始卸载"), true);
            if (!ok) return;

            _busy = true;
            _spinner.Spin(false);
            _status = Lang.T("正在卸载 ") + a.Name + Lang.T("（请在弹出的卸载窗口中完成操作）...");
            _bar.Invalidate();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string message = "";
                bool done = false;
                try { done = Apps.RunUninstaller(a, false, out message); }
                catch (Exception ex) { message = ex.Message; }
                string m = message;
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        _spinner.Spin(false);
                        _status = m;
                        _bar.Invalidate();
                        // 卸载结束后回到列表首页：清掉搜索词，重新读一遍列表
                        _search.Text2 = "";
                        Load();
                        if (done)
                        {
                            _lastUninstalled = a.Name;
                            AfterUninstall(a);
                        }
                        else
                        {
                            // 没有核实到"程序已消失"就如实说没卸掉，不能报完成、也不能去清残留
                            Dlg.Info(FindForm(), Lang.T("卸载未完成"),
                                m + Lang.T("\n\n程序仍然登记在系统里，等于没卸掉。常见原因是卸载窗口被关掉、需要卸载密码，或被安全软件拦住。\n可以再试一次；如果它的卸载器本身有问题，就到 Windows「设置 → 应用」里卸载。"),
                                540, 260);
                        }
                    });
                }
                catch (Exception) { }
            });
        }

        private void AfterUninstall(App a)
        {
            List<CleanItem> left = Apps.FindLeftovers(a, null);
            List<OrphanItem> regs = Apps.FindRegLeftovers(a, null);
            if (left.Count == 0 && regs.Count == 0)
            {
                Dlg.Info(FindForm(), Lang.T("卸载完成"), Lang.T("已核实该程序不在系统里，也没有发现残留目录和无效注册表项。"));
                return;
            }
            long bytes = 0;
            string detail = "";
            if (left.Count > 0) detail += Lang.T("残留目录 ") + left.Count + Lang.T(" 处（移入回收站）：\n");
            for (int i = 0; i < left.Count && i < 5; i++)
            {
                detail += "· " + Theme.ShortPath(left[i].Path, 70) + "   " + (left[i].Bytes > 0 ? Byt.Format(left[i].Bytes) : Lang.T("空目录")) + "\n";
                bytes += left[i].Bytes;
            }
            if (left.Count > 5) detail += Lang.T("· 其余 ") + (left.Count - 5) + Lang.T(" 处") + "\n";
            if (regs.Count > 0)
            {
                detail += Lang.T("无效注册表项 ") + regs.Count + Lang.T(" 项（直接删除，不进回收站）：\n");
                for (int i = 0; i < regs.Count && i < 5; i++)
                    detail += "· " + Theme.ShortPath(regs[i].Target, 70) + "   " + regs[i].Detail + "\n";
                if (regs.Count > 5) detail += Lang.T("· 其余 ") + (regs.Count - 5) + Lang.T(" 项") + "\n";
            }
            if (bytes > 0) detail += Lang.T("\n合计 ") + Byt.Format(bytes);
            bool ok = Dlg.Confirm(FindForm(), Lang.T("清理残留？"), detail, Lang.T("清理"), false);
            if (!ok) return;

            ThreadPool.QueueUserWorkItem(delegate
            {
                int errors = 0;
                List<string> log = null;
                long freed = CleanEngine.Execute(left, out log, out errors);
                int regErr = 0;
                if (regs.Count > 0)
                {
                    List<string> rlog = null;
                    try { Orphans.Execute(regs, out rlog, out regErr); }
                    catch (Exception) { regErr++; }
                }
                errors += regErr;
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        string done = Lang.T("目录 ") + left.Count + Lang.T(" 处、注册表 ") + regs.Count + Lang.T(" 项");
                        string tail = errors > 0 ? (Lang.T("，") + errors + Lang.T(" 项失败")) : "";
                        string head = freed > 0 ? Lang.T("释放 ") + Byt.Format(freed) : Lang.T("目录为空");
                        Dlg.Info(FindForm(), Lang.T("残留清理完成"), done + tail + "\n" + head);
                        OpLog.Write("leftover", a.Name, freed);
                        _status = Lang.T("残留已清理 ") + Byt.Format(freed);
                        _bar.Invalidate();
                    });
                }
                catch (Exception) { }
            });
        }
    }
}


