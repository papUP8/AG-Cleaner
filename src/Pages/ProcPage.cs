using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    /// <summary>
    /// 进程与服务优化：把平时根本用不到的后台服务改成手动或禁用。
    /// 每一项都先看本机有没有对应硬件，没有才给建议；改之前记录原值，随时能一键还原。
    /// </summary>
    public class ProcPage : PageBase
    {
        private ListView _lv;
        private Btn _btnApply;
        private Btn _btnPick;
        private Btn _btnClear;
        private Btn _btnRefresh;
        private Btn _btnRestore;
        private Label _status;
        private List<ProcItem> _items = new List<ProcItem>();
        private bool _busy;
        private bool _building;
        private bool _entered;
        private ProcLoading _loading;

        public override string PageTitle { get { return Lang.T("进程与服务优化"); } }
        public override string PageSubtitle { get { return Lang.T("按本机硬件实际情况给建议：没有对应硬件才建议关，有硬件的一律不建议改动；改动前记录原值，随时可一键还原"); } }

        public ProcPage()
        {
            _btnApply = new Btn();
            _btnApply.Kind = ButtonKind.Accent;
            _btnApply.Text = Lang.T("应用选中的优化");
            _btnApply.Size = new Size(190, 32);
            _btnApply.Click += delegate { DoApply(); };
            Controls.Add(_btnApply);

            _btnPick = new Btn();
            _btnPick.Kind = ButtonKind.Subtle;
            _btnPick.Text = Lang.T("勾选建议项");
            _btnPick.Size = new Size(130, 32);
            _btnPick.Click += delegate { PickSuggest(); };
            Controls.Add(_btnPick);

            _btnClear = new Btn();
            _btnClear.Kind = ButtonKind.Subtle;
            _btnClear.Text = Lang.T("全部取消");
            _btnClear.Size = new Size(100, 32);
            _btnClear.Click += delegate { ClearAll(); };
            Controls.Add(_btnClear);

            _btnRefresh = new Btn();
            _btnRefresh.Kind = ButtonKind.Subtle;
            _btnRefresh.Text = Lang.T("重新检测");
            _btnRefresh.Size = new Size(100, 32);
            _btnRefresh.Click += delegate { if (!_busy) BeginScan(); };
            Controls.Add(_btnRefresh);

            _btnRestore = new Btn();
            _btnRestore.Kind = ButtonKind.Subtle;
            _btnRestore.Text = Lang.T("还原为系统默认");
            _btnRestore.Size = new Size(150, 32);
            _btnRestore.Click += delegate { DoRestore(); };
            Controls.Add(_btnRestore);

            _status = new Label();
            _status.Text = Lang.T("正在检测...");
            _status.ForeColor = Theme.TextDim;
            _status.BackColor = Theme.Bg;
            Controls.Add(_status);

            _lv = new ListView();
            _lv.View = View.Details;
            _lv.CheckBoxes = true;
            _lv.FullRowSelect = true;
            _lv.GridLines = false;
            _lv.MultiSelect = true;
            _lv.HideSelection = false;
            _lv.BackColor = Theme.Card;
            _lv.ForeColor = Theme.Text;
            _lv.BorderStyle = BorderStyle.None;
            _lv.Font = Theme.F(9f);
            _lv.OwnerDraw = true;
            _lv.DrawColumnHeader += LvDrawHeader;
            _lv.DrawItem += LvDrawItem;
            _lv.DrawSubItem += LvDrawSub;
            _lv.Columns.Add(Lang.T("项目"), 208);
            _lv.Columns.Add(Lang.T("当前"), 132);
            _lv.Columns.Add(Lang.T("建议"), 86);
            _lv.Columns.Add(Lang.T("说明"), 260);
            _lv.ItemCheck += OnItemCheck;
            Controls.Add(_lv);

            // 扫描完成前用居中圆环盖住列表，和其它页面的加载圈保持同一套样式
            _loading = new ProcLoading();
            _loading.Text2 = Lang.T("正在扫描进程与任务...");
            Controls.Add(_loading);

            LayoutChildren();
        }

        public void LayoutChildren()
        {
            int w = Width;
            int y = HeaderH + 2;
            _btnApply.SetBounds(0, y, 190, 32);
            _btnPick.SetBounds(198, y, 130, 32);
            _btnClear.SetBounds(336, y, 100, 32);
            _btnRefresh.SetBounds(444, y, 100, 32);
            _btnRestore.SetBounds(552, y, 150, 32);
            _status.SetBounds(710, y + 7, w - 710, 22);

            int listTop = y + 40;
            int listH = Height - listTop - 16;
            _lv.SetBounds(0, listTop, w, listH);
            _loading.SetBounds(0, listTop, w, listH);

            // 最后一列吃掉剩余宽度，避免说明文字被截断
            int used = 208 + 132 + 86;
            int last = w - used - 24;
            if (last < 120) last = 120;
            if (_lv.Columns.Count >= 4) _lv.Columns[3].Width = last;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        public override void OnEnter()
        {
            // 首次进入才自动扫描；切回本页保留已有结果，不重复检测
            if (_entered) return;
            _entered = true;
            BeginScan();
        }

        private void LvDrawHeader(object s, DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.CardSoft))
                e.Graphics.FillRectangle(b, e.Bounds);
            Theme.Txt(e.Graphics, e.Header.Text, Theme.F(9f), Theme.TextDim,
                new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height),
                Theme.SF(StringAlignment.Near, StringAlignment.Center));
        }

        private void LvDrawItem(object s, DrawListViewItemEventArgs e)
        {
            // 整行背景在这里画满，避免子项间隙露出 ListView 默认底色；深色下默认黑底会压暗文字
            Color bg = e.Item.Selected ? Theme.CardHover : (e.ItemIndex % 2 == 0 ? Theme.Card : Theme.CardAlt);
            using (SolidBrush b = new SolidBrush(bg))
                e.Graphics.FillRectangle(b, e.Bounds);
        }

        private void LvDrawSub(object s, DrawListViewSubItemEventArgs e)
        {
            ProcItem it = e.Item.Tag as ProcItem;
            bool high = it != null && it.Risk == "high";
            // 文字色按列直接取主题色，不依赖 ListViewItem 的默认 ForeColor（深色下默认是黑，会压在深底上看不清）
            Color fg;
            if (e.ColumnIndex == 0) fg = high ? Theme.Warn : Theme.Text;
            else if (e.ColumnIndex == 3) fg = Theme.TextDim;
            else fg = high ? Theme.Warn : Theme.Text;
            Rectangle r = e.Bounds;
            if (e.ColumnIndex == 0)
            {
                // OwnerDraw 下系统不再画复选框，这里自绘：圆角方框，选中填主色并打勾
                Rectangle box = new Rectangle(e.Item.Bounds.X + 6, e.Bounds.Y + (e.Bounds.Height - 16) / 2, 16, 16);
                if (e.Item.Checked)
                {
                    Theme.FillRound(e.Graphics, box, 5, Theme.Accent);
                    using (Pen p = new Pen(Theme.CheckMark, 2f))
                    {
                        e.Graphics.DrawLine(p, box.X + 4, box.Y + 8, box.X + 7, box.Y + 11);
                        e.Graphics.DrawLine(p, box.X + 7, box.Y + 11, box.X + 12, box.Y + 4);
                    }
                }
                else
                {
                    Theme.FillRound(e.Graphics, box, 5, Theme.CheckBg);
                    Theme.StrokeRound(e.Graphics, box, 5, Theme.Border, 1);
                }
                r.X += 22;
            }
            Theme.Txt(e.Graphics, e.SubItem.Text, Theme.F(9f), fg,
                new Rectangle(r.X + 8, r.Y, r.Width - 12, r.Height),
                Theme.SF(StringAlignment.Near, StringAlignment.Center));
        }

        private void BeginScan()
        {
            if (_busy) return;
            _busy = true;
            _lv.Items.Clear();
            _items.Clear();
            _status.Text = Lang.T("正在检测本机硬件...");
            _loading.Text2 = Lang.T("正在扫描进程与任务...");
            _loading.Spin(true);
            _btnApply.Enabled = false;
            _btnRefresh.Enabled = false;

            Thread t = new Thread(delegate ()
            {
                List<ProcItem> got = null;
                try
                {
                    got = ProcClean.Scan(delegate (string msg)
                    {
                        if (IsDisposed) return;
                        try { BeginInvoke(new Action(delegate { _status.Text = msg; _loading.Text2 = msg; })); } catch (Exception) { }
                    });
                }
                catch (Exception ex) { got = null; _status.Text = Lang.T("检测失败：") + ex.Message; }
                if (IsDisposed) return;
                try { BeginInvoke(new Action(delegate { Fill(got); })); } catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void Fill(List<ProcItem> got)
        {
            _busy = false;
            _loading.Spin(false);
            _btnApply.Enabled = true;
            _btnRefresh.Enabled = true;
            if (got == null) { _status.Text = Lang.T("检测失败，可以点重新检测再试一次"); return; }

            _items = got;
            _building = true;
            _lv.BeginUpdate();
            _lv.Items.Clear();
            _lv.Groups.Clear();

            Dictionary<string, ListViewGroup> groups = new Dictionary<string, ListViewGroup>();
            string[,] heads = new string[,] {
                { ProcClean.GUpd, Lang.T("系统更新与遥测") },
                { ProcClean.GHw, Lang.T("硬件相关服务") },
                { ProcClean.GGame, Lang.T("游戏与 Xbox") },
                { ProcClean.GThird, Lang.T("第三方更新器") }
            };
            for (int i = 0; i < heads.GetLength(0); i++)
            {
                ListViewGroup g = new ListViewGroup(heads[i, 1]);
                _lv.Groups.Add(g);
                groups[heads[i, 0]] = g;
            }

            int suggestN = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                ProcItem it = _items[i];
                ListViewGroup g = groups.ContainsKey(it.Group) ? groups[it.Group] : null;
                ListViewItem row = new ListViewItem(it.Name);
                if (g != null) row.Group = g;
                row.SubItems.Add(it.Extra + (it.Running ? Lang.T(" · 运行中") : Lang.T(" · 已停止")));
                string sg;
                if (it.Suggest == "keep" || it.Risk == "high")
                    sg = Lang.T("保持默认");
                else if (it.IsTuned())
                    sg = it.Suggest == "disabled" ? Lang.T("已禁用") : Lang.T("已手动");
                else
                    sg = it.Suggest == "disabled" ? Lang.T("建议禁用") : Lang.T("建议手动");
                row.SubItems.Add(sg);
                row.SubItems.Add(it.Why.Length > 0 ? it.Why : it.Desc);
                row.Tag = it;
                row.ForeColor = it.Risk == "high" ? Theme.Warn : Theme.Text;
                _lv.Items.Add(row);
                if (it.Suggest != "keep" && it.Risk != "high" && !it.IsTuned()) suggestN++;
            }
            _lv.EndUpdate();
            _building = false;

            _status.Text = Lang.T("共 ") + _items.Count + Lang.T(" 项，其中 ") + suggestN + Lang.T(" 项可以优化");
        }

        private void OnItemCheck(object s, ItemCheckEventArgs e)
        {
            if (_building) return;
            if (e.Index < 0 || e.Index >= _lv.Items.Count) return;
            ListViewItem row = _lv.Items[e.Index];
            ProcItem it = row.Tag as ProcItem;
            if (it == null) return;
            if (e.NewValue == CheckState.Checked && (it.Suggest == "keep" || it.Risk == "high"))
            {
                // 有对应硬件 / 不建议动的项不允许勾：误关会直接影响上网、蓝牙、打印
                e.NewValue = CheckState.Unchecked;
                _status.Text = Lang.T("这一项不建议改动：") + it.Why;
                return;
            }
            it.Checked = e.NewValue == CheckState.Checked;
        }

        private void PickSuggest()
        {
            _building = true;
            for (int i = 0; i < _lv.Items.Count; i++)
            {
                ProcItem it = _lv.Items[i].Tag as ProcItem;
                if (it == null) continue;
                bool ok = it.Suggest != "keep" && it.Risk != "high" && !it.IsTuned();
                _lv.Items[i].Checked = ok;
                it.Checked = ok;
            }
            _building = false;
        }

        private void ClearAll()
        {
            _building = true;
            for (int i = 0; i < _lv.Items.Count; i++)
            {
                _lv.Items[i].Checked = false;
                ProcItem it = _lv.Items[i].Tag as ProcItem;
                if (it != null) it.Checked = false;
            }
            _building = false;
        }

        private List<ProcItem> Picked()
        {
            List<ProcItem> l = new List<ProcItem>();
            for (int i = 0; i < _items.Count; i++) if (_items[i].Checked) l.Add(_items[i]);
            return l;
        }

        private void DoApply()
        {
            if (_busy) return;
            List<ProcItem> picked = Picked();
            if (picked.Count == 0) { _status.Text = Lang.T("还没有勾选任何项"); return; }
            if (!Native.IsAdmin())
            {
                MessageBox.Show(FindForm(), Lang.T("改动服务需要管理员权限，请以管理员身份重新运行本程序。"),
                    Lang.T("进程与服务优化"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string text = Lang.T("将把 ") + picked.Count + Lang.T(" 项改成手动或禁用，并停止正在运行的实例。") + Environment.NewLine +
                Lang.T("改动前会记录原来的启动类型，随时可以还原。部分改动要重启后才完全生效。") + Environment.NewLine + Environment.NewLine +
                Lang.T("继续吗？");
            if (MessageBox.Show(FindForm(), text, Lang.T("确认优化"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            _busy = true;
            _btnApply.Enabled = false;
            Thread t = new Thread(delegate ()
            {
                int ok = 0, fail = 0;
                for (int i = 0; i < picked.Count; i++)
                {
                    string msg;
                    bool r = false;
                    try { r = ProcClean.Apply(picked[i], out msg); }
                    catch (Exception ex) { msg = ex.Message; r = false; }
                    if (r) ok++; else fail++;
                }
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _busy = false;
                        _btnApply.Enabled = true;
                        // 应用完成后按刷新后的状态重建列表，结果态立即生效，不用重启软件再检测
                        Fill(_items);
                        string summary = Lang.T("完成：成功 ") + ok + Lang.T(" 项，失败 ") + fail + Lang.T(" 项");
                        _status.Text = summary;
                        MessageBox.Show(FindForm(), summary, Lang.T("进程与服务优化"),
                            MessageBoxButtons.OK, fail > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                    }));
                }
                catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void DoRestore()
        {
            if (_busy) return;
            List<ProcBackup> b = ProcClean.LoadBackup();
            if (b.Count == 0) { _status.Text = Lang.T("没有可以还原的记录"); return; }
            if (MessageBox.Show(FindForm(), Lang.T("把改动过的服务恢复成原来的启动类型？"),
                Lang.T("还原为系统默认"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            _busy = true;
            _btnRestore.Enabled = false;
            Thread t = new Thread(delegate ()
            {
                int fail;
                int ok = ProcClean.Restore(null, out fail);
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _busy = false;
                        _btnRestore.Enabled = true;
                        Fill(_items);
                        _status.Text = Lang.T("已还原 ") + ok + Lang.T(" 项，失败 ") + fail + Lang.T(" 项");
                    }));
                }
                catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    /// <summary>与其它页面一致的居中加载圆环：淡轨 + 旋转弧，环下方一行说明文字。</summary>
    internal class ProcLoading : Control
    {
        private double _spin;
        private System.Windows.Forms.Timer _timer;
        public string Text2 = "";

        public ProcLoading()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Theme.Bg;
            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 60;
            _timer.Tick += delegate { _spin += 12; if (_spin >= 360) _spin -= 360; Invalidate(); };
        }

        public void Spin(bool on)
        {
            if (on) _timer.Start(); else _timer.Stop();
            Visible = on;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            using (SolidBrush b = new SolidBrush(BackColor))
                g.FillRectangle(b, ClientRectangle);

            int d = Math.Min(Math.Min(Width - 160, Height - 190), 200);
            if (d < 104) d = 104;
            int cy = Math.Max(8, Height / 2 - d / 2 - 46);
            Rectangle ring = new Rectangle(Width / 2 - d / 2, cy, d, d);
            int pen = Math.Max(10, d / 14);
            using (Pen p = new Pen(Theme.Track, pen)) g.DrawEllipse(p, ring);
            using (Pen p = new Pen(Theme.Accent, pen))
            {
                p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                g.DrawArc(p, ring, (float)(-90 + _spin), 90f);
            }
            using (StringFormat sf = Theme.SF(StringAlignment.Center, StringAlignment.Near))
            {
                sf.Trimming = StringTrimming.EllipsisCharacter;
                Theme.Txt(g, Text2.Length == 0 ? Lang.T("正在加载...") : Text2, Theme.F(12.5f, FontStyle.Bold), Theme.Text,
                    new Rectangle(30, ring.Bottom + 20, Width - 60, 30), sf);
            }
        }
    }
}
