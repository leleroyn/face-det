using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Dispatching;
using Windows.Storage;
using Windows.System;
using FaceDet.Services;

namespace FaceDet.Pages;

public sealed partial class SettingsPage : Page
{
    // 页面初始化期间滑块会被强制成 Minimum 并触发 ValueChanged，
    // 若此时回写会把已存阈值刷成最小值，必须用该标志抑制。
    private bool _loaded;
    private bool _downloading;

    public SettingsPage()
    {
        InitializeComponent();

        DataDirText.Text = App.Model.DataDir;
        ModelsDirText.Text = App.Model.ModelsDir;

        // 先抑制回写，再用真实值同步滑块与文本
        ThresholdSlider.Value = App.Model.Threshold;
        ThresholdText.Text = App.Model.Threshold.ToString("0.00");
        _loaded = true;

        RefreshModelStatus();

        ProviderText.Text = App.Model.Face.Loaded
            ? $"{App.Model.Face.ActiveProvider}（已加载）"
            : $"将在首次识别时自适应选择，当前默认 {App.Model.Face.ActiveProvider}";
    }

    private void RefreshModelStatus()
    {
        bool ready = ModelService.IsReady(App.Model.ModelsDir);
        ModelStatusText.Text = ready ? "就绪（检测模型 + 识别模型）" : "缺失，点击下方按钮下载";
        ModelInfoBar.IsOpen = !ready;
        DownloadModelButton.IsEnabled = !ready && !_downloading;
        DownloadModelButton.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void DownloadModel_Click(object sender, RoutedEventArgs e)
    {
        if (_downloading) return;
        _downloading = true;
        DownloadModelButton.IsEnabled = false;
        DownloadProgress.Visibility = Visibility.Visible;
        DownloadProgress.IsIndeterminate = true;
        DownloadStatusText.Text = "正在下载模型（约 24MB）…";

        // 下载流回调来自后台线程，用 DispatcherQueue 把进度切回 UI 线程
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            if (p.Total > 0)
            {
                DownloadProgress.IsIndeterminate = false;
                DownloadProgress.Maximum = p.Total;
                DownloadProgress.Value = p.Done;
                DownloadStatusText.Text = $"下载中 {p.Done / 1048576.0:0.0} MB / {p.Total / 1048576.0:0.0} MB";
            }
            else
            {
                DownloadProgress.IsIndeterminate = true;
                DownloadStatusText.Text = "正在校验并安装模型…";
            }
        });

        try
        {
            await Task.Run(() => ModelService.DownloadAsync(App.Model.ModelsDir, progress));
            DownloadStatusText.Text = "模型下载完成，可直接使用。";
            RefreshModelStatus();
        }
        catch (Exception ex)
        {
            DownloadStatusText.Text = $"下载失败：{ex.Message}（请检查网络后重试）";
            DownloadModelButton.IsEnabled = true;
        }
        finally
        {
            _downloading = false;
            DownloadProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void Threshold_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_loaded) return; // 初始化阶段的强制赋值不回写，避免把阈值刷成最小值
        float value = (float)e.NewValue;
        ThresholdText.Text = value.ToString("0.00");
        App.Model.SetThreshold(value);
    }

    private async void OpenData_Click(object sender, RoutedEventArgs e)
    {
        var folder = await StorageFolder.GetFolderFromPathAsync(App.Model.DataDir);
        await Launcher.LaunchFolderAsync(folder);
    }
}
