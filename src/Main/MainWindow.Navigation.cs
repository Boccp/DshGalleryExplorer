// 导航：进入/后退/前进/上级、位置记忆、目录枚举刷新、文件夹封面查找。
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
        private NavHistoryEntry CaptureCurrentViewState()
        {
            return new NavHistoryEntry
            {
                DirectoryPath = _currentDirectory,
                ScrollOffset = _grid != null ? _grid.ScrollOffset : 0,
                SelectedItemPath = (_grid != null && _grid.FocusedItem != null) ? _grid.FocusedItem.FullPath : null
            };
        }

        public void NavigateTo(string folderPath, bool recordHistory, int? explicitScrollOffset = null, string explicitSelectedPath = null)
        {
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return;
            string full = Path.GetFullPath(folderPath);

            if (_isInitialized && !string.IsNullOrEmpty(_currentDirectory))
            {
                NavHistoryEntry snap = CaptureCurrentViewState();
                _dirViewMemory[_currentDirectory] = snap;
                if (recordHistory && !string.Equals(_currentDirectory, full, StringComparison.OrdinalIgnoreCase))
                {
                    _backStack.Push(snap);
                    _forwardStack.Clear();
                }
            }

            _currentDirectory = full;
            _activeTagFilter = null;
            _addressBox.Text = _currentDirectory;
            _isInitialized = true;

            if (recordHistory && !_suppressOpenHistoryRecord && _openHistory != null)
            {
                _openHistory.RecordFolderOpened(full);
            }
            SyncSidebarSelectionForDirectory(full);

            RestoreOrDetermineSortForDirectory(_currentDirectory);

            int restoreScroll = 0;
            string restoreSel = explicitSelectedPath;

            if (explicitScrollOffset.HasValue)
            {
                restoreScroll = explicitScrollOffset.Value;
            }
            else
            {
                NavHistoryEntry mem;
                if (_dirViewMemory.TryGetValue(full, out mem) && mem != null)
                {
                    restoreScroll = mem.ScrollOffset;
                    if (string.IsNullOrEmpty(restoreSel)) restoreSel = mem.SelectedItemPath;
                }
            }

            RefreshCurrentDirectory(restoreScroll, restoreSel);
        }

        private void NavigateBack()
        {
            while (_backStack.Count > 0)
            {
                NavHistoryEntry prev = _backStack.Pop();
                if (prev != null && Directory.Exists(prev.DirectoryPath))
                {
                    NavHistoryEntry curSnap = CaptureCurrentViewState();
                    _dirViewMemory[_currentDirectory] = curSnap;
                    _forwardStack.Push(curSnap);
                    string sel = prev.SelectedItemPath;
                    if (string.IsNullOrEmpty(sel) || _currentDirectory.StartsWith(prev.DirectoryPath.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    {
                        sel = _currentDirectory;
                    }
                    NavigateTo(prev.DirectoryPath, false, prev.ScrollOffset, sel);
                    break;
                }
            }
        }

        private void NavigateForward()
        {
            while (_forwardStack.Count > 0)
            {
                NavHistoryEntry next = _forwardStack.Pop();
                if (next != null && Directory.Exists(next.DirectoryPath))
                {
                    NavHistoryEntry curSnap = CaptureCurrentViewState();
                    _dirViewMemory[_currentDirectory] = curSnap;
                    _backStack.Push(curSnap);
                    NavigateTo(next.DirectoryPath, false, next.ScrollOffset, next.SelectedItemPath);
                    break;
                }
            }
        }

        private void NavigateUp()
        {
            try
            {
                DirectoryInfo parent = Directory.GetParent(_currentDirectory);
                if (parent != null)
                {
                    string childWeJustLeft = _currentDirectory;
                    NavHistoryEntry mem;
                    int? savedParentScroll = null;
                    if (_dirViewMemory.TryGetValue(parent.FullName, out mem) && mem != null)
                    {
                        savedParentScroll = mem.ScrollOffset;
                    }
                    NavigateTo(parent.FullName, true, savedParentScroll, childWeJustLeft);
                }
            }
            catch (Exception ex) { Log.Warn(ex, "返回上级目录失败: " + _currentDirectory); }
        }

        private void SyncSidebarSelectionForDirectory(string fullDir)
        {
            if (_sidebarList == null || _suppressSidebarChange) return;
            string targetKey = NormalizeFolderKey(fullDir);
            int matchedIdx = -1;
            for (int i = 0; i < _sidebarList.Items.Count; i++)
            {
                SidebarShortcutEntry se = _sidebarList.Items[i] as SidebarShortcutEntry;
                if (se == null || se.IsSeparator || !string.IsNullOrEmpty(se.TagFilterKey)) continue;
                if (!string.IsNullOrEmpty(se.TargetPath) &&
                    string.Equals(NormalizeFolderKey(se.TargetPath), targetKey, StringComparison.OrdinalIgnoreCase))
                {
                    matchedIdx = i;
                    break;
                }
            }

            SidebarShortcutEntry curSel = _sidebarList.SelectedItem as SidebarShortcutEntry;
            if (matchedIdx >= 0 && _sidebarList.SelectedIndex != matchedIdx)
            {
                _suppressSidebarChange = true;
                try
                {
                    _sidebarList.SelectedIndex = matchedIdx;
                    _lastValidSidebarIndex = matchedIdx;
                }
                finally { _suppressSidebarChange = false; }
            }
            else if (matchedIdx < 0 && curSel != null && !string.IsNullOrEmpty(curSel.TagFilterKey))
            {
                _suppressSidebarChange = true;
                try
                {
                    _sidebarList.SelectedIndex = -1;
                    _lastValidSidebarIndex = -1;
                }
                finally { _suppressSidebarChange = false; }
            }
        }

        private void NavigateToWithHistorySuppressed(string folderPath, bool recordNavBackStack, int? explicitScrollOffset, string explicitSelectedPath)
        {
            bool prev = _suppressOpenHistoryRecord;
            _suppressOpenHistoryRecord = true;
            try
            {
                NavigateTo(folderPath, recordNavBackStack, explicitScrollOffset, explicitSelectedPath);
            }
            finally
            {
                _suppressOpenHistoryRecord = prev;
            }
        }

        private void LocateExistingFileInGrid(string parentDir, string targetFile)
        {
            if (string.IsNullOrEmpty(parentDir) || !Directory.Exists(parentDir)) return;
            bool alreadyInSameDir = string.IsNullOrEmpty(_activeTagFilter) &&
                string.Equals(NormalizeFolderKey(_currentDirectory), NormalizeFolderKey(parentDir), StringComparison.OrdinalIgnoreCase);

            if (alreadyInSameDir && _grid != null && _grid.SelectAndRevealPath(targetFile))
            {
                _grid.Focus();
                return;
            }

            NavigateToWithHistorySuppressed(parentDir, true, 0, targetFile);
            if (_grid != null)
            {
                _grid.SelectAndRevealPath(targetFile);
                _grid.Focus();
            }
        }

        private void ShowLocatedItemHud(string title, string sub, Color accent)
        {
            if (_grid == null) return;
            Point anchor = new Point(48, 76);
            EntryItem focused = _grid.FocusedItem;
            if (focused != null && !focused.Bounds.IsEmpty)
            {
                int cx = focused.Bounds.X + focused.Bounds.Width / 2;
                int cy = Math.Max(72, Math.Min(_grid.ClientSize.Height - 24, focused.Bounds.Y - _grid.ScrollOffset + 12));
                anchor = new Point(cx, cy);
            }
            _grid.ShowInstantHud(anchor, title, sub, accent);
        }

        internal void LocateFromOpenHistory(int groupIndex, OpenHistoryEntry entry)
        {
            if (entry == null) return;

            if (groupIndex == 0)
            {
                // 组 1：历史打开过文件的文件夹（点击进文件夹并定位到其中最近打开的文件位置）
                string folder = entry.FullPath;
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                {
                    ShowLocatedItemHud("文件夹已不存在", folder ?? "", Color.FromArgb(220, 80, 60));
                    return;
                }

                string targetFile = entry.SecondaryPath;
                if ((string.IsNullOrEmpty(targetFile) || !File.Exists(targetFile)) && _openHistory != null)
                {
                    string folderKey = NormalizeFolderKey(folder);
                    List<OpenHistoryEntry> recents = _openHistory.GetRecentFilesSnapshot();
                    for (int i = 0; i < recents.Count; i++)
                    {
                        string rf = recents[i].FullPath;
                        if (string.IsNullOrEmpty(rf) || !File.Exists(rf)) continue;
                        string rParent = "";
                        try { rParent = Path.GetDirectoryName(rf); } catch { }
                        if (string.Equals(NormalizeFolderKey(rParent), folderKey, StringComparison.OrdinalIgnoreCase))
                        {
                            targetFile = rf;
                            break;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(targetFile) && File.Exists(targetFile))
                {
                    LocateExistingFileInGrid(folder, targetFile);
                    ShowLocatedItemHud("已定位文件夹最近打开文件", Path.GetFileName(targetFile), Color.FromArgb(14, 165, 233));
                }
                else
                {
                    NavigateToWithHistorySuppressed(folder, true, null, null);
                    if (_grid != null) _grid.Focus();
                    ShowLocatedItemHud("已跳转到文件夹", entry.DisplayName, Color.FromArgb(14, 165, 233));
                }
                return;
            }

            if (groupIndex == 1 || (groupIndex == 2 && entry.Kind == OpenHistoryKind.File))
            {
                string targetFile = entry.FullPath;
                string parentDir = "";
                try { parentDir = Path.GetDirectoryName(targetFile); } catch { }

                if (!string.IsNullOrEmpty(targetFile) && File.Exists(targetFile))
                {
                    LocateExistingFileInGrid(parentDir, targetFile);
                    ShowLocatedItemHud("已定位文件", Path.GetFileName(targetFile), Color.FromArgb(14, 165, 233));
                }
                else if (!string.IsNullOrEmpty(parentDir) && Directory.Exists(parentDir))
                {
                    NavigateToWithHistorySuppressed(parentDir, true, null, null);
                    if (_grid != null) _grid.Focus();
                    ShowLocatedItemHud("原文件已不存在，已打开所在文件夹", entry.DisplayName, Color.FromArgb(234, 152, 40));
                }
                else
                {
                    ShowLocatedItemHud("文件及所在文件夹均已不存在", targetFile ?? "", Color.FromArgb(220, 80, 60));
                }
                return;
            }

            if (groupIndex == 2 && entry.Kind == OpenHistoryKind.Folder)
            {
                string folder = entry.FullPath;
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    NavigateToWithHistorySuppressed(folder, true, null, null);
                    if (_grid != null) _grid.Focus();
                    ShowLocatedItemHud("已跳转到文件夹", entry.DisplayName, Color.FromArgb(14, 165, 233));
                }
                else
                {
                    ShowLocatedItemHud("文件夹已不存在", folder ?? "", Color.FromArgb(220, 80, 60));
                }
            }
        }

        private void DirectOpenFromOpenHistory(int groupIndex, OpenHistoryEntry entry)
        {
            if (entry == null) return;
            LocateFromOpenHistory(groupIndex, entry);

            if (groupIndex == 2 && entry.Kind == OpenHistoryKind.Folder)
            {
                return;
            }

            string targetFile = (groupIndex == 0) ? entry.SecondaryPath : entry.FullPath;
            if (groupIndex == 0 && (string.IsNullOrEmpty(targetFile) || !File.Exists(targetFile)) && _grid != null && _grid.FocusedItem != null && !_grid.FocusedItem.IsFolder)
            {
                targetFile = _grid.FocusedItem.FullPath;
            }

            if (!string.IsNullOrEmpty(targetFile) && File.Exists(targetFile))
            {
                OnItemOpened(new EntryItem
                {
                    FullPath = targetFile,
                    Name = Path.GetFileName(targetFile),
                    IsFolder = false
                });
            }
        }

        public void RefreshCurrentDirectory(int restoreScrollOffset = 0, string restoreSelectedPath = null)
        {
            HideVideoHoverPreview();
            int gen = Interlocked.Increment(ref _claritySortGeneration);
            if (_grid != null) _grid.ShowClarityBadge = (_sortField == SortField.EffectiveResolution);

            if (!string.IsNullOrEmpty(_activeTagFilter))
            {
                TagSpec spec = null;
                foreach (var t in ORDERED_TAGS) if (t.Name == _activeTagFilter) spec = t;
                ShowTaggedItemsView(spec);
                return;
            }

            List<EntryItem> list = new List<EntryItem>();
            Perf.Scope perfScope = Perf.Measure("dir.enumerateSort");
            try
            {
                FillDirectoryEntries(list, _currentDirectory, _archiveRoot, _sortField, _sortDescending, _sortFoldersFirst, GetTagsForPath);
            }
            catch (Exception ex)
            {
                _statusLabel.Text = "读取目录出错: " + ex.Message;
            }
            perfScope.Dispose();

            _grid.SetItems(list, restoreScrollOffset, restoreSelectedPath);
            if (_sortField == SortField.EffectiveResolution)
            {
                StartBackgroundClaritySortIfNeeded(list, gen);
            }
        }

        /// <summary>
        /// 枚举目录 → 过滤隐藏/系统/缓存文件 → 匹配账本标签 → 排序，结果追加到 list。
        /// 静态纯函数，供 RefreshCurrentDirectory 与 --bench 共用；异常向调用方抛出（list 保留已填充部分）。
        /// </summary>
        internal static void FillDirectoryEntries(List<EntryItem> list, string directory, string archiveRoot,
            SortField sortField, bool sortDescending, bool sortFoldersFirst, Func<string, List<string>> tagLookup)
        {
            DirectoryInfo di = new DirectoryInfo(directory);
            bool needStat = (sortField == SortField.CreatedTime || sortField == SortField.ModifiedTime || sortField == SortField.Size || sortField == SortField.EffectiveResolution);
            if (sortField == SortField.EffectiveResolution)
            {
                ImageClarityAnalyzer.EnsureCacheLoaded();
            }
            FileSystemInfo[] entries = di.GetFileSystemInfos();
            List<EntryItem> syncClarityCandidates = sortField == SortField.EffectiveResolution ? new List<EntryItem>() : null;

            foreach (FileSystemInfo fsi in entries)
            {
                string name = fsi.Name;
                if (name.StartsWith(".") || name == "_标签索引") continue;
                bool isDir = (fsi.Attributes & FileAttributes.Directory) != 0;

                if (isDir)
                {
                    if ((fsi.Attributes & FileAttributes.Hidden) != 0 && !string.Equals(fsi.FullName, archiveRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new EntryItem
                    {
                        FullPath = fsi.FullName,
                        Name = name,
                        IsFolder = true,
                        CreatedAt = needStat ? fsi.CreationTimeUtc : DateTime.MinValue,
                        ModifiedAt = needStat ? fsi.LastWriteTimeUtc : DateTime.MinValue,
                        TagUids = tagLookup(fsi.FullName),
                        CoverImagePath = null
                    });
                }
                else
                {
                    if (string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.StartsWith("_dsh_") || name.StartsWith("_library_")) continue;
                    FileInfo fi = fsi as FileInfo;
                    string ext = Path.GetExtension(name).ToLowerInvariant();
                    bool isImage = Array.IndexOf(IMAGE_EXTS, ext) >= 0;
                    bool isMedia = isImage || VirtualGridCanvas.IsVideoExtension(ext);
                    long len = (fi != null) ? fi.Length : 0L;
                    DateTime mtimeUtc = fsi.LastWriteTimeUtc;

                    ImageClarityInfo clarity = default(ImageClarityInfo);
                    if (isImage && sortField == SortField.EffectiveResolution)
                    {
                        ImageClarityAnalyzer.TryGetCached(fsi.FullName, len, mtimeUtc.Ticks, out clarity);
                    }

                    EntryItem item = new EntryItem
                    {
                        FullPath = fsi.FullName,
                        Name = name,
                        IsFolder = false,
                        SizeBytes = needStat ? len : 0L,
                        CreatedAt = needStat ? fsi.CreationTimeUtc : DateTime.MinValue,
                        ModifiedAt = needStat ? mtimeUtc : DateTime.MinValue,
                        TagUids = tagLookup(fsi.FullName),
                        CoverImagePath = isMedia ? fsi.FullName : null,
                        Clarity = clarity
                    };
                    list.Add(item);

                    if (isImage && sortField == SortField.EffectiveResolution && !clarity.HasClarity)
                    {
                        syncClarityCandidates.Add(item);
                    }
                }
            }

            // 仅对小型目录（<= 64 项且未缓存 <= 24 张）在首屏同步算完；大目录 0ms 立即打开界面，全部转后台低优先级线程计算
            if (syncClarityCandidates != null && syncClarityCandidates.Count > 0 && syncClarityCandidates.Count <= 24 && list.Count <= 64)
            {
                ComputeClarityBatchWithBudget(syncClarityCandidates, 1200);
            }
            if (sortField == SortField.EffectiveResolution && list.Count <= 64)
            {
                ImageClarityAnalyzer.FlushCacheToDiskIfDirty();
            }

            using (Perf.Measure("dir.sort"))
            {
                list.Sort((a, b) => CompareEntries(a, b, sortField, sortDescending, sortFoldersFirst));
            }
        }

        internal static void ComputeClarityBatchWithBudget(List<EntryItem> pending, int maxBudgetMs)
        {
            if (pending == null || pending.Count == 0) return;
            Stopwatch sw = Stopwatch.StartNew();
            int next = 0;
            int maxDeg = Math.Max(2, Math.Min(Environment.ProcessorCount / 2, 6));
            Parallel.For(0, Math.Min(maxDeg, pending.Count), worker =>
            {
                while (true)
                {
                    if (sw.ElapsedMilliseconds > maxBudgetMs) break;
                    int idx = Interlocked.Increment(ref next) - 1;
                    if (idx < 0 || idx >= pending.Count) break;
                    EntryItem it = pending[idx];
                    if (it == null || it.Clarity.HasClarity) continue;
                    it.Clarity = ImageClarityAnalyzer.GetOrCompute(it.FullPath, it.SizeBytes, it.ModifiedAt.Ticks);
                }
            });
        }

        private void StartBackgroundClaritySortIfNeeded(List<EntryItem> items, int gen)
        {
            if (items == null || items.Count == 0) return;
            List<EntryItem> remaining = new List<EntryItem>();
            int totalImages = 0;
            for (int i = 0; i < items.Count; i++)
            {
                EntryItem it = items[i];
                if (it != null && !it.IsFolder && ImageClarityAnalyzer.IsSupportedImagePath(it.FullPath))
                {
                    totalImages++;
                    if (!it.Clarity.HasClarity) remaining.Add(it);
                }
            }
            if (remaining.Count == 0)
            {
                ImageClarityAnalyzer.FlushCacheToDiskIfDirty();
                return;
            }

            int baseDone = totalImages - remaining.Count;
            _statusLabel.Text = string.Format("正在计算等效分辨率 ({0}/{1}) ...", baseDone, totalImages);

            // 结果通过无锁队列投递回 UI 线程再写入 EntryItem.Clarity，彻底避免后台写与 UI 线程 List.Sort 并发竞争
            ConcurrentQueue<KeyValuePair<EntryItem, ImageClarityInfo>> readyQueue =
                new ConcurrentQueue<KeyValuePair<EntryItem, ImageClarityInfo>>();

            int workerCount = Math.Min(Math.Max(2, Environment.ProcessorCount / 4), Math.Min(4, remaining.Count));
            int next = 0;
            int doneInRemaining = 0;
            int aliveWorkers = workerCount;
            long lastStatusTick = Environment.TickCount;
            long lastResortTick = Environment.TickCount;
            int resortIntervalMs = items.Count > 240 ? 1500 : 500;

            for (int w = 0; w < workerCount; w++)
            {
                Thread th = new Thread(() =>
                {
                    try
                    {
                        while (true)
                        {
                            if (gen != _claritySortGeneration || IsDisposed) break;
                            int idx = Interlocked.Increment(ref next) - 1;
                            if (idx < 0 || idx >= remaining.Count) break;
                            EntryItem it = remaining[idx];
                            if (it != null)
                            {
                                ImageClarityInfo info = ImageClarityAnalyzer.GetOrCompute(it.FullPath, it.SizeBytes, it.ModifiedAt.Ticks);
                                if (info.HasClarity)
                                {
                                    readyQueue.Enqueue(new KeyValuePair<EntryItem, ImageClarityInfo>(it, info));
                                }
                            }
                            int curDone = Interlocked.Increment(ref doneInRemaining);
                            if ((curDone & 127) == 0)
                            {
                                ImageClarityAnalyzer.FlushCacheToDiskIfDirty();
                            }

                            long nowTick = Environment.TickCount;
                            long prevSt = Interlocked.Read(ref lastStatusTick);
                            if (nowTick - prevSt >= 250 && Interlocked.CompareExchange(ref lastStatusTick, nowTick, prevSt) == prevSt)
                            {
                                bool doResort = false;
                                long prevRs = Interlocked.Read(ref lastResortTick);
                                if (nowTick - prevRs >= resortIntervalMs && Interlocked.CompareExchange(ref lastResortTick, nowTick, prevRs) == prevRs)
                                {
                                    doResort = true;
                                }
                                PostClarityProgressUpdate(gen, readyQueue, baseDone + curDone, totalImages, doResort, false);
                            }
                        }
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref aliveWorkers) == 0)
                        {
                            ImageClarityAnalyzer.FlushCacheToDiskIfDirty();
                            if (gen == _claritySortGeneration && !IsDisposed)
                            {
                                PostClarityProgressUpdate(gen, readyQueue, totalImages, totalImages, true, true);
                            }
                        }
                    }
                });
                th.IsBackground = true;
                th.Priority = ThreadPriority.BelowNormal;
                th.Name = "dsh-clarity-" + w;
                th.Start();
            }
        }

        private void PostClarityProgressUpdate(
            int gen,
            ConcurrentQueue<KeyValuePair<EntryItem, ImageClarityInfo>> readyQueue,
            int doneCount,
            int totalCount,
            bool resortNow,
            bool finished)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(new Action(() =>
                {
                    if (gen != _claritySortGeneration || IsDisposed) return;

                    int applied = 0;
                    KeyValuePair<EntryItem, ImageClarityInfo> kv;
                    while (readyQueue.TryDequeue(out kv))
                    {
                        if (kv.Key != null)
                        {
                            kv.Key.Clarity = kv.Value;
                            applied++;
                        }
                    }

                    if ((resortNow || finished) && _sortField == SortField.EffectiveResolution && _grid != null)
                    {
                        _grid.ReSortInPlace((a, b) => CompareEntries(a, b, _sortField, _sortDescending, _sortFoldersFirst));
                    }
                    else if (applied > 0 && _grid != null && _grid.ShowClarityBadge)
                    {
                        _grid.Invalidate();
                    }

                    if (!finished)
                    {
                        _statusLabel.Text = string.Format("正在计算等效分辨率 ({0}/{1}) ...", doneCount, totalCount);
                    }
                    else
                    {
                        OnSelectionChanged();
                    }
                }));
            }
            catch { }
        }

        public static string FindFirstImageInFolder(string folderPath, int depth = 0)
        {
            if (depth > 2) return null;
            try
            {
                string leafName = Path.GetFileName(folderPath.TrimEnd('\\', '/'));
                if (string.Equals(leafName, "Windows", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leafName, "Program Files", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leafName, "Program Files (x86)", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leafName, "ProgramData", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leafName, "AppData", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leafName, "$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leafName, "System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leafName, "WinSxS", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leafName, "SystemApps", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                string[] files = Directory.GetFiles(folderPath);
                Array.Sort(files, (a, b) => NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));
                string firstVideoFallback = null;
                foreach (string f in files)
                {
                    string name = Path.GetFileName(f);
                    if (name.StartsWith(".")) continue;
                    string ext = Path.GetExtension(name).ToLowerInvariant();
                    if (Array.IndexOf(IMAGE_EXTS, ext) >= 0) return f;
                    if (firstVideoFallback == null && VirtualGridCanvas.IsVideoExtension(ext)) firstVideoFallback = f;
                }
                if (firstVideoFallback != null) return firstVideoFallback;
                string[] subdirs = Directory.GetDirectories(folderPath);
                Array.Sort(subdirs, (a, b) => NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));
                foreach (string sub in subdirs)
                {
                    if (Path.GetFileName(sub).StartsWith(".")) continue;
                    string subImg = FindFirstImageInFolder(sub, depth + 1);
                    if (subImg != null) return subImg;
                }
            }
            catch (Exception ex) { Log.Debug(ex, "查找文件夹封面: " + folderPath); }
            return null;
        }
    }
}
