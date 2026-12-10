using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT;

namespace FaceDet;

public sealed partial class MainWindow : Window
{
    private MicaController? _mica;
    private SystemBackdropConfiguration? _backdropConfig;

    public MainWindow()
    {
        InitializeComponent();

        // 标题栏融入内容区 + Mica 背景
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        TryEnableMica();

        Activate();
        Nav.SelectedItem = Nav.MenuItems[0];
    }

    private void TryEnableMica()
    {
        try
        {
            if (!MicaController.IsSupported()) return;
            _mica = new MicaController();
            _backdropConfig = new SystemBackdropConfiguration { IsInputActive = true };
            _mica.AddSystemBackdropTarget(this.As<Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop>());
            _mica.SetSystemBackdropConfiguration(_backdropConfig);
            Activated += (s, e) =>
            {
                if (_backdropConfig is not null)
                    _backdropConfig.IsInputActive = e.WindowActivationState != WindowActivationState.Deactivated;
            };
        }
        catch
        {
            _mica = null;
            _backdropConfig = null;
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item)
            return;

        var pageType = item.Tag?.ToString() switch
        {
            "Person" => typeof(Pages.PersonLibraryPage),
            "Image" => typeof(Pages.ImageSearchPage),
            "Album" => typeof(Pages.AlbumSearchPage),
            "Video" => typeof(Pages.VideoSearchPage),
            "Settings" => typeof(Pages.SettingsPage),
            _ => null
        };

        if (pageType is not null)
            ContentFrame.Navigate(pageType);
    }
}
