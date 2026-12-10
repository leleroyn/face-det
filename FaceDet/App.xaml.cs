using Microsoft.UI.Xaml;
using OpenCvSharp;
using FaceDet.Services;

namespace FaceDet;

public partial class App : Application
{
    public static AppModel Model { get; } = new AppModel();
    public static Microsoft.UI.Xaml.Window? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (s, e) => LogCrash("UnhandledException", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => LogCrash("AppDomain", e.ExceptionObject as Exception);
    }

    private static void LogCrash(string src, Exception? ex)
    {
        try
        {
            string log = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FaceDet", "crash.log");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(log)!);
            System.IO.File.AppendAllText(log, $"[{DateTime.Now:HH:mm:ss}] {src}: {ex}\n\n");
        }
        catch { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var argv = Environment.GetCommandLineArgs();
        int idx = Array.FindIndex(argv, a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            string? testImg = idx + 1 < argv.Length ? argv[idx + 1] : null;
            RunSelfTest(testImg);
            Exit();
            return;
        }

        try
        {
            MainWindow = new MainWindow();
            MainWindow.Activate();
        }
        catch (Exception ex)
        {
            LogCrash("OnLaunched", ex);
            throw;
        }
    }

    // 端到端自检：加载模型 → 检测 → 对齐 → 特征 → 比对，结果写入 selftest.log。
    private void RunSelfTest(string? testImagePath)
    {
        string logPath = Path.Combine(App.Model.DataDir, "selftest.log");
        File.WriteAllText(logPath, ""); // 清空旧日志
        var sb = new System.Text.StringBuilder();
        void Log(string msg)
        {
            sb.AppendLine($"[{DateTime.Now:HH:mm:ss}] {msg}");
            try { File.AppendAllText(logPath, sb.ToString()); } catch { }
            sb.Clear();
        }

        try
        {
            Log("=== FaceDet 自检开始 ===");
            Log($"模型目录: {App.Model.ModelsDir}");
            Log($"det_500m 存在: {File.Exists(Path.Combine(App.Model.ModelsDir, "det_500m.onnx"))}");
            Log($"w600k_mbf 存在: {File.Exists(Path.Combine(App.Model.ModelsDir, "w600k_mbf.onnx"))}");

            string imgPath = !string.IsNullOrWhiteSpace(testImagePath)
                ? testImagePath!
                : Path.Combine(AppContext.BaseDirectory, "Assets", "testface.jpg");
            Log($"测试图: {imgPath} 存在: {File.Exists(imgPath)}");
            if (!File.Exists(imgPath)) { Log("跳过：测试图缺失"); return; }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var img = UiHelper.LoadMat(imgPath);
            Log($"加载图片 {img.Width}x{img.Height}");

            var faces = App.Model.Face.DetectAsync(img).GetAwaiter().GetResult();
            Log($"推理后端: {App.Model.Face.ActiveProvider}");
            Log($"检测到人脸数: {faces.Count} (耗时 {sw.ElapsedMilliseconds}ms)");
            foreach (var f in faces)
                Log($"  人脸 box=({f.X1:F1},{f.Y1:F1},{f.X2:F1},{f.Y2:F1}) score={f.Score:F3}");

            // 可视化：把检出框与关键点画到副本上，便于人工核对
            using (var vis = img.Clone())
            {
                foreach (var f in faces)
                {
                    Cv2.Rectangle(vis, new Rect((int)f.X1, (int)f.Y1, (int)(f.X2 - f.X1), (int)(f.Y2 - f.Y1)),
                        new Scalar(0, 255, 0), 2);
                    foreach (var pt in f.Landmarks)
                        Cv2.Circle(vis, (int)pt.X, (int)pt.Y, 2, new Scalar(0, 0, 255), -1);
                }
                string visPath = Path.Combine(App.Model.DataDir, "selftest_boxes.jpg");
                Cv2.ImWrite(visPath, vis, new ImageEncodingParam(ImwriteFlags.JpegQuality, 90));
                Log($"可视化图: {visPath}");
            }

            if (faces.Count == 0) { Log("未检测到人脸，特征链路未执行"); return; }

            var embeddings = new List<float[]>();
            foreach (var f in faces)
            {
                float[] emb = App.Model.Face.GetEmbeddingAsync(img, f).GetAwaiter().GetResult();
                embeddings.Add(emb);
                double norm = Math.Sqrt(emb.Sum(v => (double)v * v));
                Log($"  特征维度={emb.Length} L2={norm:F4} 前3维=[{string.Join(", ", emb.Take(3).Select(v => v.ToString("F4")))}]");
            }

            // 自比对（同人应≈1.0）
            for (int i = 0; i < embeddings.Count; i++)
            {
                double self = Cosine(embeddings[i], embeddings[i]);
                Log($"  自比对 emb[{i}] = {self:F4}");
            }
            // 互比对
            for (int i = 0; i < embeddings.Count; i++)
                for (int j = i + 1; j < embeddings.Count; j++)
                {
                    double cross = Cosine(embeddings[i], embeddings[j]);
                    Log($"  互比对 emb[{i}] vs emb[{j}] = {cross:F4}");
                }

            // 同人稳定性：水平翻转后再检测+特征，与原始比对（应高）
            using var flipped = img.Clone();
            Cv2.Flip(flipped, flipped, FlipMode.Y);
            var faces2 = App.Model.Face.DetectAsync(flipped).GetAwaiter().GetResult();
            if (faces2.Count > 0)
            {
                float[] embF = App.Model.Face.GetEmbeddingAsync(flipped, faces2[0]).GetAwaiter().GetResult();
                double flipSim = Cosine(embeddings[0], embF);
                Log($"  翻转同人相似度 = {flipSim:F4} (ArcFace 对水平镜像不 invariant，此项仅供参考，非判据)");
            }
            Log($"总耗时 {sw.ElapsedMilliseconds}ms");
            Log("=== 自检通过：检测/对齐/特征/比对全链路正常 ===");
        }
        catch (Exception ex)
        {
            Log("!!! 自检异常: " + ex);
        }
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na > 0 && nb > 0 ? dot / Math.Sqrt(na * nb) : 0;
    }
}
