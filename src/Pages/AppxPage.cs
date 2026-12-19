using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    /// <summary>
    /// 应用商店清理：WindowsApps 里当前账户已卸载的包目录，单独占一页。
    /// 进页自动检查一次，勾选后点「清理所选」；删除要接管系统目录权限，所以确认框单独说清代价。
    /// </summary>
    public class AppxPage : PageBase
    {
        public override string PageTitle { get { return Lang.T("应用商店清理"); } }
        public override string PageSubtitle { get { return Lang.T("WindowsApps 里当前账户已卸载的包目录；应用运行时框架不算，商店与解码组件排在后面；删除要接管系统目录权限，删掉不可恢复"); } }

        private VList _list;
        private ActionBar _bar;
        private Btn _scanBtn;
        private Btn _allBtn;
        private Btn _cleanBtn;
        private Label _riskHint;
        /// <summary>清理完成后的整块视图：只写“清理完成”，不列数字。</summary>
        private Panel _done;
        private Label _doneTitle;
        private Label _doneNote;
        private Btn _doneBtn;
        private Btn _doneLogBtn;
        private List<string> _doneLog;
        private List<OrphanItem> _items = new List<OrphanItem>();
        private bool _busy;
        private bool _scanned;
        private string _status = Lang.T("进入本页会自动检查一次");

        public AppxPage()
        {
            _list = new VList();
            _list.ShowCheck = true;
            _list.RightHeader = Lang.T("体积");
            _list.IconSlot = true;
            _list.EmptyText = Lang.T("还没有检查结果");
            _list.EmptyHint = Lang.T("进入本页会自动检查一次，也可以点左上「重新扫描」");
            _list.CheckChanged += delegate { UpdateSummary(); };
            Controls.Add(_list);

            _bar = new ActionBar();
            _bar.Paint += BarPaint;
            Controls.Add(_bar);

            _scanBtn = new Btn();
            _scanBtn.Kind = ButtonKind.Subtle;
            _scanBtn.Text = Lang.T("重新扫描");
            _scanBtn.Size = new Size(96, 32);
            _scanBtn.Click += delegate { StartScan(); };
            Controls.Add(_scanBtn);

            _allBtn = new Btn();
            _allBtn.Kind = ButtonKind.Link;
            _allBtn.Text = Lang.T("全选");
            _allBtn.Size = new Size(52, 30);
            _allBtn.Click += delegate { SelectAllWithConfirm(); };
            Controls.Add(_allBtn);

            _riskHint = new Label();
            _riskHint.BackColor = Theme.Bg;
            _riskHint.ForeColor = Theme.Danger;
            _riskHint.Font = Theme.F(9f, FontStyle.Bold);
            _riskHint.TextAlign = ContentAlignment.MiddleRight;
            _riskHint.Text = Lang.T("谨慎操作：删除要接管系统目录权限，删掉无法恢复");
            Controls.Add(_riskHint);

            _cleanBtn = new Btn();
            _cleanBtn.Kind = ButtonKind.Accent;
            _cleanBtn.Text = Lang.T("清理所选");
            _cleanBtn.Enabled = false;
            _cleanBtn.Size = new Size(128, 38);
            _cleanBtn.Click += delegate { ExecuteClean(); };
            _bar.Controls.Add(_cleanBtn);

            _done = new Panel();
            _done.BackColor = Theme.Bg;
            _done.Visible = false;
            Controls.Add(_done);

            _doneTitle = new Label();
            _doneTitle.BackColor = Theme.Bg;
            _doneTitle.ForeColor = Theme.Text;
            _doneTitle.Font = Theme.F(15f, FontStyle.Bold);
            _doneTitle.TextAlign = ContentAlignment.MiddleCenter;
            _doneTitle.Text = Lang.T("清理完成");
            _done.Controls.Add(_doneTitle);

            _doneNote = new Label();
            _doneNote.BackColor = Theme.Bg;
            _doneNote.ForeColor = Theme.Danger;
            _doneNote.Font = Theme.F(9.5f);
            _doneNote.TextAlign = ContentAlignment.MiddleCenter;
            _doneNote.Visible = false;
            _done.Controls.Add(_doneNote);

            _doneBtn = new Btn();
            _doneBtn.Kind = ButtonKind.Accent;
            _doneBtn.Text = Lang.T("重新扫描");
            _doneBtn.Size = new Size(148, 42);
            _doneBtn.Click += delegate { HideDone(); StartScan(); };
            _done.Controls.Add(_doneBtn);

            _doneLogBtn = new Btn();
            _doneLogBtn.Kind = ButtonKind.Link;
            _doneLogBtn.Text = Lang.T("查看明细");
            _doneLogBtn.Size = new Size(80, 30);
            _doneLogBtn.Visible = false;
            _doneLogBtn.Click += delegate { ShowDoneLog(); };
            _done.Controls.Add(_doneLogBtn);

            LayoutChildren();
        }

        public override void OnEnter()
        {
            if (!_scanned && !_busy) StartScan();
        }

        public void LayoutChildren()
        {
            int w = Width;
            int y = HeaderH + Theme.X(2);
            _scanBtn.SetBounds(0, y, Theme.X(96), Theme.X(32));
            _allBtn.SetBounds(Theme.X(104), y + 1, Theme.X(52), Theme.X(30));
            int hw = Math.Min(Theme.X(430), Math.Max(Theme.X(280), w - Theme.X(260)));
            _riskHint.SetBounds(w - hw - Theme.X(4), Theme.X(44), hw, Theme.X(20));
            int listTop = y + Theme.X(46);
            _bar.SetBounds(0, Height - Theme.X(58), w, Theme.X(58));
            _list.SetBounds(0, listTop, w, Height - listTop - Theme.X(96));
            _cleanBtn.SetBounds(w - Theme.X(24) - Theme.X(128), Theme.X(10), Theme.X(128), Theme.X(38));
            if (_done != null)
            {
                int freeH = Height - listTop - Theme.X(40);
                if (freeH < Theme.X(170)) freeH = Theme.X(170);
                _done.SetBounds(0, listTop, w, freeH);
                int y0 = freeH / 2 - Theme.X(62);
                if (y0 < Theme.X(8)) y0 = Theme.X(8);
                _doneTitle.SetBounds(0, y0, w, Theme.X(34));
                _doneNote.SetBounds(0, y0 + Theme.X(38), w, Theme.X(22));
                int bx = (w - Theme.X(148)) / 2;
                _doneBtn.SetBounds(bx, y0 + Theme.X(76), Theme.X(148), Theme.X(42));
                _doneLogBtn.SetBounds(bx + Theme.X(156), y0 + Theme.X(82), Theme.X(80), Theme.X(30));
            }
        }

        /// <summary>清理完成后切到“清理完成”整块视图：不显示清单，也不报清理了多少、还剩多少。</summary>
        private void ShowDone(bool someFailed, List<string> log)
        {
            _doneLog = log;
            _doneNote.Text = someFailed ? Lang.T("有些目录没删掉（被占用或权限不足），可以再扫描重试") : "";
            _doneNote.Visible = someFailed;
            _doneLogBtn.Visible = someFailed && log != null && log.Count > 0;
            _done.Visible = true;
            _list.Visible = false;
            _bar.Visible = false;
            _scanBtn.Visible = false;
            _allBtn.Visible = false;
            _riskHint.Visible = false;
            _done.BringToFront();
            LayoutChildren();
            _done.Invalidate();
        }

        /// <summary>给 --shot 用的完成态模拟，不进真实删除流程。</summary>
        internal void SimulateDoneForShot(bool someFailed)
        {
            List<string> log = new List<string>();
            if (someFailed) log.Add(Lang.T("示例：某个目录没删掉（被占用）"));
            ShowDone(someFailed, log);
        }

        private void HideDone()
        {
            _done.Visible = false;
            _list.Visible = true;
            _bar.Visible = true;
            _scanBtn.Visible = true;
            _allBtn.Visible = true;
            _riskHint.Visible = true;
        }

        private void ShowDoneLog()
        {
            List<string> lines = _doneLog != null ? _doneLog : new List<string>();
            Dlg.Report(FindForm(), Lang.T("处理明细"), Lang.T("下面是每一个目录的处理结果"), lines, Lang.T("目录被占用时，关掉正在使用它的应用再试一次"));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        private void BarPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            long bytes = 0;
            int count = 0;
            for (int i = 0; i < _list.VisibleCount; i++)
            {
                VRow r = _list.RowAt(i);
                if (r == null || !r.Checked) continue;
                count++;
                OrphanItem it = r.Data as OrphanItem;
                if (it != null) bytes += it.Bytes;
            }
            Theme.Txt(g, Lang.T("已选 ") + count + Lang.T(" 项 · 预计释放 ") + Byt.Format(bytes), Theme.F(9.5f, FontStyle.Bold), Theme.Text, Theme.X(4), Theme.X(12));
            Theme.Txt(g, _status, Theme.F(9f), Theme.TextDim, Theme.X(4), Theme.X(34));
        }

        private void StartScan()
        {
            if (_busy) return;
            if (_done != null && _done.Visible) HideDone();
            _busy = true;
            _scanned = false;
            _scanBtn.Enabled = false;
            _scanBtn.Text = Lang.T("检查中...");
            _cleanBtn.Enabled = false;
            _list.SetLoading(true, Lang.T("正在检查应用商店残留目录..."), Lang.T("只读扫描，不会删除任何东西"));
            _status = Lang.T("正在检查 WindowsApps ...");
            _bar.Invalidate();

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<OrphanItem> got = null;
                string err = null;
                StepProgress prog = delegate(int pct, string msg)
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (!_busy) return;
                            _list.SetProgress(pct, msg);
                            _status = msg;
                            _bar.Invalidate();
                        });
                    }
                    catch (Exception) { }
                };
                try
                {
                    OrphanGroup g = Orphans.ScanAppx(null, prog);
                    if (g != null) got = g.Items;
                }
                catch (Exception ex) { err = ex.Message; }

                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        _scanned = true;
                        _scanBtn.Enabled = true;
                        _scanBtn.Text = Lang.T("重新扫描");
                        _list.SetLoading(false, null);
                        _items = got != null ? got : new List<OrphanItem>();
                        FillList();
                        if (err != null) _status = Lang.T("检查失败：") + err;
                        else if (_items.Count == 0) _status = Lang.T("没有发现已卸载应用的残留目录");
                        else _status = Lang.T("共 ") + _items.Count + Lang.T(" 个残留目录，勾选后点右下「清理所选」");
                        LayoutChildren();
                        UpdateSummary();
                    });
                }
                catch (Exception) { }
            });
        }

        private void FillList()
        {
            List<VRow> rows = new List<VRow>();
            for (int i = 0; i < _items.Count; i++)
            {
                OrphanItem it = _items[i];
                string leaf = it.Name == null ? "" : it.Name;
                string[] parts = leaf.Split('_');
                string ver = parts.Length >= 4 ? parts[parts.Length - 4] : "";
                string fam = parts.Length > 0 ? parts[0] : leaf;

                VRow r = new VRow();
                r.Title = fam + (ver.Length > 0 ? "  ·  " + ver : "");
                r.Sub = it.Target;
                r.Right = it.Bytes > 0 ? Byt.Format(it.Bytes) : "—";
                r.Tag = Lang.T("应用商店");
                r.TagColor = Theme.Danger;
                r.Risk = true;
                r.Checkable = true;
                r.Checked = false;
                r.Icon = Icons.GetAppxLogo(it.Target);
                if (r.Icon == null) r.Icon = Icons.GetFromDir(it.Target);
                if (r.Icon == null) r.Icon = Icons.Placeholder();
                r.Data = it;
                rows.Add(r);
            }
            _list.SetRows(rows);
            // 扫完是空的，就别再写“还没有检查结果”，直接说清没有可清的旧版本
            if (rows.Count == 0 && _scanned)
            {
                _list.EmptyText = Lang.T("没有已卸载应用的残留目录");
                _list.EmptyHint = Lang.T("想再确认一次，点左上「重新扫描」");
            }
            else
            {
                _list.EmptyText = Lang.T("还没有检查结果");
                _list.EmptyHint = Lang.T("进入本页会自动检查一次，也可以点左上「重新扫描」");
            }
        }

        private List<OrphanItem> Selected()
        {
            List<OrphanItem> sel = new List<OrphanItem>();
            for (int i = 0; i < _list.VisibleCount; i++)
            {
                VRow r = _list.RowAt(i);
                if (r == null || !r.Checked) continue;
                OrphanItem it = r.Data as OrphanItem;
                if (it != null) sel.Add(it);
            }
            return sel;
        }

        private void UpdateSummary()
        {
            List<OrphanItem> sel = Selected();
            _cleanBtn.Enabled = !_busy && sel.Count > 0;
            _bar.Invalidate();
        }

        /// <summary>删除代价说明：确认框用它，全选前的提示也用它。</summary>
        internal static string RiskBody(int count, long bytes)
        {
            return Lang.T("将删除 ") + count + Lang.T(" 个残留目录，共 ") + Byt.Format(bytes) + Lang.T("。\n\n") +
                Lang.T("· 删除前要接管 WindowsApps 的系统目录权限（只针对选中的这几个目录）\n") +
                Lang.T("· 删掉后无法恢复，只能重新安装该应用才拿回这个版本\n") +
                Lang.T("· 系统当前注册的版本不会出现在清单里，正在用的应用不受影响\n") +
                Lang.T("· 删除比清缓存慢，过程中请不要关闭程序");
        }

        /// <summary>诊断用入口：与点「全选」走同一条路径。</summary>
        internal void ClickSelectAll() { SelectAllWithConfirm(); }

        /// <summary>诊断用：当前勾选了多少行。</summary>
        internal int CheckedCount() { return Selected().Count; }

        private void SelectAllWithConfirm()
        {
            if (_items.Count == 0) return;
            long bytes = 0;
            for (int i = 0; i < _items.Count; i++) bytes += _items[i].Bytes;
            string msg = RiskBody(_items.Count, bytes);
            if (!Dlg.Confirm(FindForm(), Lang.T("全选会勾上全部 ") + _items.Count + Lang.T(" 个残留目录"), msg,
                Lang.T("仍然全选"), true, 560, CleanPage.DlgHeightFor(msg, 560))) return;
            _list.CheckAll(true);
            UpdateSummary();
        }

        private void ExecuteClean()
        {
            List<OrphanItem> sel = Selected();
            if (sel.Count == 0)
            {
                Dlg.Info(FindForm(), Lang.T("没有选中的项目"), Lang.T("请先勾选要删除的残留目录。"));
                return;
            }
            long bytes = 0;
            for (int i = 0; i < sel.Count; i++) bytes += sel[i].Bytes;

            string msg = RiskBody(sel.Count, bytes);

            bool ok = Dlg.Confirm(FindForm(), Lang.T("确认删除 ") + sel.Count + Lang.T(" 个残留目录？"),
                msg, Lang.T("删除"), true, 560, CleanPage.DlgHeightFor(msg, 560));
            if (!ok) return;

            _busy = true;
            _scanBtn.Enabled = false;
            _cleanBtn.Enabled = false;
            _status = Lang.T("正在删除...");
            _bar.Invalidate();
            _list.SetLoading(true, Lang.T("正在删除选中的残留目录..."), Lang.T("删除前会先接管目录权限，请稍候"));

            ThreadPool.QueueUserWorkItem(delegate
            {
                int errors = 0;
                List<string> log = null;
                try
                {
                    Orphans.Execute(sel, out log, out errors);
                }
                catch (Exception ex)
                {
                    log = new List<string>();
                    log.Add(Lang.T("执行失败：") + ex.Message);
                    errors++;
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        _list.SetLoading(false, null);
                        _scanBtn.Enabled = true;
                        // 直接切到“清理完成”：列表收起来，不报清理了多少、也不报还剩多少
                        ShowDone(errors > 0, log);
                    });
                }
                catch (Exception) { }
            });
        }
    }
}