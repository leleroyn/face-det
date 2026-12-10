using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenCvSharp;
using WinRT.Interop;

namespace FaceDet.Services;

public static class UiHelper
{
    public static void InitPicker(object picker)
    {
        if (App.MainWindow is null) return;
        var hwnd = WindowNative.GetWindowHandle(App.MainWindow);
        InitializeWithWindow.Initialize(picker, hwnd);
    }

    public static BitmapImage ImageFromFile(string path) => new(new Uri(path));

    public static Mat LoadMat(string path) => Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);

    public static void SaveMat(Mat mat, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Cv2.ImEncode(".png", mat, out var bytes);
        File.WriteAllBytes(path, bytes);
    }

    public static OpenCvSharp.Rect ClampRect(OpenCvSharp.Rect rect, int width, int height)
    {
        int x = Math.Clamp(rect.X, 0, Math.Max(0, width - 1));
        int y = Math.Clamp(rect.Y, 0, Math.Max(0, height - 1));
        int w = Math.Clamp(rect.Width, 1, width - x);
        int h = Math.Clamp(rect.Height, 1, height - y);
        return new Rect(x, y, w, h);
    }
}
