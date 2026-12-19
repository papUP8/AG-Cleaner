using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    public class AnalyzePage : PageBase
    {
        public override string PageTitle { get { return Lang.T("磁盘分析"); } }
        public override string PageSubtitle { get { return Lang.T("逐层下钻查看目录占用，支持大文件排行；本页只分析不删除，可定位到所在文件夹"); } }

        private VList _list;
        private ActionBar _bar;
        private Btn _drive;
        private Btn _up;
        private Btn _reveal;
        private Btn _modeBtn;
        private Spinner _spinner;

        private List<string> _drives = new List<string>();
        private int _driveIdx = 0;
        private string _path = "";
        private DiskScanResult _result;
        private bool _busy;
        private readonly List<DiskEntry> _live = new List<DiskEntry>();
        private readonly object _liveLock = new object();
        private int _liveDone;
        private int _liveTotal;
        private int _lastRefresh;
        private bool _bigMode = false;
        private string _status = Lang.T("选择一个磁盘开始扫描");
        private long _totalBytes = 0;
        private int _totalFiles = 0;

        public AnalyzePage()
        {
            _drives = Disk.Drives();
            _path = _drives.Count > 0 ? _drives[0] : "C:\\";

            _drive = new Btn();
            _drive.Kind = ButtonKind.Subtle;
            _drive.Text = _path;
            _drive.Size = new Size(90, 32);
            _drive.Click += delegate
            {
                if (_drives.Count == 0) return;
                _driveIdx = (_driveIdx + 1) % _drives.Count;
                _path = _drives[_driveIdx];
                _drive.Text = _path;
                Navigate(_path);
            };
            Controls.Add(_drive);

            _up = new Btn();
            _up.Kind = ButtonKind.Ghost;
            _up.Text = Lang.T("上一级");
            _up.Size = new Size(78, 32);
            _up.Click += delegate
            {
                string parent = Path.GetDirectoryName(_path.TrimEnd('\\'));
                if (parent == null || parent.Length < 2) return;
                Navigate(parent);
            };
            Controls.Add(_up);

            _reveal = new Btn();
            _reveal.Kind = ButtonKind.Link;
            _reveal.Text = Lang.T("打开位置");
            _reveal.Size = new Size(80, 30);
            _reveal.Click += delegate { Native.RevealInExplorer(_path); };
            Controls.Add(_reveal);

            _modeBtn = new Btn();
            _modeBtn.Kind = ButtonKind.Ghost;
            _modeBtn.Text = Lang.T("大文件排行");
            _modeBtn.Size = new Size(110, 32);
            _modeBtn.Click += delegate { _bigMode = !_bigMode; ShowResult(); };
            Controls.Add(_modeBtn);

            _list = new VList();
            _list.ShowCheck = false;
            _list.RightHeader = Lang.T("占用");
            _list.RowHeight = 66;
            _list.EmptyText = Lang.T("尚未扫描");
            _list.EmptyHint = Lang.T("点击左侧磁盘按钮选择驱动器");
            _list.RowActivated += delegate { OpenSelected(); };
            _list.ActionClicked += delegate { RevealSelected(); };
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
            _drive.SetBounds(0, y, Theme.X(90), Theme.X(32));
            _up.SetBounds(Theme.X(98), y, Theme.X(78), Theme.X(32));
            _reveal.SetBounds(Theme.X(184), y + 1, Theme.X(80), Theme.X(30));
            _modeBtn.SetBounds(w - Theme.X(110), y, Theme.X(110), Theme.X(32));
            _bar.SetBounds(0, Height - Theme.X(58), w, Theme.X(58));
            _list.SetBounds(0, y + Theme.X(44), w, Height - (y + Theme.X(44)) - Theme.X(72));
            _spinner.SetBounds(w - Theme.X(160), y - Theme.X(6), Theme.X(44), Theme.X(44));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        public override void OnEnter()
        {
            if (_result == null) Navigate(_path);
        }

        public void Navigate(string path)
        {
            if (_busy) return;
            if (!Directory.Exists(path)) return;
            _busy = true;
            _bigMode = false;
            _spinner.Spin(false); // 加载提示统一放在列表正中
            _list.SetLoading(true, Lang.T("正在扫描磁盘..."), Lang.T("统计各目录体积，条目会边扫边出现"));
            lock (_liveLock) { _live.Clear(); }
            _liveDone = 0;
            _liveTotal = 0;
            _lastRefresh = 0;
            _status = Lang.T("正在扫描 ") + path + " ...";
            _list.Clear();
            _bar.Invalidate();
            string target = path;
            ThreadPool.QueueUserWorkItem(delegate
            {
                DiskScanResult res = null;
                try
                {
                    res = Disk.Scan(target, delegate (string msg)
                    {
                        try { BeginInvoke((MethodInvoker)delegate { _status = msg; _bar.Invalidate(); }); }
                        catch (Exception) { }
                    }, true, delegate (DiskEntry e)
                    {
                        lock (_liveLock) { _live.Add(e); }
                        try { BeginInvoke((MethodInvoker)delegate { OnLiveItem(); }); }
                        catch (Exception) { }
                    }, delegate (int n, int total)
                    {
                        try { BeginInvoke((MethodInvoker)delegate { _liveDone = n; _liveTotal = total; _bar.Invalidate(); }); }
                        catch (Exception) { }
                    });
                }
                catch (Exception) { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _busy = false;
                        _spinner.Spin(false);
                        _list.SetLoading(false, null);
                        _path = target;
                        _result = res;
                        if (res != null)
                        {
                            _totalBytes = res.Total;
                            _totalFiles = res.Files;
                            _status = Lang.T("共 ") + Byt.Format(res.Total) + " · " + res.Files + Lang.T(" 个文件");
                        }
                        ShowResult();
                    });
                }
                catch (Exception) { }
            });
        }

        private void ShowResult()
        {
            if (_result == null) return;
            List<VRow> rows = new List<VRow>();
            _modeBtn.Text = _bigMode ? Lang.T("返回目录") : Lang.T("大文件排行");
            _modeBtn.Invalidate();
            _modeBarInvalidate();

            if (_bigMode)
            {
                for (int i = 0; i < _result.TopFiles.Count; i++)
                {
                    DiskEntry e = _result.TopFiles[i];
                    VRow r = new VRow();
                    r.Title = e.Name;
                    r.Sub = Theme.ShortPath(e.Path, 96);
                    r.Right = Byt.Format(e.Bytes);
                    r.Tag = Lang.T("大文件");
                    r.TagColor = Theme.Warn;
                    r.Fraction = _totalBytes > 0 ? (double)e.Bytes / _totalBytes : 0;
                    r.BarColor = Theme.Warn;
                    r.Action = Lang.T("定位");
                    r.ActionColor = Theme.Blue;
                    r.Data = e;
                    rows.Add(r);
                }
                _list.EmptyText = Lang.T("没有发现 20 MB 以上的大文件");
                _list.EmptyHint = "";
            }
            else
            {
                _list.SetRows(BuildDirRows(_result.Entries));
                _list.EmptyText = Lang.T("空目录");
                _list.EmptyHint = "";
            }
            _list.SetRows(rows);
            _bar.Invalidate();
        }

        // 扫描过程中的增量刷新：一有条目统计完就先显示，避免整盘扫描时长时间空白
        private void OnLiveItem()
        {
            int now = Environment.TickCount;
            if (_liveDone < _liveTotal && now - _lastRefresh < 400) return;
            _lastRefresh = now;
            List<DiskEntry> snap = new List<DiskEntry>();
            lock (_liveLock) { snap.AddRange(_live); }
            long sum = 0;
            for (int i = 0; i < snap.Count; i++) sum += snap[i].Bytes;
            _status = Lang.T("已统计 ") + _liveDone + "/" + _liveTotal + Lang.T(" 项 · 累计 ") + Byt.Format(sum);
            // 一旦有真实条目就先给用户看进度，加载动画让位
            if (_list.Loading && snap.Count > 0) _list.SetLoading(false, null);
            _list.SetRows(BuildDirRows(snap));
            _bar.Invalidate();
        }

        private List<VRow> BuildDirRows(List<DiskEntry> entries)
        {
            List<VRow> rows = new List<VRow>();
            List<DiskEntry> sorted = new List<DiskEntry>(entries);
            sorted.Sort(delegate (DiskEntry a, DiskEntry b) { return b.Bytes.CompareTo(a.Bytes); });
            long max = 0;
            for (int i = 0; i < sorted.Count; i++) if (sorted[i].Bytes > max) max = sorted[i].Bytes;
            for (int i = 0; i < sorted.Count; i++)
            {
                DiskEntry e = sorted[i];
                VRow r = new VRow();
                r.Title = e.Name + (e.IsDir ? "\\" : "");
                r.Sub = e.IsDir ? (e.Files + Lang.T(" 个文件")) : Lang.T("文件");
                r.Right = Byt.Format(e.Bytes);
                r.Tag = e.IsDir ? Lang.T("文件夹") : Lang.T("文件");
                r.TagColor = e.IsDir ? Theme.Blue : Theme.Muted;
                r.Fraction = max > 0 ? (double)e.Bytes / max : 0;
                r.BarColor = e.Bytes > 1024L * 1024 * 1024 ? Theme.Danger : Theme.Blue;
                r.Action = Lang.T("定位");
                r.ActionColor = Theme.Blue;
                r.Data = e;
                rows.Add(r);
            }
            return rows;
        }

        private void _modeBarInvalidate()
        {
            _bar.Invalidate();
        }

        private void BarPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            Theme.Txt(g, Theme.ShortPath(_path, 90), Theme.F(9.5f, FontStyle.Bold), Theme.Text, Theme.X(4), Theme.X(10));
            Theme.Txt(g, _status, Theme.F(9f), Theme.Muted, Theme.X(4), Theme.X(33));
            using (StringFormat sf = Theme.SF(StringAlignment.Far, StringAlignment.Near))
            {
                Theme.Txt(g, Lang.T("双击展开子文件夹 · “定位”在资源管理器中打开所在位置；本页只读，不删除任何文件"), Theme.F(9f), Theme.Hint, new Rectangle(0, Theme.X(32), _bar.Width - Theme.X(8), Theme.X(20)), sf);
            }
        }

        private void OpenSelected()
        {
            VRow r = _list.SelectedRow;
            if (r == null) return;
            DiskEntry e = r.Data as DiskEntry;
            if (e == null) return;
            if (e.IsDir && !_bigMode) Navigate(e.Path);
            else Native.RevealInExplorer(e.Path);
        }

        private void RevealSelected()
        {
            VRow r = _list.SelectedRow;
            if (r == null) return;
            DiskEntry e = r.Data as DiskEntry;
            if (e == null) return;
            Native.RevealInExplorer(e.Path);
            _status = Lang.T("已在资源管理器中定位：") + e.Path;
            _bar.Invalidate();
        }
    }
}


