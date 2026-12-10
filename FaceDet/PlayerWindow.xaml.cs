using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenCvSharp;
using System.Threading;
using Windows.Storage.Streams;
using FaceDet.Services;

namespace FaceDet;

/// <summary>
/// 视频片段内嵌播放窗口：用 OpenCvSharp(ffmpeg) 逐帧解码（不依赖系统解码器），
/// 帧经 JPEG 编码后通过 BitmapImage.SetSourceAsync 送入 UI。区间过长时按比例抽帧。
/// </summary>
public sealed partial class PlayerWindow : Microsoft.UI.Xaml.Window
{
    private const int MaxSpanSeconds = 120;  // 超过则抽帧播放，保响应
    private const int TargetFrameMs = 45;    // 抽帧目标节奏（约 22fps）

    private readonly long _startMs;
    private readonly long _endMs;
    private readonly float[]? _targetVector;

    private VideoCapture? _capture;
    private double _fps;
    private long _posMs;
    private long _stepMs = 45;
    private bool _playing;
    private readonly DispatcherTimer _timer = new();
    private readonly SemaphoreSlim _renderLock = new(1, 1);
    private int _renderSeq;

    public PlayerWindow(string videoPath, long startMs, long endMs, string personName, float[]? targetVector)
    {
        _startMs = startMs;
        _endMs = Math.Max(startMs, endMs);
        _targetVector = targetVector;

        InitializeComponent();

        Title = $"片段播放 · {personName}  {Fmt(startMs)} – {Fmt(_endMs)}";

        Closed += (s, e) => Shutdown();

        _capture = new VideoCapture(videoPath);
        if (!_capture.IsOpened())
        {
            HintText.Text = "无法打开视频文件";
            HintText.Visibility = Visibility.Visible;
            return;
        }

        _fps = _capture.Get(VideoCaptureProperties.Fps);
        if (_fps <= 0) _fps = 25;

        long spanMs = Math.Max(1000, _endMs - _startMs + 1000);
        _stepMs = Math.Max((long)(1000.0 / _fps), 1);
        if (spanMs > MaxSpanSeconds * 1000L)
        {
            long targetFrames = MaxSpanSeconds * 1000L / TargetFrameMs;
            _stepMs = Math.Max(_stepMs, spanMs / Math.Max(1, targetFrames));
        }

        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(TargetFrameMs, _stepMs));
        _timer.Tick += Timer_Tick;

        SeekSlider.Maximum = spanMs;
        SeekSlider.ValueChanged += SeekSlider_ValueChanged;

        _ = RenderFrameAsync(_startMs);
    }

    private bool _suppressSeek;

    private void SeekSlider_ValueChanged(object sender,
        Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
    {
        if (_suppressSeek) return; // 播放推进时不回跳
        long target = _startMs + (long)args.NewValue;
        _posMs = target;
        _ = RenderFrameAsync(target);
    }

    public void StartPlayback()
    {
        _posMs = _startMs;
        SetPlaying(true);
        _timer.Start();
    }

    private void Timer_Tick(object? sender, object e)
    {
        if (!_playing) return;
        if (_posMs > _endMs)
        {
            _timer.Stop();
            SetPlaying(false);
            return;
        }
        long pos = _posMs;
        _posMs += _stepMs;
        _suppressSeek = true;
        SeekSlider.Value = Math.Min(SeekSlider.Maximum, pos - _startMs);
        _suppressSeek = false;
        _ = RenderFrameAsync(pos);
    }

    private async Task RenderFrameAsync(long posMs)
    {
        if (_capture is null) return;
        if (!await _renderLock.WaitAsync(0)) return; // 上一帧未渲染完，丢弃本帧
        int seq = ++_renderSeq;
        try
        {
            // 解码 + 首帧人脸检测 + JPEG 编码放后台线程，避免卡 UI
            byte[]? jpeg = await Task.Run(() =>
            {
                try
                {
                    using var frame = new Mat();
                    _capture.Set(VideoCaptureProperties.PosMsec, posMs);
                    if (!_capture.Read(frame) || frame.Empty()) return null;

                    // 每一帧都检测并画框：片段起始处未必有脸，只在首帧画会几乎看不到框。
                    DrawFaces(frame);

                    Cv2.ImEncode(".jpg", frame, out byte[] bytes,
                        new[] { (int)ImwriteFlags.JpegQuality, 82 });
                    return bytes;
                }
                catch { return null; }
            });

            if (jpeg is null || seq != _renderSeq) return;

            using var stream = new InMemoryRandomAccessStream();
            var writer = new DataWriter(stream);
            writer.WriteBytes(jpeg);
            await writer.StoreAsync();
            writer.DetachStream();
            stream.Seek(0);

            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(stream);

            FrameImage.Source = bmp;
            TimeText.Text = $"{Fmt(posMs)} / {Fmt(_endMs + 1000)}";
        }
        catch
        {
            // 单帧解码/渲染失败不致命，跳帧继续
        }
        finally
        {
            _renderLock.Release();
        }
    }

    private void DrawFaces(Mat frame)
    {
        try
        {
            var faces = App.Model.Face.DetectAsync(frame).GetAwaiter().GetResult();
            float threshold = App.Model.Threshold;
            foreach (var f in faces)
            {
                // 有目标人物向量时只框匹配该人物的人脸，避免把满屋子人脸都标出来。
                if (_targetVector is not null && _targetVector.Length > 0)
                {
                    var emb = App.Model.Face.GetEmbeddingAsync(frame, f).GetAwaiter().GetResult();
                    if (FaceService.Cosine(emb, _targetVector) < threshold) continue;
                }
                Cv2.Rectangle(frame, UiHelper.ClampRect(f.ToRect(), frame.Width, frame.Height),
                    new Scalar(80, 200, 80), 3);
            }
        }
        catch { /* 检测失败只影响绿框，不影响播放 */ }
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_capture is null) return;
        bool toPlay = !_playing;
        if (toPlay && _posMs > _endMs) _posMs = _startMs; // 播完重播
        SetPlaying(toPlay);
        if (toPlay) _timer.Start();
        else _timer.Stop();
    }

    private void SetPlaying(bool playing)
    {
        _playing = playing;
        PlayIcon.Glyph = playing ? "" : ""; // Pause / Play
    }

    private void Shutdown()
    {
        _timer.Stop();
        _capture?.Dispose();
        _capture = null;
    }

    private static string Fmt(long ms) => TimeSpan.FromMilliseconds(Math.Max(0, ms)).ToString(@"mm\:ss");
}
