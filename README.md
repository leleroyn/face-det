# FaceDet — 人脸检索桌面应用

基于 **WinUI 3 + .NET 8**（unpackaged 自包含部署）的本地人脸检索工具：录入人物照片建立人脸库，在图片、相册目录、视频中检索目标人物，并内置视频片段播放器（不依赖系统解码器）。

## 功能一览

| 页面 | 功能 |
|---|---|
| 人物库 | 录入人物照片：SCRFD 检测人脸 + ArcFace 提取特征，入库 SQLite |
| 图片检索 | 对单张图片检索目标人物，输出标注图 |
| 相册检索 | 扫描整个目录（jpg/png/bmp），每次全量重扫，列出命中图片 |
| 视频检索 | 全帧扫描视频，按时间聚合成片段；点击片段弹出内嵌播放窗口，逐帧只绿框标注目标人物 |
| 设置 | 相似度阈值滑块（实时保存至 SQLite） |

## 技术要点

- 人脸模型：**InsightFace buffalo_sc**（`det_500m.onnx` 检测 + `w600k_mbf.onnx` 识别），仅非商业研究用途
- 视频解码：**OpenCvSharp**（自带 ffmpeg），完全绕开 Windows 系统解码器依赖
- 内嵌播放渲染链路：`VideoCapture 逐帧解码 → Cv2.ImEncode(JPEG) → DataWriter → InMemoryRandomAccessStream → BitmapImage.SetSourceAsync`
- 数据存储：SQLite（`%LOCALAPPDATA%\FaceDet\facedet.db`），数据目录 `%LOCALAPPDATA%\FaceDet\`

## 目录结构

```
FaceDet.sln
FaceDet/               主项目（WinUI 3, net8.0-windows10.0.19041.0, x64）
  Pages/               五个功能页面
  Services/            FaceService(检测/识别) SearchService(匹配) DatabaseService(SQLite) UiHelper
  Models/              数据模型与 ViewModel
  PlayerWindow.*       内嵌视频片段播放器
scripts/prepare-models.ps1   下载并校验人脸模型
tools/                 开发辅助脚本（截图、UI 探针）
```

## 环境要求

- Windows 10 1809+（建议 Win11），x64
- .NET 8 SDK（本仓库可用随附的 `.dotnet/` 本地 SDK，不进仓库，需自行准备或用相同方式部署）

## 首次搭建

```powershell
# 1. 下载人脸模型（带 SHA-256 校验，安装到 %LOCALAPPDATA%\FaceDet\models）
powershell -ExecutionPolicy Bypass -File scripts\prepare-models.ps1

# 2. 编译（x64 Release）
dotnet build FaceDet/FaceDet.csproj -c Release -p:Platform=x64

# 3. 运行
FaceDet\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\FaceDet.exe
```

## 日常更新代码流程

```bash
# 改代码后编译验证
dotnet build FaceDet/FaceDet.csproj -c Release -p:Platform=x64 -v q

# 提交并推送
git add -A
git commit -m "说明改动"
git push
```

> 提交前确认 `.gitignore` 生效：`.dotnet/`、`.tools/`、`bin/`、`obj/`、`*.onnx`、`.workbuddy/` 均不入库。

## 开发注意事项（踩坑记录）

这些是本项目验证过的硬约束，改代码时务必遵守：

1. **图片 Brush 必须缓存单实例（`??=`）并设置 `DecodePixelWidth`**。禁止在绑定求值中每次 new BitmapImage——布局期全分辨率同步解码会触发 COMException 崩溃。
2. **ListView 的 ItemTemplate 不要用带列的 Grid**，虚拟化面板中高度会塌陷导致列表空白，用 StackPanel。
3. **Slider 的 `ValueChanged` 会响应初始化赋值**。做"改动即保存"时必须用显式 `_loaded` 标志屏蔽构造阶段的强制赋值，不能靠控件是否为 null 判断。
4. **XamlCompiler 对复杂的新建 Window XAML 可能零诊断崩溃**。遇到时先建最小骨架编译通过，再增量加控件。
5. **WinUI Slider 没有 DragStarted/DragCompleted**，用 `ValueChanged` + 抑制标志区分程序推进与用户拖拽。
6. **`CryptographicBuffer.CreateFromByteArray` 要求 4 字节对齐**，写 JPEG 字节流用 `DataWriter`。
7. **导航图标不要用 `Symbol` 枚举的生僻值**（如 Albums/Video 不存在），用 `<FontIcon Glyph="&#xExxx;"/>`。
8. 崩溃日志：`%LOCALAPPDATA%\FaceDet\crash.log`（App.xaml.cs 全局捕获）。
9. 编译前若程序在运行会占用 exe，先结束 FaceDet.exe 进程。

## 许可证

- 应用代码：本仓库源码。
- 人脸模型权重（buffalo_sc）：InsightFace 官方发布，**仅限非商业研究用途**，不随仓库分发，由脚本自行下载。
