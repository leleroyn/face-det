using System.Globalization;
using FaceDet.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace FaceDet.Pages;

public sealed partial class AlbumSearchPage : Page
{
    private string? _folder;
    private readonly List<AlbumResultVm> _results = new();

    public AlbumSearchPage()
    {
        InitializeComponent();
        LoadPersons();
        ResultsGrid.ItemsSource = _results;
    }

    private void LoadPersons()
    {
        var list = App.Model.Database.GetPersons()
            .Select(p => new PersonVm { Id = p.Id, Name = p.Name, SampleCount = p.SampleCount, AvatarPath = p.AvatarPath })
            .ToList();
        PersonsList.ItemsSource = list;
    }

    private async void ResultsGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not AlbumResultVm vm) return;
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(vm.Path);
            await Windows.System.Launcher.LaunchFileAsync(file);
        }
        catch (Exception ex)
        {
            StatusText.Text = "打开文件失败：" + ex.Message;
        }
    }

    private async void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeFilter.Add("*");
            UiHelper.InitPicker(picker);

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;

            _folder = folder.Path;
            FolderText.Text = _folder;
            StatusText.Text = "目录已选择。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "选择目录失败：" + ex.Message;
        }
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_folder is null)
        {
            StatusText.Text = "请先选择相册目录。";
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

            var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".bmp" };
            var files = Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories)
                .Where(f => extensions.Contains(Path.GetExtension(f)))
                .ToList();

            var persons = App.Model.Database.GetPersons().Where(p => selectedIds.Contains(p.Id)).ToList();
            _results.Clear();
            ResultsGrid.ItemsSource = null;
            EmptyHint.Visibility = Visibility.Visible;

            int scanned = 0, hits = 0;
            Progress.Maximum = Math.Max(1, files.Count);
            Progress.Value = 0;

            foreach (var file in files)
            {
                StatusText.Text = $"正在扫描 {scanned + 1}/{files.Count}：{Path.GetFileName(file)}";
                using var image = UiHelper.LoadMat(file);
                if (!image.Empty())
                {
                    var matches = await App.Model.Search.MatchAsync(image, persons, App.Model.Threshold);
                    if (matches.Count > 0)
                    {
                        string annotated = Path.Combine(App.Model.ExportsDir, $"album_{Guid.NewGuid():N}.png");
                        App.Model.Search.SaveAnnotated(image, matches, annotated);

                        _results.Add(new AlbumResultVm
                        {
                            AnnotatedPath = annotated,
                            Path = file,
                            Names = string.Join("、", matches.Select(m => $"{m.Person.Name}({m.Score:0.00})"))
                        });

                        foreach (var match in matches)
                            await App.Model.Search.SaveScanResultAsync("album", file, match, 0, annotated);
                        hits++;
                    }
                }

                Progress.Value = ++scanned;
                await Task.Yield();
            }

            ResultsGrid.ItemsSource = _results;
            EmptyHint.Visibility = _results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = $"扫描完成：共 {files.Count} 张，命中 {hits} 张。";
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
}
