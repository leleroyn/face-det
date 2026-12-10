using FaceDet.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenCvSharp;
using Windows.Storage.Pickers;

namespace FaceDet.Pages;

public sealed partial class VideoSearchPage : Page
{
    private string? _videoPath;
    private readonly List<PlayerWindow> _openPlayers = new();
    private const int StepMs = 1000;

    public VideoSearchPage()
    {
        InitializeComponent();
        LoadPersons();
    }

    private void LoadPersons()
    {
        var list = App.Model.Database.GetPersons()
            .Select(p => new PersonVm { Id = p.Id, Name = p.Name, SampleCount = p.SampleCount, AvatarPath = p.AvatarPath })
            .ToList();
        PersonsList.ItemsSource = list;
    }

    private void SegmentsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SegmentVm seg) return;
        try
        {
            if (!File.Exists(seg.VideoPath))
            {
                StatusText.Text = "视频文件已不存在：" + seg.VideoPath;
                return;
            }
            // 打开内嵌播放窗口：OpenCvSharp 逐帧解码，绕开系统播放器缺解码器的问题
            var player = new PlayerWindow(seg.VideoPath, seg.StartMs, seg.EndMs, seg.Persons, seg.TargetVector);
            player.Activate();
            player.StartPlayback();
            _openPlayers.Add(player);
            StatusText.Text = $"正在播放片段 {seg.TimeRange}（{seg.Persons}）。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "打开播放窗口失败：" + ex.Message;
        }
    }

    private async void Pick_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
            foreach (var ext in new[] { ".mp4", ".avi", ".mov", ".mkv", ".wmv" }) picker.FileTypeFilter.Add(ext);
            UiHelper.InitPicker(picker);

            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            _videoPath = file.Path;
            VideoText.Text = Path.GetFileName(file.Path);
            StatusText.Text = "视频已选择，每秒抽样一帧。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "选择视频失败：" + ex.Message;
        }
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_videoPath is null)
        {
            StatusText.Text = "请先选择视频。";
            return;
        }

        var selectedIds = (PersonsList.ItemsSource as IEnumerable<PersonVm>)?
            .Where(p => p.IsSelected).Select(p => p.Id).ToHashSet() ?? new HashSet<long>();
        if (selectedIds.Count == 0)
        {
            StatusText.Text = "请至少勾选一个人物。";
            return;
        }

        try
        {
            RunButton.IsEnabled = false;
            await App.Model.Face.EnsureLoadedAsync();

            var persons = App.Model.Database.GetPersons().Where(p => selectedIds.Contains(p.Id)).ToList();
            var hits = new List<(long Pos, MatchResult Match)>();
            Progress.Value = 0;

            using var capture = new VideoCapture(_videoPath);
            if (!capture.IsOpened())
            {
                StatusText.Text = "无法打开视频，请确认本机已安装对应解码器。";
                return;
            }

            double fps = capture.Get(VideoCaptureProperties.Fps);
            int frameCount = (int)capture.Get(VideoCaptureProperties.FrameCount);
            long durationMs = fps > 0 && frameCount > 0
                ? (long)(frameCount / fps * 1000)
                : 0;

            if (durationMs <= 0)
            {
                StatusText.Text = "无法读取视频时长，请使用常见 MP4 编码。";
                return;
            }

            using var frame = new Mat();
            long pos = 0;
            while (pos < durationMs)
            {
                StatusText.Text = $"正在扫描 {FormatTime(pos)} / {FormatTime(durationMs)}";
                capture.Set(VideoCaptureProperties.PosMsec, pos);
                if (!capture.Read(frame) || frame.Empty())
                {
                    pos += StepMs;
                    continue;
                }

                var matches = await App.Model.Search.MatchAsync(frame, persons, App.Model.Threshold);
                foreach (var match in matches)
                {
                    hits.Add((pos, match));
                    await App.Model.Search.SaveScanResultAsync("video", _videoPath, match, pos);
                }

                Progress.Value = Math.Min(100, pos * 100.0 / durationMs);
                pos += StepMs;
                await Task.Yield();
            }

            var segments = BuildSegments(hits);
            SegmentsList.ItemsSource = segments;
            EmptyHint.Visibility = segments.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = $"扫描完成，找到 {segments.Count} 个出现片段。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "扫描失败：" + ex.Message;
        }
        finally
        {
            RunButton.IsEnabled = true;
        }
    }

    private List<SegmentVm> BuildSegments(List<(long Pos, MatchResult Match)> hits)
    {
        var segments = new List<SegmentVm>();
        if (hits.Count == 0) return segments;

        foreach (var group in hits.GroupBy(h => h.Match.Person.Id))
        {
            var points = group.OrderBy(h => h.Pos).ToList();
            int segStart = 0;

            for (int i = 1; i <= points.Count; i++)
            {
                bool close = i == points.Count || points[i].Pos - points[i - 1].Pos > StepMs * 2;
                if (!close) continue;

                var seg = points.GetRange(segStart, i - segStart);
                segStart = i;

                long start = seg[0].Pos;
                long last = seg[^1].Pos;
                int hitFrames = seg.Count;

                // 片段内取分数最高的一帧作为代表帧，裁出人脸头像
                var best = seg.OrderByDescending(h => h.Match.Score).First();
                string? faceCrop = CropFace(_videoPath!, best.Pos, best.Match);

                segments.Add(new SegmentVm
                {
                    TimeRange = $"{FormatTime(start)} – {FormatTime(last)}",
                    Persons = best.Match.Person.Name,
                    PersonId = best.Match.Person.Id,
                    TargetVector = best.Match.Person.Vector,
                    BestScore = best.Match.Score,
                    HitFrames = hitFrames,
                    FaceCropPath = faceCrop,
                    VideoPath = _videoPath!,
                    StartMs = start,
                    EndMs = last
                });
            }
        }

        return segments.OrderBy(s => s.StartMs).ToList();
    }

    // 定位到 posMs 帧，按人脸框外扩 60% 边距裁出头像保存；失败返回 null。
    private static string? CropFace(string videoPath, long posMs, MatchResult match)
    {
        try
        {
            using var capture = new VideoCapture(videoPath);
            using var frame = new Mat();
            capture.Set(VideoCaptureProperties.PosMsec, posMs);
            if (!capture.Read(frame) || frame.Empty()) return null;

            var box = match.Box;
            float w = box.X2 - box.X1, h = box.Y2 - box.Y1;
            int mx = (int)(w * 0.6f), my = (int)(h * 0.6f);
            int x = Math.Max(0, (int)box.X1 - mx);
            int y = Math.Max(0, (int)box.Y1 - my);
            int rw = Math.Min(frame.Width - x, (int)w + 2 * mx);
            int rh = Math.Min(frame.Height - y, (int)h + 2 * my);
            if (rw <= 0 || rh <= 0) return null;

            using var cropMat = new Mat(frame, new Rect(x, y, rw, rh));
            string cropPath = Path.Combine(App.Model.ExportsDir, $"video_face_{Guid.NewGuid():N}.png");
            UiHelper.SaveMat(cropMat, cropPath);
            return File.Exists(cropPath) ? cropPath : null;
        }
        catch
        {
            return null;
        }
    }

    private static string FormatTime(long ms) => TimeSpan.FromMilliseconds(ms).ToString(@"mm\:ss");
}
