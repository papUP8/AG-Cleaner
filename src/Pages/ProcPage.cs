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
    /// 列表与其它页面统一使用 VList，大类用顶部筛选胶囊切换。
    /// </summary>
    public class ProcPage : PageBase
    {
        private VList _list;
        private ActionBar _bar;
        private List<Chip> _chips = new List<Chip>();
        private Btn _btnApply;
        private Btn _btnPick;
        private Btn _btnClear;
        private Btn _btnRefresh;
        private Btn _btnRestore;
        private List<ProcItem> _items = new List<ProcItem>();
        private bool _busy;
        private bool _entered;
        private string _filter = "all";
        private string _status = Lang.T("正在检测...");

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

            _list = new VList();
            _list.ShowCheck = true;
            _list.RightHeader = Lang.T("当前");
            _list.RowHeight = 64;
            _list.EmptyText = Lang.T("没有可优化的服务");
            _list.EmptyHint = Lang.T("本机检测到的服务都已处于建议状态");
            _list.CheckChanged += delegate { SyncChecks(); };
            Controls.Add(_list);

            _bar = new ActionBar();
            _bar.Paint += BarPaint;
            Controls.Add(_bar);

            LayoutChildren();
        }

        public void LayoutChildren()
        {
            int w = Width;
            int y = HeaderH + Theme.X(2);
            _btnApply.SetBounds(0, y, Theme.X(190), Theme.X(32));
            _btnPick.SetBounds(Theme.X(198), y, Theme.X(130), Theme.X(32));
            _btnClear.SetBounds(Theme.X(336), y, Theme.X(100), Theme.X(32));
            _btnRefresh.SetBounds(Theme.X(444), y, Theme.X(100), Theme.X(32));
            _btnRestore.SetBounds(Theme.X(552), y, Theme.X(150), Theme.X(32));

            int cx = 0;
            int cy = y + Theme.X(40);
            int rows = 1;
            for (int i = 0; i < _chips.Count; i++)
            {
                Graphics g = CreateGraphics();
                int cw = _chips[i].FitWidth(g);
                g.Dispose();
                if (cx + cw > w - Theme.X(8) && cx > 0)
                {
                    cx = 0;
                    cy += Theme.X(34);
                    rows++;
                }
                _chips[i].SetBounds(cx, cy, cw, Theme.X(28));
                cx += cw + Theme.X(8);
            }

            int listTop = y + Theme.X(76) + (rows - 1) * Theme.X(34);
            _bar.SetBounds(0, Height - Theme.X(58), w, Theme.X(58));
            _list.SetBounds(0, listTop, w, Height - listTop - Theme.X(72));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        public override void OnEnter()
        {
            if (_entered) return;
            _entered = true;
            BeginScan();
        }

        private void BeginScan()
        {
            if (_busy) return;
            _busy = true;
            _items.Clear();
            _list.SetLoading(true, Lang.T("正在扫描进程与任务..."));
            _status = Lang.T("正在检测本机硬件...");
            _bar.Invalidate();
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
                        try { BeginInvoke(new Action(delegate { _status = msg; })); } catch (Exception) { }
                    });
                }
                catch (Exception ex) { got = null; _status = Lang.T("检测失败：") + ex.Message; }
                if (IsDisposed) return;
                try { BeginInvoke(new Action(delegate { Fill(got); })); } catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void BuildChips()
        {
            for (int i = 0; i < _chips.Count; i++) Controls.Remove(_chips[i]);
            _chips.Clear();
            int upd = 0, hw = 0, game = 0, third = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Group == ProcClean.GUpd) upd++;
                else if (_items[i].Group == ProcClean.GHw) hw++;
                else if (_items[i].Group == ProcClean.GGame) game++;
                else if (_items[i].Group == ProcClean.GThird) third++;
            }
            MakeChip(Lang.T("全部"), _items.Count, "all", _filter == "all");
            MakeChip(Lang.T("系统更新与遥测"), upd, ProcClean.GUpd, _filter == ProcClean.GUpd);
            MakeChip(Lang.T("硬件相关服务"), hw, ProcClean.GHw, _filter == ProcClean.GHw);
            MakeChip(Lang.T("游戏与 Xbox"), game, ProcClean.GGame, _filter == ProcClean.GGame);
            MakeChip(Lang.T("第三方更新器"), third, ProcClean.GThird, _filter == ProcClean.GThird);
            LayoutChildren();
        }

        private void MakeChip(string name, int count, string id, bool active)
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
                Fill(_items);
            };
            Controls.Add(chip);
            _chips.Add(chip);
            chip.BringToFront();
        }

        private bool Match(ProcItem it)
        {
            if (_filter == "all") return true;
            return it.Group == _filter;
        }

        private void Fill(List<ProcItem> got)
        {
            _busy = false;
            _list.SetLoading(false, null);
            _btnApply.Enabled = true;
            _btnRefresh.Enabled = true;
            if (got == null) { _status = Lang.T("检测失败，可以点重新检测再试一次"); _bar.Invalidate(); return; }

            _items = got;
            BuildChips();

            List<VRow> rows = new List<VRow>();
            int suggestN = 0;
            int shown = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                ProcItem it = _items[i];
                if (!Match(it)) continue;
                shown++;

                bool keep = it.Suggest == "keep" || it.Risk == "high";
                bool tuned = it.IsTuned();
                bool high = it.Risk == "high";

                VRow r = new VRow();
                r.Title = it.Name;
                r.Data = it;
                r.Checkable = !keep;
                r.Checked = it.Checked;
                r.Risk = high;
                r.Alarm = it.Running;

                string sub = it.Why.Length > 0 ? it.Why : it.Desc;
                r.Sub = sub;
                r.SubColor = high ? Theme.Warn : Theme.TextDim;

                string tag;
                Color tagColor;
                if (keep) { tag = Lang.T("保持默认"); tagColor = Theme.Danger; }
                else if (tuned)
                {
                    tag = it.Suggest == "disabled" ? Lang.T("已禁用") : Lang.T("已手动");
                    tagColor = Theme.Accent;
                }
                else
                {
                    tag = it.Suggest == "disabled" ? Lang.T("建议禁用") : Lang.T("建议手动");
                    tagColor = Theme.Warn;
                }
                r.Tag = tag;
                r.TagColor = tagColor;

                r.Right = it.Extra + (it.Running ? Lang.T(" · 运行中") : Lang.T(" · 已停止"));

                rows.Add(r);
                if (!keep && !tuned) suggestN++;
            }
            _list.SetRows(rows);
            _status = Lang.T("当前显示 ") + shown + Lang.T(" 项 · 共 ") + _items.Count + Lang.T(" 项，其中 ") + suggestN + Lang.T(" 项可以优化");
            _bar.Invalidate();
        }

        private void SyncChecks()
        {
            for (int i = 0; i < _list.Rows.Count; i++)
            {
                ProcItem it = _list.Rows[i].Data as ProcItem;
                if (it != null) it.Checked = _list.Rows[i].Checked;
            }
        }

        private void PickSuggest()
        {
            for (int i = 0; i < _list.Rows.Count; i++)
            {
                ProcItem it = _list.Rows[i].Data as ProcItem;
                if (it == null) continue;
                bool ok = it.Suggest != "keep" && it.Risk != "high" && !it.IsTuned();
                _list.Rows[i].Checked = ok;
                it.Checked = ok;
            }
            _list.Invalidate();
        }

        private void ClearAll()
        {
            for (int i = 0; i < _list.Rows.Count; i++)
            {
                _list.Rows[i].Checked = false;
                ProcItem it = _list.Rows[i].Data as ProcItem;
                if (it != null) it.Checked = false;
            }
            _list.Invalidate();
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
            if (picked.Count == 0) { _status = Lang.T("还没有勾选任何项"); _bar.Invalidate(); return; }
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
                        Fill(_items);
                        string summary = Lang.T("完成：成功 ") + ok + Lang.T(" 项，失败 ") + fail + Lang.T(" 项");
                        _status = summary;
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
            if (b.Count == 0) { _status = Lang.T("没有可以还原的记录"); _bar.Invalidate(); return; }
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
                        _status = Lang.T("已还原 ") + ok + Lang.T(" 项，失败 ") + fail + Lang.T(" 项");
                    }));
                }
                catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void BarPaint(object sender, PaintEventArgs e)
        {
            Theme.Smooth(e.Graphics);
            Theme.Txt(e.Graphics, Lang.T("改动前记录原值，可一键还原；停用服务需要管理员权限"), Theme.F(8.5f), Theme.TextDim, Theme.X(26), Theme.X(12));
            Theme.Txt(e.Graphics, _status, Theme.F(8f), Theme.Muted, Theme.X(26), Theme.X(34));
        }
    }
}
