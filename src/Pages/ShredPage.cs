using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using AGCleaner.Core;

namespace AGCleaner
{
    /// <summary>
    /// 文件粉碎：把删不掉的文件、目录拖进来，覆写内容后直接删除，不进回收站。
    /// </summary>
    public class ShredPage : PageBase
    {
        private ListBox _list;
        private List<Chip> _passChips = new List<Chip>();
        private int _passIndex = 0;
        private Label _passLabel;
        private Btn _btnGo;
        private Btn _btnFile;
        private Btn _btnDir;
        private Btn _btnDel;
        private Btn _btnClear;
        private Label _droptip;
        private Panel _barHost;
        private Panel _barFill;
        private System.Windows.Forms.Timer _anim;
        private int _pos;
        private int _dir = 1;
        private Label _status;
        private Card _logCard;
        private TextBox _out;
        private bool _busy;

        public override string PageTitle { get { return Lang.T("文件粉碎"); } }
        public override string PageSubtitle { get { return Lang.T("删不掉的文件和目录拖进来，先覆写内容再删除；普通删除只摘掉文件名，粉碎会把内容整段盖掉再释放"); } }

        public ShredPage()
        {
            AllowDrop = true;
            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;

            _btnFile = new Btn();
            _btnFile.Kind = ButtonKind.Subtle;
            _btnFile.Text = Lang.T("添加文件");
            _btnFile.Size = new Size(120, 32);
            _btnFile.Click += delegate { AddFiles(); };
            Controls.Add(_btnFile);

            _btnDir = new Btn();
            _btnDir.Kind = ButtonKind.Subtle;
            _btnDir.Text = Lang.T("添加文件夹");
            _btnDir.Size = new Size(120, 32);
            _btnDir.Click += delegate { AddFolder(); };
            Controls.Add(_btnDir);

            _btnDel = new Btn();
            _btnDel.Kind = ButtonKind.Subtle;
            _btnDel.Text = Lang.T("移除选中");
            _btnDel.Size = new Size(110, 32);
            _btnDel.Click += delegate { RemoveSelected(); };
            Controls.Add(_btnDel);

            _btnClear = new Btn();
            _btnClear.Kind = ButtonKind.Subtle;
            _btnClear.Text = Lang.T("清空列表");
            _btnClear.Size = new Size(110, 32);
            _btnClear.Click += delegate { _list.Items.Clear(); _status.Text = Lang.T("等待添加文件"); };
            Controls.Add(_btnClear);

            _passLabel = new Label();
            _passLabel.Text = Lang.T("覆写遍数");
            _passLabel.ForeColor = Theme.TextDim;
            _passLabel.BackColor = Theme.Bg;
            Controls.Add(_passLabel);

            MakePassChip(Lang.T("1 遍"), 0);
            MakePassChip(Lang.T("3 遍"), 1);

            _droptip = new Label();
            _droptip.Text = Lang.T("把文件或文件夹拖到这里");
            _droptip.ForeColor = Theme.TextDim;
            _droptip.BackColor = Theme.Bg;
            Controls.Add(_droptip);

            _list = new ListBox();
            _list.BackColor = Theme.Card;
            _list.ForeColor = Theme.Text;
            _list.BorderStyle = BorderStyle.None;
            _list.AllowDrop = true;
            _list.DragEnter += OnDragEnter;
            _list.DragDrop += OnDragDrop;
            Controls.Add(_list);

            _btnGo = new Btn();
            _btnGo.Kind = ButtonKind.Danger;
            _btnGo.Text = Lang.T("开始粉碎");
            _btnGo.Size = new Size(160, 38);
            _btnGo.Click += delegate { Go(); };
            Controls.Add(_btnGo);

            _barHost = new Panel();
            _barHost.BackColor = Theme.CardSoft;
            Controls.Add(_barHost);

            _barFill = new Panel();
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
            _status.BackColor = Theme.Bg;
            Controls.Add(_status);

            _logCard = new Card();
            Controls.Add(_logCard);

            _out = new TextBox();
            _out.Multiline = true;
            _out.ReadOnly = true;
            _out.ScrollBars = ScrollBars.Vertical;
            _out.BorderStyle = BorderStyle.None;
            _out.BackColor = Theme.CardSoft;
            _out.ForeColor = Theme.TextDim;
            _out.Font = Theme.Mono(8.5f);
            _logCard.Controls.Add(_out);

            LayoutChildren();
        }

        public void LayoutChildren()
        {
            int w = Width;
            int y = HeaderH + Theme.X(2);
            _btnFile.SetBounds(0, y, Theme.X(120), Theme.X(32));
            _btnDir.SetBounds(Theme.X(128), y, Theme.X(120), Theme.X(32));
            _btnDel.SetBounds(Theme.X(256), y, Theme.X(110), Theme.X(32));
            _btnClear.SetBounds(Theme.X(374), y, Theme.X(110), Theme.X(32));
            _passLabel.SetBounds(Theme.X(500), y + Theme.X(7), Theme.X(70), Theme.X(22));
            int cx = Theme.X(576);
            for (int i = 0; i < _passChips.Count; i++)
            {
                Graphics g = CreateGraphics();
                int cw = _passChips[i].FitWidth(g);
                g.Dispose();
                _passChips[i].SetBounds(cx, y, cw, Theme.X(28));
                cx += cw + Theme.X(8);
            }

            _droptip.SetBounds(0, y + Theme.X(38), w, Theme.X(22));

            int logH = Theme.X(120);
            int logY = Height - logH - 4;
            int actionY = logY - Theme.X(48);
            int listTop = y + Theme.X(64);
            _list.SetBounds(0, listTop, w, actionY - listTop - Theme.X(12));

            _btnGo.SetBounds(0, actionY, Theme.X(160), Theme.X(38));
            _barHost.SetBounds(Theme.X(176), actionY + Theme.X(16), w - Theme.X(176), Theme.X(6));
            _status.SetBounds(Theme.X(176), actionY + Theme.X(26), w - Theme.X(176), Theme.X(20));

            _logCard.SetBounds(0, logY, w, logH);
            _out.SetBounds(Theme.X(18), Theme.X(16), w - Theme.X(36), logH - Theme.X(28));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        private void MakePassChip(string text, int index)
        {
            Chip chip = new Chip();
            chip.Text = text;
            chip.Active = index == _passIndex;
            chip.Click += delegate
            {
                _passIndex = index;
                for (int i = 0; i < _passChips.Count; i++)
                {
                    _passChips[i].Active = i == index;
                    _passChips[i].Invalidate();
                }
            };
            Controls.Add(chip);
            _passChips.Add(chip);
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
                    MessageBox.Show(FindForm(), why + Environment.NewLine + p, Lang.T("不能粉碎"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                if (d.ShowDialog(FindForm()) == DialogResult.OK) AddPaths(d.FileNames);
            }
        }

        private void AddFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = Lang.T("选择要粉碎的文件夹（会连同里面的内容一起处理）");
                if (d.ShowDialog(FindForm()) == DialogResult.OK) AddPaths(new string[] { d.SelectedPath });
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
                MessageBox.Show(FindForm(), Lang.T("先把要粉碎的文件或文件夹拖进来"), Lang.T("列表是空的"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(FindForm(),
                Lang.T("粉碎会覆写内容并直接删除，不进回收站，无法撤销。确定继续？") + Environment.NewLine +
                Lang.T("固态盘上不保证原物理块被覆盖，这一点软件做不到。"),
                Lang.T("确认粉碎"), MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

            List<string> targets = new List<string>();
            foreach (object o in _list.Items) targets.Add(o.ToString());
            int passes = _passIndex == 1 ? 3 : 1;

            _busy = true;
            _btnGo.Enabled = false;
            _btnFile.Enabled = false;
            _btnDir.Enabled = false;
            for (int i = 0; i < _passChips.Count; i++) _passChips[i].Enabled = false;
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
            for (int i = 0; i < _passChips.Count; i++) _passChips[i].Enabled = true;
            _anim.Stop();
            _barFill.Visible = false;

            if (err != null || r == null)
            {
                _status.Text = Lang.T("粉碎过程出错");
                _out.Text = err == null ? Lang.T("没有结果") : err;
                MessageBox.Show(FindForm(), err, Lang.T("粉碎失败"), MessageBoxButtons.OK, MessageBoxIcon.Error);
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
