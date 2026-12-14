using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    /// <summary>
    /// 文件粉碎窗口：把删不掉的文件、目录拖进来，覆写后删除。
    /// 这里是独立窗口而不是主界面的一页——它跟磁盘清理不是一条流程，用完就关，不该占着侧栏。
    /// </summary>
    public class ShredForm : Form
    {
        private ListBox _list;
        private ComboBox _passes;
        private Button _btnGo;
        private Button _btnFile;
        private Button _btnDir;
        private Button _btnDel;
        private Button _btnClear;
        private Label _droptip;
        private Panel _barHost;
        private Panel _barFill;
        private System.Windows.Forms.Timer _anim;
        private int _pos;
        private int _dir = 1;
        private Label _status;
        private TextBox _out;
        private bool _busy;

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

        public ShredForm()
        {
            Text = Lang.T("文件粉碎");
            ClientSize = new Size(820, 640);
            MinimumSize = new Size(760, 600);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.F(9f);
            AllowDrop = true;
            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
            BuildUi();
        }

        private void BuildUi()
        {
            Label title = new Label();
            title.Text = Lang.T("文件粉碎");
            title.Font = Theme.F(16f, FontStyle.Bold);
            title.ForeColor = Theme.Text;
            title.SetBounds(20, 16, 400, 30);
            Controls.Add(title);

            Label tip = new Label();
            tip.Text = Lang.T("删不掉的文件和目录拖进来，先覆写内容再删除。") + Environment.NewLine +
                Lang.T("普通删除只摘掉文件名，数据还在盘上；粉碎会把内容整段盖掉再释放。") + Environment.NewLine +
                Lang.T("实在删不掉时会停掉占用它的厂商服务、让占用程序正常退出，并登记重启后删除。") + Environment.NewLine +
                Lang.T("固态盘受磨损均衡影响，软件无法保证原物理块被擦除；被驱动保护的程序只能登记重启后删除。");
            tip.ForeColor = Theme.TextDim;
            tip.SetBounds(20, 50, 780, 88);
            Controls.Add(tip);

            _list = new ListBox();
            _list.SetBounds(20, 168, 620, 256);
            _list.BackColor = Theme.Card;
            _list.ForeColor = Theme.Text;
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.AllowDrop = true;
            _list.DragEnter += OnDragEnter;
            _list.DragDrop += OnDragDrop;
            Controls.Add(_list);

            _droptip = new Label();
            _droptip.Text = Lang.T("把文件或文件夹拖到这里");
            _droptip.ForeColor = Theme.TextDim;
            _droptip.BackColor = Theme.Bg;
            _droptip.SetBounds(20, 142, 620, 22);
            Controls.Add(_droptip);

            _btnFile = MakeBtn(Lang.T("添加文件"), 652, 168, Theme.CardSoft, Theme.Text);
            _btnFile.Click += delegate { AddFiles(); };
            _btnDir = MakeBtn(Lang.T("添加文件夹"), 652, 210, Theme.CardSoft, Theme.Text);
            _btnDir.Click += delegate { AddFolder(); };
            _btnDel = MakeBtn(Lang.T("移除选中"), 652, 252, Theme.CardSoft, Theme.Text);
            _btnDel.Click += delegate { RemoveSelected(); };
            _btnClear = MakeBtn(Lang.T("清空列表"), 652, 294, Theme.CardSoft, Theme.Text);
            _btnClear.Click += delegate { _list.Items.Clear(); _status.Text = Lang.T("等待添加文件"); };

            Label pl = new Label();
            pl.Text = Lang.T("覆写遍数");
            pl.ForeColor = Theme.TextDim;
            pl.SetBounds(652, 344, 120, 20);
            Controls.Add(pl);

            _passes = new ComboBox();
            _passes.DropDownStyle = ComboBoxStyle.DropDownList;
            _passes.SetBounds(652, 366, 140, 26);
            _passes.BackColor = Theme.Card;
            _passes.ForeColor = Theme.Text;
            _passes.Items.Add(Lang.T("1 遍（随机数据）"));
            _passes.Items.Add(Lang.T("3 遍（更慢，机械盘更彻底）"));
            _passes.SelectedIndex = 0;
            Controls.Add(_passes);

            _btnGo = MakeBtn(Lang.T("开始粉碎"), 20, 436, Theme.Danger, Theme.AccentFg);
            _btnGo.SetBounds(20, 436, 160, 38);
            _btnGo.Font = Theme.F(10.5f, FontStyle.Bold);
            _btnGo.Click += delegate { Go(); };

            _barHost = new Panel();
            _barHost.SetBounds(192, 452, 608, 6);
            _barHost.BackColor = Theme.CardSoft;
            Controls.Add(_barHost);

            _barFill = new Panel();
            _barFill.SetBounds(0, 0, 150, 6);
            _barFill.BackColor = Theme.Accent;
            _barFill.Visible = false;
            _barHost.Controls.Add(_barFill);

            _anim = new System.Windows.Forms.Timer();
            _anim.Interval = 24;
            _anim.Tick += delegate
            {
                int max = _barHost.Width - _barFill.Width;
                _pos += _dir * 9;
                if (_pos >= max) { _pos = max; _dir = -1; }
                if (_pos <= 0) { _pos = 0; _dir = 1; }
                _barFill.Left = _pos;
            };

            _status = new Label();
            _status.Text = Lang.T("等待添加文件");
            _status.ForeColor = Theme.TextDim;
            _status.SetBounds(20, 482, 780, 22);
            Controls.Add(_status);

            _out = new TextBox();
            _out.SetBounds(20, 508, 780, 112);
            _out.Multiline = true;
            _out.ReadOnly = true;
            _out.ScrollBars = ScrollBars.Vertical;
            _out.BackColor = Theme.Card;
            _out.ForeColor = Theme.Text;
            _out.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(_out);
        }

        private Button MakeBtn(string text, int x, int y, Color back, Color fore)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, y, 140, 34);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Theme.Border;
            b.BackColor = back;
            b.ForeColor = fore;
            b.Cursor = Cursors.Hand;
            Controls.Add(b);
            return b;
        }

        private void OnDragEnter(object s, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            else e.Effect = DragDropEffects.None;
        }

        private void OnDragDrop(object s, DragEventArgs e)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;
            AddPaths(files);
        }

        private void AddPaths(string[] paths)
        {
            int added = 0;
            for (int i = 0; i < paths.Length; i++)
            {
                string p = paths[i];
                if (string.IsNullOrEmpty(p)) continue;
                string why;
                if (Shred.Forbidden(p, out why))
                {
                    MessageBox.Show(this, why + Environment.NewLine + p, Lang.T("不能粉碎"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    continue;
                }
                if (!_list.Items.Contains(p)) { _list.Items.Add(p); added++; }
            }
            _status.Text = Lang.T("待处理 ") + _list.Items.Count + Lang.T(" 项");
            if (added == 0 && _list.Items.Count > 0) _status.Text = Lang.T("这些已经在列表里了");
        }

        private void AddFiles()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Multiselect = true;
                d.Title = Lang.T("选择要粉碎的文件");
                if (d.ShowDialog(this) == DialogResult.OK) AddPaths(d.FileNames);
            }
        }

        private void AddFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = Lang.T("选择要粉碎的文件夹（会连同里面的内容一起处理）");
                if (d.ShowDialog(this) == DialogResult.OK) AddPaths(new string[] { d.SelectedPath });
            }
        }

        private void RemoveSelected()
        {
            List<object> del = new List<object>();
            foreach (object o in _list.SelectedItems) del.Add(o);
            for (int i = 0; i < del.Count; i++) _list.Items.Remove(del[i]);
            _status.Text = Lang.T("待处理 ") + _list.Items.Count + Lang.T(" 项");
        }

        private void Go()
        {
            if (_busy) return;
            if (_list.Items.Count == 0)
            {
                MessageBox.Show(this, Lang.T("先把要粉碎的文件或文件夹拖进来"), Lang.T("列表是空的"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this,
                Lang.T("粉碎会覆写内容并直接删除，不进回收站，无法撤销。确定继续？") + Environment.NewLine +
                Lang.T("固态盘上不保证原物理块被覆盖，这一点软件做不到。"),
                Lang.T("确认粉碎"), MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

            List<string> targets = new List<string>();
            foreach (object o in _list.Items) targets.Add(o.ToString());
            int passes = _passes.SelectedIndex == 1 ? 3 : 1;

            _busy = true;
            _btnGo.Enabled = false;
            _btnFile.Enabled = false;
            _btnDir.Enabled = false;
            _passes.Enabled = false;
            _barFill.Visible = true;
            _pos = 0;
            _dir = 1;
            _barFill.Left = 0;
            _anim.Start();
            _out.Text = "";
            _status.Text = Lang.T("正在粉碎...");

            Thread t = new Thread(delegate ()
            {
                Shred.ShredResult r = null;
                string err = null;
                try
                {
                    r = Shred.Run(targets, passes, delegate (long bytes, string name)
                    {
                        try
                        {
                            BeginInvoke((Action)delegate
                            {
                                _status.Text = Lang.T("正在处理：") + name + "  " + Shred.Bytes(bytes);
                            });
                        }
                        catch (Exception) { }
                    });
                }
                catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((Action)delegate { Finish(r, err); });
                }
                catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void Finish(Shred.ShredResult r, string err)
        {
            _busy = false;
            _btnGo.Enabled = true;
            _btnFile.Enabled = true;
            _btnDir.Enabled = true;
            _passes.Enabled = true;
            _anim.Stop();
            _barFill.Visible = false;

            if (err != null || r == null)
            {
                _status.Text = Lang.T("粉碎过程出错");
                _out.Text = err == null ? Lang.T("没有结果") : err;
                MessageBox.Show(this, err, Lang.T("粉碎失败"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Lang.T("已粉碎文件 ") + r.Files + Lang.T(" 个、目录 ") + r.Dirs + Lang.T(" 个，共 ") + Shred.Bytes(r.Bytes));
            if (r.Failed.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(Lang.T("没处理掉的 ") + r.Failed.Count + Lang.T(" 项："));
                for (int i = 0; i < r.Failed.Count && i < 30; i++) sb.AppendLine("  " + r.Failed[i]);
                if (r.Failed.Count > 30) sb.AppendLine("  ...");
                sb.AppendLine();
                sb.AppendLine(Lang.T("占用者：") + string.Join("、", r.Failed.Count > 0 ? Shred.Holders(LastFailedPath(r), 4).ToArray() : new string[0]));
            }
            if (r.Notes.Count > 0)
            {
                sb.AppendLine();
                for (int i = 0; i < r.Notes.Count && i < 10; i++) sb.AppendLine(r.Notes[i]);
            }
            _out.Text = sb.ToString();
            _status.Text = r.Failed.Count == 0 ? Lang.T("全部处理完成") : Lang.T("部分文件没能删除，原因见下方");
            _list.Items.Clear();
        }

        private string LastFailedPath(Shred.ShredResult r)
        {
            if (r.Failed.Count == 0) return "";
            string s = r.Failed[0];
            int cut = s.IndexOf(" · ", StringComparison.Ordinal);
            return cut > 0 ? s.Substring(0, cut) : s;
        }
    }
}