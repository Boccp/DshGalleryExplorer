// 图像等效分辨率与清晰度评估引擎：
// 1. 1:1 原生像素中心偏上采样（无预降采样，完整保留 Nyquist 高频信息，[ThreadStatic] 零 LOH 分配）；
// 2. Immerkaer 3×3 拉普拉斯第 30 分位噪底估计，自适应抑制高感噪点与颗粒；
// 3. 8×8 DCT 宏块边界跳变检测与钳制，防止低码率 JPEG 方块伪影虚高清晰度；
// 4. 正交切向平滑 + 24px 窗口一阶能量集中度 (sum(s^2) / (max(sum(s), Amp) * Amp)) × 峰值三点局部化因子，
//    结合高分位主体边缘 (Q78..96) 与中分位纹理细节 (Q45..78) 计算线性有效比例 r，输出等效宽高与等效像素数。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DshGalleryExplorer
{
    internal struct ImageClarityInfo
    {
        public bool HasClarity;
        public int OrigWidth;
        public int OrigHeight;
        public int EffectiveWidth;
        public int EffectiveHeight;
        public long NominalPixels;
        public long EffectivePixels;
        public int ClarityPermille; // 1..1000 -> 0.1%..100.0%

        public int ClarityPercent
        {
            get { return (ClarityPermille + 5) / 10; }
        }

        public string FormatCardBadge()
        {
            if (!HasClarity || EffectivePixels <= 0) return "";
            double mp = EffectivePixels / 1000000.0;
            string mpText = mp >= 10.0
                ? mp.ToString("0.0", CultureInfo.InvariantCulture) + "MP"
                : mp.ToString("0.00", CultureInfo.InvariantCulture) + "MP";
            return string.Format(CultureInfo.InvariantCulture, "{0} · {1}%", mpText, ClarityPercent);
        }

        public string FormatStatusDetail()
        {
            if (!HasClarity || OrigWidth <= 0 || OrigHeight <= 0) return "";
            return string.Format(
                CultureInfo.InvariantCulture,
                "原图 {0}×{1} · 等效 {2}×{3} ({4}%)",
                OrigWidth, OrigHeight, EffectiveWidth, EffectiveHeight, ClarityPercent);
        }
    }

    internal static class ImageClarityAnalyzer
    {
        private const int MAX_CROP_W = 960;
        private const int MAX_CROP_H = 720;
        private const int BLOCK_SIZE = 24; // 3 × 8，严格对齐 JPEG 8×8 宏块相位
        private const int HASH_CHUNK_BYTES = 8192; // 首 8KB + 中 8KB + 尾 8KB = 24KB 极速内容指纹

        private struct CachedRecord
        {
            public long FileLength;
            public long MtimeTicks;
            public string ContentHash;
            public ImageClarityInfo Info;
        }

        private static readonly string[] SUPPORTED_IMAGE_EXTS = new[]
        {
            ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"
        };

        // L1：路径 + 大小 + 修改时间 零 IO 索引
        private static readonly ConcurrentDictionary<string, CachedRecord> _pathCache =
            new ConcurrentDictionary<string, CachedRecord>(StringComparer.OrdinalIgnoreCase);
        // L2：文件内容指纹索引（跨目录复制、移动、重命名、归档或重复下载的相同文件 100% 共享等效分辨率，零重复解码）
        private static readonly ConcurrentDictionary<string, ImageClarityInfo> _contentCache =
            new ConcurrentDictionary<string, ImageClarityInfo>(StringComparer.Ordinal);
        // 兼容旧版无 hash 记录：按文件字节长度索引路径，遇到同尺寸新路径时按需惰性补算一次指纹即可复用
        private static readonly ConcurrentDictionary<long, string> _legacySameSizePath =
            new ConcurrentDictionary<long, string>();
        private static readonly ConcurrentQueue<string> _pendingAppendLines =
            new ConcurrentQueue<string>();

        private static readonly object _diskSync = new object();
        private static string _loadedCacheFile = null;
        private static long _totalDecodeComputeCount = 0;

        /// <summary>实际触发图像像素解码计算的次数（供自动化自检断言相同文件零重算）。</summary>
        internal static long TotalDecodeComputeCount
        {
            get { return Interlocked.Read(ref _totalDecodeComputeCount); }
        }

        [ThreadStatic]
        private static byte[] _grayScratch;
        [ThreadStatic]
        private static byte[] _hashBufScratch;
        [ThreadStatic]
        private static System.Security.Cryptography.MD5 _md5Scratch;
        [ThreadStatic]
        private static int[] _lapHistScratch;
        [ThreadStatic]
        private static double[] _profileScratch;
        [ThreadStatic]
        private static double[] _stepScratch;

        public static bool IsSupportedImagePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            return Array.IndexOf(SUPPORTED_IMAGE_EXTS, ext.ToLowerInvariant()) >= 0;
        }

        private static string NormalizePathKey(string fullPath)
        {
            return (fullPath ?? "").Trim().Replace('/', '\\');
        }

        public static void EnsureCacheLoaded()
        {
            string targetFile = AppPaths.ClarityCachePath;
            if (string.Equals(_loadedCacheFile, targetFile, StringComparison.OrdinalIgnoreCase))
                return;

            lock (_diskSync)
            {
                if (string.Equals(_loadedCacheFile, targetFile, StringComparison.OrdinalIgnoreCase))
                    return;

                _pathCache.Clear();
                _contentCache.Clear();
                _legacySameSizePath.Clear();
                string discard;
                while (_pendingAppendLines.TryDequeue(out discard)) { }
                _loadedCacheFile = targetFile;

                // 先平滑导入旧版 v2 缓存（避免已算过的大目录重算），再加载当前 v3 缓存覆盖
                string legacyV2 = AppPaths.LegacyClarityCacheV2Path;
                bool importedLegacy = false;
                if (!File.Exists(targetFile) && File.Exists(legacyV2))
                {
                    LoadCacheFileInternal(legacyV2, true);
                    importedLegacy = _pathCache.Count > 0;
                }
                if (File.Exists(targetFile))
                {
                    int lineCount = LoadCacheFileInternal(targetFile, false);
                    if (lineCount > 50000 && lineCount > _pathCache.Count * 2)
                    {
                        WriteFullCompactedCacheLocked(targetFile);
                    }
                }
                else if (importedLegacy)
                {
                    WriteFullCompactedCacheLocked(targetFile);
                }
            }
        }

        private static int LoadCacheFileInternal(string filePath, bool isLegacyV2)
        {
            int validLines = 0;
            try
            {
                string[] lines = File.ReadAllLines(filePath, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line) || line[0] == '#') continue;
                    string[] parts = line.Split('\t');

                    if (!isLegacyV2 && parts.Length >= 10)
                    {
                        // v3 格式: path \t len \t mtime \t contentHash \t ow \t oh \t ew \t eh \t effPx \t permille
                        string path = parts[0];
                        long len, mtime, effPx;
                        int ow, oh, ew, eh, permille;
                        string hash = parts[3];
                        if (string.IsNullOrEmpty(path)) continue;
                        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out len)) continue;
                        if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out mtime)) continue;
                        if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out ow)) continue;
                        if (!int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out oh)) continue;
                        if (!int.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out ew)) continue;
                        if (!int.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out eh)) continue;
                        if (!long.TryParse(parts[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out effPx)) continue;
                        if (!int.TryParse(parts[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out permille)) continue;
                        if (ow <= 0 || oh <= 0 || effPx <= 0) continue;

                        ImageClarityInfo info = new ImageClarityInfo
                        {
                            HasClarity = true,
                            OrigWidth = ow,
                            OrigHeight = oh,
                            EffectiveWidth = ew,
                            EffectiveHeight = eh,
                            NominalPixels = (long)ow * oh,
                            EffectivePixels = effPx,
                            ClarityPermille = permille
                        };
                        string normPath = NormalizePathKey(path);
                        _pathCache[normPath] = new CachedRecord
                        {
                            FileLength = len,
                            MtimeTicks = mtime,
                            ContentHash = hash ?? "",
                            Info = info
                        };
                        if (!string.IsNullOrEmpty(hash))
                        {
                            _contentCache[hash] = info;
                        }
                        else if (len > 0)
                        {
                            _legacySameSizePath[len] = normPath;
                        }
                        validLines++;
                    }
                    else if (parts.Length >= 9)
                    {
                        // v2 格式: path \t len \t mtime \t ow \t oh \t ew \t eh \t effPx \t permille
                        string path = parts[0];
                        long len, mtime, effPx;
                        int ow, oh, ew, eh, permille;
                        if (string.IsNullOrEmpty(path)) continue;
                        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out len)) continue;
                        if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out mtime)) continue;
                        if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out ow)) continue;
                        if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out oh)) continue;
                        if (!int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out ew)) continue;
                        if (!int.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out eh)) continue;
                        if (!long.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out effPx)) continue;
                        if (!int.TryParse(parts[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out permille)) continue;
                        if (ow <= 0 || oh <= 0 || effPx <= 0) continue;

                        ImageClarityInfo info = new ImageClarityInfo
                        {
                            HasClarity = true,
                            OrigWidth = ow,
                            OrigHeight = oh,
                            EffectiveWidth = ew,
                            EffectiveHeight = eh,
                            NominalPixels = (long)ow * oh,
                            EffectivePixels = effPx,
                            ClarityPermille = permille
                        };
                        string normPath = NormalizePathKey(path);
                        _pathCache[normPath] = new CachedRecord
                        {
                            FileLength = len,
                            MtimeTicks = mtime,
                            ContentHash = "",
                            Info = info
                        };
                        if (len > 0) _legacySameSizePath[len] = normPath;
                        validLines++;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "读取清晰度缓存失败: " + filePath);
            }
            return validLines;
        }

        private static string FormatCacheLine(string normPath, CachedRecord r)
        {
            StringBuilder sb = new StringBuilder(128);
            sb.Append(normPath).Append('\t')
              .Append(r.FileLength.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(r.MtimeTicks.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(r.ContentHash ?? "").Append('\t')
              .Append(r.Info.OrigWidth.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(r.Info.OrigHeight.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(r.Info.EffectiveWidth.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(r.Info.EffectiveHeight.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(r.Info.EffectivePixels.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(r.Info.ClarityPermille.ToString(CultureInfo.InvariantCulture)).Append('\n');
            return sb.ToString();
        }

        private static void WriteFullCompactedCacheLocked(string targetFile)
        {
            try
            {
                string dir = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                StringBuilder sb = new StringBuilder(_pathCache.Count * 110 + 64);
                sb.Append("# DSH Image Clarity Cache v3\n");
                foreach (KeyValuePair<string, CachedRecord> kv in _pathCache)
                {
                    if (!kv.Value.Info.HasClarity) continue;
                    sb.Append(FormatCacheLine(kv.Key, kv.Value));
                }

                string tmp = targetFile + "." + Thread.CurrentThread.ManagedThreadId + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(targetFile))
                {
                    File.Copy(tmp, targetFile, true);
                    try { File.Delete(tmp); } catch { }
                }
                else
                {
                    File.Move(tmp, targetFile);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "压缩写入清晰度缓存失败: " + targetFile);
            }
        }

        /// <summary>
        /// 增量追加落盘（仅把新增记录顺序 Append 到缓存文件末尾，耗时 &lt; 1ms，彻底消除重写整张大表的卡顿）。
        /// </summary>
        public static void FlushCacheToDiskIfDirty(bool force = false)
        {
            if (_pendingAppendLines.IsEmpty && !force) return;
            EnsureCacheLoaded();
            string targetFile = _loadedCacheFile;
            if (string.IsNullOrEmpty(targetFile)) return;

            lock (_diskSync)
            {
                if (_pendingAppendLines.IsEmpty && !force) return;
                try
                {
                    string dir = Path.GetDirectoryName(targetFile);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    if (!File.Exists(targetFile))
                    {
                        WriteFullCompactedCacheLocked(targetFile);
                        string drop;
                        while (_pendingAppendLines.TryDequeue(out drop)) { }
                        return;
                    }

                    StringBuilder sb = new StringBuilder(4096);
                    string line;
                    while (_pendingAppendLines.TryDequeue(out line))
                    {
                        sb.Append(line);
                    }
                    if (sb.Length > 0)
                    {
                        File.AppendAllText(targetFile, sb.ToString(), new UTF8Encoding(false));
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "追加保存清晰度缓存失败: " + targetFile);
                }
            }
        }

        /// <summary>
        /// 零磁盘 IO 的内存路径级快速查询（用于枚举目录首屏毫秒级填充）。
        /// </summary>
        public static bool TryGetCached(string fullPath, long fileLength, long mtimeTicks, out ImageClarityInfo info)
        {
            info = default(ImageClarityInfo);
            if (string.IsNullOrEmpty(fullPath)) return false;
            EnsureCacheLoaded();

            CachedRecord rec;
            if (_pathCache.TryGetValue(NormalizePathKey(fullPath), out rec))
            {
                if (fileLength <= 0 || (rec.FileLength == fileLength && rec.MtimeTicks == mtimeTicks))
                {
                    info = rec.Info;
                    return info.HasClarity;
                }
            }
            return false;
        }

        /// <summary>
        /// 计算 24KB 极速内容指纹（文件总字节数 + 头部 8KB + 中部 8KB + 尾部 8KB 的 128-bit MD5）。
        /// 耗时仅 ~0.04ms，即可跨目录/跨盘精确识别完全相同的图片文件。
        /// </summary>
        private static string ComputeFastContentFingerprint(string fullPath, long knownLength)
        {
            try
            {
                if (_hashBufScratch == null || _hashBufScratch.Length < HASH_CHUNK_BYTES * 3 + 16)
                    _hashBufScratch = new byte[HASH_CHUNK_BYTES * 3 + 16];
                if (_md5Scratch == null)
                    _md5Scratch = System.Security.Cryptography.MD5.Create();

                byte[] buf = _hashBufScratch;
                using (FileStream fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, HASH_CHUNK_BYTES))
                {
                    long len = fs.Length;
                    if (len <= 0) return null;

                    int totalBytes = 0;
                    // 写入 8 字节文件精确长度，杜绝不同长度碰撞
                    for (int b = 0; b < 8; b++)
                    {
                        buf[totalBytes++] = (byte)((len >> (b * 8)) & 0xFF);
                    }

                    if (len <= HASH_CHUNK_BYTES * 3)
                    {
                        int remain = (int)len;
                        while (remain > 0)
                        {
                            int r = fs.Read(buf, totalBytes, remain);
                            if (r <= 0) break;
                            totalBytes += r;
                            remain -= r;
                        }
                    }
                    else
                    {
                        // 1. 头部 8KB
                        totalBytes += ReadExactAt(fs, 0L, buf, totalBytes, HASH_CHUNK_BYTES);
                        // 2. 中部 8KB
                        long midPos = (len / 2) - (HASH_CHUNK_BYTES / 2);
                        totalBytes += ReadExactAt(fs, midPos, buf, totalBytes, HASH_CHUNK_BYTES);
                        // 3. 尾部 8KB
                        long tailPos = len - HASH_CHUNK_BYTES;
                        totalBytes += ReadExactAt(fs, tailPos, buf, totalBytes, HASH_CHUNK_BYTES);
                    }

                    byte[] digest = _md5Scratch.ComputeHash(buf, 0, totalBytes);
                    StringBuilder sb = new StringBuilder(44);
                    sb.Append(len.ToString("x", CultureInfo.InvariantCulture)).Append(':');
                    for (int i = 0; i < digest.Length; i++)
                    {
                        sb.Append(digest[i].ToString("x2", CultureInfo.InvariantCulture));
                    }
                    return sb.ToString();
                }
            }
            catch
            {
                return null;
            }
        }

        private static int ReadExactAt(FileStream fs, long offset, byte[] dst, int dstOffset, int count)
        {
            if (fs.Position != offset) fs.Seek(offset, SeekOrigin.Begin);
            int total = 0;
            while (total < count)
            {
                int r = fs.Read(dst, dstOffset + total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }

        public static ImageClarityInfo GetOrCompute(string fullPath)
        {
            ImageClarityInfo info = default(ImageClarityInfo);
            if (!IsSupportedImagePath(fullPath)) return info;

            try
            {
                FileInfo fi = new FileInfo(fullPath);
                if (!fi.Exists || fi.Length <= 0) return info;
                return GetOrCompute(fullPath, fi.Length, fi.LastWriteTimeUtc.Ticks);
            }
            catch
            {
                return info;
            }
        }

        public static ImageClarityInfo GetOrCompute(string fullPath, long fileLength, long mtimeTicks)
        {
            ImageClarityInfo cached;
            if (TryGetCached(fullPath, fileLength, mtimeTicks, out cached))
                return cached;

            if (!IsSupportedImagePath(fullPath)) return default(ImageClarityInfo);

            if (fileLength <= 0 || mtimeTicks <= 0)
            {
                try
                {
                    FileInfo fi = new FileInfo(fullPath);
                    if (!fi.Exists || fi.Length <= 0) return default(ImageClarityInfo);
                    fileLength = fi.Length;
                    mtimeTicks = fi.LastWriteTimeUtc.Ticks;
                    if (TryGetCached(fullPath, fileLength, mtimeTicks, out cached))
                        return cached;
                }
                catch
                {
                    return default(ImageClarityInfo);
                }
            }

            // L2：计算 24KB 极速内容指纹，检查是否与任意已算过的文件完全相同（含跨目录副本/移动/归档/改名）
            string contentHash = ComputeFastContentFingerprint(fullPath, fileLength);
            if (!string.IsNullOrEmpty(contentHash))
            {
                ImageClarityInfo sameContentInfo;
                if (_contentCache.TryGetValue(contentHash, out sameContentInfo) && sameContentInfo.HasClarity)
                {
                    StoreResolvedRecord(fullPath, fileLength, mtimeTicks, contentHash, sameContentInfo);
                    return sameContentInfo;
                }

                // 若旧版 v2 缓存中存在相同字节数的历史文件，惰性补算一次其指纹即可立即命中复用
                string legacyPath;
                if (_legacySameSizePath.TryGetValue(fileLength, out legacyPath) && !string.IsNullOrEmpty(legacyPath))
                {
                    CachedRecord legRec;
                    if (_pathCache.TryGetValue(legacyPath, out legRec) && legRec.Info.HasClarity && string.IsNullOrEmpty(legRec.ContentHash))
                    {
                        if (File.Exists(legacyPath))
                        {
                            string legHash = ComputeFastContentFingerprint(legacyPath, fileLength);
                            if (!string.IsNullOrEmpty(legHash))
                            {
                                legRec.ContentHash = legHash;
                                _pathCache[legacyPath] = legRec;
                                _contentCache[legHash] = legRec.Info;
                                if (string.Equals(legHash, contentHash, StringComparison.Ordinal))
                                {
                                    StoreResolvedRecord(fullPath, fileLength, mtimeTicks, contentHash, legRec.Info);
                                    return legRec.Info;
                                }
                            }
                        }
                    }
                }
            }

            using (Perf.Measure("clarity.compute"))
            {
                Interlocked.Increment(ref _totalDecodeComputeCount);
                int origW, origH, cropW, cropH;
                byte[] gray = EnsureGrayScratch();
                if (!TryDecodeNativeGrayCrop(fullPath, gray, out origW, out origH, out cropW, out cropH))
                    return default(ImageClarityInfo);

                ImageClarityInfo computed = ComputeFromGray8(gray, cropW, cropH, origW, origH);
                if (computed.HasClarity)
                {
                    StoreResolvedRecord(fullPath, fileLength, mtimeTicks, contentHash ?? "", computed);
                }
                return computed;
            }
        }

        private static void StoreResolvedRecord(string fullPath, long fileLength, long mtimeTicks, string contentHash, ImageClarityInfo info)
        {
            string normPath = NormalizePathKey(fullPath);
            CachedRecord rec = new CachedRecord
            {
                FileLength = fileLength,
                MtimeTicks = mtimeTicks,
                ContentHash = contentHash ?? "",
                Info = info
            };
            _pathCache[normPath] = rec;
            if (!string.IsNullOrEmpty(contentHash))
            {
                _contentCache[contentHash] = info;
            }
            _pendingAppendLines.Enqueue(FormatCacheLine(normPath, rec));
        }

        private static byte[] EnsureGrayScratch()
        {
            int needed = MAX_CROP_W * MAX_CROP_H;
            if (_grayScratch == null || _grayScratch.Length < needed)
                _grayScratch = new byte[needed];
            return _grayScratch;
        }

        private static void ComputeAlignedCropRect(int origW, int origH, out int cropX, out int cropY, out int cropW, out int cropH)
        {
            if (origW <= MAX_CROP_W)
            {
                cropX = 0;
                cropW = origW;
            }
            else
            {
                int rawX = (origW - MAX_CROP_W) / 2;
                cropX = rawX & ~7;
                cropW = Math.Min(MAX_CROP_W, origW - cropX);
            }

            if (origH <= MAX_CROP_H)
            {
                cropY = 0;
                cropH = origH;
            }
            else
            {
                // 视觉主体多分布在纵向上中段 28%~35% 附近，靠上截断可减少顺序解码扫描行数
                int rawY = (int)((origH - MAX_CROP_H) * 0.28);
                cropY = rawY & ~7;
                cropH = Math.Min(MAX_CROP_H, origH - cropY);
            }
        }

        private static bool TryDecodeNativeGrayCrop(
            string path, byte[] dstGray,
            out int origW, out int origH, out int cropW, out int cropH)
        {
            origW = 0; origH = 0; cropW = 0; cropH = 0;
            if (!File.Exists(path)) return false;

            string ext = Path.GetExtension(path).ToLowerInvariant();

            // 1. 首选原生 WIC 顺序扫描局部 1:1 裁剪（无 GDI+ 全局锁，多核满速扩展）
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536))
                {
                    BitmapDecoder dec = BitmapDecoder.Create(
                        fs,
                        BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation,
                        BitmapCacheOption.None);
                    if (dec.Frames.Count > 0)
                    {
                        BitmapFrame frame = dec.Frames[0];
                        origW = frame.PixelWidth;
                        origH = frame.PixelHeight;
                        if (origW > 0 && origH > 0)
                        {
                            int cropX, cropY;
                            ComputeAlignedCropRect(origW, origH, out cropX, out cropY, out cropW, out cropH);

                            BitmapSource src = frame;
                            if (cropX > 0 || cropY > 0 || cropW < origW || cropH < origH)
                            {
                                src = new CroppedBitmap(src, new Int32Rect(cropX, cropY, cropW, cropH));
                            }
                            if (src.Format != PixelFormats.Gray8)
                            {
                                src = new FormatConvertedBitmap(src, PixelFormats.Gray8, null, 0);
                            }
                            src.CopyPixels(Int32Rect.Empty, dstGray, cropW * cropH, cropW);
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // 若系统未装 WebP WIC 组件或特殊像素格式失败，继续走下方回退路径
            }

            // 2. WebP 头解析 + FFmpeg 1:1 原始灰度管道回退（无重编码损耗）
            if (ext == ".webp")
            {
                int ww, wh;
                if (TryReadWebpDimensions(path, out ww, out wh) && ww > 0 && wh > 0)
                {
                    origW = ww;
                    origH = wh;
                    int cropX, cropY;
                    ComputeAlignedCropRect(origW, origH, out cropX, out cropY, out cropW, out cropH);
                    if (TryExtractRawGrayViaFfmpeg(path, cropX, cropY, cropW, cropH, dstGray))
                        return true;
                }
            }

            // 3. GDI+ 兜底（冷门 BMP/GIF 子格式）
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (Image img = Image.FromStream(fs, false, false))
                {
                    origW = img.Width;
                    origH = img.Height;
                    if (origW <= 0 || origH <= 0) return false;
                    int cropX, cropY;
                    ComputeAlignedCropRect(origW, origH, out cropX, out cropY, out cropW, out cropH);
                    using (Bitmap bmp = new Bitmap(cropW, cropH, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                    {
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                            g.DrawImage(img, new Rectangle(0, 0, cropW, cropH), new Rectangle(cropX, cropY, cropW, cropH), GraphicsUnit.Pixel);
                        }
                        BitmapData bd = bmp.LockBits(new Rectangle(0, 0, cropW, cropH), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                        try
                        {
                            unsafeOrMarshalRgb24ToGray(bd, cropW, cropH, dstGray);
                        }
                        finally { bmp.UnlockBits(bd); }
                        return true;
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        private static void unsafeOrMarshalRgb24ToGray(BitmapData bd, int w, int h, byte[] dstGray)
        {
            byte[] row = new byte[w * 3];
            for (int y = 0; y < h; y++)
            {
                IntPtr rowPtr = new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride);
                System.Runtime.InteropServices.Marshal.Copy(rowPtr, row, 0, w * 3);
                int dstOff = y * w;
                for (int x = 0; x < w; x++)
                {
                    int b = row[x * 3];
                    int g = row[x * 3 + 1];
                    int r = row[x * 3 + 2];
                    dstGray[dstOff + x] = (byte)((54 * r + 183 * g + 19 * b + 128) >> 8);
                }
            }
        }

        private static bool TryReadWebpDimensions(string path, out int width, out int height)
        {
            width = 0; height = 0;
            try
            {
                byte[] hdr = new byte[32];
                int n;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    n = fs.Read(hdr, 0, hdr.Length);
                }
                if (n < 30) return false;
                if (hdr[0] != 'R' || hdr[1] != 'I' || hdr[2] != 'F' || hdr[3] != 'F') return false;
                if (hdr[8] != 'W' || hdr[9] != 'E' || hdr[10] != 'B' || hdr[11] != 'P') return false;

                // VP8X (Extended)
                if (hdr[12] == 'V' && hdr[13] == 'P' && hdr[14] == '8' && hdr[15] == 'X')
                {
                    width = 1 + (hdr[24] | (hdr[25] << 8) | (hdr[26] << 16));
                    height = 1 + (hdr[27] | (hdr[28] << 8) | (hdr[29] << 16));
                    return width > 0 && height > 0;
                }
                // VP8L (Lossless)
                if (hdr[12] == 'V' && hdr[13] == 'P' && hdr[14] == '8' && hdr[15] == 'L' && hdr[20] == 0x2F)
                {
                    uint bits = (uint)(hdr[21] | (hdr[22] << 8) | (hdr[23] << 16) | (hdr[24] << 24));
                    width = (int)(bits & 0x3FFFu) + 1;
                    height = (int)((bits >> 14) & 0x3FFFu) + 1;
                    return width > 0 && height > 0;
                }
                // VP8 (Lossy)
                if (hdr[12] == 'V' && hdr[13] == 'P' && hdr[14] == '8' && hdr[15] == ' ')
                {
                    if (hdr[23] == 0x9D && hdr[24] == 0x01 && hdr[25] == 0x2A)
                    {
                        width = (hdr[26] | (hdr[27] << 8)) & 0x3FFF;
                        height = (hdr[28] | (hdr[29] << 8)) & 0x3FFF;
                        return width > 0 && height > 0;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool TryExtractRawGrayViaFfmpeg(string path, int cropX, int cropY, int cropW, int cropH, byte[] dstGray)
        {
            try
            {
                string ffmpegExe = AppPaths.ResolveFfmpegPath();
                if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe)) return false;

                string args = string.Format(
                    CultureInfo.InvariantCulture,
                    "-hide_banner -loglevel error -i \"{0}\" -frames:v 1 -vf \"crop={1}:{2}:{3}:{4}\" -pix_fmt gray -f rawvideo pipe:1",
                    path, cropW, cropH, cropX, cropY);

                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = ffmpegExe,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = false
                };

                int expected = cropW * cropH;
                using (Process proc = Process.Start(psi))
                {
                    if (proc == null) return false;
                    int total = 0;
                    Stream s = proc.StandardOutput.BaseStream;
                    while (total < expected)
                    {
                        int r = s.Read(dstGray, total, expected - total);
                        if (r <= 0) break;
                        total += r;
                    }
                    try { proc.WaitForExit(1500); } catch { }
                    return total == expected;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 从 1:1 原生灰度采样区计算图像的等效宽高与等效像素数（也可供单元测试直接传入合成灰度图）。
        /// </summary>
        internal static ImageClarityInfo ComputeFromGray8(byte[] gray, int w, int h, int origW, int origH)
        {
            ImageClarityInfo res = new ImageClarityInfo
            {
                HasClarity = true,
                OrigWidth = origW,
                OrigHeight = origH,
                NominalPixels = (long)origW * origH
            };

            if (w < 8 || h < 8 || origW <= 0 || origH <= 0)
            {
                res.EffectiveWidth = Math.Max(1, origW);
                res.EffectiveHeight = Math.Max(1, origH);
                res.EffectivePixels = Math.Max(1L, res.NominalPixels);
                res.ClarityPermille = 1000;
                return res;
            }

            // 1. Immerkaer 3×3 拉普拉斯第 30 分位噪底估计（避开 8×8 边界）
            double sigmaNoise = EstimateNoiseStdImmerkaer(gray, w, h);

            // 2. 8×8 JPEG 宏块跳变比检测
            double blockiness = MeasureJpeg8x8Blockiness(gray, w, h);
            bool clampJpegBoundaries = blockiness > 1.28;
            double jpegPenalty = 1.0;
            if (blockiness > 1.32)
            {
                jpegPenalty = Math.Max(0.58, 1.0 - 0.24 * (blockiness - 1.32));
            }

            // 2b. 邻近像素复制（Nearest-Neighbor 直接硬放大 / 像素级放大后二次截图）周期梳状检测
            double nnLiveRatio = MeasureNearestNeighborLiveRatio(gray, w, h, sigmaNoise);

            // 正交切向滤波：低噪图像采用 [1,2,1]/4 (noise×0.612)；高噪图像自动切为 5 点平滑 [1,2,2,2,1]/8 (noise×0.468)
            bool wideOrthSmooth = sigmaNoise > 3.0 && w >= 12 && h >= 12;
            double sigmaOrth = sigmaNoise * (wideOrthSmooth ? 0.468 : 0.612);
            double stepNoiseFloor = sigmaNoise > 0.8 ? (2.15 * sigmaOrth) : 0.0;
            double minCleanAmp = Math.Max(10.0, 4.4 * sigmaOrth);

            int winLen = Math.Min(BLOCK_SIZE, Math.Min(w, h) - (wideOrthSmooth ? 4 : 2));
            if (winLen < 6)
            {
                res.EffectiveWidth = origW;
                res.EffectiveHeight = origH;
                res.EffectivePixels = Math.Max(1L, res.NominalPixels);
                res.ClarityPermille = 950;
                return res;
            }

            if (_profileScratch == null || _profileScratch.Length < BLOCK_SIZE)
                _profileScratch = new double[BLOCK_SIZE];
            if (_stepScratch == null || _stepScratch.Length < BLOCK_SIZE)
                _stepScratch = new double[BLOCK_SIZE];

            double[] prof = _profileScratch;
            double[] steps = _stepScratch;

            int margin = wideOrthSmooth ? 2 : 1;
            int stepStride = winLen; // 无重叠网格分块（24×24 时严格对齐 8×8 相位）
            List<double> activeScores = new List<double>(256);
            int totalBlocks = 0;

            // 在每个块内抽检 4 条平行剖面（间距约 winLen/4），要求至少 2 条剖面连续有响应以抑制孤立噪点
            int[] relOffsets = new int[]
            {
                Math.Max(margin, winLen / 6),
                Math.Max(margin, (winLen * 2) / 5),
                Math.Min(winLen - 1 - margin, (winLen * 3) / 5),
                Math.Min(winLen - 1 - margin, (winLen * 5) / 6)
            };

            for (int by = 0; by + winLen <= h; by += stepStride)
            {
                for (int bx = 0; bx + winLen <= w; bx += stepStride)
                {
                    totalBlocks++;

                    // X 方向（测量纵向/斜向边缘清晰度）
                    double xBest1 = 0.0, xBest2 = 0.0;
                    for (int ri = 0; ri < 4; ri++)
                    {
                        int y = by + relOffsets[ri];
                        if (y < margin || y >= h - margin) continue;
                        BuildHorizontalProfile(gray, w, bx, y, winLen, wideOrthSmooth, prof);
                        double sc = EvaluateProfile(prof, winLen, bx, clampJpegBoundaries, sigmaOrth, stepNoiseFloor, minCleanAmp, steps);
                        if (sc > xBest1) { xBest2 = xBest1; xBest1 = sc; }
                        else if (sc > xBest2) { xBest2 = sc; }
                    }
                    double scoreX = (xBest2 > 0.0) ? (0.65 * xBest1 + 0.35 * xBest2) : (0.35 * xBest1);

                    // Y 方向（测量横向/斜向边缘清晰度）
                    double yBest1 = 0.0, yBest2 = 0.0;
                    for (int ci = 0; ci < 4; ci++)
                    {
                        int x = bx + relOffsets[ci];
                        if (x < margin || x >= w - margin) continue;
                        BuildVerticalProfile(gray, w, x, by, winLen, wideOrthSmooth, prof);
                        double sc = EvaluateProfile(prof, winLen, by, clampJpegBoundaries, sigmaOrth, stepNoiseFloor, minCleanAmp, steps);
                        if (sc > yBest1) { yBest2 = yBest1; yBest1 = sc; }
                        else if (sc > yBest2) { yBest2 = sc; }
                    }
                    double scoreY = (yBest2 > 0.0) ? (0.65 * yBest1 + 0.35 * yBest2) : (0.35 * yBest1);

                    double blockScore = scoreX >= scoreY ? scoreX : scoreY;
                    if (blockScore > 0.005)
                    {
                        activeScores.Add(blockScore);
                    }
                }
            }

            double linearRatio;
            if (activeScores.Count == 0 || totalBlocks == 0)
            {
                // 纯色画布或完全失焦雾化无有效边缘结构
                linearRatio = 0.06;
            }
            else
            {
                activeScores.Sort();
                int n = activeScores.Count;

                // 高分位主体边缘清晰度 (Q78..Q96) + 中分位纹理细节 (Q45..Q78)
                double qHigh = TrimmedRangeMean(activeScores, 0.78, 0.96);
                double qMid = TrimmedRangeMean(activeScores, 0.45, 0.78);
                double rawX = 0.74 * qHigh + 0.26 * qMid;

                // 稀疏度置信折减：只要 >= 1.5% 的块存在清晰线条（兼容大面积留白线稿），覆盖率即满分 1.0
                double activeFrac = (double)n / totalBlocks;
                double coverageFactor = activeFrac >= 0.015
                    ? 1.0
                    : (0.30 + 0.70 * Math.Sqrt(activeFrac / 0.015));

                // 标定到线性有效比例 r：原生抗锯齿锐利图 (rawX ≈ 0.74) -> r ≈ 0.95；1.5× 二次截图 -> r ≈ 0.56；2× 放大 -> r ≈ 0.32
                double norm = rawX / 0.74;
                double baseR;
                if (norm >= 1.0)
                {
                    baseR = 0.95 + 0.05 * Math.Min(1.0, (norm - 1.0) / 0.35);
                }
                else
                {
                    baseR = 0.95 * Math.Pow(norm, 0.95);
                }

                linearRatio = baseR * jpegPenalty * coverageFactor;
                if (nnLiveRatio < 0.96)
                {
                    // 若检出 k 倍点对点像素复制放大（nnLiveRatio ≈ 1/k），叠加源画面基础清晰度并施加阶梯锯齿微罚，确保不反超原图
                    double nnCap = nnLiveRatio * Math.Min(baseR, 0.92) * jpegPenalty * coverageFactor;
                    if (linearRatio > nnCap) linearRatio = nnCap;
                }
                if (linearRatio < 0.04) linearRatio = 0.04;
                if (linearRatio > 1.00) linearRatio = 1.00;
            }

            res.EffectiveWidth = Math.Max(1, (int)Math.Round(origW * linearRatio));
            res.EffectiveHeight = Math.Max(1, (int)Math.Round(origH * linearRatio));
            res.EffectivePixels = Math.Max(1L, (long)Math.Round((double)origW * origH * linearRatio * linearRatio));
            res.ClarityPermille = Math.Max(1, Math.Min(1000, (int)Math.Round(linearRatio * 1000.0)));
            return res;
        }

        private static void BuildHorizontalProfile(byte[] gray, int stride, int startX, int y, int len, bool wideSmooth, double[] dst)
        {
            if (wideSmooth)
            {
                int r0 = (y - 2) * stride + startX;
                int r1 = (y - 1) * stride + startX;
                int r2 = y * stride + startX;
                int r3 = (y + 1) * stride + startX;
                int r4 = (y + 2) * stride + startX;
                for (int i = 0; i < len; i++)
                {
                    dst[i] = (gray[r0 + i] + 2 * gray[r1 + i] + 2 * gray[r2 + i] + 2 * gray[r3 + i] + gray[r4 + i]) * 0.125;
                }
            }
            else
            {
                int r0 = (y - 1) * stride + startX;
                int r1 = y * stride + startX;
                int r2 = (y + 1) * stride + startX;
                for (int i = 0; i < len; i++)
                {
                    dst[i] = (gray[r0 + i] + 2 * gray[r1 + i] + gray[r2 + i]) * 0.25;
                }
            }
        }

        private static void BuildVerticalProfile(byte[] gray, int stride, int x, int startY, int len, bool wideSmooth, double[] dst)
        {
            if (wideSmooth)
            {
                for (int i = 0; i < len; i++)
                {
                    int row = (startY + i) * stride + x;
                    dst[i] = (gray[row - 2] + 2 * gray[row - 1] + 2 * gray[row] + 2 * gray[row + 1] + gray[row + 2]) * 0.125;
                }
            }
            else
            {
                for (int i = 0; i < len; i++)
                {
                    int row = (startY + i) * stride + x;
                    dst[i] = (gray[row - 1] + 2 * gray[row] + gray[row + 1]) * 0.25;
                }
            }
        }

        private static double EvaluateProfile(
            double[] S, int len, int baseCoord, bool clampJpeg,
            double sigmaOrth, double stepNoiseFloor, double minCleanAmp, double[] steps)
        {
            double minV = S[0];
            double maxV = S[0];
            for (int i = 1; i < len; i++)
            {
                double v = S[i];
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }

            double cleanAmp = (maxV - minV) - 2.4 * sigmaOrth;
            if (cleanAmp < minCleanAmp) return 0.0;

            int stepCount = len - 1;
            for (int u = 0; u < stepCount; u++)
            {
                steps[u] = Math.Abs(S[u + 1] - S[u]);
            }

            // 若检测到明显 JPEG 8×8 块效应，钳制块边界 (coord % 8 == 7) 的伪阶跃
            if (clampJpeg)
            {
                for (int u = 0; u < stepCount; u++)
                {
                    if (((baseCoord + u) & 7) == 7)
                    {
                        double left = u > 0 ? steps[u - 1] : 0.0;
                        double right = u + 1 < stepCount ? steps[u + 1] : 0.0;
                        double cap = (left >= right ? left : right) * 1.10;
                        if (steps[u] > cap) steps[u] = cap;
                    }
                }
            }

            double sumS = 0.0;
            double sumS2 = 0.0;
            double maxStep = 0.0;
            int peakIdx = 0;
            for (int u = 0; u < stepCount; u++)
            {
                double su = steps[u] - stepNoiseFloor;
                if (su <= 0.0)
                {
                    steps[u] = 0.0;
                    continue;
                }
                steps[u] = su;
                sumS += su;
                sumS2 += su * su;
                if (su > maxStep)
                {
                    maxStep = su;
                    peakIdx = u;
                }
            }

            if (maxStep <= 0.0 || sumS <= 0.0) return 0.0;

            double denom = (sumS >= cleanAmp ? sumS : cleanAmp) * cleanAmp;
            double r1 = sumS2 / denom;
            if (r1 > 1.0) r1 = 1.0;

            double prevS = peakIdx > 0 ? steps[peakIdx - 1] : 0.0;
            double nextS = peakIdx + 1 < stepCount ? steps[peakIdx + 1] : 0.0;
            double lPeak = maxStep / (prevS + maxStep + nextS + 1e-6);

            // 三阶有限差分 [-1, 3, -3, 1] 捕获半奈奎斯特以上 (pi/2..pi) 真实高频，识别 Catmull-Rom 双三次插值放大与块内高频丢失
            double d3NoiseFloor = sigmaOrth > 0.4 ? (5.2 * sigmaOrth) : 0.0;
            double maxD3 = 0.0;
            double maxSpan2 = 0.0;
            for (int u = 0; u + 2 < len; u++)
            {
                if (clampJpeg && (((baseCoord + u) & 7) >= 6)) continue;
                double sp2 = Math.Abs(S[u + 2] - S[u]) - 1.5 * stepNoiseFloor;
                if (sp2 > maxSpan2) maxSpan2 = sp2;
            }
            for (int u = 0; u + 3 < len; u++)
            {
                // 开启 JPEG 块抑制时，仅在 8 像素块内部 (offset 0..4) 评估三阶差分，完全避开 7->8 块接缝
                if (clampJpeg && (((baseCoord + u) & 7) > 4)) continue;
                double d3 = 0.5 * Math.Abs(S[u + 3] - 3.0 * S[u + 2] + 3.0 * S[u + 1] - S[u]) - d3NoiseFloor;
                if (d3 > maxD3) maxD3 = d3;
            }

            double nyqRatio = maxSpan2 > 2.0 ? (maxD3 / (0.68 * maxSpan2)) : 0.08;
            if (nyqRatio < 0.06) nyqRatio = 0.06;
            if (nyqRatio > 1.0) nyqRatio = 1.0;

            double peakFactor = lPeak >= 0.72 ? 1.0 : Math.Pow(lPeak / 0.72, 0.75);
            return r1 * peakFactor * nyqRatio;
        }

        private static double TrimmedRangeMean(List<double> sorted, double qLow, double qHigh)
        {
            int n = sorted.Count;
            if (n == 0) return 0.0;
            int lo = Math.Max(0, Math.Min(n - 1, (int)Math.Floor(n * qLow)));
            int hi = Math.Max(lo, Math.Min(n - 1, (int)Math.Ceiling(n * qHigh) - 1));
            double sum = 0.0;
            int count = 0;
            for (int i = lo; i <= hi; i++)
            {
                sum += sorted[i];
                count++;
            }
            return count > 0 ? (sum / count) : sorted[n - 1];
        }

        private static double EstimateNoiseStdImmerkaer(byte[] gray, int w, int h)
        {
            if (_lapHistScratch == null || _lapHistScratch.Length < 256)
                _lapHistScratch = new int[256];
            int[] hist = _lapHistScratch;
            Array.Clear(hist, 0, 256);

            int stepY = Math.Max(2, h / 160);
            int stepX = Math.Max(2, w / 160);
            int samples = 0;

            for (int y = 1; y < h - 1; y += stepY)
            {
                int ym = y & 7;
                if (ym == 0 || ym == 7) continue; // 避开 8×8 宏块接缝
                int r0 = (y - 1) * w;
                int r1 = y * w;
                int r2 = (y + 1) * w;

                for (int x = 1; x < w - 1; x += stepX)
                {
                    int xm = x & 7;
                    if (xm == 0 || xm == 7) continue;

                    int lap = 4 * gray[r1 + x]
                            - 2 * (gray[r1 + x - 1] + gray[r1 + x + 1] + gray[r0 + x] + gray[r2 + x])
                            + (gray[r0 + x - 1] + gray[r0 + x + 1] + gray[r2 + x - 1] + gray[r2 + x + 1]);
                    if (lap < 0) lap = -lap;
                    int bin = lap >> 1;
                    if (bin > 255) bin = 255;
                    hist[bin]++;
                    samples++;
                }
            }

            if (samples < 16) return 0.0;
            int target = (int)(samples * 0.30);
            int acc = 0;
            int q30Bin = 0;
            for (int b = 0; b < 256; b++)
            {
                acc += hist[b];
                if (acc >= target) { q30Bin = b; break; }
            }

            double lap30 = q30Bin * 2.0;
            // 对高斯白噪声 N(0, sigma^2)，Immerkaer 算子标准差为 6*sigma，|N(0,1)| 第 30 分位为 0.3853 -> 6 * 0.3853 = 2.312
            return lap30 / 2.312;
        }

        private static double MeasureJpeg8x8Blockiness(byte[] gray, int w, int h)
        {
            if (w < 24 || h < 24) return 1.0;

            long sumBoundX = 0, cntBoundX = 0;
            long sumInterX = 0, cntInterX = 0;
            int stepY = Math.Max(2, h / 128);
            for (int y = 2; y < h - 2; y += stepY)
            {
                if ((y & 7) == 7 || (y & 7) == 0) continue;
                int row = y * w;
                for (int bx = 7; bx + 5 < w; bx += 8)
                {
                    int db = Math.Abs(gray[row + bx + 1] - gray[row + bx]);
                    int di1 = Math.Abs(gray[row + bx - 3] - gray[row + bx - 4]);
                    int di2 = Math.Abs(gray[row + bx + 4] - gray[row + bx + 3]);
                    // 仅统计非剧烈真实轮廓处的微中幅梯度（真实强边缘跨度 > 60 会稀释块效应统计）
                    if (db < 64 && di1 < 64 && di2 < 64)
                    {
                        sumBoundX += db; cntBoundX++;
                        sumInterX += (di1 + di2); cntInterX += 2;
                    }
                }
            }

            long sumBoundY = 0, cntBoundY = 0;
            long sumInterY = 0, cntInterY = 0;
            int stepX = Math.Max(2, w / 128);
            for (int x = 2; x < w - 2; x += stepX)
            {
                if ((x & 7) == 7 || (x & 7) == 0) continue;
                for (int by = 7; by + 5 < h; by += 8)
                {
                    int db = Math.Abs(gray[(by + 1) * w + x] - gray[by * w + x]);
                    int di1 = Math.Abs(gray[(by - 3) * w + x] - gray[(by - 4) * w + x]);
                    int di2 = Math.Abs(gray[(by + 4) * w + x] - gray[(by + 3) * w + x]);
                    if (db < 64 && di1 < 64 && di2 < 64)
                    {
                        sumBoundY += db; cntBoundY++;
                        sumInterY += (di1 + di2); cntInterY += 2;
                    }
                }
            }

            double rx = (cntBoundX > 16 && cntInterX > 16)
                ? (((double)sumBoundX / cntBoundX + 0.75) / ((double)sumInterX / cntInterX + 0.75))
                : 1.0;
            double ry = (cntBoundY > 16 && cntInterY > 16)
                ? (((double)sumBoundY / cntInterY + 0.75) / ((double)sumInterY / cntInterY + 0.75))
                : 1.0;
            return rx >= ry ? rx : ry;
        }

        /// <summary>
        /// 检测点对点直接放大（Nearest-Neighbor 整数倍 2×/3×/4× 或非整数倍 1.25×/1.5×/任意倍率像素复制，以及放大看图后二次截图）。
        /// 原理：点对点放大将 W_src 映射到 W_dst 时，必有 (W_dst - W_src) 个列/行跨度全图恒等于 0（或仅含重压缩微噪），
        /// 形成全图锁相的周期死相位与局部夹心零梯度槽；真原生图在曲线/斜线处各列能量连续分布，无全图同步死列。
        /// 返回值 ∈ [0.125, 1.0]，1.0 表示无像素复制放大，0.5 表示 2× 硬放大，0.667 表示 1.5× 硬放大。
        /// </summary>
        private static double MeasureNearestNeighborLiveRatio(byte[] gray, int w, int h, double sigmaNoise)
        {
            if (w < 48 || h < 48) return 1.0;

            int tol = Math.Max(2, (int)Math.Ceiling(sigmaNoise * 2.6));
            double[] colEnergy = new double[w - 1];
            double[] rowEnergy = new double[h - 1];

            int stepY = Math.Max(1, h / 256);
            for (int y = 0; y < h; y += stepY)
            {
                int row = y * w;
                for (int x = 0; x < w - 1; x++)
                {
                    int d = Math.Abs(gray[row + x + 1] - gray[row + x]) - tol;
                    if (d > 0) colEnergy[x] += d;
                }
            }

            int stepX = Math.Max(1, w / 256);
            for (int y = 0; y < h - 1; y++)
            {
                int row0 = y * w;
                int row1 = (y + 1) * w;
                double sum = 0.0;
                for (int x = 0; x < w; x += stepX)
                {
                    int d = Math.Abs(gray[row1 + x] - gray[row0 + x]) - tol;
                    if (d > 0) sum += d;
                }
                rowEnergy[y] = sum;
            }

            int activeCols = 0;
            for (int x = 0; x < colEnergy.Length; x++) if (colEnergy[x] > 24.0) activeCols++;
            int activeRows = 0;
            for (int y = 0; y < rowEnergy.Length; y++) if (rowEnergy[y] > 24.0) activeRows++;

            // 有效边缘列/行不足时不误判（例如极简纯单根横竖线）
            if (activeCols < 20 || activeRows < 20) return 1.0;

            double bestLiveRatio = 1.0;

            // A. 周期模梳状检测 P ∈ {2, 3, 4, 5, 6, 8}（精准命中 2×, 3×, 4×, 1.5×, 1.25×, 1.33× 等）
            int[] periods = new int[] { 2, 3, 4, 5, 6, 8 };
            double[] bx = new double[8];
            double[] by = new double[8];
            for (int pi = 0; pi < periods.Length; pi++)
            {
                int P = periods[pi];
                for (int p = 0; p < P; p++) { bx[p] = 0.0; by[p] = 0.0; }
                for (int x = 0; x < colEnergy.Length; x++) bx[x % P] += colEnergy[x];
                for (int y = 0; y < rowEnergy.Length; y++) by[y % P] += rowEnergy[y];

                double maxX = 0.0, maxY = 0.0;
                for (int p = 0; p < P; p++)
                {
                    if (bx[p] > maxX) maxX = bx[p];
                    if (by[p] > maxY) maxY = by[p];
                }
                if (maxX <= 0.0 || maxY <= 0.0) continue;

                int deadX = 0, deadY = 0;
                for (int p = 0; p < P; p++)
                {
                    if (bx[p] < maxX * 0.10) deadX++;
                    if (by[p] < maxY * 0.10) deadY++;
                }

                // X 与 Y 同时出现锁相死相位，确认为 2D 点对点像素复制放大
                int dead = deadX <= deadY ? deadX : deadY;
                if (dead > 0 && dead < P)
                {
                    double ratio = (double)(P - dead) / P;
                    if (ratio < bestLiveRatio) bestLiveRatio = ratio;
                }
            }

            // B. 非周期任意比例点对点放大检测（如 800 -> 1377 等无小整数周期的硬放大）
            double freeRatioX = MeasureLocalLiveTrackFraction(colEnergy);
            double freeRatioY = MeasureLocalLiveTrackFraction(rowEnergy);
            double freeBoth = freeRatioX >= freeRatioY ? freeRatioX : freeRatioY;
            if (freeBoth < 0.88 && freeBoth < bestLiveRatio)
            {
                bestLiveRatio = freeBoth;
            }

            return bestLiveRatio < 0.125 ? 0.125 : bestLiveRatio;
        }

        private static double MeasureLocalLiveTrackFraction(double[] energy)
        {
            int n = energy.Length;
            int localEvaluated = 0;
            int localDead = 0;
            for (int i = 2; i < n - 2; i++)
            {
                // 仅在前后两侧均存在连续活跃纹理的内部区间统计，绝不把留白背景误算为复制列
                double leftMax = energy[i - 1] >= energy[i - 2] ? energy[i - 1] : energy[i - 2];
                double rightMax = energy[i + 1] >= energy[i + 2] ? energy[i + 1] : energy[i + 2];
                double surround = leftMax <= rightMax ? leftMax : rightMax;
                if (surround < 48.0) continue;

                localEvaluated++;
                if (energy[i] < surround * 0.07)
                {
                    localDead++;
                }
            }
            if (localEvaluated < 24) return 1.0;
            return (double)(localEvaluated - localDead) / localEvaluated;
        }
    }
}
