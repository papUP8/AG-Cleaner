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
    /// 隐形软件：应用列表里找不到、但还在挂右键、开机启动或常驻服务的程序。
    /// 这一页只负责把它摊出来、告诉你它装在哪、谁在用它；删不删由用户自己定。
    /// </summary>
    public class GhostPage : PageBase
    {
        public override string PageTitle { get { return Lang.T("隐形软件"); } }
        public override string PageSubtitle { get { return Lang.T("应用列表里找不到、却还在挂菜单或开机启动的程序；只做定位，删不删你定"); } }

        private VList _list;
        private ActionBar _bar;
        private Btn _scanBtn;
        private Btn _openBtn;
        private Btn _purgeBtn;
        private Label _riskHint;
        private List<GhostItem> _items = new List<GhostItem>();
        private bool _busy;
        private bool _scanned;
        private string _status = Lang.T("进入本页会自动查一次");

        public GhostPage()
        {
            _list = new VList();
            _list.ShowCheck = false;
            _list.RightHeader = Lang.T("状态");
            _list.IconSlot = true;
            _list.EmptyText = Lang.T("还没有检查结果");
            _list.EmptyHint = Lang.T("进入本页会自动查一次，也可以点左上「重新扫描」");
            _list.RowActivated += delegate { OpenSelected(); };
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

            _openBtn = new Btn();
            _openBtn.Kind = ButtonKind.Link;
            _openBtn.Text = Lang.T("打开目录");
            _openBtn.Size = new Size(72, 30);
            _openBtn.Click += delegate { OpenSelected(); };
            Controls.Add(_openBtn);

            _purgeBtn = new Btn();
            _purgeBtn.Kind = ButtonKind.Link;
            _purgeBtn.Text = Lang.T("清理失效登记");
            _purgeBtn.Size = new Size(96, 30);
            _purgeBtn.Click += delegate { PurgeSelected(); };
            Controls.Add(_purgeBtn);

            _riskHint = new Label();
            _riskHint.BackColor = Theme.Bg;
            _riskHint.ForeColor = Theme.Danger;
            _riskHint.Font = Theme.F(9f, FontStyle.Bold);
            _riskHint.TextAlign = ContentAlignment.MiddleRight;
            _riskHint.Text = Lang.T("这一页只看不动手：它装在哪、谁在用它，都是你自己判断");
            Controls.Add(_riskHint);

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
            _openBtn.SetBounds(Theme.X(104), y + 1, Theme.X(72), Theme.X(30));
            _purgeBtn.SetBounds(Theme.X(180), y + 1, Theme.X(96), Theme.X(30));
            int hw = Math.Min(Theme.X(430), Math.Max(Theme.X(280), w - Theme.X(380)));
            _riskHint.SetBounds(w - hw - Theme.X(4), Theme.X(44), hw, Theme.X(20));
            int listTop = y + Theme.X(46);
            _bar.SetBounds(0, Height - Theme.X(58), w, Theme.X(58));
            _list.SetBounds(0, listTop, w, Height - listTop - Theme.X(96));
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
            Theme.Txt(g, Lang.T("共 ") + _items.Count + Lang.T(" 个 · 双击一行打开它装在哪"), Theme.F(9.5f, FontStyle.Bold), Theme.Text, Theme.X(4), Theme.X(12));
            Theme.Txt(g, _status, Theme.F(9f), Theme.TextDim, Theme.X(4), Theme.X(34));
        }

        private void StartScan()
        {
            if (_busy) return;
            _busy = true;
            _scanned = false;
            _scanBtn.Enabled = false;
            _scanBtn.Text = Lang.T("检查中...");
            _list.SetLoading(true, Lang.T("正在比对已安装列表和右键、启动、服务..."), Lang.T("只读检查，不会改动任何东西"));
            _status = Lang.T("正在检查...");
            _bar.Invalidate();

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<GhostItem> got = null;
                string err = null;
                try
                {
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
                    got = Ghosts.Scan(delegate (string s)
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
                                ? Lang.T("查到了：这些程序在系统里有痕迹，应用列表里却没有卸载入口")
                                : Lang.T("没查到这样的程序，应用列表和系统里的痕迹是对得上的");
                        }
                        else
                        {
                            _items = new List<GhostItem>();
                            _status = Lang.T("检查出错了：") + (err == null ? "" : err);
                        }
                        FillList();
                        _bar.Invalidate();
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
                GhostItem it = _items[i];
                VRow r = new VRow();
                r.Title = it.Name;
                if (it.Gone)
                {
                    r.Sub = Lang.T("文件已经不在了，只剩卸载登记") + (it.Sample.Length > 0 ? "：" + Shorten(it.Sample, 90) : "");
                }
                else
                {
                    r.Sub = Shorten(it.Root, 86) + "  ·  " + Human(it.Size);
                }
                r.Right = it.Gone ? Lang.T("只剩登记") : Lang.T("无卸载入口");
                r.Tag = it.Marks();
                r.TagColor = it.Gone ? Theme.TextDim : Theme.Danger;
                r.Checkable = false;
                r.Icon = Icons.Get(it.Sample);
                if (r.Icon == null && it.Root.Length > 0) r.Icon = Icons.GetFromDir(it.Root);
                if (r.Icon == null) r.Icon = Icons.Placeholder();
                r.Data = it;
                rows.Add(r);
            }
            _list.SetRows(rows);
            if (rows.Count == 0 && _scanned)
            {
                _list.EmptyText = Lang.T("没有藏起来的程序");
                _list.EmptyHint = Lang.T("系统里的痕迹和已安装列表对得上，没有找不到出处的项");
            }
            else
            {
                _list.EmptyText = Lang.T("还没有检查结果");
                _list.EmptyHint = Lang.T("进入本页会自动查一次，也可以点左上「重新扫描」");
            }
        }

        private static string Human(long bytes)
        {
            if (bytes < 0) return Lang.T("体积未知");
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return Math.Round(kb) + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return Math.Round(mb, 1) + " MB";
            return Math.Round(mb / 1024.0, 2) + " GB";
        }

        private static string Shorten(string s, int max)
        {
            if (s == null) return "";
            if (s.Length <= max) return s;
            return s.Substring(0, max - 1) + "…";
        }

        private GhostItem Selected()
        {
            VRow r = _list.SelectedRow;
            if (r == null) return null;
            return r.Data as GhostItem;
        }

        private void OpenSelected()
        {
            GhostItem it = Selected();
            if (it == null)
            {
                Dlg.Info(FindForm(), Lang.T("先选一行"), Lang.T("点中一行，再打开它所在的那个目录。"));
                return;
            }
            try
            {
                if (it.Root.Length > 0 && Directory.Exists(it.Root))
                    Process.Start("explorer.exe", "\"" + it.Root + "\"");
                else if (it.Sample.Length > 0 && File.Exists(it.Sample))
                    Process.Start("explorer.exe", "/select,\"" + it.Sample + "\"");
                else
                    Dlg.Info(FindForm(), Lang.T("这个已经没文件了"), Lang.T("它只剩下一条卸载登记，没有目录可以打开。"));
            }
            catch (Exception) { }
        }

        private void PurgeSelected()
        {
            GhostItem it = Selected();
            if (it == null || !it.Gone || it.Leftovers.Count == 0)
            {
                Dlg.Info(FindForm(), Lang.T("这一行没有可清的登记"), Lang.T("只有文件已经不在了、只剩卸载登记的项，才能在这里清掉。"));
                return;
            }
            string msg = Lang.T("这条登记的软件文件已经不在了，留在应用列表里只会占个位置、点卸载也卸不掉。")
                + Lang.T("清掉之前会先把这一条注册表导出成 .reg 备份，双击就能还原。");
            bool ok = Dlg.Confirm(FindForm(), Lang.T("清掉「") + it.Name + Lang.T("」的失效登记？"),
                msg, Lang.T("清掉"), true, 560, CleanPage.DlgHeightFor(msg, 560));
            if (!ok) return;

            List<GhostItem> sel = new List<GhostItem>();
            sel.Add(it);
            _busy = true;
            _scanBtn.Enabled = false;
            _list.SetLoading(true, Lang.T("正在导出备份并删除登记..."), Lang.T("请稍候"));
            ThreadPool.QueueUserWorkItem(delegate
            {
                int errors = 0;
                List<string> log = null;
                try
                {
                    Ghosts.Purge(sel, out log, out errors);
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
                        _items.Remove(it);
                        FillList();
                        _bar.Invalidate();
                        if (errors > 0 && log != null)
                            Dlg.Report(FindForm(), Lang.T("有些没删掉"), Lang.T("多半是权限不够，用管理员身份再试一次"), log, Lang.T("备份在本地备份目录"));
                        else
                            Dlg.Info(FindForm(), Lang.T("清掉了"), Lang.T("这条失效登记已经移除，重新扫描不会再出现。"));
                    });
                }
                catch (Exception) { }
            });
        }

        /// <summary>给 --ghost 诊断用。</summary>
        internal static List<GhostItem> ScanForDiag()
        {
            return Ghosts.Scan(null);
        }
    }
}