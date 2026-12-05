using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    /// <summary>
    /// 应用商店清理：WindowsApps 里已卸载应用的旧版本目录，单独占一页。
    /// 进页自动检查一次，勾选后点「清理所选」；删除要接管系统目录权限，所以确认框单独说清代价。
    /// </summary>
    public class AppxPage : PageBase
    {
        public override string PageTitle { get { return Lang.T("应用商店清理"); } }
        public override string PageSubtitle { get { return Lang.T("WindowsApps 里已卸载应用的旧版本目录；删除要接管系统目录权限，删掉不可恢复"); } }

        private VList _list;
        private ActionBar _bar;
        private Btn _scanBtn;
        private Btn _allBtn;
        private Btn _cleanBtn;
        private Label _riskHint;
        private List<OrphanItem> _items = new List<OrphanItem>();
        private bool _busy;
        private bool _scanned;
        private string _status = Lang.T("进入本页会自动检查一次");

        public AppxPage()
        {
            _list = new VList();
            _list.ShowCheck = true;
            _list.RightHeader = Lang.T("体积");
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

            LayoutChildren();
        }

        public override void OnEnter()
        {
            if (!_scanned && !_busy) StartScan();
        }

        public void LayoutChildren()
        {
            int w = Width;
            int y = HeaderH + 2;
            _scanBtn.SetBounds(0, y, 96, 32);
            _allBtn.SetBounds(104, y + 1, 52, 30);
            int hw = Math.Min(430, Math.Max(280, w - 260));
            _riskHint.SetBounds(w - hw - 4, 44, hw, 20);
            int listTop = y + 46;
            _bar.SetBounds(0, Height - 58, w, 58);
            _list.SetBounds(0, listTop, w, Height - listTop - 96);
            _cleanBtn.SetBounds(w - 24 - 128, 10, 128, 38);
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
            Theme.Txt(g, Lang.T("已选 ") + count + Lang.T(" 项 · 预计释放 ") + Byt.Format(bytes), Theme.F(9.5f, FontStyle.Bold), Theme.Text, 4, 12);
            Theme.Txt(g, _status, Theme.F(9f), Theme.TextDim, 4, 34);
        }

        private void StartScan()
        {
            if (_busy) return;
            _busy = true;
            _scanned = false;
            _scanBtn.Enabled = false;
            _scanBtn.Text = Lang.T("检查中...");
            _cleanBtn.Enabled = false;
            _list.SetLoading(true, Lang.T("正在检查应用商店旧版本目录..."), Lang.T("只读扫描，不会删除任何东西"));
            _status = Lang.T("正在检查 WindowsApps ...");
            _bar.Invalidate();

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<OrphanItem> got = null;
                string err = null;
                try
                {
                    OrphanGroup g = Orphans.ScanAppx(null);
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
                        else if (_items.Count == 0) _status = Lang.T("没有发现已卸载应用的旧版本目录");
                        else _status = Lang.T("共 ") + _items.Count + Lang.T(" 个旧版本目录，勾选后点右下「清理所选」");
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
                r.Data = it;
                rows.Add(r);
            }
            _list.SetRows(rows);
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
            return Lang.T("将删除 ") + count + Lang.T(" 个旧版本目录，共 ") + Byt.Format(bytes) + Lang.T("。\n\n") +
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
            if (!Dlg.Confirm(FindForm(), Lang.T("全选会勾上全部 ") + _items.Count + Lang.T(" 个旧版本目录"), msg,
                Lang.T("仍然全选"), true, 560, CleanPage.DlgHeightFor(msg, 560))) return;
            _list.CheckAll(true);
            UpdateSummary();
        }

        private void ExecuteClean()
        {
            List<OrphanItem> sel = Selected();
            if (sel.Count == 0)
            {
                Dlg.Info(FindForm(), Lang.T("没有选中的项目"), Lang.T("请先勾选要删除的旧版本目录。"));
                return;
            }
            long bytes = 0;
            for (int i = 0; i < sel.Count; i++) bytes += sel[i].Bytes;

            string msg = RiskBody(sel.Count, bytes);

            bool ok = Dlg.Confirm(FindForm(), Lang.T("确认删除 ") + sel.Count + Lang.T(" 个旧版本目录？"),
                msg, Lang.T("删除"), true, 560, CleanPage.DlgHeightFor(msg, 560));
            if (!ok) return;

            _busy = true;
            _scanned = false;
            _scanBtn.Enabled = false;
            _cleanBtn.Enabled = false;
            _status = Lang.T("正在删除...");
            _bar.Invalidate();
            _list.SetLoading(true, Lang.T("正在删除选中的旧版本目录..."), Lang.T("删除前会先接管目录权限，请稍候"));

            ThreadPool.QueueUserWorkItem(delegate
            {
                long freed = 0;
                int errors = 0;
                List<string> log = null;
                try
                {
                    freed = Orphans.Execute(sel, out log, out errors);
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
                        List<string> lines = log != null ? log : new List<string>();
                        string summary = Lang.T("本次删除 ") + (sel.Count - errors) + Lang.T(" 项，释放 ") + Byt.Format(freed);
                        if (errors > 0) summary += Lang.T("；") + errors + Lang.T(" 项没删掉（目录被占用或权限不足）");
                        Dlg.Report(FindForm(), Lang.T("应用商店清理完成"), summary, lines, Lang.T("明细里是每一个目录的结果，失败原因也写在里面"));
                        StartScan();
                    });
                }
                catch (Exception) { }
            });
        }
    }
}