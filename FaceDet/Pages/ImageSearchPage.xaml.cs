using FaceDet.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenCvSharp;
using Windows.Storage.Pickers;

namespace FaceDet.Pages;

public sealed partial class ImageSearchPage : Page
{
    private string? _imagePath;
    private Mat? _image;
    private List<MatchResult> _matches = new();
    private string? _annotatedPath;

    public ImageSearchPage()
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

    private static Microsoft.UI.Xaml.Media.SolidColorBrush MakeBrush(string hex)
    {
        // #RRGGBB 手工解析，避免依赖 Windows.UI.ColorHelper
        var r = Convert.ToByte(hex.Substring(1, 2), 16);
        var g = Convert.ToByte(hex.Substring(3, 2), 16);
        var b = Convert.ToByte(hex.Substring(5, 2), 16);
        return new Microsoft.UI.Xaml.Media.SolidColorBrush(
            Microsoft.UI.ColorHelper.FromArgb(255, r, g, b));
    }

    private async void Pick_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".bmp" }) picker.FileTypeFilter.Add(ext);
            UiHelper.InitPicker(picker);

            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            _image?.Dispose();
            _image = UiHelper.LoadMat(file.Path);
            _imagePath = file.Path;
            _annotatedPath = null;
            _matches.Clear();
            MatchesList.ItemsSource = null;
            PreviewImage.Source = UiHelper.ImageFromFile(file.Path);
            PreviewHint.Visibility = Visibility.Collapsed;
            StatusText.Text = $"已载入：{Path.GetFileName(file.Path)}";
        }
        catch (Exception ex)
        {
            StatusText.Text = "载入失败：" + ex.Message;
        }
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_image is null || _image.Empty())
        {
            StatusText.Text = "请先选择图片。";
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
            StatusText.Text = "正在识别…";

            var persons = App.Model.Database.GetPersons().Where(p => selectedIds.Contains(p.Id)).ToList();
            _matches = await App.Model.Search.MatchAsync(_image, persons, App.Model.Threshold);

            _annotatedPath = Path.Combine(App.Model.ExportsDir, $"image_{Guid.NewGuid():N}.png");
            App.Model.Search.SaveAnnotated(_image, _matches, _annotatedPath);
            PreviewImage.Source = UiHelper.ImageFromFile(_annotatedPath);

            MatchesList.ItemsSource = _matches.Select((m, i) => new MatchVm
            {
                PersonName = m.Person.Name,
                Score = m.Score,
                X = m.Box.X1,
                Y = m.Box.Y1,
                Width = m.Box.X2 - m.Box.X1,
                Height = m.Box.Y2 - m.Box.Y1,
                ColorHex = new[] { "#E63946", "#28A05A", "#326EDC", "#DC9628", "#9650D2", "#1EB4BE" }[i % 6],
                Brush = MakeBrush(new[] { "#E63946", "#28A05A", "#326EDC", "#DC9628", "#9650D2", "#1EB4BE" }[i % 6])
            }).ToList();

            foreach (var match in _matches)
                await App.Model.Search.SaveScanResultAsync("image", _imagePath!, match);

            StatusText.Text = _matches.Count == 0
                ? "未找到选中人物。"
                : $"找到 {_matches.Count} 处命中，结果已标注。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "识别失败：" + ex.Message;
        }
        finally
        {
            RunButton.IsEnabled = true;
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_annotatedPath is null || !File.Exists(_annotatedPath))
        {
            StatusText.Text = "还没有可导出的标注图。";
            return;
        }
        StatusText.Text = "标注图已保存到：" + _annotatedPath;
    }
}
