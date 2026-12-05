// 快捷路径 / 归档库路径编辑对话框（支持高分屏 DPI 缩放与暗色悬停态）。
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace DshGalleryExplorer
{
    internal sealed class PathEditorDialog : Form
    {
        private readonly float _dpiScale;
        private readonly TextBox _labelBox;
        private readonly TextBox _pathBox;
        public string EditedLabel { get { return _labelBox != null ? _labelBox.Text.Trim() : ""; } }
        public string EditedPath { get { return _pathBox != null ? _pathBox.Text.Trim() : ""; } }

        private int S(int v) { return (int)Math.Round(v * _dpiScale); }

        public PathEditorDialog(string title, string currentLabel, string currentPath, bool showLabelField)
        {
            using (Graphics g = CreateGraphics()) { _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f); }

            Text = title;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(536), showLabelField ? S(198) : S(136));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(20, 23, 31);
            ForeColor = Color.FromArgb(236, 240, 246);

            int padX = S(18);
            int y = S(16);
            if (showLabelField)
            {
                Label lblName = new Label
                {
                    Text = "名称",
                    Location = new Point(padX, y),
                    AutoSize = true,
                    ForeColor = Color.FromArgb(180, 190, 206),
                    Font = new Font("Microsoft YaHei UI", 9.2f)
                };
                _labelBox = new TextBox
                {
                    Text = currentLabel ?? "",
                    Location = new Point(padX, y + S(24)),
                    Width = S(500),
                    Font = new Font("Microsoft YaHei UI", 10f),
                    BackColor = Color.FromArgb(13, 16, 22),
                    ForeColor = Color.FromArgb(241, 245, 249),
                    BorderStyle = BorderStyle.FixedSingle
                };
                Controls.Add(lblName);
                Controls.Add(_labelBox);
                y += S(62);
            }

            Label lblPath = new Label
            {
                Text = "文件夹路径",
                Location = new Point(padX, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(180, 190, 206),
                Font = new Font("Microsoft YaHei UI", 9.2f)
            };
            _pathBox = new TextBox
            {
                Text = currentPath ?? "",
                Location = new Point(padX, y + S(24)),
                Width = S(408),
                Font = new Font("Microsoft YaHei UI", 10f),
                BackColor = Color.FromArgb(13, 16, 22),
                ForeColor = Color.FromArgb(241, 245, 249),
                BorderStyle = BorderStyle.FixedSingle
            };

            Button btnBrowse = BuildDialogButton("浏览...", new Point(padX + S(416), y + S(22)), new Size(S(84), S(28)), false);
            btnBrowse.Click += (s, e) =>
            {
                using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                {
                    fbd.Description = title;
                    if (!string.IsNullOrEmpty(_pathBox.Text) && Directory.Exists(_pathBox.Text))
                        fbd.SelectedPath = _pathBox.Text;
                    if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                    {
                        _pathBox.Text = fbd.SelectedPath;
                    }
                }
            };

            Button btnOk = BuildDialogButton("保存", new Point(padX + S(324), y + S(66)), new Size(S(84), S(32)), true);
            btnOk.DialogResult = DialogResult.OK;

            Button btnCancel = BuildDialogButton("取消", new Point(padX + S(416), y + S(66)), new Size(S(84), S(32)), false);
            btnCancel.DialogResult = DialogResult.Cancel;

            AcceptButton = btnOk;
            CancelButton = btnCancel;
            Controls.AddRange(new Control[] { lblPath, _pathBox, btnBrowse, btnOk, btnCancel });
        }

        internal static Button BuildDialogButton(string text, Point loc, Size sz, bool primary)
        {
            Button b = new Button
            {
                Text = text,
                Location = loc,
                Size = sz,
                FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Color.FromArgb(14, 165, 233) : Color.FromArgb(32, 38, 50),
                ForeColor = primary ? Color.FromArgb(10, 16, 24) : Color.FromArgb(232, 236, 244),
                Font = new Font("Microsoft YaHei UI", 9.2f, primary ? FontStyle.Bold : FontStyle.Regular),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = primary ? Color.FromArgb(56, 189, 248) : Color.FromArgb(54, 64, 82);
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(56, 189, 248) : Color.FromArgb(44, 52, 68);
            b.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(2, 132, 199) : Color.FromArgb(25, 30, 40);
            return b;
        }
    }
}
