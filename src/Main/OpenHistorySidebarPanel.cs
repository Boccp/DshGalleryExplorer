// 左下角三组轻量可展开快捷记忆面板（纯自绘暗色圆角、6px 细滚动条、多组按需展开、悬停完整路径提示、右键管理菜单）：
// 组 0：打开过文件的目录（仅统计打开过文件的目录，不重复，点击进目录并定位最近打开的文件）
// 组 1：历史打开文件（去重快捷清单，点击跳转定位到文件位置）
// 组 2：历史打开记录（文件 300 条 + 文件夹 100 条统一时间轴清单，显示精确打开时间）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace DshGalleryExplorer
{
    internal sealed class OpenHistorySidebarPanel : Control
    {
        private sealed class SectionView
        {
            public string Title;
            public string EmptyText;
            public string HeaderHint;
            public bool Expanded;
            public List<OpenHistoryEntry> Items = new List<OpenHistoryEntry>();
            public int ScrollOffset;
            public int MaxScroll;
            public Rectangle HeaderBounds;
            public Rectangle ListBounds;
            public Rectangle ScrollThumbBounds;
        }

        private readonly OpenHistoryStore _store;
        private readonly float _dpiScale;
        private readonly SectionView[] _sections;
        private readonly ToolTip _toolTip;
        private readonly ContextMenuStrip _menu;

        private int _hoverHeaderIdx = -1;
        private int _hoverSectionIdx = -1;
        private int _hoverItemIdx = -1;
        private string _lastTooltipText = "";

        private int _dragScrollSection = -1;
        private int _dragStartY = 0;
        private int _dragStartScroll = 0;

        private Font _headerFont;
        private Font _countFont;
        private Font _itemTitleFont;
        private Font _itemSubFont;
        private Font _timeFont;

        public event Action<int, OpenHistoryEntry> EntryLocateRequested;
        public event Action<int, OpenHistoryEntry> EntryDirectOpenRequested;

        private int S(int v) { return (int)Math.Round(v * _dpiScale); }

        public OpenHistorySidebarPanel(OpenHistoryStore store, float dpiScale)
        {
            _store = store;
            _dpiScale = Math.Max(1.0f, dpiScale);

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);
            DoubleBuffered = true;
            BackColor = Color.FromArgb(22, 24, 32);
            ForeColor = Color.FromArgb(226, 232, 240);
            TabStop = false;

            _headerFont = new Font("Microsoft YaHei UI", 8.9f, FontStyle.Bold);
            _countFont = new Font("Consolas", 8.4f, FontStyle.Bold);
            _itemTitleFont = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Regular);
            _itemSubFont = new Font("Microsoft YaHei UI", 7.8f, FontStyle.Regular);
            _timeFont = new Font("Consolas", 7.8f, FontStyle.Regular);

            _sections = new SectionView[]
            {
                new SectionView
                {
                    Title = "打开过文件的文件夹",
                    EmptyText = "还没有打开过文件",
                    HeaderHint = "仅统计打开过文件的文件夹（不重复），单击定位文件，双击直接打开"
                },
                new SectionView
                {
                    Title = "历史打开过的文件",
                    EmptyText = "还没有打开过文件",
                    HeaderHint = "软件内打开过的文件（不重复），单击跳转定位到文件位置，双击直接打开"
                },
                new SectionView
                {
                    Title = "历史打开记录",
                    EmptyText = "暂无打开记录",
                    HeaderHint = "统一时间轴清单（文件记录 300 条 + 文件夹记录 100 条）"
                }
            };

            _toolTip = new ToolTip
            {
                InitialDelay = 320,
                ReshowDelay = 120,
                AutoPopDelay = 12000,
                ShowAlways = true
            };

            _menu = new ContextMenuStrip
            {
                Font = new Font("Microsoft YaHei UI", 9.2f),
                BackColor = Color.FromArgb(24, 28, 36),
                ForeColor = Color.FromArgb(234, 238, 245),
                ShowImageMargin = false,
                Renderer = new ToolStripProfessionalRenderer(new DarkMenuColorTable())
            };

            if (_store != null)
            {
                _store.Changed += OnStoreChanged;
            }
            ReloadSnapshots();
        }

        private void OnStoreChanged()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(ReloadSnapshots)); } catch { }
                return;
            }
            ReloadSnapshots();
        }

        public void ReloadSnapshots()
        {
            if (_store != null)
            {
                _sections[0].Items = _store.GetFileFoldersSnapshot();
                _sections[1].Items = _store.GetRecentFilesSnapshot();
                _sections[2].Items = _store.GetMergedTimelineSnapshot();
            }
            RecalculateHeightAndBounds();
            Invalidate();
        }

        public void NotifyParentResized()
        {
            RecalculateHeightAndBounds();
            Invalidate();
        }

        public void SetSectionExpanded(int sectionIndex, bool expanded)
        {
            if (sectionIndex < 0 || sectionIndex >= _sections.Length) return;
            if (_sections[sectionIndex].Expanded != expanded)
            {
                _sections[sectionIndex].Expanded = expanded;
                RecalculateHeightAndBounds();
                Invalidate();
            }
        }

        public bool IsSectionExpanded(int sectionIndex)
        {
            if (sectionIndex < 0 || sectionIndex >= _sections.Length) return false;
            return _sections[sectionIndex].Expanded;
        }

        private void RecalculateHeightAndBounds()
        {
            int headerH = S(30);
            int rowH = S(38);
            int gap = S(3);
            int topDividerSpace = S(8);

            int expandedCount = 0;
            for (int i = 0; i < _sections.Length; i++)
            {
                if (_sections[i].Expanded) expandedCount++;
            }

            int baseChromeH = topDividerSpace + _sections.Length * headerH + (_sections.Length - 1) * gap + S(2);
            int parentH = (Parent != null && Parent.ClientSize.Height > 0) ? Parent.ClientSize.Height : S(780);
            // 始终为上方「快捷路径 + 四色筛选」保留至少 S(180) 高度
            int maxTotalH = Math.Max(baseChromeH + S(80), parentH - S(180));
            int availForLists = Math.Max(S(72), maxTotalH - baseChromeH - expandedCount * S(4));

            int perListCap = expandedCount <= 1
                ? Math.Min(S(246), availForLists)
                : (expandedCount == 2 ? Math.Min(S(168), availForLists / 2) : Math.Min(S(126), availForLists / 3));
            perListCap = Math.Max(S(48), perListCap);

            int[] listHeights = new int[_sections.Length];
            int totalH = topDividerSpace;

            for (int i = 0; i < _sections.Length; i++)
            {
                SectionView sec = _sections[i];
                totalH += headerH;
                if (sec.Expanded)
                {
                    int contentH = sec.Items.Count == 0 ? S(40) : (sec.Items.Count * rowH + S(6));
                    int lh = Math.Min(perListCap, Math.Max(S(40), contentH));
                    listHeights[i] = lh;
                    totalH += S(2) + lh;
                }
                if (i + 1 < _sections.Length) totalH += gap;
            }
            totalH += S(2);

            if (Height != totalH)
            {
                Height = totalH;
            }

            int w = Math.Max(S(120), ClientSize.Width);
            int y = topDividerSpace;
            for (int i = 0; i < _sections.Length; i++)
            {
                SectionView sec = _sections[i];
                sec.HeaderBounds = new Rectangle(0, y, w, headerH);
                y += headerH;

                if (sec.Expanded)
                {
                    y += S(2);
                    int lh = listHeights[i];
                    sec.ListBounds = new Rectangle(0, y, w, lh);
                    int innerH = Math.Max(1, lh - S(6));
                    int totalRowsH = sec.Items.Count * rowH;
                    sec.MaxScroll = Math.Max(0, totalRowsH - innerH);
                    if (sec.ScrollOffset > sec.MaxScroll) sec.ScrollOffset = sec.MaxScroll;
                    if (sec.ScrollOffset < 0) sec.ScrollOffset = 0;

                    if (sec.MaxScroll > 0 && totalRowsH > 0)
                    {
                        float ratio = (float)innerH / totalRowsH;
                        int thumbH = Math.Max(S(22), (int)Math.Round(innerH * ratio));
                        int trackH = Math.Max(1, innerH - thumbH);
                        int thumbY = sec.ListBounds.Top + S(3) + (int)Math.Round((float)sec.ScrollOffset / sec.MaxScroll * trackH);
                        sec.ScrollThumbBounds = new Rectangle(sec.ListBounds.Right - S(8), thumbY, S(5), thumbH);
                    }
                    else
                    {
                        sec.ScrollThumbBounds = Rectangle.Empty;
                    }
                    y += lh;
                }
                else
                {
                    sec.ListBounds = Rectangle.Empty;
                    sec.ScrollThumbBounds = Rectangle.Empty;
                    sec.MaxScroll = 0;
                }

                if (i + 1 < _sections.Length) y += gap;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RecalculateHeightAndBounds();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // 顶部分隔细线（与上方快捷路径列表自然分区）
            using (Pen topSep = new Pen(Color.FromArgb(40, 46, 60), 1f))
            {
                g.DrawLine(topSep, S(4), S(3), ClientSize.Width - S(4), S(3));
            }

            for (int i = 0; i < _sections.Length; i++)
            {
                DrawSectionHeader(g, i, _sections[i]);
                if (_sections[i].Expanded && !_sections[i].ListBounds.IsEmpty)
                {
                    DrawSectionList(g, i, _sections[i]);
                }
            }
        }

        private void DrawSectionHeader(Graphics g, int idx, SectionView sec)
        {
            Rectangle hr = sec.HeaderBounds;
            if (hr.Width <= 4 || hr.Height <= 4) return;

            bool isHov = (_hoverHeaderIdx == idx);
            Color bg = sec.Expanded
                ? (isHov ? Color.FromArgb(36, 44, 58) : Color.FromArgb(31, 38, 50))
                : (isHov ? Color.FromArgb(29, 34, 45) : Color.FromArgb(25, 29, 38));
            Color border = sec.Expanded ? Color.FromArgb(52, 64, 84) : Color.FromArgb(38, 44, 56);

            Rectangle box = new Rectangle(hr.X + 1, hr.Y + 1, hr.Width - 2, hr.Height - 2);
            using (GraphicsPath gp = MakeRoundRect(box, S(5)))
            using (SolidBrush bFill = new SolidBrush(bg))
            using (Pen bPen = new Pen(border, 1f))
            {
                g.FillPath(bFill, gp);
                g.DrawPath(bPen, gp);
            }

            // 展开/收起三角箭头（矢量绘制，避免字体缺字）
            int cx = box.X + S(11);
            int cy = box.Y + box.Height / 2;
            Color chevColor = sec.Expanded ? Color.FromArgb(56, 189, 248) : Color.FromArgb(156, 168, 188);
            using (SolidBrush cb = new SolidBrush(chevColor))
            {
                PointF[] tri = sec.Expanded
                    ? new PointF[]
                    {
                        new PointF(cx - S(4), cy - S(2)),
                        new PointF(cx + S(4), cy - S(2)),
                        new PointF(cx, cy + S(3))
                    }
                    : new PointF[]
                    {
                        new PointF(cx - S(2), cy - S(4)),
                        new PointF(cx - S(2), cy + S(4)),
                        new PointF(cx + S(3), cy)
                    };
                g.FillPolygon(cb, tri);
            }

            // 右侧等宽计数胶囊
            string cntText = sec.Items.Count.ToString();
            Size cntSz = TextRenderer.MeasureText(cntText, _countFont);
            int pillW = Math.Max(S(24), cntSz.Width + S(8));
            int pillH = S(18);
            Rectangle pillRect = new Rectangle(box.Right - pillW - S(7), box.Y + (box.Height - pillH) / 2, pillW, pillH);
            using (GraphicsPath pgp = MakeRoundRect(pillRect, S(4)))
            using (SolidBrush pFill = new SolidBrush(Color.FromArgb(18, 22, 30)))
            using (Pen pPen = new Pen(Color.FromArgb(44, 52, 68), 1f))
            {
                g.FillPath(pFill, pgp);
                g.DrawPath(pPen, pgp);
            }
            TextRenderer.DrawText(
                g,
                cntText,
                _countFont,
                pillRect,
                sec.Items.Count > 0 ? Color.FromArgb(188, 202, 222) : Color.FromArgb(110, 122, 142),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // 组标题
            Rectangle titleRect = new Rectangle(box.X + S(21), box.Y, Math.Max(10, pillRect.Left - (box.X + S(25))), box.Height);
            TextRenderer.DrawText(
                g,
                sec.Title,
                _headerFont,
                titleRect,
                sec.Expanded ? Color.FromArgb(241, 245, 249) : Color.FromArgb(204, 214, 228),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void DrawSectionList(Graphics g, int secIdx, SectionView sec)
        {
            Rectangle lb = sec.ListBounds;
            Rectangle outer = new Rectangle(lb.X + 1, lb.Y, lb.Width - 2, lb.Height - 1);
            using (GraphicsPath gp = MakeRoundRect(outer, S(6)))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(15, 18, 25)))
            using (Pen pen = new Pen(Color.FromArgb(36, 43, 56), 1f))
            {
                g.FillPath(bg, gp);
                g.DrawPath(pen, gp);
            }

            Rectangle clipRect = new Rectangle(outer.X + S(2), outer.Y + S(3), outer.Width - S(4), Math.Max(1, outer.Height - S(6)));
            if (sec.Items.Count == 0)
            {
                TextRenderer.DrawText(
                    g,
                    sec.EmptyText,
                    _itemSubFont,
                    clipRect,
                    Color.FromArgb(112, 124, 144),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }

            Region prevClip = g.Clip;
            g.SetClip(clipRect);
            try
            {
                int rowH = S(38);
                int firstIdx = Math.Max(0, sec.ScrollOffset / rowH);
                int lastIdx = Math.Min(sec.Items.Count - 1, (sec.ScrollOffset + clipRect.Height) / rowH + 1);
                int rightReserve = sec.MaxScroll > 0 ? S(10) : S(3);

                for (int i = firstIdx; i <= lastIdx; i++)
                {
                    OpenHistoryEntry item = sec.Items[i];
                    int rowY = clipRect.Top + i * rowH - sec.ScrollOffset;
                    Rectangle rowRect = new Rectangle(clipRect.X + S(1), rowY, Math.Max(10, clipRect.Width - rightReserve), rowH - S(1));

                    bool isHov = (_hoverSectionIdx == secIdx && _hoverItemIdx == i);
                    if (isHov)
                    {
                        // 同心圆角：外容器 R=6, 内缩 3px -> 行胶囊 R=4
                        using (GraphicsPath rgp = MakeRoundRect(rowRect, S(4)))
                        using (SolidBrush hFill = new SolidBrush(Color.FromArgb(29, 36, 49)))
                        {
                            g.FillPath(hFill, rgp);
                        }
                    }

                    // 左侧文件/目录微图标
                    int iconX = rowRect.X + S(6);
                    int iconY = rowRect.Y + S(6);
                    DrawEntryMicroIcon(g, item, iconX, iconY);

                    // 第一行右侧紧凑等宽时间（第 3 组时间轴必显；第 1/2 组悬停或宽裕时也显示短时间）
                    string timeStr = item.FormatCompactLocalTime();
                    int timeW = 0;
                    if (secIdx == 2 && !string.IsNullOrEmpty(timeStr))
                    {
                        Size tSz = TextRenderer.MeasureText(timeStr, _timeFont);
                        timeW = tSz.Width + S(2);
                        Rectangle timeRect = new Rectangle(rowRect.Right - timeW - S(4), rowRect.Y + S(3), timeW, S(16));
                        TextRenderer.DrawText(
                            g,
                            timeStr,
                            _timeFont,
                            timeRect,
                            Color.FromArgb(132, 146, 168),
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }

                    int textLeft = iconX + S(16);
                    int titleAvailW = Math.Max(16, rowRect.Right - textLeft - timeW - S(6));
                    Rectangle line1Rect = new Rectangle(textLeft, rowRect.Y + S(2), titleAvailW, S(17));
                    TextRenderer.DrawText(
                        g,
                        item.DisplayName,
                        _itemTitleFont,
                        line1Rect,
                        isHov ? Color.FromArgb(245, 248, 252) : Color.FromArgb(222, 229, 240),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                    // 第二行辅助定位说明
                    string subLine;
                    if (secIdx == 0)
                    {
                        string lastLeaf = !string.IsNullOrEmpty(item.SecondaryPath) ? Path.GetFileName(item.SecondaryPath) : "";
                        subLine = !string.IsNullOrEmpty(lastLeaf)
                            ? (lastLeaf + "  ·  " + item.ParentDirectoryDisplay)
                            : item.FullPath;
                    }
                    else if (secIdx == 1)
                    {
                        subLine = item.ParentDirectoryDisplay;
                    }
                    else
                    {
                        string kindTag = item.Kind == OpenHistoryKind.Folder ? "文件夹" : "文件";
                        subLine = kindTag + "  ·  " + item.ParentDirectoryDisplay;
                    }

                    Rectangle line2Rect = new Rectangle(textLeft, rowRect.Y + S(19), Math.Max(16, rowRect.Right - textLeft - S(5)), S(16));
                    TextRenderer.DrawText(
                        g,
                        subLine,
                        _itemSubFont,
                        line2Rect,
                        isHov ? Color.FromArgb(156, 170, 192) : Color.FromArgb(118, 130, 150),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
            }
            finally
            {
                g.Clip = prevClip;
            }

            if (!sec.ScrollThumbBounds.IsEmpty)
            {
                bool draggingThis = (_dragScrollSection == secIdx);
                using (GraphicsPath sgp = MakeRoundRect(sec.ScrollThumbBounds, S(2)))
                using (SolidBrush sb = new SolidBrush(draggingThis ? Color.FromArgb(56, 189, 248) : Color.FromArgb(68, 80, 102)))
                {
                    g.FillPath(sb, sgp);
                }
            }
        }

        private void DrawEntryMicroIcon(Graphics g, OpenHistoryEntry item, int x, int y)
        {
            int sz = S(11);
            if (item.Kind == OpenHistoryKind.Folder)
            {
                using (SolidBrush fb = new SolidBrush(Color.FromArgb(232, 178, 66)))
                {
                    g.FillRectangle(fb, x, y + S(1), S(5), S(2));
                    g.FillRectangle(fb, x, y + S(3), sz, S(7));
                }
            }
            else
            {
                bool isVid = VirtualGridCanvas.IsVideoExtension(Path.GetExtension(item.FullPath));
                Color c = isVid ? Color.FromArgb(45, 212, 191) : Color.FromArgb(56, 189, 248);
                using (Pen fp = new Pen(c, 1.2f))
                {
                    g.DrawRectangle(fp, x + S(1), y + S(1), S(8), S(10));
                }
                if (isVid)
                {
                    using (SolidBrush vb = new SolidBrush(c))
                    {
                        PointF[] tri = new PointF[]
                        {
                            new PointF(x + S(3.5f), y + S(3.5f)),
                            new PointF(x + S(3.5f), y + S(8.5f)),
                            new PointF(x + S(7.5f), y + S(6f))
                        };
                        g.FillPolygon(vb, tri);
                    }
                }
            }
        }

        private float S(float v) { return v * _dpiScale; }

        private static GraphicsPath MakeRoundRect(Rectangle r, int radius)
        {
            GraphicsPath gp = new GraphicsPath();
            int d = Math.Max(2, Math.Min(Math.Min(r.Width, r.Height), radius * 2));
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        private bool HitTestPoint(Point pt, out int headerIdx, out int listSecIdx, out int itemIdx, out bool onScrollThumb)
        {
            headerIdx = -1;
            listSecIdx = -1;
            itemIdx = -1;
            onScrollThumb = false;

            for (int i = 0; i < _sections.Length; i++)
            {
                SectionView sec = _sections[i];
                if (sec.HeaderBounds.Contains(pt))
                {
                    headerIdx = i;
                    return true;
                }
                if (sec.Expanded && !sec.ListBounds.IsEmpty && sec.ListBounds.Contains(pt))
                {
                    listSecIdx = i;
                    if (!sec.ScrollThumbBounds.IsEmpty)
                    {
                        Rectangle hitThumb = Rectangle.Inflate(sec.ScrollThumbBounds, S(3), S(2));
                        if (hitThumb.Contains(pt))
                        {
                            onScrollThumb = true;
                            return true;
                        }
                    }
                    int relY = (pt.Y - (sec.ListBounds.Top + S(3))) + sec.ScrollOffset;
                    int rowH = S(38);
                    int idx = relY >= 0 ? (relY / rowH) : -1;
                    if (idx >= 0 && idx < sec.Items.Count)
                    {
                        itemIdx = idx;
                    }
                    return true;
                }
            }
            return false;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (_dragScrollSection >= 0 && _dragScrollSection < _sections.Length)
            {
                SectionView sec = _sections[_dragScrollSection];
                int innerH = Math.Max(1, sec.ListBounds.Height - S(6));
                int thumbH = sec.ScrollThumbBounds.Height;
                int trackH = Math.Max(1, innerH - thumbH);
                int dy = e.Y - _dragStartY;
                sec.ScrollOffset = Math.Max(0, Math.Min(sec.MaxScroll, _dragStartScroll + (int)Math.Round((double)dy / trackH * sec.MaxScroll)));
                RecalculateHeightAndBounds();
                Invalidate();
                return;
            }

            int hHead, hSec, hItem;
            bool onThumb;
            HitTestPoint(e.Location, out hHead, out hSec, out hItem, out onThumb);

            Cursor = (hHead >= 0 || hItem >= 0 || onThumb) ? Cursors.Hand : Cursors.Default;

            if (hHead != _hoverHeaderIdx || hSec != _hoverSectionIdx || hItem != _hoverItemIdx)
            {
                _hoverHeaderIdx = hHead;
                _hoverSectionIdx = hSec;
                _hoverItemIdx = hItem;
                UpdateHoverTooltip(hHead, hSec, hItem);
                Invalidate();
            }
        }

        private void UpdateHoverTooltip(int hHead, int hSec, int hItem)
        {
            string tip = "";
            if (hHead >= 0 && hHead < _sections.Length)
            {
                tip = _sections[hHead].HeaderHint;
            }
            else if (hSec >= 0 && hSec < _sections.Length && hItem >= 0 && hItem < _sections[hSec].Items.Count)
            {
                OpenHistoryEntry it = _sections[hSec].Items[hItem];
                if (hSec == 0 && !string.IsNullOrEmpty(it.SecondaryPath))
                {
                    tip = it.FullPath + "\n最近打开文件：" + Path.GetFileName(it.SecondaryPath) + "\n时间：" + it.FormatFullLocalTime();
                }
                else
                {
                    tip = it.FullPath + "\n打开时间：" + it.FormatFullLocalTime();
                }
            }

            if (!string.Equals(tip, _lastTooltipText, StringComparison.Ordinal))
            {
                _lastTooltipText = tip;
                _toolTip.SetToolTip(this, tip);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverHeaderIdx != -1 || _hoverSectionIdx != -1 || _hoverItemIdx != -1)
            {
                _hoverHeaderIdx = -1;
                _hoverSectionIdx = -1;
                _hoverItemIdx = -1;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();

            int hHead, hSec, hItem;
            bool onThumb;
            HitTestPoint(e.Location, out hHead, out hSec, out hItem, out onThumb);

            if (e.Button == MouseButtons.Left)
            {
                if (onThumb && hSec >= 0)
                {
                    _dragScrollSection = hSec;
                    _dragStartY = e.Y;
                    _dragStartScroll = _sections[hSec].ScrollOffset;
                    Capture = true;
                    Invalidate();
                    return;
                }

                if (hHead >= 0)
                {
                    _sections[hHead].Expanded = !_sections[hHead].Expanded;
                    RecalculateHeightAndBounds();
                    Invalidate();
                    return;
                }

                if (hSec >= 0 && hItem >= 0 && hItem < _sections[hSec].Items.Count)
                {
                    OpenHistoryEntry entry = _sections[hSec].Items[hItem];
                    Action<int, OpenHistoryEntry> handler = EntryLocateRequested;
                    if (handler != null) handler(hSec, entry);
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                if (hHead >= 0)
                {
                    ShowContextMenuForSection(hHead, null, e.Location);
                }
                else if (hSec >= 0)
                {
                    OpenHistoryEntry entry = (hItem >= 0 && hItem < _sections[hSec].Items.Count) ? _sections[hSec].Items[hItem] : null;
                    ShowContextMenuForSection(hSec, entry, e.Location);
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragScrollSection >= 0)
            {
                _dragScrollSection = -1;
                Capture = false;
                Invalidate();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;

            int hHead, hSec, hItem;
            bool onThumb;
            HitTestPoint(e.Location, out hHead, out hSec, out hItem, out onThumb);
            if (!onThumb && hHead < 0 && hSec >= 0 && hItem >= 0 && hItem < _sections[hSec].Items.Count)
            {
                OpenHistoryEntry entry = _sections[hSec].Items[hItem];
                Action<int, OpenHistoryEntry> handler = EntryDirectOpenRequested;
                if (handler != null) handler(hSec, entry);
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int targetSec = -1;
            for (int i = 0; i < _sections.Length; i++)
            {
                if (_sections[i].Expanded && _sections[i].ListBounds.Contains(e.Location))
                {
                    targetSec = i;
                    break;
                }
            }
            if (targetSec < 0)
            {
                // 若光标在已展开组的标题上，也允许直接滚轮滚动该组
                for (int i = 0; i < _sections.Length; i++)
                {
                    if (_sections[i].Expanded && _sections[i].HeaderBounds.Contains(e.Location))
                    {
                        targetSec = i;
                        break;
                    }
                }
            }
            if (targetSec < 0) return;

            SectionView sec = _sections[targetSec];
            if (sec.MaxScroll <= 0) return;
            int step = S(38) * 3;
            int next = sec.ScrollOffset - Math.Sign(e.Delta) * step;
            sec.ScrollOffset = Math.Max(0, Math.Min(sec.MaxScroll, next));
            RecalculateHeightAndBounds();
            Invalidate();
        }

        private void ShowContextMenuForSection(int secIdx, OpenHistoryEntry entry, Point clientPt)
        {
            _menu.Items.Clear();
            SectionView sec = _sections[secIdx];

            if (entry != null)
            {
                _menu.Items.Add("定位到位置", null, (s, e) =>
                {
                    if (EntryLocateRequested != null) EntryLocateRequested(secIdx, entry);
                });
                _menu.Items.Add("直接打开", null, (s, e) =>
                {
                    if (EntryDirectOpenRequested != null) EntryDirectOpenRequested(secIdx, entry);
                });
                _menu.Items.Add("在资源管理器中显示", null, (s, e) =>
                {
                    string target = (secIdx == 0 && !string.IsNullOrEmpty(entry.SecondaryPath) && File.Exists(entry.SecondaryPath))
                        ? entry.SecondaryPath
                        : entry.FullPath;
                    try { Process.Start("explorer.exe", "/select,\"" + target + "\""); } catch { }
                });
                _menu.Items.Add("复制路径", null, (s, e) =>
                {
                    try { Clipboard.SetText(entry.FullPath); } catch { }
                });
                _menu.Items.Add(new ToolStripSeparator());
                _menu.Items.Add("移除此条记录", null, (s, e) =>
                {
                    if (_store != null) _store.RemoveEntry(secIdx, entry);
                });
            }
            else
            {
                _menu.Items.Add(sec.Expanded ? "收起列表" : "展开列表", null, (s, e) =>
                {
                    sec.Expanded = !sec.Expanded;
                    RecalculateHeightAndBounds();
                    Invalidate();
                });
            }

            if (sec.Items.Count > 0 && _store != null)
            {
                if (_menu.Items.Count > 0) _menu.Items.Add(new ToolStripSeparator());
                _menu.Items.Add("清理已不存在的路径", null, (s, e) =>
                {
                    _store.PruneMissingEntries(secIdx);
                });
                _menu.Items.Add("清空「" + sec.Title + "」", null, (s, e) =>
                {
                    _store.ClearGroup(secIdx);
                });
            }

            if (_menu.Items.Count > 0)
            {
                _menu.Show(PointToScreen(clientPt));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_store != null) _store.Changed -= OnStoreChanged;
                if (_toolTip != null) _toolTip.Dispose();
                if (_menu != null) _menu.Dispose();
                if (_headerFont != null) _headerFont.Dispose();
                if (_countFont != null) _countFont.Dispose();
                if (_itemTitleFont != null) _itemTitleFont.Dispose();
                if (_itemSubFont != null) _itemSubFont.Dispose();
                if (_timeFont != null) _timeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
