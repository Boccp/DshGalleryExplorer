// 重命名 / 新建文件夹 / 重命名快捷路径 通用输入对话框（支持高分屏 DPI 缩放）。
using System;
using System.Drawing;
using System.Windows.Forms;

namespace DshGalleryExplorer
{
    internal sealed class RenameDialog : Form
    {
        private readonly float _dpiScale;
        private readonly TextBox _box;
        public string NewName { get { return _box.Text.Trim(); } }

        private int S(int v) { return (int)Math.Round(v * _dpiScale); }

        public RenameDialog(string currentName)
        {
            using (Graphics g = CreateGraphics()) { _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f); }

            Text = "重命名";
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(440), S(134));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(20, 23, 31);
            ForeColor = Color.FromArgb(236, 240, 246);

            int padX = S(18);
            Label lbl = new Label
            {
                Text = "新名称",
                Location = new Point(padX, S(16)),
                AutoSize = true,
                ForeColor = Color.FromArgb(180, 190, 206),
                Font = new Font("Microsoft YaHei UI", 9.2f)
            };

            _box = new TextBox
            {
                Text = currentName ?? "",
                Location = new Point(padX, S(40)),
                Width = S(404),
                Font = new Font("Microsoft YaHei UI", 10.2f),
                BackColor = Color.FromArgb(13, 16, 22),
                ForeColor = Color.FromArgb(241, 245, 249),
                BorderStyle = BorderStyle.FixedSingle
            };
            string initial = currentName ?? "";
            int dot = initial.LastIndexOf('.');
            if (dot > 0)
            {
                _box.SelectionStart = 0;
                _box.SelectionLength = dot;
            }
            else
            {
                _box.SelectAll();
            }

            Button btnOk = PathEditorDialog.BuildDialogButton("确定", new Point(padX + S(228), S(84)), new Size(S(84), S(32)), true);
            btnOk.DialogResult = DialogResult.OK;

            Button btnCancel = PathEditorDialog.BuildDialogButton("取消", new Point(padX + S(320), S(84)), new Size(S(84), S(32)), false);
            btnCancel.DialogResult = DialogResult.Cancel;

            AcceptButton = btnOk;
            CancelButton = btnCancel;
            Controls.AddRange(new Control[] { lbl, _box, btnOk, btnCancel });
        }
    }
}
