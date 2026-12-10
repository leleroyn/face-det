using System.ComponentModel;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FaceDet;

public sealed class PersonVm : INotifyPropertyChanged
{
    private bool _isSelected;

    public long Id { get; init; }
    public string Name { get; init; } = "";
    public int SampleCount { get; init; }

    public string? AvatarPath { get; init; }

    // 模板内禁用 Image 元素（net472 XamlCompiler 编译含 Image 的模板会崩溃），
    // 头像用 Border.Background = ImageBrush，运行期 Binding。无头像返回 null。
    // 关键：Brush 必须缓存为单一实例，且 BitmapImage 限制解码尺寸。
    // 每次绑定求值都 new BitmapImage 同步全分辨率解码会在 ListView 排列时
    // 抛 COMException(0x80004005)（ArrangeOverride 崩溃）。
    private Brush? _avatarBrush;
    public Brush? AvatarBrush => _avatarBrush ??= ThumbFactory.MakeBrush(AvatarPath, 64);

    public Visibility InitialVisibility => AvatarBrush is null ? Visibility.Visible : Visibility.Collapsed;

    public string Initial => Name.Length > 0 ? Name[..1] : "?";

    public string Subtitle => SampleCount > 0 ? $"{SampleCount} 个样本" : "无样本";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class CandidateVm
{
    public required string ImagePath { get; init; }
    public required string CropPath { get; init; }
    public required float[] Embedding { get; init; }
    public string Label { get; init; } = "人脸";
    public bool IsSelected { get; set; }

    private Brush? _previewBrush;
    public Brush PreviewBrush => _previewBrush ??= ThumbFactory.MakeBrush(CropPath, 320)!;
}

public sealed class MatchVm
{
    public required string PersonName { get; init; }
    public float Score { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public required string ColorHex { get; init; }

    public SolidColorBrush Brush { get; init; } = new(Microsoft.UI.Colors.DodgerBlue);

    public string ScoreText => Score.ToString("0.00");
}

public sealed class AlbumResultVm
{
    public required string AnnotatedPath { get; init; }
    public required string Path { get; init; }
    public required string Names { get; init; }
    public string FileName => System.IO.Path.GetFileName(Path);

    private Brush? _previewBrush;
    public Brush PreviewBrush => _previewBrush ??= ThumbFactory.MakeBrush(AnnotatedPath, 360)!;
}

public sealed class SegmentVm
{
    public required string TimeRange { get; init; }
    public required string Persons { get; init; }
    public string? ThumbnailPath { get; init; }

    // 该片段匹配到的人物 Id，供播放器只框目标人物
    public long PersonId { get; init; }

    // 目标人物特征向量，播放器逐帧只对匹配该向量的人脸画框
    public float[]? TargetVector { get; init; }

    // 相似度（片段内命中帧的最高分）与命中帧数
    public float BestScore { get; init; }
    public int HitFrames { get; init; }

    // 点击片段打开视频并定位到起点用
    public string VideoPath { get; init; } = "";
    public long StartMs { get; init; }
    public long EndMs { get; init; }

    public string? FaceCropPath { get; init; }

    public string ScoreText => BestScore > 0 ? $"相似度 {BestScore:0.00}" : "";
    public string FramesText => $"命中 {HitFrames} 帧";

    // 优先用人脸裁剪图，缺失时回落整帧缩略图。缓存为单实例，避免反复解码崩溃。
    private Brush? _thumbBrush;
    public Brush? ThumbBrush
    {
        get
        {
            if (_thumbBrush is not null) return _thumbBrush;
            string? p = !string.IsNullOrEmpty(FaceCropPath) && File.Exists(FaceCropPath)
                ? FaceCropPath
                : (ThumbnailPath is not null && File.Exists(ThumbnailPath) ? ThumbnailPath : null);
            return _thumbBrush = ThumbFactory.MakeBrush(p, 200);
        }
    }
}

/// <summary>
/// 缩略图 Brush 工厂：统一限制解码尺寸并缓存，避免 ListView 反复求值时
/// 同步解码大图触发 WinUI 布局期 COMException 崩溃。
/// </summary>
internal static class ThumbFactory
{
    public static Brush? MakeBrush(string? path, int decodeWidth)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        var bmp = new BitmapImage { DecodePixelWidth = decodeWidth };
        bmp.UriSource = new Uri(path!);
        return new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
    }
}
