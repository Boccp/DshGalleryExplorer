// --self-test-sort：文件夹排序记忆、零分配自然序比较器与多尺度等效分辨率算法对抗自检（返回 0 表示全部通过）。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DshGalleryExplorer
{
    internal static partial class Program
    {
        public static int RunSortSelfTest()
        {
            // 1. 路径键规范化自检
            string k1 = MainWindow.NormalizeFolderKey(@"F:\Openclow\画师素材库\");
            string k2 = MainWindow.NormalizeFolderKey(@"f:\OPENCLOW\画师素材库");
            string k3 = MainWindow.NormalizeFolderKey(@"F:/Openclow/画师素材库///");
            if (k1 != k2 || k2 != k3 || k1 != @"f:\openclow\画师素材库") return 10;

            string u1 = MainWindow.NormalizeFolderKey(@"F:\Openclow\users_test\x01_artist\");
            string u2 = MainWindow.NormalizeFolderKey(@"f:\openclow\users_test\x01_artist");
            if (u1 != u2 || u1 != @"f:\openclow\users_test\x01_artist") return 12;

            string root1 = MainWindow.NormalizeFolderKey(@"F:\");
            string root2 = MainWindow.NormalizeFolderKey(@"f:");
            if (root1 != root2 || root1 != @"f:\") return 11;

            // 2. 零分配自然序比较器自检（数值比较、大小写无关、前导零严格弱序、超过 ulong 上限的超长数字）
            if (MainWindow.NaturalCompare("img_2.jpg", "img_10.jpg") >= 0) return 13;
            if (MainWindow.NaturalCompare("IMG_10.jpg", "img_10.jpg") != 0) return 14;
            if (MainWindow.NaturalCompare("p_1.png", "p_01.png") == 0) return 15;
            if (MainWindow.NaturalCompare("p_1.png", "p_01.png") != -MainWindow.NaturalCompare("p_01.png", "p_1.png")) return 16;
            if (MainWindow.NaturalCompare(
                "twitter_999999999999999999999999999998.jpg",
                "twitter_999999999999999999999999999999.jpg") >= 0) return 17;

            // 3. 隔离缓存目录（绝不触碰用户真实 gallery_cache）验证跨实例排序记忆与等效分辨率对抗用例
            string tempCache = Path.Combine(Path.GetTempPath(), "dsh_selftest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempCache);
            AppPaths.OverrideCacheRoot(tempCache);

            string dirA = Path.Combine(tempCache, "dirA");
            string dirB = Path.Combine(tempCache, "dirB");
            string dirClarity = Path.Combine(tempCache, "dirClarity");
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);
            Directory.CreateDirectory(dirClarity);

            try
            {
                // 3a. 生成等效分辨率对抗测试样本（含大面积纯色留白 + 抗锯齿精细线条图案）
                string pNative1600 = Path.Combine(dirClarity, "a_native_1600.png");
                string pNative800 = Path.Combine(dirClarity, "b_native_800.png");
                string pUpscaled1600 = Path.Combine(dirClarity, "c_upscaled2x_1600.png");
                string pNearest1600 = Path.Combine(dirClarity, "c2_nearest2x_1600.png");
                string pReScreenshot1200 = Path.Combine(dirClarity, "c3_rescreenshot_1200.jpg");
                string pNoisyBlur1600 = Path.Combine(dirClarity, "d_noisy_blur_1600.png");
                string pBlockyJpeg1600 = Path.Combine(dirClarity, "e_blocky_blur_1600.jpg");
                string pTextNote = Path.Combine(dirClarity, "0_readme.txt");
                File.WriteAllText(pTextNote, "non-image file", Encoding.UTF8);
                string pDirAFile1 = Path.Combine(dirA, "sample_1.txt");
                string pDirAFile2 = Path.Combine(dirA, "sample_2.txt");
                File.WriteAllText(pDirAFile1, "a1", Encoding.UTF8);
                File.WriteAllText(pDirAFile2, "a2", Encoding.UTF8);

                using (Bitmap bmp1600 = RenderSyntheticIllustration(1600, 1200))
                {
                    bmp1600.Save(pNative1600, ImageFormat.Png);
                }
                using (Bitmap bmp800 = RenderSyntheticIllustration(800, 600))
                {
                    bmp800.Save(pNative800, ImageFormat.Png);
                    // 1) 双三次插值直接放大 2× (800×600 -> 1600×1200)
                    using (Bitmap up2x = ResizeBicubic(bmp800, 1600, 1200))
                    {
                        up2x.Save(pUpscaled1600, ImageFormat.Png);
                    }
                    // 2) 点对点像素复制直接放大 2× (NearestNeighbor 800×600 -> 1600×1200)
                    using (Bitmap nn2x = ResizeNearestNeighbor(bmp800, 1600, 1200))
                    {
                        nn2x.Save(pNearest1600, ImageFormat.Png);
                    }
                    // 3) 模拟 150% DPI 缩放显示后二次有损截图 (800×600 -> 1200×900 Bilinear + Q=78 JPEG)
                    using (Bitmap reshot = ResizeBilinear(bmp800, 1200, 900))
                    {
                        SaveJpegWithQuality(reshot, pReScreenshot1200, 78L);
                    }
                }
                // 生成 240×180 -> 1600×1200 重度模糊底图，分别注入强高斯噪点与 Q=6 重度 8×8 JPEG 压缩块伪影
                using (Bitmap tiny = RenderSyntheticIllustration(240, 180))
                using (Bitmap blur1600 = ResizeBicubic(tiny, 1600, 1200))
                {
                    SaveJpegWithQuality(blur1600, pBlockyJpeg1600, 6L);
                    using (Bitmap noisy = CloneWithAdditiveNoise(blur1600, 22))
                    {
                        noisy.Save(pNoisyBlur1600, ImageFormat.Png);
                    }
                }

                ImageClarityInfo cNat1600 = ImageClarityAnalyzer.GetOrCompute(pNative1600);
                ImageClarityInfo cNat800 = ImageClarityAnalyzer.GetOrCompute(pNative800);
                ImageClarityInfo cUp1600 = ImageClarityAnalyzer.GetOrCompute(pUpscaled1600);
                ImageClarityInfo cNn1600 = ImageClarityAnalyzer.GetOrCompute(pNearest1600);
                ImageClarityInfo cReshot1200 = ImageClarityAnalyzer.GetOrCompute(pReScreenshot1200);
                ImageClarityInfo cNoisy1600 = ImageClarityAnalyzer.GetOrCompute(pNoisyBlur1600);
                ImageClarityInfo cBlocky1600 = ImageClarityAnalyzer.GetOrCompute(pBlockyJpeg1600);

                if (!cNat1600.HasClarity || !cNat800.HasClarity || !cUp1600.HasClarity ||
                    !cNn1600.HasClarity || !cReshot1200.HasClarity || !cNoisy1600.HasClarity || !cBlocky1600.HasClarity)
                    return 30;

                // 断言 1：大面积留白下的真原生清晰图清晰度百分比应 >= 80%，且 1600×1200 等效像素远高于 800×600
                if (cNat1600.ClarityPercent < 80 || cNat800.ClarityPercent < 80) return 31;
                if (cNat1600.EffectivePixels < cNat800.EffectivePixels * 25 / 10) return 32;

                // 断言 2a：防双三次插值放大虚标
                if (cUp1600.EffectivePixels > cNat800.EffectivePixels * 105 / 100) return 33;
                if (cNat1600.EffectivePixels < cUp1600.EffectivePixels * 25 / 10) return 34;

                // 断言 2b：防 NearestNeighbor 点对点像素复制直接放大虚标（800×600 硬放大为 1600×1200 后等效像素不得超过原图）
                if (cNn1600.EffectivePixels > cNat800.EffectivePixels * 105 / 100) return 51;
                if (cNn1600.ClarityPercent > 52) return 52;

                // 断言 2c：防 150% DPI 缩放二次有损截图虚标（800×600 -> 1200×900 二次截图等效像素不得超过 800×600 原图）
                if (cReshot1200.EffectivePixels > cNat800.EffectivePixels * 105 / 100) return 53;

                // 断言 3：防高感噪点欺骗 —— 模糊大图叠加高强度噪点后，等效像素仍必须显著低于真 800×600 小图
                if (cNoisy1600.EffectivePixels >= cNat800.EffectivePixels) return 35;
                if (cNoisy1600.ClarityPercent >= 40) return 36;

                // 断言 4：防低质 JPEG 8×8 方块边界欺骗 —— Q=6 方块伪影糊图等效像素必须显著低于真 800×600 小图
                if (cBlocky1600.EffectivePixels >= cNat800.EffectivePixels) return 37;
                if (cBlocky1600.ClarityPercent >= 40) return 38;

                // 断言 5：完全相同文件跨目录复制/改名/修改时间戳后 100% 命中 24KB 内容指纹缓存（零像素解码重算）
                string pCopiedDiffMeta = Path.Combine(dirB, "moved_or_archived_copy.png");
                File.Copy(pNative1600, pCopiedDiffMeta, true);
                File.SetLastWriteTimeUtc(pCopiedDiffMeta, DateTime.UtcNow.AddHours(-5));
                long decodesBeforeCopy = ImageClarityAnalyzer.TotalDecodeComputeCount;
                ImageClarityInfo cCopied = ImageClarityAnalyzer.GetOrCompute(pCopiedDiffMeta);
                long decodesAfterCopy = ImageClarityAnalyzer.TotalDecodeComputeCount;
                if (!cCopied.HasClarity || cCopied.EffectivePixels != cNat1600.EffectivePixels) return 54;
                if (decodesAfterCopy != decodesBeforeCopy) return 55; // 必须零像素重算！
                try { File.Delete(pCopiedDiffMeta); } catch { }

                // 3b. 验证窗口级等效分辨率升降序排列、非图片末尾置放 (NULLS LAST) 与跨重启持久化
                using (MainWindow w1 = new MainWindow(dirA))
                {
                    w1.NavigateTo(dirA + "\\", false);
                    w1.ApplySortForTest(MainWindow.SortField.ModifiedTime, true);
                    w1.NavigateTo(dirB, true);
                    w1.ApplySortForTest(MainWindow.SortField.Size, false);
                    w1.NavigateTo(dirA.ToLowerInvariant(), true);
                    if (!w1.VerifyCurrentSortForTest(MainWindow.SortField.ModifiedTime, true)) return 20;

                    w1.NavigateTo(dirClarity, true);
                    w1.ApplySortForTest(MainWindow.SortField.EffectiveResolution, true); // 降序：最清晰在前
                    List<string> descNames = w1.GetCurrentItemNamesForTest();
                    if (descNames.Count != 8) return 40;
                    if (descNames[0] != "a_native_1600.png") return 41;
                    if (descNames[1] != "b_native_800.png") return 42;
                    if (descNames[7] != "0_readme.txt") return 43; // 非图片项排在最后

                    w1.ApplySortForTest(MainWindow.SortField.EffectiveResolution, false); // 升序：最糊图片在前，非图片仍在最后
                    List<string> ascNames = w1.GetCurrentItemNamesForTest();
                    if (ascNames.Count != 8) return 44;
                    if (ascNames[7] != "0_readme.txt") return 45;
                    if (ascNames[6] != "a_native_1600.png") return 46;

                    // 3c. 验证左下角三组快捷记忆列表：
                    // 规则 1：纯浏览/打开文件夹只入账第 3 组时间轴，绝不统计到第 1 组「打开过文件的文件夹」或第 2 组「历史打开过的文件」
                    if (w1.OpenHistoryForTest.GetFileFoldersSnapshot().Count != 0) return 60;
                    if (w1.OpenHistoryForTest.GetRecentFilesSnapshot().Count != 0) return 61;
                    if (w1.OpenHistoryForTest.GetMergedTimelineSnapshot().Count < 3) return 62;

                    // 规则 2：打开文件后，第 1 组按文件夹严格去重并记录该文件夹最近打开的文件，第 2 组按文件去重
                    DateTime tBase = DateTime.UtcNow.AddHours(-2);
                    w1.OpenHistoryForTest.RecordFileOpened(pDirAFile1, tBase.AddSeconds(1));
                    w1.OpenHistoryForTest.RecordFileOpened(pNative800, tBase.AddSeconds(2));
                    w1.OpenHistoryForTest.RecordFileOpened(pDirAFile2, tBase.AddSeconds(3));
                    w1.OpenHistoryForTest.RecordFileOpened(pNative800, tBase.AddSeconds(4));

                    List<OpenHistoryEntry> ffSnap = w1.OpenHistoryForTest.GetFileFoldersSnapshot();
                    if (ffSnap.Count != 2) return 63; // dirClarity 与 dirA 各仅一条（不重复显示）
                    if (MainWindow.NormalizeFolderKey(ffSnap[0].FullPath) != MainWindow.NormalizeFolderKey(dirClarity)) return 64;
                    if (!string.Equals(ffSnap[1].SecondaryPath, Path.GetFullPath(pDirAFile2), StringComparison.OrdinalIgnoreCase)) return 65;

                    List<OpenHistoryEntry> rfSnap = w1.OpenHistoryForTest.GetRecentFilesSnapshot();
                    if (rfSnap.Count != 3) return 66;

                    // 规则 3：点击第 1 组与第 2 组可快捷跳转并定位聚焦到目标文件，且定位操作本身不污染历史记录
                    int tlCountBeforeLocate = w1.OpenHistoryForTest.GetMergedTimelineSnapshot().Count;
                    w1.LocateFromOpenHistory(0, ffSnap[1]); // 跳回 dirA 并聚焦最近打开的 sample_2.txt
                    if (MainWindow.NormalizeFolderKey(w1.CurrentDirectoryForTest) != MainWindow.NormalizeFolderKey(dirA)) return 67;
                    if (!string.Equals(w1.FocusedItemPathForTest, Path.GetFullPath(pDirAFile2), StringComparison.OrdinalIgnoreCase)) return 67;

                    w1.LocateFromOpenHistory(1, new OpenHistoryEntry
                    {
                        Kind = OpenHistoryKind.File,
                        FullPath = Path.GetFullPath(pNative1600),
                        OpenedAtUtc = DateTime.UtcNow
                    });
                    if (MainWindow.NormalizeFolderKey(w1.CurrentDirectoryForTest) != MainWindow.NormalizeFolderKey(dirClarity)) return 68;
                    if (!string.Equals(w1.FocusedItemPathForTest, Path.GetFullPath(pNative1600), StringComparison.OrdinalIgnoreCase)) return 68;
                    if (w1.OpenHistoryForTest.GetMergedTimelineSnapshot().Count != tlCountBeforeLocate) return 69;

                    // 规则 4：第 3 组统一时间轴独立上限（文件记录 300 条 + 文件夹记录 100 条 = 400 条，按时间轴倒序合并）
                    DateTime tBulk = DateTime.UtcNow.AddMinutes(-30);
                    for (int i = 0; i < 325; i++)
                    {
                        string fPath = (i % 2 == 0) ? pDirAFile1 : pNative1600;
                        w1.OpenHistoryForTest.RecordFileOpened(fPath, tBulk.AddSeconds(i * 2), false);
                    }
                    for (int i = 0; i < 115; i++)
                    {
                        string dPath = (i % 2 == 0) ? dirA : dirB;
                        w1.OpenHistoryForTest.RecordFolderOpened(dPath, tBulk.AddSeconds(i * 2 + 1), false);
                    }
                    w1.OpenHistoryForTest.SaveToDisk();
                }

                // 新实例（模拟程序完整重启，验证文件夹等效分辨率排序配置、清晰度缓存与三组打开历史持久化恢复）
                using (MainWindow w2 = new MainWindow(dirB + "\\"))
                {
                    int ffCnt, rfCnt, tlTotal, tlFile, tlFolder;
                    w2.OpenHistoryForTest.GetCounts(out ffCnt, out rfCnt, out tlTotal, out tlFile, out tlFolder);
                    if (ffCnt != 2) return 70;
                    if (tlFile != 300 || tlFolder != 100 || tlTotal != 400) return 71;

                    List<OpenHistoryEntry> merged = w2.OpenHistoryForTest.GetMergedTimelineSnapshot();
                    if (merged.Count != 400) return 72;
                    int seenFiles = 0, seenFolders = 0;
                    for (int i = 0; i < merged.Count; i++)
                    {
                        if (merged[i].Kind == OpenHistoryKind.File) seenFiles++;
                        else seenFolders++;
                        if (i > 0 && merged[i].OpenedAtUtc > merged[i - 1].OpenedAtUtc) return 73;
                    }
                    if (seenFiles != 300 || seenFolders != 100) return 74;

                    if (!w2.VerifyCurrentSortForTest(MainWindow.SortField.Size, false)) return 21;
                    w2.NavigateTo(dirA, true);
                    if (!w2.VerifyCurrentSortForTest(MainWindow.SortField.ModifiedTime, true)) return 22;
                    w2.NavigateTo(dirClarity, true);
                    if (!w2.VerifyCurrentSortForTest(MainWindow.SortField.EffectiveResolution, false)) return 47;
                }
                if (!File.Exists(AppPaths.ClarityCachePath)) return 48;
                if (!File.Exists(AppPaths.OpenHistoryPath)) return 75;
            }
            finally
            {
                Log.Flush(500);
                try { Directory.Delete(tempCache, true); } catch { }
            }
            return 0;
        }

        private static Bitmap RenderSyntheticIllustration(int w, int h)
        {
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                // 约 75% 纯净浅色背景 + 中心 25% 区域抗锯齿几何线稿与排线细节
                g.Clear(Color.FromArgb(246, 247, 250));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                float cx = w * 0.5f;
                float cy = h * 0.45f;
                float rBase = Math.Min(w, h) * 0.24f;

                using (SolidBrush accentFill = new SolidBrush(Color.FromArgb(42, 56, 84)))
                using (SolidBrush lightFill = new SolidBrush(Color.FromArgb(232, 236, 244)))
                using (Pen inkBold = new Pen(Color.FromArgb(20, 24, 32), 1.6f))
                using (Pen inkFine = new Pen(Color.FromArgb(32, 38, 52), 1.0f))
                {
                    g.FillEllipse(accentFill, cx - rBase, cy - rBase, rBase * 2f, rBase * 2f);
                    g.FillEllipse(lightFill, cx - rBase * 0.72f, cy - rBase * 0.72f, rBase * 1.44f, rBase * 1.44f);
                    g.DrawEllipse(inkBold, cx - rBase * 1.08f, cy - rBase * 1.08f, rBase * 2.16f, rBase * 2.16f);

                    // 放射细线与精细交叉排线（模拟画师发丝/衣纹细节，密度随真实分辨率自适应）
                    int spokes = Math.Max(24, Math.Min(96, w / 20));
                    for (int i = 0; i < spokes; i++)
                    {
                        double ang = (Math.PI * 2.0 * i) / spokes;
                        float x1 = cx + (float)(Math.Cos(ang) * rBase * 0.18);
                        float y1 = cy + (float)(Math.Sin(ang) * rBase * 0.18);
                        float x2 = cx + (float)(Math.Cos(ang) * rBase * 0.95);
                        float y2 = cy + (float)(Math.Sin(ang) * rBase * 0.95);
                        g.DrawLine(inkFine, x1, y1, x2, y2);
                    }

                    float boxW = rBase * 1.2f;
                    float boxH = rBase * 0.5f;
                    float bx = cx - boxW * 0.5f;
                    float by = cy + rBase * 1.15f;
                    for (float x = bx; x <= bx + boxW; x += 6f)
                    {
                        g.DrawLine(inkFine, x, by, x + 12f, by + boxH);
                    }
                }
            }
            return bmp;
        }

        private static Bitmap ResizeBicubic(Bitmap src, int dstW, int dstH)
        {
            Bitmap dst = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmpOrDst(dst)))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(src, new Rectangle(0, 0, dstW, dstH), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
                }
            }
            return dst;
        }

        private static Bitmap bmpOrDst(Bitmap b) { return b; }

        private static Bitmap ResizeBilinear(Bitmap src, int dstW, int dstH)
        {
            Bitmap dst = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(src, new Rectangle(0, 0, dstW, dstH), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
                }
            }
            return dst;
        }

        private static Bitmap ResizeNearestNeighbor(Bitmap src, int dstW, int dstH)
        {
            Bitmap dst = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(src, new Rectangle(0, 0, dstW, dstH), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
            }
            return dst;
        }

        private static Bitmap CloneWithAdditiveNoise(Bitmap src, int amplitude)
        {
            int w = src.Width;
            int h = src.Height;
            Bitmap dst = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            BitmapData sbd = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            BitmapData dbd = dst.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int rowBytes = w * 3;
                byte[] buf = new byte[rowBytes];
                uint seed = 0x9E3779B9u;
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(new IntPtr(sbd.Scan0.ToInt64() + (long)y * sbd.Stride), buf, 0, rowBytes);
                    for (int i = 0; i < rowBytes; i++)
                    {
                        seed ^= seed << 13;
                        seed ^= seed >> 17;
                        seed ^= seed << 5;
                        int delta = (int)(seed % (uint)(amplitude * 2 + 1)) - amplitude;
                        int v = buf[i] + delta;
                        if (v < 0) v = 0;
                        else if (v > 255) v = 255;
                        buf[i] = (byte)v;
                    }
                    Marshal.Copy(buf, 0, new IntPtr(dbd.Scan0.ToInt64() + (long)y * dbd.Stride), rowBytes);
                }
            }
            finally
            {
                src.UnlockBits(sbd);
                dst.UnlockBits(dbd);
            }
            return dst;
        }

        private static void SaveJpegWithQuality(Bitmap bmp, string path, long quality)
        {
            ImageCodecInfo jpegCodec = null;
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
            for (int i = 0; i < codecs.Length; i++)
            {
                if (string.Equals(codecs[i].MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
                {
                    jpegCodec = codecs[i];
                    break;
                }
            }
            if (jpegCodec == null)
            {
                bmp.Save(path, ImageFormat.Jpeg);
                return;
            }
            using (EncoderParameters ep = new EncoderParameters(1))
            {
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                bmp.Save(path, jpegCodec, ep);
            }
        }
    }
}
