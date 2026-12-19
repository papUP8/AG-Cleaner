using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    public class OptimizePage : PageBase
    {
        public override string PageTitle { get { return Lang.T("系统优化"); } }
        public override string PageSubtitle { get { return Lang.T("网络缓存刷新、磁盘 TRIM 与更新缓存清理，安全可控"); } }

        private VList _list;
        private Card _logCard;
        private TextBox _log;
        private Btn _adminBtn;
        private Btn _logClear;
        private Card _oneCard;
        private Btn _oneBtn;
        private Btn _revertBtn;
        private List<string> _diag = new List<string>();
        private List<OptimizeAction> _actions = new List<OptimizeAction>();
        private bool _busy;

        public OptimizePage()
        {
            _actions = Optimizer.Actions();

            _oneCard = new Card();
            _oneCard.Paint += OnePaint;
            Controls.Add(_oneCard);

            _oneBtn = new Btn();
            _oneBtn.Text = Lang.T("一键优化");
            _oneBtn.Kind = ButtonKind.Accent;
            _oneBtn.Size = new Size(112, 34);
            _oneBtn.Click += delegate { RunOneClick(); };
            _oneCard.Controls.Add(_oneBtn);

            _revertBtn = new Btn();
            _revertBtn.Kind = ButtonKind.Link;
            _revertBtn.Text = Lang.T("恢复默认");
            _revertBtn.Size = new Size(72, 24);
            _revertBtn.Click += delegate { RunRevert(); };
            _oneCard.Controls.Add(_revertBtn);

            _list = new VList();
            _list.ShowCheck = false;
            _list.RightHeader = "";
            _list.RowHeight = 74;
            _list.EmptyText = Lang.T("没有可用的优化项");
            _list.ActionClicked += delegate { RunSelected(); };
            Controls.Add(_list);

            _logCard = new Card();
            _logCard.Paint += LogPaint;
            Controls.Add(_logCard);

            _log = new TextBox();
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.None;
            _log.WordWrap = true;
            _log.BorderStyle = BorderStyle.None;
            _log.BackColor = Theme.CardSoft;
            _log.ForeColor = Theme.TextDim;
            _log.Font = Theme.Mono(8.5f);
            _logCard.Controls.Add(_log);

            _logClear = new Btn();
            _logClear.Kind = ButtonKind.Link;
            _logClear.Text = Lang.T("清空");
            _logClear.Size = new Size(48, 24);
            _logClear.Click += delegate { _log.Text = ""; };
            _logCard.Controls.Add(_logClear);

            _adminBtn = new Btn();
            _adminBtn.Kind = ButtonKind.Ghost;
            _adminBtn.Text = Lang.T("以管理员身份重启");
            _adminBtn.Size = new Size(150, 32);
            _adminBtn.Click += delegate
            {
                if (Dlg.Confirm(FindForm(), Lang.T("以管理员身份重启？"), Lang.T("将以 UAC 提权方式重新启动 AG Windows Cleaner，解锁 ARP 缓存、磁盘 TRIM 与 Windows 更新缓存清理。当前窗口会关闭。"), Lang.T("重启"), false))
                {
                    if (Native.RelaunchAsAdmin()) Application.Exit();
                }
            };
            Controls.Add(_adminBtn);

            Fill();
            LayoutChildren();
            Append(Lang.T("AG Windows Cleaner 系统优化 · ") + (Native.IsAdmin() ? Lang.T("当前为管理员权限") : Lang.T("当前为普通用户权限，标记“需要管理员”的项目会被拦截")));
            LoadDiag();
        }

        /// <summary>体检：启动项、第三方服务、计划任务、过滤驱动、系统盘余量。只读，不改任何东西。</summary>
        public void LoadDiag()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> d = new List<string>();
                try { d = Tune.Diagnose(); }
                catch (Exception) { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _diag = d;
                        _oneCard.Invalidate();
                    });
                }
                catch (Exception) { }
            });
        }

        private void RunOneClick()
        {
            if (_busy)
            {
                Append(Lang.T("已有任务在执行，请稍候"));
                return;
            }
            _busy = true;
            Append(Lang.T("▶ 一键优化：只处理零风险项，不删文件、不改服务、不动驱动"));
            ThreadPool.QueueUserWorkItem(delegate
            {
                int ok = 0, fail = 0;
                try
                {
                    Tune.ApplyAll(delegate (string line)
                    {
                        try { BeginInvoke((MethodInvoker)delegate { Append("  " + line); }); } catch (Exception) { }
                    }, out ok, out fail);
                }
                catch (Exception ex) { Append(ex.Message); }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        Append(Lang.T("✔ 一键优化完成：") + ok + Lang.T(" 项生效") + (fail > 0 ? Lang.T("，") + fail + Lang.T(" 项未执行") : ""));
                        LoadDiag();
                    });
                }
                catch (Exception) { }
            });
        }

        private void RunRevert()
        {
            if (_busy)
            {
                Append(Lang.T("已有任务在执行，请稍候"));
                return;
            }
            _busy = true;
            Append(Lang.T("▶ 恢复默认：把所有开关改回系统原样"));
            ThreadPool.QueueUserWorkItem(delegate
            {
                int ok = 0, fail = 0;
                try
                {
                    Tune.RevertAll(delegate (string line)
                    {
                        try { BeginInvoke((MethodInvoker)delegate { Append("  " + line); }); } catch (Exception) { }
                    }, out ok, out fail);
                }
                catch (Exception ex) { Append(ex.Message); }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        Append(Lang.T("✔ 已恢复系统默认"));
                        LoadDiag();
                    });
                }
                catch (Exception) { }
            });
        }

        private void OnePaint(object sender, PaintEventArgs e)
        {
            Theme.Smooth(e.Graphics);
            Theme.Txt(e.Graphics, Lang.T("一键优化"), Theme.F(10f, FontStyle.Bold), Theme.Text, Theme.X(18), Theme.X(16));
            string sub = Lang.T("只做零风险项：关推荐与广告标识、停遥测上报、限速上传；不删文件、不改服务、不动驱动，随时可恢复默认");
            Theme.Txt(e.Graphics, sub, Theme.F(8.8f), Theme.TextDim, new Rectangle(Theme.X(18), Theme.X(40), _oneCard.Width - Theme.X(220), Theme.X(18)), Theme.SF(StringAlignment.Near, StringAlignment.Near));
            for (int i = 0; i < _diag.Count && i < 2; i++)
            {
                Theme.Txt(e.Graphics, _diag[i], Theme.F(8.8f), Theme.TextDim, new Rectangle(Theme.X(18), Theme.X(64) + i * Theme.X(20), _oneCard.Width - Theme.X(24), Theme.X(18)), Theme.SF(StringAlignment.Near, StringAlignment.Near));
            }
        }

        private void Fill()
        {
            List<VRow> rows = new List<VRow>();
            for (int i = 0; i < _actions.Count; i++)
            {
                OptimizeAction a = _actions[i];
                VRow r = new VRow();
                r.Title = a.Name;
                r.Sub = a.Desc;
                r.Right = "";
                if (a.AdminOnly) { r.Tag = Lang.T("需要管理员"); r.TagColor = Theme.Warn; }
                r.Action = Lang.T("执行");
                r.ActionColor = Theme.Accent;
                r.Data = a;
                rows.Add(r);
            }
            _list.SetRows(rows);
        }

        public void LayoutChildren()
        {
            int w = Width;
            int y = HeaderH + Theme.X(2);
            int ch = Theme.X(108);
            _adminBtn.Visible = !Native.IsAdmin();
            if (_adminBtn.Visible) { _adminBtn.SetBounds(w - Theme.X(150), y, Theme.X(150), Theme.X(32)); y += Theme.X(40); }
            _oneCard.SetBounds(0, y, w, ch);
            _oneBtn.SetBounds(w - Theme.X(130), ch - Theme.X(44), Theme.X(112), Theme.X(34));
            _revertBtn.SetBounds(w - Theme.X(130) - Theme.X(80), ch - Theme.X(40), Theme.X(72), Theme.X(24));
            int listTop = y + ch + Theme.X(10);
            int listH = _actions.Count * _list.RealRowHeight + Theme.X(34);
            int avail = Height - listTop - Theme.X(140);
            if (listH > avail) listH = avail;
            if (listH < Theme.X(110)) listH = Theme.X(110);
            _list.SetBounds(0, listTop, w, listH);
            int logY = _list.Bottom + Theme.X(14);
            _logCard.SetBounds(0, logY, w, Math.Max(Theme.X(90), Height - logY - 4));
            _log.SetBounds(Theme.X(18), Theme.X(46), w - Theme.X(40), Math.Max(Theme.X(40), _logCard.Height - Theme.X(60)));
            _logClear.SetBounds(w - Theme.X(66), Theme.X(18), Theme.X(48), Theme.X(24));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        private void LogPaint(object sender, PaintEventArgs e)
        {
            Theme.Smooth(e.Graphics);
            Theme.Txt(e.Graphics, Lang.T("执行日志"), Theme.F(9.5f, FontStyle.Bold), Theme.Text, Theme.X(18), Theme.X(18));
        }

        private void Append(string line)
        {
            string ts = DateTime.Now.ToString("HH:mm:ss");
            _log.AppendText("[" + ts + "] " + line + "\r\n");
        }

        private void RunSelected()
        {
            VRow r = _list.SelectedRow;
            if (r == null) return;
            OptimizeAction a = r.Data as OptimizeAction;
            if (a == null) return;
            if (_busy)
            {
                Append(Lang.T("已有任务在执行，请稍候"));
                return;
            }
            if (a.AdminOnly && !Native.IsAdmin())
            {
                Dlg.Info(FindForm(), Lang.T("需要管理员权限"), Lang.T("该操作需要管理员权限，请点击右上角“以管理员身份重启”后再执行。"));
                return;
            }
            if (a.Id == "recycle")
            {
                long size = 0;
                int items = 0;
                Shell.RecycleBinInfo(ref size, ref items);
                if (!Dlg.Confirm(FindForm(), Lang.T("清空回收站？"), Lang.T("将删除回收站中的 ") + items + Lang.T(" 项文件（") + Byt.Format(size) + Lang.T("），此操作不可恢复。"), Lang.T("清空"), true)) return;
            }
            if (a.Id == "vssclean")
            {
                if (!Dlg.Confirm(FindForm(), Lang.T("删除旧的系统还原点？"), Lang.T("将删除除最新一个之外的所有还原点，删除后无法恢复。保留最新的一份仍可回滚最近一次系统变更。"), Lang.T("删除"), true)) return;
            }
            if (a.LongRunning)
            {
                if (!Dlg.Confirm(FindForm(), Lang.T("执行 ") + a.Name + "？", a.Desc + Lang.T("\n\n可能需要数分钟，期间请勿关闭窗口。"), Lang.T("开始执行"), false)) return;
            }

            _busy = true;
            Append(Lang.T("▶ 开始：") + a.Name);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string summary = "";
                bool ok = false;
                try
                {
                    ok = Optimizer.Run(a, delegate (string line)
                    {
                        try
                        {
                            BeginInvoke((MethodInvoker)delegate { Append("  " + line); });
                        }
                        catch (Exception) { }
                    }, out summary);
                }
                catch (Exception ex) { summary = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        Append((ok ? "✔ " : "✖ ") + a.Name + "：" + summary);
                    });
                }
                catch (Exception) { }
            });
        }
    }
}

