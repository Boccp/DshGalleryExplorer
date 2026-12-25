// 主窗口界面构建：顶栏、底栏、侧边栏控件、网格、右键菜单、状态栏文字。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DshGalleryExplorer
{
    internal sealed partial class MainWindow
    {
        private void BuildUI()
        {
            using (Graphics g = CreateGraphics()) { _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f); }

            // Top Navigation & Shortcut Bar
            Panel topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(58),
                BackColor = Color.FromArgb(24, 27, 35),
                Padding = new Padding(S(10), S(8), S(10), S(8))
            };

            Button btnBack = CreateNavButton("← 后退", S(74), S(36), (sender, e) => NavigateBack());
            btnBack.Location = new Point(S(10), S(11));

            Button btnForward = CreateNavButton("→ 前进", S(74), S(36), (sender, e) => NavigateForward());
            btnForward.Location = new Point(S(90), S(11));

            Button btnUp = CreateNavButton("↑ 上级", S(74), S(36), (sender, e) => NavigateUp());
            btnUp.Location = new Point(S(170), S(11));

            Button btnRefresh = CreateNavButton("刷新", S(64), S(36), (sender, e) => RefreshCurrentDirectory(_grid.ScrollOffset, _grid.FocusedItem != null ? _grid.FocusedItem.FullPath : null));
            btnRefresh.Location = new Point(S(250), S(11));

            _addressBox = new TextBox
            {
                Location = new Point(S(324), S(14)),
                Width = S(460),
                Height = S(32),
                Font = new Font("Microsoft YaHei UI", 10.2f),
                BackColor = Color.FromArgb(13, 16, 22),
                ForeColor = Color.FromArgb(236, 240, 246),
                BorderStyle = BorderStyle.FixedSingle
            };
            _addressBox.KeyDown += (sender, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    string target = _addressBox.Text.Trim();
                    if (Directory.Exists(target)) NavigateTo(target, true);
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    _addressBox.Text = _currentDirectory;
                    if (_grid != null) _grid.Focus();
                }
            };

            _btnSortMode = CreateNavButton("排序: 名称", S(136), S(36), (sender, e) => CycleSortField());
            _btnSortDir = CreateNavButton("升序", S(66), S(36), (sender, e) => ToggleSortDirection());
            _btnArchiveConfig = CreateNavButton("归档库: " + _archiveRoot, S(174), S(36), (sender, e) => PromptCustomArchiveRoot());

            Action layoutTopBar = () =>
            {
                int rightPad = S(12);
                int gap = S(8);
                int rightGroupW = _btnSortMode.Width + gap + _btnSortDir.Width + gap + _btnArchiveConfig.Width;
                int minAddrW = S(150);
                int leftEnd = btnRefresh.Right + S(10);
                int rightStart = Math.Max(leftEnd + minAddrW + S(10), topBar.ClientSize.Width - rightPad - rightGroupW);

                _addressBox.Width = Math.Max(minAddrW, rightStart - leftEnd - S(10));
                _btnSortMode.Location = new Point(rightStart, S(11));
                _btnSortDir.Location = new Point(_btnSortMode.Right + gap, S(11));
                _btnArchiveConfig.Location = new Point(_btnSortDir.Right + gap, S(11));
            };
            topBar.Resize += (sender, e) => layoutTopBar();

            topBar.Controls.AddRange(new Control[] { btnBack, btnForward, btnUp, btnRefresh, _addressBox, _btnSortMode, _btnSortDir, _btnArchiveConfig });
            layoutTopBar();

            // Bottom Status & Zoom Bar
            Panel bottomBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = S(42),
                BackColor = Color.FromArgb(20, 23, 31)
            };

            _statusLabel = new Label
            {
                Location = new Point(S(14), S(11)),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9.4f),
                ForeColor = Color.FromArgb(178, 188, 204),
                Text = "就绪"
            };

            int defaultTile = S(260);
            _zoomLabel = new Label
            {
                Text = defaultTile + " px",
                AutoSize = false,
                Width = S(68),
                Height = S(24),
                TextAlign = ContentAlignment.MiddleRight,
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(196, 206, 222),
                Anchor = AnchorStyles.Right | AnchorStyles.Top,
                Location = new Point(ClientSize.Width - S(428), S(9))
            };

            Button btnZoomOut = CreateNavButton("－", S(34), S(28), (sender, e) => { _grid.TileSize -= 32; });
            btnZoomOut.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            btnZoomOut.Location = new Point(ClientSize.Width - S(352), S(7));

            _zoomSlider = new DarkZoomSlider
            {
                Minimum = 96,
                Maximum = 768,
                Value = Math.Min(768, defaultTile),
                Width = S(196),
                Height = S(28),
                Anchor = AnchorStyles.Right | AnchorStyles.Top,
                Location = new Point(ClientSize.Width - S(312), S(7))
            };

            Button btnZoomIn = CreateNavButton("＋", S(34), S(28), (sender, e) => { _grid.TileSize += 32; });
            btnZoomIn.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            btnZoomIn.Location = new Point(ClientSize.Width - S(110), S(7));

            _zoomSlider.ValueChanged += (sender, e) =>
            {
                _grid.TileSize = _zoomSlider.Value;
                _zoomLabel.Text = _grid.TileSize + " px";
            };

            bottomBar.Controls.Add(_statusLabel);
            bottomBar.Controls.Add(_zoomLabel);
            bottomBar.Controls.Add(btnZoomOut);
            bottomBar.Controls.Add(_zoomSlider);
            bottomBar.Controls.Add(btnZoomIn);

            // Left Quick-Access & Tag Filter Sidebar (with Add / Remove shortcut buttons & drag-drop)
            Panel leftPanel = new Panel
            {
                Dock = DockStyle.Left,
                Width = S(248),
                BackColor = Color.FromArgb(22, 24, 32),
                Padding = new Padding(S(8))
            };

            Panel sidebarHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(34),
                BackColor = Color.FromArgb(22, 24, 32)
            };

            Label sidebarTitle = new Label
            {
                Text = "快捷路径",
                Location = new Point(S(4), S(6)),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(180, 190, 210)
            };

            Button btnAddShortcut = CreateNavButton("添加", S(48), S(26), (sender, e) => AddCurrentOrSelectedFolderToShortcuts());
            btnAddShortcut.Location = new Point(S(82), S(3));
            btnAddShortcut.Font = new Font("Microsoft YaHei UI", 8.2f);

            Button btnRemoveShortcut = CreateNavButton("移除", S(48), S(26), (sender, e) => RemoveSelectedSidebarShortcut());
            btnRemoveShortcut.Location = new Point(S(134), S(3));
            btnRemoveShortcut.Font = new Font("Microsoft YaHei UI", 8.2f);

            Button btnGearShortcut = CreateNavButton("更多", S(44), S(26), (sender, e) =>
            {
                if (_sidebarContextMenu != null)
                {
                    _sidebarContextMenu.Show(sidebarHeader.PointToScreen(new Point(S(186), S(29))));
                }
            });
            btnGearShortcut.Location = new Point(S(186), S(3));
            btnGearShortcut.Font = new Font("Microsoft YaHei UI", 8.2f);

            sidebarHeader.Controls.Add(sidebarTitle);
            sidebarHeader.Controls.Add(btnAddShortcut);
            sidebarHeader.Controls.Add(btnRemoveShortcut);
            sidebarHeader.Controls.Add(btnGearShortcut);

            _sidebarList = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(20, 22, 30),
                ForeColor = Color.FromArgb(220, 226, 238),
                BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed,
                Font = new Font("Microsoft YaHei UI", 9.6f),
                ItemHeight = S(32),
                IntegralHeight = false,
                AllowDrop = true
            };
            _sidebarList.DrawItem += OnSidebarDrawItem;
            _sidebarList.SelectedIndexChanged += OnSidebarSelectionChanged;
            _sidebarList.MouseMove += (sender, e) =>
            {
                int hit = _sidebarList.IndexFromPoint(e.Location);
                if (hit >= _sidebarList.Items.Count) hit = -1;
                if (hit >= 0)
                {
                    SidebarShortcutEntry he = _sidebarList.Items[hit] as SidebarShortcutEntry;
                    if (he != null && he.IsSeparator) hit = -1;
                }
                if (hit != _sidebarHoverIndex)
                {
                    int prev = _sidebarHoverIndex;
                    _sidebarHoverIndex = hit;
                    if (prev >= 0 && prev < _sidebarList.Items.Count) _sidebarList.Invalidate(_sidebarList.GetItemRectangle(prev));
                    if (hit >= 0 && hit < _sidebarList.Items.Count) _sidebarList.Invalidate(_sidebarList.GetItemRectangle(hit));
                }
            };
            _sidebarList.MouseLeave += (sender, e) =>
            {
                if (_sidebarHoverIndex >= 0 && _sidebarHoverIndex < _sidebarList.Items.Count)
                {
                    int prev = _sidebarHoverIndex;
                    _sidebarHoverIndex = -1;
                    _sidebarList.Invalidate(_sidebarList.GetItemRectangle(prev));
                }
            };
            _sidebarList.MouseDown += (sender, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    int hit = _sidebarList.IndexFromPoint(e.Location);
                    if (hit >= 0 && hit < _sidebarList.Items.Count)
                    {
                        SidebarShortcutEntry se = _sidebarList.Items[hit] as SidebarShortcutEntry;
                        if (se != null && !se.IsSeparator) _sidebarList.SelectedIndex = hit;
                    }
                    if (_sidebarContextMenu != null)
                    {
                        _sidebarContextMenu.Show(_sidebarList.PointToScreen(e.Location));
                    }
                }
            };
            _sidebarList.KeyDown += (sender, e) =>
            {
                if (e.KeyCode == Keys.Delete)
                {
                    RemoveSelectedSidebarShortcut();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };
            _sidebarList.DragEnter += (sender, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Link;
                else e.Effect = DragDropEffects.None;
            };
            _sidebarList.DragDrop += (sender, e) =>
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                string[] dropped = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (dropped == null) return;
                bool added = false;
                foreach (string p in dropped)
                {
                    string folder = Directory.Exists(p) ? p : (File.Exists(p) ? Path.GetDirectoryName(p) : null);
                    if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                    {
                        if (AddShortcutPathInternal(folder)) added = true;
                    }
                }
                if (added)
                {
                    SaveShortcutsToDisk();
                    RebuildSidebarItems();
                }
            };

            BuildSidebarContextMenu();
            RebuildSidebarItems();

            _openHistoryPanel = new OpenHistorySidebarPanel(_openHistory, _dpiScale)
            {
                Dock = DockStyle.Bottom
            };
            _openHistoryPanel.EntryLocateRequested += LocateFromOpenHistory;
            _openHistoryPanel.EntryDirectOpenRequested += DirectOpenFromOpenHistory;
            leftPanel.Resize += (s, e) =>
            {
                if (_openHistoryPanel != null) _openHistoryPanel.NotifyParentResized();
            };

            leftPanel.Controls.Add(_sidebarList);
            leftPanel.Controls.Add(_openHistoryPanel);
            leftPanel.Controls.Add(sidebarHeader);

            _grid = new VirtualGridCanvas
            {
                Dock = DockStyle.Fill,
                TileSize = defaultTile
            };
            _grid.ItemOpened += OnItemOpened;
            _grid.ItemHovered += OnItemHovered;
            _grid.SelectionChanged += OnSelectionChanged;
            _grid.HotkeyActionTriggered += OnHotkeyActionTriggered;
            _grid.NavigateBackRequested += NavigateBack;
            _grid.NavigateForwardRequested += NavigateForward;
            _grid.ContextMenuRequested += OnContextMenuRequested;
            _grid.ItemsDroppedIntoFolder += OnItemsDroppedIntoFolder;
            _grid.TileSizeChanged += (newSize) =>
            {
                _zoomSlider.Value = Math.Max(_zoomSlider.Minimum, Math.Min(_zoomSlider.Maximum, newSize));
                _zoomLabel.Text = newSize + " px";
            };

            _videoHoverDebounceTimer = new System.Windows.Forms.Timer { Interval = 35 };
            _videoHoverDebounceTimer.Tick += (s, e) =>
            {
                _videoHoverDebounceTimer.Stop();
                if (string.IsNullOrEmpty(_pendingHoverVideoPath) || !File.Exists(_pendingHoverVideoPath))
                {
                    HideVideoHoverPreview();
                    return;
                }
                if (_videoHoverPopup == null)
                {
                    _videoHoverPopup = new VideoHoverPreviewWindow();
                }
                Bitmap coverBmp = _grid != null ? _grid.TryGetCachedThumbnail(_pendingHoverVideoPath) : null;
                _videoHoverPopup.ShowOrUpdatePreview(_pendingHoverVideoPath, _lastHoverScreenPt, coverBmp);
            };
            Shown += (s, e) =>
            {
                try
                {
                    if (_openHistoryPanel != null) _openHistoryPanel.NotifyParentResized();
                    if (_videoHoverPopup == null)
                    {
                        _videoHoverPopup = new VideoHoverPreviewWindow();
                    }
                }
                catch { }
            };
            Deactivate += (s, e) => HideVideoHoverPreview();
            FormClosing += (s, e) =>
            {
                try
                {
                    Interlocked.Increment(ref _claritySortGeneration);
                    ImageClarityAnalyzer.FlushCacheToDiskIfDirty();
                    if (_openHistory != null) _openHistory.SaveToDisk();
                    HideVideoHoverPreview();
                    if (_videoHoverPopup != null) { _videoHoverPopup.Close(); _videoHoverPopup = null; }
                }
                catch { }
            };

            Controls.Add(_grid);
            Controls.Add(leftPanel);
            Controls.Add(topBar);
            Controls.Add(bottomBar);
        }

        private void BuildContextMenu()
        {
            _contextMenu = new ContextMenuStrip
            {
                Font = new Font("Microsoft YaHei UI", 9.6f),
                BackColor = Color.FromArgb(24, 28, 36),
                ForeColor = Color.FromArgb(234, 238, 245),
                ShowImageMargin = false,
                Renderer = CreateDarkMenuRenderer()
            };

            _contextMenu.Items.Add("打开 (Enter)", null, (s, e) =>
            {
                if (_grid.FocusedItem != null) OnItemOpened(_grid.FocusedItem);
            });
            _contextMenu.Items.Add("添加到快捷路径", null, (s, e) =>
            {
                AddCurrentOrSelectedFolderToShortcuts();
            });
            _contextMenu.Items.Add("在资源管理器中显示", null, (s, e) =>
            {
                EntryItem it = _grid.FocusedItem;
                string p = it != null ? it.FullPath : _currentDirectory;
                try { Process.Start("explorer.exe", "/select,\"" + p + "\""); } catch { }
            });
            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem sortMenu = new ToolStripMenuItem("排序方式");
            sortMenu.DropDown.BackColor = Color.FromArgb(28, 31, 40);
            sortMenu.DropDown.ForeColor = Color.White;
            sortMenu.DropDownOpening += (s, e) => UpdateSortButtonsUI();

            _miRememberCurrentFolderSort = new ToolStripMenuItem("记忆此文件夹排序", null, (s, e) =>
            {
                if (_isUpdatingSortUi) return;
                ToggleRememberCurrentFolderSort();
            });
            sortMenu.DropDownItems.Add(_miRememberCurrentFolderSort);

            _miAutoSyncSystemSort = new ToolStripMenuItem("未记忆时跟随资源管理器排序", null, (s, e) =>
            {
                if (_isUpdatingSortUi) return;
                _autoSyncSystemFolderSort = !_autoSyncSystemFolderSort;
                SaveFolderSortsToDisk();
                if (_autoSyncSystemFolderSort && !IsCurrentFolderSortRemembered())
                {
                    TryApplyExplorerSortForDirectory(_currentDirectory);
                }
                UpdateSortButtonsUI();
                RefreshCurrentDirectory(_grid.ScrollOffset, _grid.FocusedItem != null ? _grid.FocusedItem.FullPath : null);
            });
            sortMenu.DropDownItems.Add(_miAutoSyncSystemSort);
            sortMenu.DropDownItems.Add(new ToolStripSeparator());

            _miSortByName = new ToolStripMenuItem("名称", null, (s, e) => { if (!_isUpdatingSortUi) ApplySort(SortField.Name, _sortDescending, true); });
            _miSortByCreated = new ToolStripMenuItem("创建时间", null, (s, e) => { if (!_isUpdatingSortUi) ApplySort(SortField.CreatedTime, _sortDescending, true); });
            _miSortByModified = new ToolStripMenuItem("修改时间", null, (s, e) => { if (!_isUpdatingSortUi) ApplySort(SortField.ModifiedTime, _sortDescending, true); });
            _miSortBySize = new ToolStripMenuItem("大小", null, (s, e) => { if (!_isUpdatingSortUi) ApplySort(SortField.Size, _sortDescending, true); });
            _miSortByClarity = new ToolStripMenuItem("等效分辨率", null, (s, e) => { if (!_isUpdatingSortUi) ApplySort(SortField.EffectiveResolution, _sortDescending, true); });
            _miSortByTag = new ToolStripMenuItem("标签颜色", null, (s, e) => { if (!_isUpdatingSortUi) ApplySort(SortField.Tag, _sortDescending, true); });
            sortMenu.DropDownItems.AddRange(new ToolStripItem[] { _miSortByName, _miSortByCreated, _miSortByModified, _miSortBySize, _miSortByClarity, _miSortByTag });

            sortMenu.DropDownItems.Add(new ToolStripSeparator());
            _miSortAsc = new ToolStripMenuItem("升序", null, (s, e) => { if (!_isUpdatingSortUi) ApplySort(_sortField, false, true); });
            _miSortDesc = new ToolStripMenuItem("降序", null, (s, e) => { if (!_isUpdatingSortUi) ApplySort(_sortField, true, true); });
            sortMenu.DropDownItems.Add(_miSortAsc);
            sortMenu.DropDownItems.Add(_miSortDesc);

            sortMenu.DropDownItems.Add(new ToolStripSeparator());
            _miSortFoldersFirst = new ToolStripMenuItem("文件夹置顶", null, (s, e) =>
            {
                if (_isUpdatingSortUi) return;
                _sortFoldersFirst = !_sortFoldersFirst;
                _defaultSortFoldersFirst = _sortFoldersFirst;
                PersistCurrentFolderSort();
                UpdateSortButtonsUI();
                RefreshCurrentDirectory(_grid.ScrollOffset, _grid.FocusedItem != null ? _grid.FocusedItem.FullPath : null);
            });
            sortMenu.DropDownItems.Add(_miSortFoldersFirst);
            _contextMenu.Items.Add(sortMenu);
            _contextMenu.Items.Add(new ToolStripSeparator());

            _contextMenu.Items.Add("红标记 (Ctrl+Q)", null, (s, e) => TriggerTagOnSelection((int)Keys.Q));
            _contextMenu.Items.Add("橙标记 (Ctrl+W)", null, (s, e) => TriggerTagOnSelection((int)Keys.W));
            _contextMenu.Items.Add("黄标记 (Ctrl+E)", null, (s, e) => TriggerTagOnSelection((int)Keys.E));
            _contextMenu.Items.Add("绿标记 (Ctrl+R)", null, (s, e) => TriggerTagOnSelection((int)Keys.R));
            _miArchiveToggle = new ToolStripMenuItem("移入 / 复原归档库 (Ctrl+T)", null, (s, e) => TriggerTagOnSelection((int)Keys.T));
            _contextMenu.Items.Add(_miArchiveToggle);
            _contextMenu.Items.Add("归档库路径...", null, (s, e) => PromptCustomArchiveRoot());
            _contextMenu.Items.Add(new ToolStripSeparator());

            _contextMenu.Items.Add("剪切 (Ctrl+X)", null, (s, e) => CopyOrCutSelectionToClipboard(true));
            _contextMenu.Items.Add("复制 (Ctrl+C)", null, (s, e) => CopyOrCutSelectionToClipboard(false));
            _contextMenu.Items.Add("粘贴 (Ctrl+V)", null, (s, e) => PasteFromClipboardToCurrentDirectory());
            _contextMenu.Items.Add("复制路径 (Ctrl+Shift+C)", null, (s, e) => CopySelectedPathsToClipboard());
            _contextMenu.Items.Add(new ToolStripSeparator());

            _contextMenu.Items.Add("重命名 (F2)", null, (s, e) => RenameFocusedItem());
            _contextMenu.Items.Add("新建文件夹 (Ctrl+Shift+N)", null, (s, e) => CreateNewFolderInCurrentDirectory());
            _contextMenu.Items.Add("删除 (Delete)", null, (s, e) => DeleteSelectedItems());
            _contextMenu.Items.Add(new ToolStripSeparator());

            _contextMenu.Items.Add("全选 (Ctrl+A)", null, (s, e) => _grid.SelectAll());
            _contextMenu.Items.Add("反选 (Ctrl+I)", null, (s, e) => _grid.InvertSelection());
        }

        private void TriggerTagOnSelection(int vk)
        {
            List<EntryItem> sel = _grid.SelectedItems;
            if (sel.Count > 0)
            {
                OnHotkeyActionTriggered(sel, vk);
                _grid.Invalidate();
            }
        }

        private void OnContextMenuRequested(EntryItem item, Point clientPt)
        {
            UpdateSortButtonsUI();
            Point screenPt = _grid.PointToScreen(clientPt);
            _contextMenu.Show(screenPt);
        }

        private static ToolStripProfessionalRenderer CreateDarkMenuRenderer()
        {
            return new ToolStripProfessionalRenderer(new DarkMenuColorTable());
        }

        private static Button CreateNavButton(string text, int width, int height, EventHandler onClick)
        {
            Button b = new Button
            {
                Text = text,
                Width = width,
                Height = height,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(31, 36, 47),
                ForeColor = Color.FromArgb(236, 240, 246),
                Font = new Font("Microsoft YaHei UI", 9.1f),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(48, 56, 72);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(42, 49, 64);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(24, 28, 38);
            b.Click += onClick;
            return b;
        }

        private void OnSidebarDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _sidebarList.Items.Count) return;
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            using (SolidBrush clearBrush = new SolidBrush(_sidebarList.BackColor))
            {
                g.FillRectangle(clearBrush, r);
            }

            SidebarShortcutEntry entry = _sidebarList.Items[e.Index] as SidebarShortcutEntry;
            if (entry == null) return;

            if (entry.IsSeparator)
            {
                int midY = r.Top + r.Height / 2;
                using (Pen sepPen = new Pen(Color.FromArgb(40, 46, 60), 1f))
                {
                    g.DrawLine(sepPen, r.Left + S(8), midY, r.Right - S(8), midY);
                }
                return;
            }

            bool isSelected = (e.State & DrawItemState.Selected) != 0;
            bool isHover = (e.Index == _sidebarHoverIndex);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle pill = new Rectangle(r.Left + S(2), r.Top + S(2), r.Width - S(4), r.Height - S(4));
            if (isSelected)
            {
                using (SolidBrush selFill = new SolidBrush(Color.FromArgb(34, 46, 66)))
                using (SolidBrush accentBar = new SolidBrush(Color.FromArgb(56, 189, 248)))
                using (GraphicsPath gp = BuildSidebarRoundRect(pill, S(5)))
                {
                    g.FillPath(selFill, gp);
                    g.FillRectangle(accentBar, pill.X + S(2), pill.Y + S(5), S(3), Math.Max(4, pill.Height - S(10)));
                }
            }
            else if (isHover)
            {
                using (SolidBrush hovFill = new SolidBrush(Color.FromArgb(29, 34, 45)))
                using (GraphicsPath gp = BuildSidebarRoundRect(pill, S(5)))
                {
                    g.FillPath(hovFill, gp);
                }
            }

            int textX = pill.X + S(12);
            if (!string.IsNullOrEmpty(entry.TagFilterKey))
            {
                Color dotColor = Color.FromArgb(148, 163, 184);
                foreach (TagSpec ts in ORDERED_TAGS)
                {
                    if (string.Equals(ts.Key, entry.TagFilterKey, StringComparison.OrdinalIgnoreCase))
                    {
                        dotColor = ts.Color;
                        break;
                    }
                }
                int dotSize = S(8);
                int dotY = r.Top + (r.Height - dotSize) / 2;
                if (entry.TagFilterKey == "ALL")
                {
                    using (Pen ringPen = new Pen(dotColor, 1.6f))
                    {
                        g.DrawEllipse(ringPen, textX, dotY, dotSize, dotSize);
                    }
                }
                else
                {
                    using (SolidBrush dotBrush = new SolidBrush(dotColor))
                    {
                        g.FillEllipse(dotBrush, textX, dotY, dotSize, dotSize);
                    }
                }
                textX += dotSize + S(8);
            }

            Color fg = isSelected ? Color.FromArgb(245, 248, 252) : Color.FromArgb(210, 218, 232);
            Rectangle textRect = new Rectangle(textX, r.Top, Math.Max(10, pill.Right - textX - S(6)), r.Height);
            TextRenderer.DrawText(
                g,
                entry.Label ?? "",
                _sidebarList.Font,
                textRect,
                fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static GraphicsPath BuildSidebarRoundRect(Rectangle r, int radius)
        {
            GraphicsPath gp = new GraphicsPath();
            int d = Math.Max(2, radius * 2);
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        private void OnSelectionChanged()
        {
            List<EntryItem> sel = _grid.SelectedItems;
            if (sel.Count == 0)
            {
                _statusLabel.Text = string.Format("{0}  ·  共 {1} 项", _currentDirectory, _grid.Items.Count);
            }
            else if (sel.Count == 1)
            {
                EntryItem item = sel[0];
                if (!item.IsFolder && !item.Clarity.HasClarity && ImageClarityAnalyzer.IsSupportedImagePath(item.FullPath))
                {
                    ImageClarityInfo cached;
                    if (ImageClarityAnalyzer.TryGetCached(item.FullPath, item.SizeBytes, item.ModifiedAt.Ticks, out cached))
                    {
                        item.Clarity = cached;
                    }
                    else
                    {
                        string targetPath = item.FullPath;
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            ImageClarityInfo computed = ImageClarityAnalyzer.GetOrCompute(targetPath);
                            if (!computed.HasClarity) return;
                            try
                            {
                                if (!IsDisposed && IsHandleCreated)
                                {
                                    BeginInvoke(new Action(() =>
                                    {
                                        item.Clarity = computed;
                                        if (_grid != null && _grid.ShowClarityBadge) _grid.Invalidate();
                                        List<EntryItem> curSel = _grid != null ? _grid.SelectedItems : null;
                                        if (curSel != null && curSel.Count == 1 && ReferenceEquals(curSel[0], item))
                                        {
                                            OnSelectionChanged();
                                        }
                                    }));
                                }
                            }
                            catch { }
                        });
                    }
                }

                List<TagSpec> specs = ResolveTagSpecs(item.TagUids);
                string tagStr = specs.Count > 0
                    ? "  ·  标记：" + string.Join("、", specs.ConvertAll(s => s.Name).ToArray())
                    : "";
                string clarityStr = (!item.IsFolder && item.Clarity.HasClarity)
                    ? "  ·  " + item.Clarity.FormatStatusDetail()
                    : "";
                _statusLabel.Text = string.Format("已选 1 项：{0}{1}{2}  ·  共 {3} 项", item.Name, clarityStr, tagStr, _grid.Items.Count);
            }
            else
            {
                _statusLabel.Text = string.Format("已选 {0} 项  ·  共 {1} 项", sel.Count, _grid.Items.Count);
            }
        }
    }

    internal sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(24, 28, 36); } }
        public override Color MenuBorder { get { return Color.FromArgb(48, 56, 72); } }
        public override Color MenuItemBorder { get { return Color.FromArgb(62, 74, 96); } }
        public override Color MenuItemSelected { get { return Color.FromArgb(38, 46, 62); } }
        public override Color MenuItemSelectedGradientBegin { get { return Color.FromArgb(38, 46, 62); } }
        public override Color MenuItemSelectedGradientEnd { get { return Color.FromArgb(38, 46, 62); } }
        public override Color MenuItemPressedGradientBegin { get { return Color.FromArgb(30, 36, 48); } }
        public override Color MenuItemPressedGradientEnd { get { return Color.FromArgb(30, 36, 48); } }
        public override Color SeparatorDark { get { return Color.FromArgb(42, 49, 64); } }
        public override Color SeparatorLight { get { return Color.Transparent; } }
        public override Color CheckBackground { get { return Color.FromArgb(28, 58, 84); } }
        public override Color CheckSelectedBackground { get { return Color.FromArgb(36, 72, 102); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(24, 28, 36); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(24, 28, 36); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(24, 28, 36); } }
    }

    internal sealed class DarkZoomSlider : Control
    {
        private int _min = 96;
        private int _max = 768;
        private int _val = 260;
        private bool _dragging = false;
        private bool _hovered = false;

        public event EventHandler ValueChanged;

        public int Minimum
        {
            get { return _min; }
            set { _min = value; if (_val < _min) Value = _min; Invalidate(); }
        }

        public int Maximum
        {
            get { return _max; }
            set { _max = Math.Max(_min + 1, value); if (_val > _max) Value = _max; Invalidate(); }
        }

        public int Value
        {
            get { return _val; }
            set
            {
                int c = Math.Max(_min, Math.Min(_max, value));
                if (_val != c)
                {
                    _val = c;
                    Invalidate();
                    if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
                }
            }
        }

        public DarkZoomSlider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Color.FromArgb(20, 23, 31));
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int pad = 8;
            int trackW = Math.Max(10, Width - pad * 2);
            int cy = Height / 2;
            float t = (float)(_val - _min) / Math.Max(1, _max - _min);
            int fillW = (int)Math.Round(t * trackW);
            int thumbX = pad + fillW;

            using (SolidBrush trackBg = new SolidBrush(Color.FromArgb(42, 49, 64)))
            using (SolidBrush fillBg = new SolidBrush(Color.FromArgb(14, 165, 233)))
            {
                g.FillRectangle(trackBg, pad, cy - 2, trackW, 4);
                if (fillW > 0) g.FillRectangle(fillBg, pad, cy - 2, fillW, 4);
            }

            int r = (_dragging || _hovered) ? 6 : 5;
            using (SolidBrush thumbFill = new SolidBrush(Color.FromArgb(241, 245, 249)))
            using (Pen thumbRing = new Pen(Color.FromArgb(56, 189, 248), 1.8f))
            {
                g.FillEllipse(thumbFill, thumbX - r, cy - r, r * 2, r * 2);
                g.DrawEllipse(thumbRing, thumbX - r, cy - r, r * 2, r * 2);
            }
        }

        private void UpdateFromMouse(int x)
        {
            int pad = 8;
            int trackW = Math.Max(1, Width - pad * 2);
            double ratio = (double)(x - pad) / trackW;
            if (ratio < 0.0) ratio = 0.0;
            if (ratio > 1.0) ratio = 1.0;
            Value = _min + (int)Math.Round(ratio * (_max - _min));
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                Capture = true;
                UpdateFromMouse(e.X);
                Invalidate();
            }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) UpdateFromMouse(e.X);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                Invalidate();
            }
        }
    }
}
