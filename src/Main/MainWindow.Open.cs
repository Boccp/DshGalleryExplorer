// 打开条目：文件夹进入、图片用内置看图器、视频交给 ScreenboxLite（带 DSH_GALLERY_SORT_SPEC）。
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
        private static string ResolveScreenboxLitePath()
        {
            return AppPaths.ResolveScreenboxLitePath();
        }

        private void OnItemOpened(EntryItem item)
        {
            HideVideoHoverPreview();
            if (item == null) return;
            if (item.IsFolder)
            {
                NavigateTo(item.FullPath, true);
            }
            else
            {
                if (!_suppressOpenHistoryRecord && _openHistory != null && !string.IsNullOrEmpty(item.FullPath))
                {
                    _openHistory.RecordFileOpened(item.FullPath);
                }

                string ext = Path.GetExtension(item.FullPath).ToLowerInvariant();
                if (Array.IndexOf(IMAGE_EXTS, ext) >= 0)
                {
                    List<string> orderedImgs = new List<string>();
                    if (_grid != null && _grid.Items != null)
                    {
                        foreach (EntryItem it in _grid.Items)
                        {
                            if (it != null && !it.IsFolder && Array.IndexOf(IMAGE_EXTS, Path.GetExtension(it.FullPath).ToLowerInvariant()) >= 0)
                                orderedImgs.Add(it.FullPath);
                        }
                    }
                    FastImageViewerForm viewer = new FastImageViewerForm(item.FullPath, orderedImgs);
                    viewer.Show(this);
                }
                else if (VirtualGridCanvas.IsVideoExtension(ext))
                {
                    try
                    {
                        string screenboxExe = ResolveScreenboxLitePath();
                        if (!string.IsNullOrEmpty(screenboxExe))
                        {
                            string sortProp = "System.ItemNameDisplay";
                            if (_sortField == SortField.CreatedTime) sortProp = "System.DateCreated";
                            else if (_sortField == SortField.ModifiedTime) sortProp = "System.DateModified";
                            else if (_sortField == SortField.Size) sortProp = "System.Size";
                            string sortSpec = "prop:" + (_sortDescending ? "-" : "") + sortProp + ";";

                            string playlistFile = null;
                            if ((_sortField == SortField.Tag || _sortField == SortField.EffectiveResolution || !string.IsNullOrEmpty(_activeTagFilter)) && _grid != null && _grid.Items != null)
                            {
                                try
                                {
                                    List<string> orderedVideos = new List<string>();
                                    foreach (EntryItem it in _grid.Items)
                                    {
                                        if (it != null && !it.IsFolder && VirtualGridCanvas.IsVideoExtension(Path.GetExtension(it.FullPath).ToLowerInvariant()))
                                            orderedVideos.Add(it.FullPath);
                                    }
                                    if (orderedVideos.Count > 0)
                                    {
                                        string cacheDir = AppPaths.CacheRoot;
                                        if (!Directory.Exists(cacheDir)) Directory.CreateDirectory(cacheDir);
                                        playlistFile = Path.Combine(cacheDir, "_dsh_active_video_playlist.txt");
                                        File.WriteAllLines(playlistFile, orderedVideos.ToArray(), new UTF8Encoding(false));
                                    }
                                }
                                catch (Exception ex) { Log.Debug(ex, "写入视频播放列表文件"); playlistFile = null; }
                            }

                            ProcessStartInfo psi = new ProcessStartInfo
                            {
                                FileName = screenboxExe,
                                Arguments = "\"" + item.FullPath + "\"",
                                UseShellExecute = false
                            };
                            psi.EnvironmentVariables["DSH_GALLERY_SORT_SPEC"] = sortSpec;
                            if (!string.IsNullOrEmpty(playlistFile))
                                psi.EnvironmentVariables["DSH_GALLERY_PLAYLIST_FILE"] = playlistFile;
                            Process.Start(psi);
                        }
                        else
                        {
                            Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
                        }
                    }
                    catch (Exception ex) { Log.Warn(ex, "启动视频播放器失败: " + item.FullPath); }
                }
                else
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
                    }
                    catch (Exception ex) { Log.Warn(ex, "打开文件失败: " + item.FullPath); }
                }
            }
        }
    }
}
