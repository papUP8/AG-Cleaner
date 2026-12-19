using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    /// <summary>
    /// 右键清理：把文件、文件夹、桌面、回收站、驱动器右键里第三方加的项和失效项列出来，
    /// 勾选后删掉；系统自带的项一律不动，删除前自动把注册表项导出成 .reg 备份。
    /// </summary>
    public class ContextPage : PageBase
    {
        public override string PageTitle { get { return Lang.T("右键清理"); } }
        public override string PageSubtitle { get { return Lang.T("右键里第三方加的项和失效项；系统自带的不动，删除前自动备份"); } }

        private VList _list;
        private ActionBar _bar;
        private Btn _scanBtn;
        private Btn _allBtn;
        private Btn _cleanBtn;
        private Btn _backupBtn;
        private Label _riskHint;
        private Panel _done;
        private Label _doneTitle;
        private Label _doneNote;
        private Btn _doneBtn;
        private Btn _doneLogBtn;
        private List<string> _doneLog;
        private List<CtxItem> _items = new List<CtxItem>();
        private bool _busy;
        private bool _scanned;
        private string _status = Lang.T("进入本页会自动检查一次");

        public ContextPage()
        {
            _list = new VList();
            _list.ShowCheck = true;
            _list.RightHeader = Lang.T("状态");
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

            _backupBtn = new Btn();
            _backupBtn.Kind = ButtonKind.Link;
            _backupBtn.Text = Lang.T("备份目录");
            _backupBtn.Size = new Size(72, 30);
            _backupBtn.Click += delegate { OpenBackup(); };
            Controls.Add(_backupBtn);

            _riskHint = new Label();
            _riskHint.BackColor = Theme.Bg;
            _riskHint.ForeColor = Theme.Danger;
            _riskHint.Font = Theme.F(9f, FontStyle.Bold);
            _riskHint.TextAlign = ContentAlignment.MiddleRight;
            _riskHint.Text = Lang.T("谨慎操作：删掉对应菜单项就没了，删除前会自动备份");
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
            _backupBtn.SetBounds(Theme.X(162), y + 1, Theme.X(72), Theme.X(30));
            int hw = Math.Min(Theme.X(430), Math.Max(Theme.X(280), w - Theme.X(350)));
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

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        private void BarPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            int count = 0;
            for (int i = 0; i < _list.VisibleCount; i++)
            {
                VRow r = _list.RowAt(i);
                if (r != null && r.Checked) count++;
            }
            Theme.Txt(g, Lang.T("已选 ") + count + Lang.T(" 项 · 删掉后右键菜单会短一截"), Theme.F(9.5f, FontStyle.Bold), Theme.Text, Theme.X(4), Theme.X(12));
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
            _list.SetLoading(true, Lang.T("正在读各个位置的右键菜单..."), Lang.T("只读检查，不会改动任何东西"));
            _status = Lang.T("正在检查右键菜单...");
            _bar.Invalidate();

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<CtxItem> got = null;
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
                    got = CtxMenu.Scan(delegate (string s)
                    {
                        try
                        {
                            BeginInvoke((MethodInvoker)delegate
                            {
                                _status = s;
                                _bar.Invalidate();
                            });
                        }
                        catch (Exception) { }
                    }, prog);
                }
                catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        _scanned = true;
                        _list.SetLoading(false, null);
                        _scanBtn.Enabled = true;
                        _scanBtn.Text = Lang.T("重新扫描");
                        if (got != null)
                        {
                            _items = got;
                            _status = got.Count > 0
                                ? Lang.T("检查完了：这些项可以清掉，勾选后点右下「清理所选」")
                                : Lang.T("没有发现可以清理的右键项，系统的自带项一个都没动");
                        }
                        else
                        {
                            _items = new List<CtxItem>();
                            _status = Lang.T("检查出错了：") + (err == null ? "" : err);
                        }
                        FillList();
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
                CtxItem it = _items[i];
                VRow r = new VRow();
                r.Title = it.Name;
                r.Sub = Shorten(it.Detail, 120);
                r.Right = it.Broken ? Lang.T("已失效") : Lang.T("第三方");
                r.Tag = it.AreaCount > 2
                    ? it.Area + Lang.T(" 等 ") + it.AreaCount + Lang.T(" 处")
                    : it.Area;
                r.TagColor = it.Broken ? Theme.TextDim : Theme.Danger;
                r.Risk = !it.Broken;
                r.Checkable = true;
                r.Checked = false;
                r.Icon = it.Broken ? Icons.FromCommand(it.Command) : (Icons.FromCommand(it.Command) ?? Icons.Get(it.Target));
                if (r.Icon == null) r.Icon = Icons.RegDefault();
                r.Data = it;
                rows.Add(r);
            }
            _list.SetRows(rows);
            if (rows.Count == 0 && _scanned)
            {
                _list.EmptyText = Lang.T("没有可以清理的右键项");
                _list.EmptyHint = Lang.T("系统自带的菜单项都在，第三方项也还没进来");
            }
            else
            {
                _list.EmptyText = Lang.T("还没有检查结果");
                _list.EmptyHint = Lang.T("进入本页会自动检查一次，也可以点左上「重新扫描」");
            }
        }

        private static string Shorten(string s, int max)
        {
            if (s == null) return "";
            if (s.Length <= max) return s;
            return s.Substring(0, max - 1) + "…";
        }

        private List<CtxItem> Selected()
        {
            List<CtxItem> sel = new List<CtxItem>();
            for (int i = 0; i < _list.VisibleCount; i++)
            {
                VRow r = _list.RowAt(i);
                if (r == null || !r.Checked) continue;
                CtxItem it = r.Data as CtxItem;
                if (it != null) sel.Add(it);
            }
            return sel;
        }

        private void UpdateSummary()
        {
            List<CtxItem> sel = Selected();
            _cleanBtn.Enabled = !_busy && sel.Count > 0;
            _bar.Invalidate();
        }

        /// <summary>全选前把代价说清楚：第三方项删掉后对应软件的右键入口就没了。</summary>
        internal static string RiskBody(int total, int third, int broken)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(Lang.T("列表里一共 ")).Append(total).Append(Lang.T(" 项："));
            if (broken > 0) sb.Append(Lang.T("失效项 ")).Append(broken).Append(Lang.T(" 项（目标程序已经不在了，删掉不影响任何软件）；"));
            if (third > 0) sb.Append(Lang.T("第三方项 ")).Append(third).Append(Lang.T(" 项（对应软件的右键入口会消失，软件本身照常能用）；"));
            sb.Append(Lang.T("系统自带的项不在这个列表里，也不会被删。"));
            sb.Append(Lang.T("每一条都会先把注册表项导出成 .reg 备份，放在本地备份目录，双击就能还原。"));
            return sb.ToString();
        }

        private void SelectAllWithConfirm()
        {
            if (_busy || _items.Count == 0) return;
            int third = 0;
            int broken = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Broken) broken++;
                else third++;
            }
            string msg = RiskBody(_items.Count, third, broken);
            bool ok = Dlg.Confirm(FindForm(), Lang.T("全选会把列表里的项都勾上"),
                msg, Lang.T("仍然全选"), false, 560, CleanPage.DlgHeightFor(msg, 560));
            if (!ok) return;
            _list.CheckAll(true);
            UpdateSummary();
        }

        private void OpenBackup()
        {
            try
            {
                string dir = CtxMenu.BackupRoot();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception) { }
        }

        private void ExecuteClean()
        {
            List<CtxItem> sel = Selected();
            if (sel.Count == 0)
            {
                Dlg.Info(FindForm(), Lang.T("没有选中的项"), Lang.T("请先勾选要清掉的右键菜单项。"));
                return;
            }
            int third = 0;
            for (int i = 0; i < sel.Count; i++) { if (!sel[i].Broken) third++; }

            string msg = Lang.T("这些菜单项会从右键里消失：") + (third > 0 ? Lang.T("其中有 ") + third + Lang.T(" 项是第三方软件加的，删掉后那款软件的右键入口就没了，软件本身照常能用。") : Lang.T("选中的都是失效项，目标程序已经不在了，删掉不影响任何软件。"))
                + Lang.T("删除前会先把每一条的注册表项导出成 .reg 备份，双击备份就能还原。");

            bool ok = Dlg.Confirm(FindForm(), Lang.T("确认移除 ") + sel.Count + Lang.T(" 个右键菜单项？"),
                msg, Lang.T("移除"), true, 560, CleanPage.DlgHeightFor(msg, 560));
            if (!ok) return;

            _busy = true;
            _scanBtn.Enabled = false;
            _cleanBtn.Enabled = false;
            _status = Lang.T("正在移除...");
            _bar.Invalidate();
            _list.SetLoading(true, Lang.T("正在导出备份并删除注册表项..."), Lang.T("一条一条来，请稍候"));

            ThreadPool.QueueUserWorkItem(delegate
            {
                int errors = 0;
                List<string> log = null;
                try
                {
                    CtxMenu.Execute(sel, out log, out errors);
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
                        ShowDone(errors > 0, log);
                    });
                }
                catch (Exception) { }
            });
        }

        private void ShowDone(bool someFailed, List<string> log)
        {
            _doneLog = log;
            _doneNote.Text = someFailed ? Lang.T("有些项没删掉（权限不足或被占用），可以再扫描重试") : "";
            _doneNote.Visible = someFailed;
            _doneLogBtn.Visible = someFailed && log != null && log.Count > 0;
            _done.Visible = true;
            _list.Visible = false;
            _bar.Visible = false;
            _scanBtn.Visible = false;
            _allBtn.Visible = false;
            _backupBtn.Visible = false;
            _riskHint.Visible = false;
            _done.BringToFront();
            LayoutChildren();
            _done.Invalidate();
        }

        private void HideDone()
        {
            _done.Visible = false;
            _list.Visible = true;
            _bar.Visible = true;
            _scanBtn.Visible = true;
            _allBtn.Visible = true;
            _backupBtn.Visible = true;
            _riskHint.Visible = true;
        }

        private void ShowDoneLog()
        {
            List<string> lines = _doneLog != null ? _doneLog : new List<string>();
            Dlg.Report(FindForm(), Lang.T("处理明细"), Lang.T("下面是每一个菜单项的处理结果"), lines, Lang.T("备份放在本地备份目录，双击 .reg 就能还原"));
        }

        /// <summary>给 --shot 用的完成态模拟，不进真实删除流程。</summary>
        internal void SimulateDoneForShot(bool someFailed)
        {
            List<string> log = new List<string>();
            if (someFailed) log.Add(Lang.T("示例：某个项没删掉（权限不足）"));
            ShowDone(someFailed, log);
        }

        /// <summary>给 --ctx 诊断用：直接返回扫描结果。</summary>
        internal static List<CtxItem> ScanForDiag()
        {
            return CtxMenu.Scan(null);
        }
    }
}