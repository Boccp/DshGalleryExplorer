# DSH Gallery Explorer 构建记录与验证台账

本文档记录每次重要版本的构建环境、模块变更、编译产物、自动化自检以及真实素材库目录的基准测试结果，便于后续维护与跨设备复现。

---

## v2.0.8 构建与开发记录（2026-12-17）

### 1. 变更摘要
1. **消除快捷键连发高频无效系统提示音与按住打标闪烁（`src/Main/MainWindow.Keyboard.cs`、`src/Main/MainWindow.UI.cs`、`src/Grid/VirtualGridCanvas.Input.cs`、`src/Viewer/FastImageViewerForm.cs`）**：
   - 主窗口与内置看图器均拦截 `WM_MENUCHAR`（返回 `MNC_CLOSE`）与非编辑态 `WM_SYSCHAR`，并在全部已处理快捷键上补齐 `e.SuppressKeyPress = true`，根治焦点位于侧边栏 `ListBox`、按钮或无菜单窗体时按住 `Ctrl + Q/W/E/R/T`、`Alt + ←/→`、`Backspace`、`Esc` 等触发 Win32 `DefWindowProc` / 控件 `30 Hz` 高频连续 `MessageBeep` 无效提示音。
   - 主窗口 `ProcessCmdKey` 在 `TranslateMessage` 之前统一接管 `Ctrl + Q/W/E/R/T` 并过滤硬件按键连发标志（`bit 30`），防止按住热键准备悬停单击卡片期间以 `30 Hz` 反复翻转当前选中项标签与刷写账本。
2. **视频悬停预览彻底剥离 `MediaElement` 后台 WASAPI 音频会话并修复竞态崩溃（`src/Video/VideoHoverPreviewWindow.cs`、`src/Video/VideoHoverPreviewWindow.Reel.cs`）**：
   - 存在 `ffmpeg.exe` 时，长短视频统一采用 `ffmpeg -an` 纯无声内存帧流预览（`≤ 8s` 短视频单进程线性提取并按原片时长循环，`> 8s` 视频多段浓缩提取），彻底不再调用 WPF `MediaElement`（`wmp.dll`），确保长时浏览数百个视频期间创建 **0 个 Windows WASAPI 后台音频会话**。
   - 修复 `HidePreview()` 置空 `_currentVideoPath` 后延迟到达的 `OnMediaOpened` 回调向 `ConcurrentDictionary.TryGetValue` 传入 `null` 导致的未处理 `ArgumentNullException` 闪退（Windows 事件日志 ID 1026）。

### 2. 构建产物与自检结果
| 产物路径 | 大小 | 编译器 / 警告 (`/warn:4`) | `--self-test-sort` 结果 |
| :--- | ---: | :--- | :--- |
| `out\dsh-gallery-explorer.exe` | `237.0 KB` | `csc.exe` C# 5 / `0` 警告 | **PASS (`exit 0`)** |

---

## v2.0.7 构建与开发记录（2026-12-16）

### 1. 变更摘要
1. **左下角三组轻量可展开快捷记忆面板与持久化模型（`src/Core/OpenHistoryStore.cs`、`src/Main/OpenHistorySidebarPanel.cs`、`src/Core/AppPaths.cs`）**：
   - **打开过文件的文件夹**：仅在软件内实际打开文件时统计其所在文件夹（纯浏览/打开文件夹不计入），按规范化路径严格去重，并记忆该文件夹内最近一次打开的文件；若最近文件已被归档或删除，自动回退匹配该文件夹内次近仍存在的文件。
   - **历史打开过的文件**：记录软件内打开过的文件去重快捷列表（上限 `300` 条）。
   - **历史打开记录**：独立维护最近 `300` 条文件打开记录与最近 `100` 条文件夹打开记录（记录软件内打开文件夹的时间），在单一可展开清单内按时间轴倒序合并展示（每行右侧以 `Consolas` 等宽数字显示时间，悬停提示完整路径与精确到秒的打开时间）。
   - **自绘暗色可展开控件**：默认折叠仅占侧栏底部紧凑高度，支持单组或多组同时展开并自动保留上方「快捷路径 + 四色筛选」安全高度；内置 `6px` 暗色细滚动条、同心圆角悬停胶囊与暗色右键菜单（定位到位置、直接打开、在资源管理器中显示、复制路径、移除单条、清理失效路径、清空该组），持久化至 `_dsh_open_history_v1.tsv`。
2. **网格文件精准跳转定位与自动化自检（`src/Main/MainWindow.Navigation.cs`、`src/Grid/VirtualGridCanvas.cs`、`src/SelfTest/Program.SelfTest.cs`）**：
   - 新增 `VirtualGridCanvas.SelectAndRevealPath` 并修正带历史滚动偏移目录在显式指定选中文件时的视口自动揭示逻辑，确保从任意目录或筛选视图点击历史条目均可一步跳转、选中、滚入视口并聚焦卡片（定位跳转自身抑制历史重复写入，避免列表行在光标下跳动；双击条目可直接打开）。
   - `--self-test-sort` 新增纯打开文件夹零污染校验、文件夹/文件去重校验、`300 + 100 = 400` 条时间轴配额与单调倒序校验、跨目录文件定位聚焦校验及重启持久化恢复校验。

### 2. 构建产物与自检结果
| 产物路径 | 大小 | 编译器 / 警告 (`/warn:4`) | `--self-test-sort` 结果 |
| :--- | ---: | :--- | :--- |
| `out\dsh-gallery-explorer.exe` | `236.0 KB` | `csc.exe` C# 5 / `0` 警告 | **PASS (`exit 0`)** |

---

## v2.0.6 构建与开发记录（2026-12-05）

### 1. 变更摘要
1. **弹性顶底栏布局、自绘侧边栏与暗色缩放滑块（`src/Main/MainWindow.UI.cs`、`src/Main/MainWindow.Sidebar.cs`）**：
   - 顶栏移除常驻快捷键教程文字，改为地址栏随窗口宽度自适应伸缩、右侧操作组右锚定，兼顾 4K 宽屏长路径展示与窄窗防裁切；所有按钮补齐暗色悬停/按下态，右键菜单接入 `DarkMenuColorTable`。
   - 左侧栏改为 `OwnerDrawFixed` 自绘圆角胶囊与左侧激活条，消除原生 `ListBox` 亮蓝选中条与可点击字符串分隔线，并为四色筛选补齐颜色圆点指示。
   - 底栏替换原生 Win32 灰槽 `TrackBar` 为双缓冲自绘 `DarkZoomSlider`，缩放尺寸与等效分辨率角标统一改用 `Consolas` 等宽数字避免拖动抖动。
2. **网格同心圆角、单层文件夹视觉、高分屏子弹窗与看图器细节（`src/Grid/*`、`src/Dialogs/*`、`src/Viewer/*`、`README.md`）**：
   - 网格卡片外框 `R=10` + 内边距 `6px` 搭配内缩略图四角 `R=4` 预乘抗锯齿同心圆角遮罩（零绘制期裁剪开销）；文件夹封面去除粗黄框与耳朵贴图（`.v2.png`），仅保留右下角单枚精致文件夹徽标；收敛视频角标与看图器浮层的霓虹青描边。
   - `PathEditorDialog` 与 `RenameDialog` 补齐 Per-Monitor DPI 缩放 `S(...)`；修正 `README.md` 中看图器滚轮翻页与双击关闭的真实交互说明。

### 2. 构建产物与自检结果
| 产物路径 | 大小 | 编译器 / 警告 (`/warn:4`) | `--self-test-sort` 结果 |
| :--- | ---: | :--- | :--- |
| `out\dsh-gallery-explorer.exe` | `210.0 KB` | `csc.exe` C# 5 / `0` 警告 | **PASS (`exit 0`)** |

---

## v2.0.5 构建与开发记录（2026-12-05）

### 1. 变更摘要
1. **相同文件 24KB 极速内容指纹缓存与增量追加落盘（`src/Core/ImageClarityAnalyzer.cs`、`src/Core/AppPaths.cs`）**：
   - 新增两级缓存索引：L1 为零磁盘 IO 的 `路径 + 大小 + 修改时间` 内存表；L2 为 `文件字节长度 + 首 8KB + 中 8KB + 尾 8KB` 的 128-bit MD5 内容指纹表（单文件指纹读取仅约 `0.04 ms`），跨目录复制、移动、重命名、跨盘归档或重复保存的相同图片文件直接复用等效分辨率结果，零像素重解码。
   - 自动无感继承已有 `_dsh_clarity_cache_v2.tsv` 历史结果至 `_dsh_clarity_cache_v3.tsv`，并将落盘方式从全表重写改为后台增量 `Append` 追加，消除写盘卡顿；采样窗精简至 `960×720` 靠上视觉主体区以缩短大图顺序解码行数。
2. **根治打开数千项大文件夹时的界面阻塞、重排抖动与缩略图并发风暴（`src/Main/MainWindow.Navigation.cs`、`src/Main/MainWindow.Sort.cs`、`src/Grid/VirtualGridCanvas*.cs`）**：
   - 大目录（`> 64` 项）首屏完全移除主线程同步解码等待（`0 ms` 立即展开网格），后台清晰度计算改用低优先级线程 + 无锁队列回传 UI 线程合并重排（间隔 `1.5 s`），消除后台写与 `List.Sort` 并发竞争及高频跳动。
   - 虚拟网格缩略图预载从「12 线程一次性全量扫盘数千项」改为「4 线程仅预载当前视口附近 `280` 项 + 滚动按需续载」，仅在可见视口附近缩略图就绪时才触发重绘，并为内存缩略图增加 `1,350 -> 900` 张淘汰上限，防止跨大目录浏览突破 Windows 单进程 `10,000` GDI 句柄限制。
   - 资源管理器窗口排序同步（`Shell.Application` COM）增加 `4 s` 快照缓存与慢响应退避，避免未记忆目录打开时被系统外壳 RPC 阻塞。
3. **自动化自检增强（`src/SelfTest/Program.SelfTest.cs`）**：
   - 新增跨目录复制 + 改名 + 修改时间戳后的零重算断言（验证 `TotalDecodeComputeCount` 严格不变）。

### 2. 构建产物与自检结果
| 产物路径 | 大小 | 编译器 / 警告 (`/warn:4`) | `--self-test-sort` 结果 |
| :--- | ---: | :--- | :--- |
| `out\dsh-gallery-explorer.exe` | `203.0 KB` | `csc.exe` C# 5 / `0` 警告 | **PASS (`exit 0`)** |

---

## v2.0.4 构建与开发记录（2026-12-05）

### 1. 变更摘要
1. **新增「等效分辨率」排序与多尺度图像清晰度评估引擎（`src/Core/ImageClarityAnalyzer.cs`）**：
   - **1:1 原生像素局部采样**：通过原生 WIC 顺序裁剪图像纵向上中段 `1536×1024` 1:1 原始像素区（不做预降采样，完整保留 Nyquist 高频信息，并使用 `[ThreadStatic]` 缓冲实现零大对象堆分配；`.webp` 在缺少系统 WIC 组件时自动回退 RIFF 头解析 + `ffmpeg` 1:1 灰度管道）。
   - **四重物理特征联合评估**：
     1. **Immerkaer 3×3 拉普拉斯第 30 分位噪底估计**：避开 `8×8` 块接缝估算传感器高斯噪底 $\hat{\sigma}_n$，自适应切换正交切向滤波宽度并扣除梯度噪底，防止高感噪点虚增清晰度；
     2. **8×8 DCT 宏块跳变比检测与接缝钳制**：自动识别低码率 JPEG 方块伪影并钳制块边界伪阶跃；
     3. **一阶梯度能量集中度 + 三阶有限差分高频比 + 周期死相位梳状检测**：在对齐 `8×8` 相位的 `24×24` 分块内联合计算正交平滑剖面的能量集中度 $\sum s_u^2 / (\max(\sum s_u, \text{Amp}) \cdot \text{Amp})$、峰值三点局部化因子与块内三阶差分 `[-1, 3, -3, 1]` 半奈奎斯特高频比，识别双线性/双三次插值放大与失焦模糊；同时通过全图横纵梯度模梳状死相位（`P ∈ {2,3,4,5,6,8}`）与夹心零梯度槽占比检测 `Nearest-Neighbor` 点对点像素复制放大及放大看图后二次截图；
     4. **高/中分位结构聚合（`Q78..96` + `Q45..78`）**：兼容大面积纯色留白插画/线稿（有效结构块占比 $\ge 1.5\%$ 即不因留白折减），输出线性有效比例 $r$、等效宽高 $W_{\text{eff}} \times H_{\text{eff}}$ 与等效像素数 $P_{\text{eff}} = W \cdot H \cdot r^2$。
2. **界面联动、增量后台计算与持久化缓存（`src/Main/*`、`src/Grid/*`）**：
   - 顶栏排序切换与右键「排序方式」菜单新增「等效分辨率」（升序将最模糊图片排前便于清理，降序将高清晰度大图排前；非图片文件在升降序下均自动排在已评分图片之后）。
   - 结果按文件长度与修改时间校验持久化至 `_dsh_clarity_cache_v2.tsv`；中小目录在 `150 ms` 并行预算内首屏直接排定，超大冷目录转后台多核增量计算并实时更新底栏进度与网格次序。
   - 处于「等效分辨率」排序时卡片右下角显示 `等效MP · 清晰度%` 胶囊角标；单选任意图片时底栏显示 `原图 W×H · 等效 Weff×Heff (XX%)`。
3. **对抗性自动化自检（`src/SelfTest/Program.SelfTest.cs`）**：
   - `--self-test-sort` 新增五组合成图像对抗断言（真 `1600×1200` vs 真 `800×600`、`800×600` 双三次 2× 放大至 `1600×1200` 防虚标、模糊大图叠加 `±22` 强噪点防欺骗、`Q=6` 重度 `8×8` JPEG 块伪影防欺骗、跨实例排序与缓存持久化）。

### 2. 构建产物与自检结果
| 产物路径 | 大小 | 编译器 / 警告 (`/warn:4`) | `--self-test-sort` 结果 |
| :--- | ---: | :--- | :--- |
| `out\dsh-gallery-explorer.exe` | `196.0 KB` | `csc.exe` C# 5 / `0` 警告 | **PASS (`exit 0`)** |

---

## v2.0.3 构建与开发记录（2026-12-04）

### 1. 变更摘要
1. **主界面、菜单、对话框与内置看图器文案精简（`src/Main/*`、`src/Dialogs/*`、`src/Viewer/*`）**：
   - 移除窗口标题、顶栏按钮、侧边栏、右键菜单、状态栏与提示浮层中的装饰性 Emoji、中英双语括号标注与重复快捷键教程文案，保留直接清晰的名词与动词短语。
   - 内置看图器移除进出 `~` 截图模式与选框落地的冗余提示浮层（准星放大镜与选框尺寸标签本身已表达当前状态）。
2. **开源页与发布说明同步整理（`README.md`、`tools/RepoSync.ps1`）**：
   - 重写 `README.md` 为平实紧凑的安装、快捷键、存储配置与构建说明；改进 `RepoSync.ps1` 的 GitHub Release 说明生成逻辑，按上一版本 Tag 增量提取提交摘要并过滤同步噪音。

### 2. 构建产物与自检结果
| 产物路径 | 大小 | 编译器 / 警告 (`/warn:4`) | `--self-test-sort` 结果 |
| :--- | ---: | :--- | :--- |
| `out\dsh-gallery-explorer.exe` | `174.5 KB` | `csc.exe` C# 5 / `0` 警告 | **PASS (`exit 0`)** |

---

## v2.0.2 构建与开发记录（2026-11-16，Commit `805e8f4`，2026-11-18 补录文档并复验）

### 1. 变更摘要
1. **内置看图器 `~` 框选截图支持 `Tab` 键水平镜像翻转（`src/Viewer/FastImageViewerForm.Screenshot.cs`、`src/Viewer/FastImageViewerForm.cs`）**：
   - 在 `~` 截图模式下按 **`Tab` 键** 可一键切换水平镜像翻转（`_shotFlipHorizontal`），再次按 `Tab` 恢复原向。
   - **预览、选框与导出 PNG 完全一致**：镜像状态下全屏预览画面、局部像素放大镜、拖拽选框坐标映射以及最终从原始全分辨率位图无损裁切出的 PNG（`RotateFlip(RotateFlipType.RotateNoneFlipX)`）保持严格左右对称一致，HUD 同步显示 `[已水平翻转 | Tab 复原]` 状态提示。
2. **双仓库自动同步脚本代理与凭据增强（`tools/RepoSync.ps1`）**：
   - 自动按「进程环境变量 → `git config http.proxy` → Windows 系统 Internet Settings (`ProxyEnable` / `ProxyServer`)」三级探测代理，并自动复用 Git Credential Manager / `gh auth` 令牌上传 GitHub Release 产物。
   - 2026-11-18 同步加固：`Publish-Release` 新增 Release 附件完整性校验与 `System32\curl.exe` HTTP/1.1 自动重试补传机制，防止网络抖动留下无附件的空 Release。

### 2. 构建产物与自检结果
| 产物路径 | 大小 | 编译器 / 警告 (`/warn:4`) | `--self-test-sort` 结果 |
| :--- | ---: | :--- | :--- |
| `out\dsh-gallery-explorer.exe` | `177.5 KB` | `csc.exe` C# 5 / `0` 警告 | **PASS (`exit 0`)** |

---

## v2.0.1 构建与开发记录（2026-11-16，Commit `1a73853`）

### 1. 变更摘要
1. **四色标签筛选/标签排序视频播放列表无缝接力 `ScreenboxLite`（`src/Main/MainWindow.Open.cs`）**：
   - 双击视频唤起 `ScreenboxLite` 时，除常规目录传递 `DSH_GALLERY_SORT_SPEC`（如 `Name:Asc`、`ModifiedTime:Desc`）外，当用户处于**按标签颜色排序（`SortField.Tag`）**或**左侧四色标签筛选视图（`_activeTagFilter != null`）**时，自动将当前视图中的有序视频完整路径清单写入 `%USERPROFILE%\.dsh\gallery_cache\_dsh_active_video_playlist.txt`，并通过环境变量 `DSH_GALLERY_PLAYLIST_FILE` 传递给 `ScreenboxLite`（v2.0.3+），使 `ScreenboxLite` 内 `PageUp / PageDown` 切换上下视频严格遵循当前筛选/标签顺序。
2. **Windows 受控文件夹访问（Controlled Folder Access）自检兼容（`build.ps1`、`tools/RepoSync.ps1`）**：
   - 执行 `--self-test-sort` 前先将临时测试二进制复制至 `%TEMP%` 隔离路径下运行并自动清理，避免在受策略保护的工作区目录中直接派生测试子进程被拦截。

### 2. 构建产物与自检结果
| 产物路径 | 大小 | 编译器 / 警告 (`/warn:4`) | `--self-test-sort` 结果 |
| :--- | ---: | :--- | :--- |
| `out\dsh-gallery-explorer.exe` | `176.0 KB` | `csc.exe` C# 5 / `0` 警告 | **PASS (`exit 0`)** |

---

## v2.0.0 构建记录（2026-11-14）

### 1. 构建环境与工具链
- **操作系统**：Windows x64（24 逻辑 CPU）
- **编译器**：`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（C# 5，`/target:winexe /platform:anycpu /optimize+ /warn:4`）
- **系统程序集引用**：`System.dll`、`System.Core.dll`、`System.Drawing.dll`、`System.Windows.Forms.dll`、`PresentationCore.dll`、`PresentationFramework.dll`、`WindowsBase.dll`、`System.Xaml.dll`（100% Windows 内置，零外部 NuGet / DLL 依赖）
- **源码规模**：`src\` 下 **30 个模块化 `.cs` 文件**（由 v1 单文件 `6,800` 行重构拆分）
- **构建命令**：
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
  ```

### 2. 构建产物与自检结果
| 产物路径 | 大小 | 编译耗时 | 编译警告 (`/warn:4`) | `--self-test-sort` 结果 |
| :--- | ---: | ---: | ---: | :--- |
| `out\dsh-gallery-explorer.exe` | `175.0 KB` | `0.26 s` | `0` | **PASS (`exit 0`)** |

**`--self-test-sort` 覆盖项与捕获修复记录**：
1. 盘符根目录、斜杠混用、大小写与特殊转义字符文件夹键名规范化（`NormalizeFolderKey`）。
2. 零分配自然序比较器（`NaturalCompare`）严格弱序验证：数值段大小比较、大小写无关、前导零确定性次序（`"p_1" != "p_01"` 且反对称）、30 位超长数字（超过 `ulong.MaxValue`）无溢出比较。
3. 临时隔离缓存目录（`AppPaths.OverrideCacheRoot`）跨实例持久化记忆测试：在重构隔离自检过程中发现并修复了 v1 `LoadFolderSortsFromDisk` 中正则 `([^}]*)` 将外层 `"folders": {` 与字典序首个文件夹条目吞并丢弃的潜伏缺陷（改为 `([^{}]*)`）。

### 3. 五个真实素材目录 `--bench` 实测汇总（v1 基线 vs v2.0.0）
只读测试集：`F:\QQ`（213 项）、`F:\Openclow\画师素材库`（48 个画师目录）、`Pin`（8,398 项）、`照片`（2,011 项）、`@jiraiya`（855 项）。原始完整报告见 [baseline-run1.md](bench/baseline-run1.md)、[baseline-run2.md](bench/baseline-run2.md)、[optimized-run1.md](bench/optimized-run1.md)、[optimized-run2.md](bench/optimized-run2.md) 及汇总表 [perf-baseline.md](perf-baseline.md)。

- **`Pin (8,398 项)` 自然序名称排序**：纯排序从 `406.0 ms` 降至 **`5.75 ms`**（**70.6× 提速**），目录枚举+排序总耗时从 `431.1 ms` 降至 **`31.4 ms`**（**13.7×**）。
- **202 项真实并发缩略图冷加载**：从 `12.5 s`（`16 项/s`，受制于 `gdiplus.dll` 全局锁）降至 **`0.58 s`（`347.5 项/s`，WIC 多核无锁并发，21.5× 提速）**；磁盘缓存热加载从 `256 ms` 降至 **`53.8 ms`（`3,756 项/s`）**。
- **虚拟网格离屏渲染帧率**：
  - `1920×1080`（`128 / 260 / 420 / 640 px` 四档）：从 `65–88 ms/帧` 降至 **`7.95–10.50 ms/帧`（`95–126 fps`）**。
  - `3840×2160` 4K（`128 / 260 / 420 / 640 px` 四档）：从 `185–334 ms/帧`（`3–5 fps`）降至 **`21.3–25.9 ms/帧`（`39–47 fps`，`p50` 达 `58 fps`）**。
- **内置看图器 `34.8 MB` 大图渲染**：普通模式与 `~` 截图十字准星/放大镜重绘从 `1,720–2,236 ms/帧` 降至 **`1.43–1.77 ms/帧`（`560–700 fps`，提速 1200×+）**，同时保持原图 100% 原始分辨率无损裁切。
- **视频悬停 611 帧胶片抽取与播放**：全量抽帧耗时从 `1,983–3,826 ms`（未解码）降至 **`775–1,149 ms`（含全量后台预解码冻结）**，WPF UI 线程每帧 JPEG 解码耗时从 `1.68 ms` 降至 **`0.00 ms`**。
