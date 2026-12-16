// 左下角三组快捷记忆数据模型与持久化存储：
// 1. 打开过文件的文件夹（FileFolders）：仅在打开文件时统计其父文件夹（纯浏览/打开文件夹不统计），按规范化路径去重，记忆该文件夹最近打开的文件以便定位；
// 2. 历史打开过的文件（RecentFiles）：软件内打开过的文件去重快捷列表（上限 300 条）；
// 3. 历史打开记录（MergedTimeline）：统一时间轴清单，独立保留最近 300 条文件打开记录 + 最近 100 条文件夹打开记录，按时间倒序合并展示。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DshGalleryExplorer
{
    internal enum OpenHistoryKind
    {
        File = 0,
        Folder = 1
    }

    internal sealed class OpenHistoryEntry
    {
        public OpenHistoryKind Kind;
        public string FullPath;
        public string SecondaryPath; // Group 1 中保存该文件夹内最后一次打开的文件路径，点击时直接定位到该文件
        public DateTime OpenedAtUtc;

        public string DisplayName
        {
            get
            {
                if (string.IsNullOrEmpty(FullPath)) return "";
                string trimmed = FullPath.TrimEnd('\\', '/');
                if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";
                string leaf = Path.GetFileName(trimmed);
                return string.IsNullOrEmpty(leaf) ? FullPath : leaf;
            }
        }

        public string ParentDirectoryDisplay
        {
            get
            {
                if (string.IsNullOrEmpty(FullPath)) return "";
                try
                {
                    string trimmed = FullPath.TrimEnd('\\', '/');
                    if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";
                    string dir = Path.GetDirectoryName(trimmed);
                    return dir ?? "";
                }
                catch
                {
                    return "";
                }
            }
        }

        public string FormatCompactLocalTime()
        {
            if (OpenedAtUtc <= DateTime.MinValue) return "";
            DateTime local = OpenedAtUtc.ToLocalTime();
            DateTime now = DateTime.Now;
            if (local.Year == now.Year)
            {
                return local.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
            }
            return local.ToString("yy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        public string FormatFullLocalTime()
        {
            if (OpenedAtUtc <= DateTime.MinValue) return "";
            return OpenedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
    }

    internal sealed class OpenHistoryStore
    {
        public const int MaxFileTimelineRecords = 300;
        public const int MaxFolderTimelineRecords = 100;
        public const int MaxUniqueFiles = 300;
        public const int MaxUniqueFileFolders = 100;

        private readonly object _sync = new object();
        // 组 1：打开过文件的文件夹（不重复，仅打开文件时录入）
        private readonly List<OpenHistoryEntry> _fileFolders = new List<OpenHistoryEntry>();
        // 组 2：历史打开过的文件（不重复快捷列表，最多 300 条）
        private readonly List<OpenHistoryEntry> _recentFiles = new List<OpenHistoryEntry>();
        // 组 3 时间轴拆分为独立配额的两条队列（文件 300 条 + 文件夹 100 条），展示时按时间轴合并
        private readonly List<OpenHistoryEntry> _fileTimeline = new List<OpenHistoryEntry>();
        private readonly List<OpenHistoryEntry> _folderTimeline = new List<OpenHistoryEntry>();

        public event Action Changed;

        public static string NormalizePath(string path, bool isFolder)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string raw = path.Trim().Replace('/', '\\');
                if (raw.Length == 2 && raw[1] == ':') raw += "\\";
                string full = Path.GetFullPath(raw);
                if (isFolder)
                {
                    string trimmed = full.TrimEnd('\\');
                    if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";
                    return trimmed;
                }
                return full;
            }
            catch
            {
                return path.Trim().Replace('/', '\\');
            }
        }

        private static bool PathEquals(string a, string b, bool isFolder)
        {
            if (isFolder)
            {
                return string.Equals(MainWindow.NormalizeFolderKey(a), MainWindow.NormalizeFolderKey(b), StringComparison.OrdinalIgnoreCase);
            }
            return string.Equals(NormalizePath(a, false), NormalizePath(b, false), StringComparison.OrdinalIgnoreCase);
        }

        public void LoadFromDisk()
        {
            string file = AppPaths.OpenHistoryPath;
            lock (_sync)
            {
                _fileFolders.Clear();
                _recentFiles.Clear();
                _fileTimeline.Clear();
                _folderTimeline.Clear();

                try
                {
                    if (!File.Exists(file)) return;
                    string[] lines = File.ReadAllLines(file, Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i];
                        if (string.IsNullOrEmpty(line) || line[0] == '#') continue;
                        string[] parts = line.Split('\t');
                        if (parts.Length < 3) continue;

                        string bucket = parts[0];
                        long ticks;
                        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks)) continue;
                        string fullPath = parts[2];
                        if (string.IsNullOrWhiteSpace(fullPath)) continue;
                        string secondary = parts.Length >= 4 ? parts[3] : "";
                        DateTime ts = ticks > 0 ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.UtcNow;

                        if (bucket == "FF")
                        {
                            if (_fileFolders.Count < MaxUniqueFileFolders)
                            {
                                _fileFolders.Add(new OpenHistoryEntry
                                {
                                    Kind = OpenHistoryKind.Folder,
                                    FullPath = NormalizePath(fullPath, true),
                                    SecondaryPath = string.IsNullOrWhiteSpace(secondary) ? "" : NormalizePath(secondary, false),
                                    OpenedAtUtc = ts
                                });
                            }
                        }
                        else if (bucket == "RF")
                        {
                            if (_recentFiles.Count < MaxUniqueFiles)
                            {
                                _recentFiles.Add(new OpenHistoryEntry
                                {
                                    Kind = OpenHistoryKind.File,
                                    FullPath = NormalizePath(fullPath, false),
                                    OpenedAtUtc = ts
                                });
                            }
                        }
                        else if (bucket == "TF")
                        {
                            if (_fileTimeline.Count < MaxFileTimelineRecords)
                            {
                                _fileTimeline.Add(new OpenHistoryEntry
                                {
                                    Kind = OpenHistoryKind.File,
                                    FullPath = NormalizePath(fullPath, false),
                                    OpenedAtUtc = ts
                                });
                            }
                        }
                        else if (bucket == "TD")
                        {
                            if (_folderTimeline.Count < MaxFolderTimelineRecords)
                            {
                                _folderTimeline.Add(new OpenHistoryEntry
                                {
                                    Kind = OpenHistoryKind.Folder,
                                    FullPath = NormalizePath(fullPath, true),
                                    OpenedAtUtc = ts
                                });
                            }
                        }
                    }

                    DeduplicateInPlace(_fileFolders, true, MaxUniqueFileFolders);
                    DeduplicateInPlace(_recentFiles, false, MaxUniqueFiles);
                    _fileTimeline.Sort((a, b) => b.OpenedAtUtc.CompareTo(a.OpenedAtUtc));
                    _folderTimeline.Sort((a, b) => b.OpenedAtUtc.CompareTo(a.OpenedAtUtc));
                    TrimList(_fileTimeline, MaxFileTimelineRecords);
                    TrimList(_folderTimeline, MaxFolderTimelineRecords);
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "读取打开历史记录失败: " + file);
                }
            }
        }

        private static void DeduplicateInPlace(List<OpenHistoryEntry> list, bool isFolder, int maxCount)
        {
            list.Sort((a, b) => b.OpenedAtUtc.CompareTo(a.OpenedAtUtc));
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<OpenHistoryEntry> clean = new List<OpenHistoryEntry>(Math.Min(list.Count, maxCount));
            for (int i = 0; i < list.Count && clean.Count < maxCount; i++)
            {
                string key = isFolder ? MainWindow.NormalizeFolderKey(list[i].FullPath) : NormalizePath(list[i].FullPath, false).ToLowerInvariant();
                if (string.IsNullOrEmpty(key) || !seen.Add(key)) continue;
                clean.Add(list[i]);
            }
            list.Clear();
            list.AddRange(clean);
        }

        private static void TrimList(List<OpenHistoryEntry> list, int maxCount)
        {
            if (list.Count > maxCount)
            {
                list.RemoveRange(maxCount, list.Count - maxCount);
            }
        }

        public void SaveToDisk()
        {
            string file = AppPaths.OpenHistoryPath;
            lock (_sync)
            {
                try
                {
                    string dir = Path.GetDirectoryName(file);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    StringBuilder sb = new StringBuilder(
                        (_fileFolders.Count + _recentFiles.Count + _fileTimeline.Count + _folderTimeline.Count) * 96 + 64);
                    sb.Append("# DSH Open History v1 (FF=FileFolders, RF=RecentFiles, TF=FileTimeline<=300, TD=FolderTimeline<=100)\n");

                    AppendBucket(sb, "FF", _fileFolders, true);
                    AppendBucket(sb, "RF", _recentFiles, false);
                    AppendBucket(sb, "TF", _fileTimeline, false);
                    AppendBucket(sb, "TD", _folderTimeline, false);

                    string tmp = file + ".tmp";
                    File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                    if (File.Exists(file))
                    {
                        File.Copy(tmp, file, true);
                        try { File.Delete(tmp); } catch { }
                    }
                    else
                    {
                        File.Move(tmp, file);
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "保存打开历史记录失败: " + file);
                }
            }
        }

        private static void AppendBucket(StringBuilder sb, string tag, List<OpenHistoryEntry> list, bool includeSecondary)
        {
            for (int i = 0; i < list.Count; i++)
            {
                OpenHistoryEntry e = list[i];
                if (e == null || string.IsNullOrEmpty(e.FullPath)) continue;
                sb.Append(tag).Append('\t')
                  .Append(e.OpenedAtUtc.Ticks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                  .Append(e.FullPath.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
                if (includeSecondary && !string.IsNullOrEmpty(e.SecondaryPath))
                {
                    sb.Append('\t').Append(e.SecondaryPath.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
                }
                sb.Append('\n');
            }
        }

        /// <summary>
        /// 记录用户在软件内打开了一个文件（同步更新：1. 打开过文件的文件夹去重表；2. 历史打开过的文件去重表；3. 时间轴文件记录 <=300 条）。
        /// </summary>
        public void RecordFileOpened(string filePath, DateTime? explicitUtc = null, bool persist = true)
        {
            string normFile = NormalizePath(filePath, false);
            if (string.IsNullOrEmpty(normFile)) return;
            string parentDir = "";
            try { parentDir = NormalizePath(Path.GetDirectoryName(normFile), true); } catch { }

            DateTime nowUtc = explicitUtc.HasValue ? explicitUtc.Value : DateTime.UtcNow;

            lock (_sync)
            {
                // 1. 更新「打开过文件的文件夹」（不重复显示，置于首位并记住最新打开的文件路径用于跳转定位）
                if (!string.IsNullOrEmpty(parentDir))
                {
                    for (int i = _fileFolders.Count - 1; i >= 0; i--)
                    {
                        if (PathEquals(_fileFolders[i].FullPath, parentDir, true))
                            _fileFolders.RemoveAt(i);
                    }
                    _fileFolders.Insert(0, new OpenHistoryEntry
                    {
                        Kind = OpenHistoryKind.Folder,
                        FullPath = parentDir,
                        SecondaryPath = normFile,
                        OpenedAtUtc = nowUtc
                    });
                    TrimList(_fileFolders, MaxUniqueFileFolders);
                }

                // 2. 更新「历史打开过的文件」（去重快捷列表，最多 300 条）
                for (int i = _recentFiles.Count - 1; i >= 0; i--)
                {
                    if (PathEquals(_recentFiles[i].FullPath, normFile, false))
                        _recentFiles.RemoveAt(i);
                }
                _recentFiles.Insert(0, new OpenHistoryEntry
                {
                    Kind = OpenHistoryKind.File,
                    FullPath = normFile,
                    OpenedAtUtc = nowUtc
                });
                TrimList(_recentFiles, MaxUniqueFiles);

                // 3. 写入时间轴文件清单（保留 300 条；仅防 800ms 内同文件双击抖动重复入账）
                if (!explicitUtc.HasValue && _fileTimeline.Count > 0 &&
                    PathEquals(_fileTimeline[0].FullPath, normFile, false) &&
                    Math.Abs((nowUtc - _fileTimeline[0].OpenedAtUtc).TotalMilliseconds) < 800)
                {
                    _fileTimeline[0].OpenedAtUtc = nowUtc;
                }
                else
                {
                    _fileTimeline.Insert(0, new OpenHistoryEntry
                    {
                        Kind = OpenHistoryKind.File,
                        FullPath = normFile,
                        OpenedAtUtc = nowUtc
                    });
                    if (explicitUtc.HasValue)
                    {
                        _fileTimeline.Sort((a, b) => b.OpenedAtUtc.CompareTo(a.OpenedAtUtc));
                    }
                    TrimList(_fileTimeline, MaxFileTimelineRecords);
                }
            }

            if (persist)
            {
                SaveToDisk();
            }
            RaiseChanged();
        }

        /// <summary>
        /// 记录用户在软件内打开了一个文件夹（仅写入时间轴文件夹记录 &lt;=100 条；绝不计入「打开过文件的文件夹」与「历史打开过的文件」）。
        /// </summary>
        public void RecordFolderOpened(string folderPath, DateTime? explicitUtc = null, bool persist = true)
        {
            string normDir = NormalizePath(folderPath, true);
            if (string.IsNullOrEmpty(normDir)) return;
            DateTime nowUtc = explicitUtc.HasValue ? explicitUtc.Value : DateTime.UtcNow;

            lock (_sync)
            {
                // 连续刷新同一目录（< 1.5s）只刷新时间戳，避免刷屏
                if (!explicitUtc.HasValue && _folderTimeline.Count > 0 &&
                    PathEquals(_folderTimeline[0].FullPath, normDir, true) &&
                    Math.Abs((nowUtc - _folderTimeline[0].OpenedAtUtc).TotalMilliseconds) < 1500)
                {
                    _folderTimeline[0].OpenedAtUtc = nowUtc;
                }
                else
                {
                    _folderTimeline.Insert(0, new OpenHistoryEntry
                    {
                        Kind = OpenHistoryKind.Folder,
                        FullPath = normDir,
                        OpenedAtUtc = nowUtc
                    });
                    if (explicitUtc.HasValue)
                    {
                        _folderTimeline.Sort((a, b) => b.OpenedAtUtc.CompareTo(a.OpenedAtUtc));
                    }
                    TrimList(_folderTimeline, MaxFolderTimelineRecords);
                }
            }

            if (persist)
            {
                SaveToDisk();
            }
            RaiseChanged();
        }

        public List<OpenHistoryEntry> GetFileFoldersSnapshot()
        {
            lock (_sync)
            {
                return CloneList(_fileFolders);
            }
        }

        public List<OpenHistoryEntry> GetRecentFilesSnapshot()
        {
            lock (_sync)
            {
                return CloneList(_recentFiles);
            }
        }

        /// <summary>
        /// 获取统一时间轴清单：合并最多 300 条文件记录 + 最多 100 条文件夹记录，按打开时间倒序排列。
        /// </summary>
        public List<OpenHistoryEntry> GetMergedTimelineSnapshot()
        {
            lock (_sync)
            {
                List<OpenHistoryEntry> merged = new List<OpenHistoryEntry>(_fileTimeline.Count + _folderTimeline.Count);
                merged.AddRange(CloneList(_fileTimeline));
                merged.AddRange(CloneList(_folderTimeline));
                merged.Sort((a, b) =>
                {
                    int cmp = b.OpenedAtUtc.CompareTo(a.OpenedAtUtc);
                    if (cmp != 0) return cmp;
                    return string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase);
                });
                return merged;
            }
        }

        public void GetCounts(out int fileFolderCount, out int recentFileCount, out int timelineTotalCount, out int timelineFileCount, out int timelineFolderCount)
        {
            lock (_sync)
            {
                fileFolderCount = _fileFolders.Count;
                recentFileCount = _recentFiles.Count;
                timelineFileCount = _fileTimeline.Count;
                timelineFolderCount = _folderTimeline.Count;
                timelineTotalCount = _fileTimeline.Count + _folderTimeline.Count;
            }
        }

        public void RemoveEntry(int groupIndex, OpenHistoryEntry target)
        {
            if (target == null) return;
            lock (_sync)
            {
                if (groupIndex == 0)
                {
                    _fileFolders.RemoveAll(e => PathEquals(e.FullPath, target.FullPath, true));
                }
                else if (groupIndex == 1)
                {
                    _recentFiles.RemoveAll(e => PathEquals(e.FullPath, target.FullPath, false));
                }
                else if (groupIndex == 2)
                {
                    if (target.Kind == OpenHistoryKind.Folder)
                    {
                        RemoveSingleTimelineMatch(_folderTimeline, target, true);
                    }
                    else
                    {
                        RemoveSingleTimelineMatch(_fileTimeline, target, false);
                    }
                }
            }
            SaveToDisk();
            RaiseChanged();
        }

        private static void RemoveSingleTimelineMatch(List<OpenHistoryEntry> list, OpenHistoryEntry target, bool isFolder)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].OpenedAtUtc == target.OpenedAtUtc && PathEquals(list[i].FullPath, target.FullPath, isFolder))
                {
                    list.RemoveAt(i);
                    return;
                }
            }
        }

        public int PruneMissingEntries(int groupIndex)
        {
            int removed = 0;
            lock (_sync)
            {
                if (groupIndex == 0)
                {
                    removed += _fileFolders.RemoveAll(e => string.IsNullOrEmpty(e.FullPath) || !Directory.Exists(e.FullPath));
                }
                else if (groupIndex == 1)
                {
                    removed += _recentFiles.RemoveAll(e => string.IsNullOrEmpty(e.FullPath) || !File.Exists(e.FullPath));
                }
                else if (groupIndex == 2)
                {
                    removed += _fileTimeline.RemoveAll(e => string.IsNullOrEmpty(e.FullPath) || !File.Exists(e.FullPath));
                    removed += _folderTimeline.RemoveAll(e => string.IsNullOrEmpty(e.FullPath) || !Directory.Exists(e.FullPath));
                }
            }
            if (removed > 0)
            {
                SaveToDisk();
                RaiseChanged();
            }
            return removed;
        }

        public void ClearGroup(int groupIndex)
        {
            lock (_sync)
            {
                if (groupIndex == 0) _fileFolders.Clear();
                else if (groupIndex == 1) _recentFiles.Clear();
                else if (groupIndex == 2)
                {
                    _fileTimeline.Clear();
                    _folderTimeline.Clear();
                }
            }
            SaveToDisk();
            RaiseChanged();
        }

        private static List<OpenHistoryEntry> CloneList(List<OpenHistoryEntry> src)
        {
            List<OpenHistoryEntry> copy = new List<OpenHistoryEntry>(src.Count);
            for (int i = 0; i < src.Count; i++)
            {
                OpenHistoryEntry e = src[i];
                copy.Add(new OpenHistoryEntry
                {
                    Kind = e.Kind,
                    FullPath = e.FullPath,
                    SecondaryPath = e.SecondaryPath,
                    OpenedAtUtc = e.OpenedAtUtc
                });
            }
            return copy;
        }

        private void RaiseChanged()
        {
            Action handler = Changed;
            if (handler != null) handler();
        }
    }
}
