using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Storage;
using Windows.System;

namespace FaceDet.Pages;

public sealed partial class SettingsPage : Page
{
    // 页面初始化期间滑块会被强制成 Minimum 并触发 ValueChanged，
    // 若此时回写会把已存阈值刷成最小值，必须用该标志抑制。
    private bool _loaded;

    public SettingsPage()
    {
        InitializeComponent();

        DataDirText.Text = App.Model.DataDir;
        ModelsDirText.Text = App.Model.ModelsDir;

        // 先抑制回写，再用真实值同步滑块与文本
        ThresholdSlider.Value = App.Model.Threshold;
        ThresholdText.Text = App.Model.Threshold.ToString("0.00");
        _loaded = true;

        bool det = File.Exists(Path.Combine(App.Model.ModelsDir, "det_500m.onnx"));
        bool rec = File.Exists(Path.Combine(App.Model.ModelsDir, "w600k_mbf.onnx"));
        bool ready = det && rec;
        ModelStatusText.Text = ready ? "就绪（检测模型 + 识别模型）" : "缺失，请先运行模型准备脚本";
        ModelInfoBar.IsOpen = !ready;

        ProviderText.Text = App.Model.Face.Loaded
            ? $"{App.Model.Face.ActiveProvider}（已加载）"
            : $"将在首次识别时自适应选择，当前默认 {App.Model.Face.ActiveProvider}";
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
