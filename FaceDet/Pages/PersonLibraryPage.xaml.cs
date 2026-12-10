using FaceDet.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenCvSharp;
using Windows.Storage.Pickers;

namespace FaceDet.Pages;

public sealed partial class PersonLibraryPage : Page
{
    private List<CandidateVm> _candidates = new();

    public PersonLibraryPage()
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

    private void PersonsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PersonsList.SelectedItem is PersonVm person)
            NameBox.Text = person.Name;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => LoadPersons();

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".bmp" }) picker.FileTypeFilter.Add(ext);
            UiHelper.InitPicker(picker);

            var files = await picker.PickMultipleFilesAsync();
            if (files.Count == 0) return;

            StatusText.Text = "正在检测候选人脸…";
            await App.Model.Face.EnsureLoadedAsync();

            var list = new List<CandidateVm>();
            foreach (var file in files)
            {
                using var image = UiHelper.LoadMat(file.Path);
                if (image.Empty()) continue;

                var faces = await App.Model.Face.DetectAsync(image);
                foreach (var face in faces)
                {
                    var rect = UiHelper.ClampRect(face.ToRect(), image.Width, image.Height);
                    using var roi = new Mat(image, rect);
                    using var crop = new Mat();
                    Cv2.Resize(roi, crop, new Size(112, 112));

                    string cropPath = Path.Combine(App.Model.ThumbsDir, $"cand_{Guid.NewGuid():N}.png");
                    UiHelper.SaveMat(crop, cropPath);

                    var embedding = await App.Model.Face.GetEmbeddingAsync(image, face);
                    list.Add(new CandidateVm
                    {
                        ImagePath = file.Path,
                        CropPath = cropPath,
                        Embedding = embedding,
                        Label = Path.GetFileName(file.Path)
                    });
                }
            }

            _candidates = list;
            CandidatesGrid.ItemsSource = _candidates;
            EmptyHint.Visibility = _candidates.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = $"检测到 {_candidates.Count} 张候选人脸，请勾选后保存。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "导入失败：" + ex.Message;
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string name = NameBox.Text.Trim();
            if (name.Length == 0)
            {
                StatusText.Text = "请先填写人物姓名。";
                return;
            }

            var selected = _candidates.Where(c => c.IsSelected).ToList();
            if (selected.Count == 0)
            {
                StatusText.Text = "请至少勾选一张候选人脸。";
                return;
            }

            var existing = App.Model.Database.GetPersons().FirstOrDefault(p => p.Name == name);
            long personId = existing?.Id ?? App.Model.Database.AddPerson(name);
            foreach (var candidate in selected)
                App.Model.Database.AddEmbedding(personId, candidate.Embedding, candidate.CropPath);

            _candidates.Clear();
            CandidatesGrid.ItemsSource = null;
            EmptyHint.Visibility = Visibility.Visible;
            LoadPersons();
            await Task.CompletedTask;
            StatusText.Text = $"已保存 {selected.Count} 张人脸样本到「{name}」。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "保存失败：" + ex.Message;
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (PersonsList.SelectedItem is not PersonVm person)
        {
            StatusText.Text = "请先选中要删除的人物。";
            return;
        }

        App.Model.Database.DeletePerson(person.Id);
        LoadPersons();
        StatusText.Text = $"已删除「{person.Name}」及其所有样本。";
    }
}
