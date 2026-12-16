# DshGalleryExplorer

Windows 本地图片与视频素材库管理器，基于 C#（WinForms / WIC / WPF）单文件构建，支持虚拟网格浏览、NTFS 数据流四色标记、内置大图裁剪截图、视频悬停预览与跨盘归档。

- 构建记录：[docs/BUILD_LOG.md](docs/BUILD_LOG.md)
- 架构说明：[docs/architecture.md](docs/architecture.md)
- 性能实测：[docs/perf-baseline.md](docs/perf-baseline.md)

---

## 安装与更新

### 从 Release 下载
在 GitHub Releases 下载单文件 `dsh-gallery-explorer.exe`，放到任意目录或覆盖 `%USERPROFILE%\.dsh\tools\dsh-gallery-explorer.exe` 即可运行。

### 从源码编译部署
使用系统内置 `.NET Framework 4.x` `csc.exe` 编译，无需安装额外 SDK：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\RepoSync.ps1 deploy -Only DshGalleryExplorer -NoPause
```

脚本会执行编译与自检，并将程序更新到 `%USERPROFILE%\.dsh\tools\dsh-gallery-explorer.exe` 与 `%LOCALAPPDATA%\Programs\DshGalleryExplorer\dsh-gallery-explorer.exe`，保留原有的标签账本、缩略图缓存、侧栏快捷入口与各文件夹排序记录。

---

## 快捷键与使用

### 1. 浏览、导航与文件操作

| 操作 / 快捷键 | 说明 |
| :--- | :--- |
| 双击项目 / `Enter` | 文件夹：进入目录；图片：打开内置看图器；视频：调用 `ScreenboxLite` 播放并同步当前排序或筛选列表 |
| `Backspace` / `Alt + ←` / 鼠标后退侧键 (`XButton1`) | 返回上一历史目录，恢复离开时的滚动位置与选中项 |
| `Alt + →` / 鼠标前进侧键 (`XButton2`) | 前进到下一历史目录 |
| `Alt + ↑` / 顶栏「上级」 | 返回父目录并聚焦刚离开的子目录 |
| `Ctrl + 滚轮` / 底栏缩放条 | 调整网格卡片尺寸（`128px – 640px`） |
| 空白处按住左键拖动 | 拉框多选（配合 `Ctrl` 加选、`Shift` 连选、`Ctrl + A` 全选） |
| 在已选项目上按住左键拖动 | 标准 `CF_HDROP` 拖放：拖入子目录移动，或拖到外部软件 |
| `Ctrl + C` / `Ctrl + X` / `Ctrl + V` | 复制 / 剪切 / 粘贴文件或文件夹（跨卷保留四色标记） |
| `Ctrl + Shift + C` | 复制选中项完整路径 |
| `F2` / `Ctrl + Shift + N` / `Delete` | 重命名 / 新建文件夹 / 删除选中项 |
| 顶栏「排序」/ 右键菜单 | 按名称（自然数字序）、创建时间、修改时间、大小、等效分辨率或标签颜色升序/降序，按文件夹独立记忆 |
| 左下角快捷记忆面板 | 三组可展开清单：打开过文件的文件夹（去重）、历史打开过的文件（去重）、历史打开记录（文件 300 条 + 文件夹 100 条时间轴合并）；单击跳转定位到文件位置，双击直接打开 |

### 2. 四色标记（`Ctrl + Q / W / E / R`）

鼠标悬停在卡片上按 `Ctrl + Q/W/E/R + 左键单击`，或选中多项后直接按 `Ctrl + Q/W/E/R`，即可切换颜色标记（同一项目可叠加多种颜色）：

| 快捷键 | 颜色 | 存储与筛选 |
| :--- | :---: | :--- |
| `Ctrl + Q`（+ 左键） | 红 (`#E81123`) | 写入 NTFS `:files` 备用数据流（不改动原文件名），并同步更新集中账本 `_dsh_tags_ledger.json` 与 `tags_index\` |
| `Ctrl + W`（+ 左键） | 橙 (`#F7630C`) | 可在左侧栏底部按单色或「全部标记」筛选 |
| `Ctrl + E`（+ 左键） | 黄 (`#FFB900`) | 同上 |
| `Ctrl + R`（+ 左键） | 绿 (`#107C10`) | 可配合 `python/dsh_file_tags.py` 供脚本读写与销项 |

### 3. 跨盘归档与原路复原（`Ctrl + T`）

- 在普通素材目录按 `Ctrl + T`（或 `Ctrl + T + 左键`）：按原盘符目录结构（如 `F:\素材\画师A` -> `V:\归档\F盘\素材\画师A`）移入归档库并保留标记。
- 在归档库目录按 `Ctrl + T`：识别原盘符路径并移回原素材库位置。
- 点击顶栏「归档库」或右键左侧栏可修改归档库根目录。

### 4. 内置看图器与 `~` 键裁剪截图

- **浏览**：滚轮、`← / →`、`A / D`、`PageUp / PageDown` 或鼠标侧键切换上/下一张；双击画面或按 `Esc` 关闭看图器。
- **裁剪截图**：
  1. 按左上角 `~` 键进入截图模式，显示十字准星与局部像素放大镜（坐标与 RGB 色值）；
  2. 按 `Tab` 键切换水平镜像（预览、选框映射与导出 PNG 同步翻转）；
  3. 左键拖拽或两次单击定框，拖动选框或 8 个控制柄微调，右键撤回上一步调整；
  4. 双击选框内部或按 `~` / `Enter`，从原始分辨率位图裁切导出 PNG 并写入剪贴板（顶栏可开关自动落盘与修改保存目录）。

### 5. 视频悬停预览

鼠标在视频卡片上悬停时弹出无焦点预览窗：短视频直接硬解播放，长视频抽取浓缩预览帧并以 120fps 循环播放，缓存后再次悬停直接读取本地胶片缓存。

---

## 缓存、配置与命令行脚本

数据默认保存在 `%USERPROFILE%\.dsh\gallery_cache\`（可通过环境变量 `DSH_GALLERY_CACHE_DIR` 指定其他位置）：

- `thumbnails\`：`320px` 缩略图缓存
- `video_reels\`：视频悬停预览缓存
- `_dsh_tags_ledger.json`、`tags_index\`：四色标记账本与分色索引
- `_dsh_folder_sorts.json`：各文件夹排序方式记录
- `_dsh_clarity_cache_v3.tsv`：图像等效分辨率与相同文件内容指纹缓存
- `_dsh_open_history_v1.tsv`：左下角三组打开历史与时间轴持久化记录
- `_dsh_sidebar_shortcuts.json`、`_dsh_archive_root.txt`：侧栏快捷路径与归档根目录配置
- `logs\gallery-yyyyMMdd.log`：运行日志（保留最近 7 天，加 `--verbose` 或设 `LogLevel=Debug` 输出调试日志）
- `config.ini`（可选）：
  ```ini
  DefaultStartDir=F:\Openclow\画师素材库
  DefaultArchiveDir=V:\归档
  ScreenboxPath=C:\Users\Administrator\AppData\Local\Programs\ScreenboxLite\ScreenboxLite.exe
  FfmpegPath=D:\_tools\ffmpeg.exe
  LogLevel=Info
  ```

### Python 标签读写 CLI（`python/dsh_file_tags.py`）
```powershell
python .\python\dsh_file_tags.py list --color 红
python .\python\dsh_file_tags.py add "F:\Openclow\画师素材库\@artist" 红
python .\python\dsh_file_tags.py remove "F:\Openclow\画师素材库\@artist" 红
```

---

## 编译、自检与同步

```powershell
# 编译并运行隔离缓存自检
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test

# 运行目录性能基准测试（只读，缓存隔离）
Start-Process -FilePath .\out\dsh-gallery-explorer.exe -ArgumentList '--bench "F:\QQ" "F:\Openclow\画师素材库\Pin"' -Wait -NoNewWindow

# 查看仓库状态 / 拉取部署 / 发布更新
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\RepoSync.ps1 status
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\RepoSync.ps1 pull -Only DshGalleryExplorer
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\RepoSync.ps1 push -Only DshGalleryExplorer -Message "更新说明"
```

## 开源协议

MIT License
