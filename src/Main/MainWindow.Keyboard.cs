// 主窗口全局快捷键（F5/F2/Delete/Ctrl+C/X/V/Ctrl+Shift+C/N/Alt+←→/Backspace）。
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
        protected override void WndProc(ref Message m)
        {
            const int WM_MENUCHAR = 0x0120;
            const int WM_SYSCHAR = 0x0106;
            if (m.Msg == WM_MENUCHAR)
            {
                // MNC_CLOSE (1 << 16)：禁止无菜单窗体在按住 Alt+任意键时触发连续系统提示音 MessageBeep
                m.Result = new IntPtr(1 << 16);
                return;
            }
            if (m.Msg == WM_SYSCHAR && (_addressBox == null || !_addressBox.Focused))
            {
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // 在地址栏编辑态外统一接管 Ctrl + Q/W/E/R/T：
            // 1) 在 TranslateMessage 之前返回 true，彻底阻止生成控制字符 WM_CHAR (0x11..0x14) 落入侧边栏 ListBox / 按钮引发高频连续无效提示音；
            // 2) 过滤按住不放时的硬件自动连发 (bit 30)，防止按住 Ctrl+Q 准备悬停点选卡片期间以 30Hz 反复闪烁切换当前焦点项标签。
            if (_addressBox == null || !_addressBox.Focused)
            {
                Keys mods = keyData & Keys.Modifiers;
                Keys kc = keyData & Keys.KeyCode;
                if (mods == Keys.Control && (kc == Keys.Q || kc == Keys.W || kc == Keys.E || kc == Keys.R || kc == Keys.T))
                {
                    bool isRepeat = (msg.LParam.ToInt64() & (1L << 30)) != 0;
                    if (!isRepeat && _grid != null && _grid.Focused)
                    {
                        List<EntryItem> sel = _grid.SelectedItems;
                        if (sel.Count > 0)
                        {
                            OnHotkeyActionTriggered(sel, (int)kc);
                            _grid.Invalidate();
                        }
                    }
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_addressBox != null && _addressBox.Focused) return;

            if (e.KeyCode == Keys.F5)
            {
                int curScroll = _grid.ScrollOffset;
                string curSel = _grid.FocusedItem != null ? _grid.FocusedItem.FullPath : null;
                _grid.ClearThumbnailCache();
                RefreshCurrentDirectory(curScroll, curSel);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.F2)
            {
                RenameFocusedItem();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Delete)
            {
                DeleteSelectedItems();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Control && e.Shift && e.KeyCode == Keys.N)
            {
                CreateNewFolderInCurrentDirectory();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Control && e.Shift && e.KeyCode == Keys.C)
            {
                CopySelectedPathsToClipboard();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Control && e.KeyCode == Keys.C)
            {
                CopyOrCutSelectionToClipboard(false);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Control && e.KeyCode == Keys.X)
            {
                CopyOrCutSelectionToClipboard(true);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Control && e.KeyCode == Keys.V)
            {
                PasteFromClipboardToCurrentDirectory();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Alt && e.KeyCode == Keys.Left)
            {
                NavigateBack();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Alt && e.KeyCode == Keys.Right)
            {
                NavigateForward();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Back)
            {
                NavigateBack();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }
    }
}
