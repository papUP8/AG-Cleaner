using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    /// <summary>
    /// 进程与服务优化：把平时根本用不到的后台服务改成手动或禁用。
    /// 每一项都先看本机有没有对应硬件，没有才给建议；改之前记录原值，随时能一键还原。
    /// </summary>
    public class ProcForm : Form
    {
        private ListView _lv;
        private TextBox _log;
        private Button _btnApply;
        private Button _btnRestore;
        private Button _btnPick;
        private Button _btnClear;
        private Button _btnRefresh;
        private Label _status;
        private List<ProcItem> _items = new List<ProcItem>();
        private bool _busy;
        private bool _building;
        private Label _loadingLbl;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = Theme.IsLight ? 0 : 1;
                DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                DwmSetWindowAttribute(Handle, 19, ref dark, 4);
            }
            catch (Exception) { }
        }

        public ProcForm()
        {
            Text = Lang.T("进程与服务优化");
            ClientSize = new Size(960, 720);
            MinimumSize = new Size(880, 660);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.F(9f);
            BuildUi();
            BeginScan();
        }

        private void BuildUi()
        {
            // 布局用三个区：顶部标题、中间列表（自动占满）、底部操作区。
            // 底部用固定高度的面板，按钮位置就不受窗口缩放影响。
            Panel pMid = new Panel();
            pMid.Dock = DockStyle.Fill;
            pMid.Padding = new Padding(20, 6, 20, 10);
            pMid.BackColor = Theme.Bg;

            _lv = new ListView();
            _lv.Dock = DockStyle.Fill;
            _lv.View = View.Details;
            _lv.CheckBoxes = true;
            _lv.FullRowSelect = true;
            _lv.GridLines = false;
            _lv.MultiSelect = true;
            _lv.HideSelection = false;
            _lv.BackColor = Theme.Card;
            _lv.ForeColor = Theme.Text;
            _lv.BorderStyle = BorderStyle.FixedSingle;
            _lv.Columns.Add(Lang.T("项目"), 330);
            _lv.Columns.Add(Lang.T("当前"), 112);
            _lv.Columns.Add(Lang.T("建议"), 90);
            _lv.Columns.Add(Lang.T("说明"), 358);
            _lv.ItemCheck += OnItemCheck;
            pMid.Controls.Add(_lv);

            // 扫描完成前列表是空的，用这块居中提示盖住，避免打开窗口一片空白让人以为卡住
            _loadingLbl = new Label();
            _loadingLbl.Dock = DockStyle.Fill;
            _loadingLbl.BackColor = Theme.Bg;
            _loadingLbl.TextAlign = ContentAlignment.MiddleCenter;
            _loadingLbl.ForeColor = Theme.TextDim;
            _loadingLbl.Font = Theme.F(10.5f);
            _loadingLbl.Visible = false;
            pMid.Controls.Add(_loadingLbl);
            Controls.Add(pMid);

            Panel pHeader = new Panel();
            pHeader.Dock = DockStyle.Top;
            pHeader.Height = 110;
            pHeader.BackColor = Theme.Bg;

            Label title = new Label();
            title.Text = Lang.T("进程与服务优化");
            title.Font = Theme.F(16f, FontStyle.Bold);
            title.ForeColor = Theme.Text;
            title.SetBounds(20, 8, 500, 30);
            pHeader.Controls.Add(title);

            Label tip = new Label();
            tip.Text = Lang.T("电脑里常年跑着一批用不到的后台服务：不玩游戏却有 Xbox 服务，没有蓝牙却有蓝牙服务，还有各种软件的更新程序。") + Environment.NewLine +
                Lang.T("这里按本机硬件实际情况给建议：没有对应硬件才建议关，有硬件的一律标为不建议改动。") + Environment.NewLine +
                Lang.T("改动会先记录原值：关掉时顺带停掉正在跑的实例，并禁用会把它拉起来的计划任务，随时可以一键还原。");
            tip.ForeColor = Theme.TextDim;
            tip.SetBounds(20, 40, 900, 66);
            pHeader.Controls.Add(tip);
            Controls.Add(pHeader);

            Panel pBottom = new Panel();
            pBottom.Dock = DockStyle.Bottom;
            pBottom.Height = 186;
            pBottom.BackColor = Theme.Bg;

            _btnApply = MakeBtn(Lang.T("应用选中的优化"), 20, 8, 190, Theme.Accent, Color.White);
            _btnApply.Click += delegate { DoApply(); };
            pBottom.Controls.Add(_btnApply);

            _btnPick = MakeBtn(Lang.T("勾选建议项"), 220, 8, 130, Theme.CardSoft, Theme.Text);
            _btnPick.Click += delegate { PickSuggest(); };
            pBottom.Controls.Add(_btnPick);

            _btnClear = MakeBtn(Lang.T("全部取消"), 360, 8, 100, Theme.CardSoft, Theme.Text);
            _btnClear.Click += delegate { ClearAll(); };
            pBottom.Controls.Add(_btnClear);

            _btnRefresh = MakeBtn(Lang.T("重新检测"), 470, 8, 100, Theme.CardSoft, Theme.Text);
            _btnRefresh.Click += delegate { if (!_busy) BeginScan(); };
            pBottom.Controls.Add(_btnRefresh);

            _btnRestore = MakeBtn(Lang.T("还原为系统默认"), 580, 8, 150, Theme.CardSoft, Theme.Text);
            _btnRestore.Click += delegate { DoRestore(); };
            pBottom.Controls.Add(_btnRestore);

            _status = new Label();
            _status.Text = Lang.T("正在检测...");
            _status.ForeColor = Theme.TextDim;
            _status.SetBounds(20, 48, 900, 22);
            pBottom.Controls.Add(_status);

            _log = new TextBox();
            _log.SetBounds(20, 74, 910, 96);
            _log.Multiline = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.ReadOnly = true;
            _log.BackColor = Theme.Card;
            _log.ForeColor = Theme.TextDim;
            _log.BorderStyle = BorderStyle.FixedSingle;
            _log.Font = Theme.F(8.5f);
            _log.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pBottom.Controls.Add(_log);

            Controls.Add(pBottom);
        }

        private Button MakeBtn(string text, int x, int y, int w, Color bg, Color fg)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, y, w, 32);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = bg;
            b.ForeColor = fg;
            b.Font = Theme.F(9f);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private void Log(string s)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { try { BeginInvoke(new Action<string>(Log), s); } catch (Exception) { } return; }
            _log.AppendText(s + Environment.NewLine);
        }

        private void BeginScan()
        {
            if (_busy) return;
            _busy = true;
            _lv.Items.Clear();
            _items.Clear();
            _status.Text = Lang.T("正在检测本机硬件...");
            _loadingLbl.Text = Lang.T("正在扫描进程与任务...");
            _loadingLbl.Visible = true;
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
                        try { BeginInvoke(new Action(delegate { _status.Text = msg; _loadingLbl.Text = msg; })); } catch (Exception) { }
                    });
                }
                catch (Exception ex) { got = null; Log(Lang.T("检测失败：") + ex.Message); }
                if (IsDisposed) return;
                try { BeginInvoke(new Action(delegate { Fill(got); })); } catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void Fill(List<ProcItem> got)
        {
            _busy = false;
            _loadingLbl.Visible = false;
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
            Log(Lang.T("检测完成：") + _items.Count + Lang.T(" 项服务") +
                (Native.IsAdmin() ? "" : Lang.T("；当前不是管理员，改动会被拒绝")));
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
                MessageBox.Show(this, Lang.T("改动服务需要管理员权限，请以管理员身份重新运行本程序。"),
                    Lang.T("进程与服务优化"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string text = Lang.T("将把 ") + picked.Count + Lang.T(" 项改成手动或禁用，并停止正在运行的实例。") + Environment.NewLine +
                Lang.T("改动前会记录原来的启动类型，随时可以还原。部分改动要重启后才完全生效。") + Environment.NewLine + Environment.NewLine +
                Lang.T("继续吗？");
            if (MessageBox.Show(this, text, Lang.T("确认优化"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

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
                    if (r) { ok++; Log("✔ " + picked[i].Name + " · " + msg); }
                    else { fail++; Log("✖ " + picked[i].Name + " · " + msg); }
                }
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _busy = false;
                        _btnApply.Enabled = true;
                        _status.Text = Lang.T("完成：成功 ") + ok + Lang.T(" 项，失败 ") + fail + Lang.T(" 项");
                        Log(Lang.T("完成：成功 ") + ok + Lang.T(" 项，失败 ") + fail + Lang.T(" 项"));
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
            if (MessageBox.Show(this, Lang.T("把改动过的服务恢复成原来的启动类型？"),
                Lang.T("还原为系统默认"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            _busy = true;
            _btnRestore.Enabled = false;
            Thread t = new Thread(delegate ()
            {
                int fail;
                int ok = ProcClean.Restore(new Action<string>(Log), out fail);
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _busy = false;
                        _btnRestore.Enabled = true;
                        _status.Text = Lang.T("已还原 ") + ok + Lang.T(" 项，失败 ") + fail + Lang.T(" 项");
                    }));
                }
                catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }
    }
}