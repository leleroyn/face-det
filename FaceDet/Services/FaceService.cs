using System.Numerics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace FaceDet.Services;

public sealed class FaceService
{
    private static readonly int[] Strides = { 8, 16, 32 };
    private static readonly Point2f[] ArcFaceReference =
    {
        new(38.2946f, 51.6963f),
        new(73.5318f, 51.5014f),
        new(56.0252f, 71.7366f),
        new(41.5493f, 92.3655f),
        new(70.7299f, 92.2041f)
    };

    private readonly string _modelsDir;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _loaded;

    private InferenceSession? _detSession;
    private InferenceSession? _recSession;
    private string _detInputName = "";
    private string _recInputName = "";
    private string _recOutputName = "";
    private List<string> _detOutputNames = new();
    private int _detH = 640;
    private int _detW = 640;
    private int _recH = 112;
    private int _recW = 112;
    private int _fmc = 3;
    private int _numAnchors = 2;

    /// <summary>本次实际使用的执行后端："DML(GPU)" 或 "CPU"。</summary>
    public string ActiveProvider { get; private set; } = "CPU";

    /// <summary>模型是否已加载。</summary>
    public bool Loaded => _loaded;

    private Dictionary<string, long[]> _detOutputShapes = new();
    public string InputShapeInfo { get; private set; } = "";

    /// <summary>检测模型各输出的张量形状（运行时捕获），供诊断布局用。</summary>
    public string DescribeDetOutputs() => string.Join("; ",
        _detOutputNames.Select(n => $"{n}[{string.Join("x", _detOutputShapes.GetValueOrDefault(n, Array.Empty<long>()))}]"));

    public FaceService(string modelsDir)
    {
        _modelsDir = modelsDir;
    }

    public async Task EnsureLoadedAsync()
    {
        if (_loaded) return;
        await _gate.WaitAsync();
        try
        {
            if (_loaded) return;
            LoadModels();
            _loaded = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    // 自适应后端：优先尝试 DirectML(GPU)，失败则用纯 CPU。设 FORCE_CPU=1 可强制 CPU。
    private InferenceSession CreateSession(string modelPath)
    {
        bool forceCpu = Environment.GetEnvironmentVariable("FORCE_CPU") == "1";
        if (!forceCpu)
        {
            try
            {
                var optsGpu = new SessionOptions();
                optsGpu.AppendExecutionProvider_DML(0);
                var s = new InferenceSession(modelPath, optsGpu);
                ActiveProvider = "DML(GPU)";
                return s;
            }
            catch
            {
                // 落 CPU
            }
        }
        var optsCpu = new SessionOptions();
        optsCpu.AppendExecutionProvider_CPU(0);
        var s2 = new InferenceSession(modelPath, optsCpu);
        ActiveProvider = "CPU";
        return s2;
    }

    private void LoadModels()
    {
        string detPath = Path.Combine(_modelsDir, "det_500m.onnx");
        string recPath = Path.Combine(_modelsDir, "w600k_mbf.onnx");

        if (!File.Exists(detPath) || !File.Exists(recPath))
            throw new InvalidOperationException(
                $"未找到模型文件：{detPath} 或 {recPath}。请先运行 scripts/prepare-models.ps1。");

        var detModel = CreateSession(detPath);
        var recModel = CreateSession(recPath);

        _detInputName = detModel.InputMetadata.Keys.First();
        _recInputName = recModel.InputMetadata.Keys.First();
        _recOutputName = recModel.OutputMetadata.Keys.First();
        // 按输出张量形状确定性归类：score=[anchors,1]、bbox=[anchors,4]、kps=[anchors,10]，
        // 每类按 anchors 从大到小对应 stride 8/16/32。重排为 [s8,s16,s32,b8,b16,b32,k8,k16,k32]。
        _detOutputNames = OrderOutputsByShape(detModel.OutputMetadata);

        // det_500m 支持动态输入，检测统一用 640×640；w600k_mbf 固定 112×112。
        _detH = 640;
        _detW = 640;
        _recH = 112;
        _recW = 112;

        int n = _detOutputNames.Count;
        if (n == 6 || n == 9)
        {
            _fmc = n / 3;
            _numAnchors = 2;
        }
        else if (n == 10 || n == 15)
        {
            _fmc = n / 5;
            _numAnchors = 1;
        }
        else
        {
            throw new InvalidOperationException($"不支持的检测模型输出数量：{n}，期望 6/9/10/15。");
        }

        if (n != 9)
            throw new InvalidOperationException("当前实现需要带关键点的检测模型（9 输出），请使用 buffalo_sc 的 det_500m.onnx。");

        _detSession = detModel;
        _recSession = recModel;
    }

    // 按输出张量形状归类重排为 [s8,s16,s32,b8,b16,b32,k8,k16,k32]：
    // score=[anchors,1] bbox=[anchors,4] kps=[anchors,10]，同类按 anchors 降序对应 stride 8/16/32。
    private static List<string> OrderOutputsByShape(IReadOnlyDictionary<string, NodeMetadata> meta)
    {
        var scores = new List<(string name, long anchors)>();
        var bboxes = new List<(string name, long anchors)>();
        var kpss = new List<(string name, long anchors)>();
        foreach (var (name, md) in meta)
        {
            var d = md.Dimensions;
            if (d == null || d.Length < 2) continue;
            long ch = d[d.Length - 1];
            long anchors = d[d.Length - 2];
            if (ch == 1) scores.Add((name, anchors));
            else if (ch == 4) bboxes.Add((name, anchors));
            else if (ch == 10) kpss.Add((name, anchors));
        }
        if (scores.Count < 3 || bboxes.Count < 3 || kpss.Count < 3)
            throw new InvalidOperationException("检测模型输出形状不符合 SCRFD（[anchors,1/4/10]）预期。");
        // stride 8 的 anchors 最多(12800)，对应 Strides[]={8,16,32} 的第一项 → 按 anchors 降序。
        return scores.OrderByDescending(x => x.anchors).Select(x => x.name)
            .Concat(bboxes.OrderByDescending(x => x.anchors).Select(x => x.name))
            .Concat(kpss.OrderByDescending(x => x.anchors).Select(x => x.name))
            .ToList();
    }

    public async Task<List<FaceBox>> DetectAsync(Mat image, CancellationToken ct = default)
    {
        await EnsureLoadedAsync();
        ct.ThrowIfCancellationRequested();

        // 官方 SCRFD 用 blobFromImage 直接拉伸到输入尺寸（不做等比 padding）。
        // 黑色 padding 区会产生极值像素，实测会诱发大量贴边误检，故改为拉伸缩放。
        using var resized = new Mat();
        Cv2.Resize(image, resized, new Size(_detW, _detH));

        using var rgb = new Mat();
        Cv2.CvtColor(resized, rgb, ColorConversionCodes.BGR2RGB);
        using var fmat = new Mat();
        rgb.ConvertTo(fmat, MatType.CV_32FC3, 1.0 / 128.0, -127.5 / 128.0);

        var tensor = ToNchwTensor(fmat, _detH, _detW);
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_detInputName, tensor) };

        using var results = _detSession!.Run(inputs);
        var outputs = new List<float[]>(_detOutputNames.Count);
        var shapes = new List<int[]>(_detOutputNames.Count);
        foreach (var name in _detOutputNames)
        {
            var t = results.First(v => v.Name == name).AsTensor<float>();
            shapes.Add(t.Dimensions.ToArray());
            outputs.Add(t.ToArray());
        }
        _detOutputShapes = _detOutputNames
            .Zip(shapes, (n, s) => (n, s))
            .ToDictionary(x => x.n, x => x.s.Select(v => (long)v).ToArray());
        InputShapeInfo = $"{_detInputName}[{string.Join("x", tensor.Dimensions.ToArray())}]";

        float scaleX = _detW / (float)image.Width;
        float scaleY = _detH / (float)image.Height;
        return DecodeDetections(outputs, shapes, _detH, _detW, scaleX, scaleY, 0.5f, 0.4f, 50);
    }

    private List<FaceBox> DecodeDetections(IReadOnlyList<float[]> outputs, IReadOnlyList<int[]> shapes,
        int inputH, int inputW, float scaleX, float scaleY, float threshold, float nmsThreshold, int maxNum)
    {
        // SCRFD 输出（层级分组顺序）：scores[idx] [anchors,1]、bbox [anchors,4] (l,t,r,b)、kps [anchors,10]。
        // 展平顺序与官方 permute(0,2,3,1) 一致：cell-major，index = (y*W + x)*num_anchors + a，
        // 每个 anchor 中心 = (x, y)*stride。
        // score 探测只看 3 个 score 张量（bbox/kps 值域可 >1，不可混入探测）。
        bool scoresAreLogits = outputs.Take(Strides.Length)
            .SelectMany(s => s)
            .Any(v => v < -1e-4f || v > 1f + 1e-4f);

        var allScores = new List<float>();
        var allBoxes = new List<float[]>();
        var allKps = new List<float[]>();

        for (int idx = 0; idx < Strides.Length; idx++)
        {
            int stride = Strides[idx];
            var scores = outputs[idx];
            var bboxPred = outputs[idx + _fmc];
            var kpsPred = outputs[idx + _fmc * 2];

            int h = inputH / stride;
            int w = inputW / stride;
            int spatial = h * w;

            // 官方 flatten 顺序：cell-major，anchor 在内层。score/bbox/kps 同序对齐。
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            for (int a = 0; a < _numAnchors; a++)
            {
                int i = (y * w + x) * _numAnchors + a;
                if (i >= scores.Length) break;

                float score = scoresAreLogits
                    ? 1f / (1f + (float)Math.Exp(-scores[i]))
                    : scores[i];
                if (score < threshold) continue;

                int bo = i * 4;
                int ko = i * 10;
                if (bo + 3 >= bboxPred.Length || ko + 9 >= kpsPred.Length) continue;

                float cx = x * stride;
                float cy = y * stride;

                float x1 = Math.Clamp(cx - bboxPred[bo + 0] * stride, 0, inputW - 1);
                float y1 = Math.Clamp(cy - bboxPred[bo + 1] * stride, 0, inputH - 1);
                float x2 = Math.Clamp(cx + bboxPred[bo + 2] * stride, 0, inputW - 1);
                float y2 = Math.Clamp(cy + bboxPred[bo + 3] * stride, 0, inputH - 1);
                if (x2 <= x1 || y2 <= y1) continue;

                var landmarks = new Point2f[5];
                for (int j = 0; j < 5; j++)
                {
                    landmarks[j] = new Point2f(
                        cx + kpsPred[ko + j * 2] * stride,
                        cy + kpsPred[ko + j * 2 + 1] * stride);
                }

                allScores.Add(score);
                allBoxes.Add(new[] { x1, y1, x2, y2 });
                allKps.Add(new[]
                {
                    landmarks[0].X, landmarks[0].Y, landmarks[1].X, landmarks[1].Y,
                    landmarks[2].X, landmarks[2].Y, landmarks[3].X, landmarks[3].Y,
                    landmarks[4].X, landmarks[4].Y
                });
            }
        }

        if (allScores.Count == 0) return new List<FaceBox>();

        var order = Enumerable.Range(0, allScores.Count)
            .OrderByDescending(i => allScores[i]).ToArray();
        var keep = Nms(allBoxes, order, nmsThreshold);

        var result = new List<FaceBox>();
        foreach (int i in keep.Take(maxNum))
        {
            var b = allBoxes[i];
            var k = allKps[i];
            var landmarks = new Point2f[5];
            for (int j = 0; j < 5; j++)
                landmarks[j] = new Point2f(k[j * 2] / scaleX, k[j * 2 + 1] / scaleY);

            result.Add(new FaceBox
            {
                X1 = b[0] / scaleX,
                Y1 = b[1] / scaleY,
                X2 = b[2] / scaleX,
                Y2 = b[3] / scaleY,
                Score = allScores[i],
                Landmarks = landmarks
            });
        }

        return result;
    }

    private static List<int> Nms(IReadOnlyList<float[]> boxes, int[] order, float threshold)
    {
        var keep = new List<int>();
        var areas = boxes.Select(b => Math.Max(0f, b[2] - b[0]) * Math.Max(0f, b[3] - b[1])).ToArray();
        var active = order.ToList();

        while (active.Count > 0)
        {
            int i = active[0];
            keep.Add(i);
            var next = new List<int>();
            foreach (int j in active.Skip(1))
            {
                float xx1 = Math.Max(boxes[i][0], boxes[j][0]);
                float yy1 = Math.Max(boxes[i][1], boxes[j][1]);
                float xx2 = Math.Min(boxes[i][2], boxes[j][2]);
                float yy2 = Math.Min(boxes[i][3], boxes[j][3]);
                float inter = Math.Max(0, xx2 - xx1) * Math.Max(0, yy2 - yy1);
                float union = areas[i] + areas[j] - inter;
                float overlap = union > 0 ? inter / union : 0;
                if (overlap <= threshold) next.Add(j);
            }
            active = next;
        }

        return keep;
    }

    public async Task<float[]> GetEmbeddingAsync(Mat image, FaceBox box, CancellationToken ct = default)
    {
        await EnsureLoadedAsync();
        ct.ThrowIfCancellationRequested();

        var src = box.Landmarks;
        var target = ChooseTarget(src);
        using var affine = EstimateSimilarity(src, target);

        using var aligned = new Mat();
        Cv2.WarpAffine(image, aligned, affine, new Size(_recW, _recH),
            InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));

        using var rgb = new Mat();
        Cv2.CvtColor(aligned, rgb, ColorConversionCodes.BGR2RGB);
        using var fmat = new Mat();
        rgb.ConvertTo(fmat, MatType.CV_32FC3, 1.0 / 128.0, -127.5 / 128.0);

        var tensor = ToNchwTensor(fmat, _recH, _recW);
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_recInputName, tensor) };

        using var results = _recSession!.Run(inputs);
        var vector = results.First(v => v.Name == _recOutputName).AsEnumerable<float>().ToArray();

        return DatabaseService.Normalize(vector);
    }

    private static Point2f[] ChooseTarget(Point2f[] src)
    {
        var candidates = new[]
        {
            ArcFaceReference,
            ArcFaceReference.Select(p => new Point2f(111 - p.X, p.Y)).ToArray(),
            ArcFaceReference.Select(p => new Point2f(p.X, 111 - p.Y)).ToArray()
        };

        Point2f[] best = ArcFaceReference;
        double bestError = double.MaxValue;
        foreach (var candidate in candidates)
        {
            using var m = EstimateSimilarity(src, candidate);
            double error = 0;
            for (int i = 0; i < src.Length; i++)
            {
                double x = m.At<double>(0, 0) * src[i].X + m.At<double>(0, 1) * src[i].Y + m.At<double>(0, 2);
                double y = m.At<double>(1, 0) * src[i].X + m.At<double>(1, 1) * src[i].Y + m.At<double>(1, 2);
                double dx = x - candidate[i].X;
                double dy = y - candidate[i].Y;
                error += dx * dx + dy * dy;
            }
            if (error < bestError)
            {
                bestError = error;
                best = candidate;
            }
        }
        return best;
    }

    private static Mat EstimateSimilarity(Point2f[] src, Point2f[] dst)
    {
        double sx = src.Average(p => p.X), sy = src.Average(p => p.Y);
        double dx = dst.Average(p => p.X), dy = dst.Average(p => p.Y);

        Complex numerator = Complex.Zero;
        double denominator = 0;
        for (int i = 0; i < src.Length; i++)
        {
            var zs = new Complex(src[i].X - sx, src[i].Y - sy);
            var zd = new Complex(dst[i].X - dx, dst[i].Y - dy);
            numerator += Complex.Conjugate(zs) * zd;
            denominator += zs.Magnitude * zs.Magnitude;
        }

        Complex a = denominator > 1e-12 ? numerator / denominator : new Complex(1, 0);
        Complex b = new Complex(dx, dy) - a * new Complex(sx, sy);

        var m = new Mat(2, 3, MatType.CV_64F);
        m.At<double>(0, 0) = a.Real;
        m.At<double>(0, 1) = -a.Imaginary;
        m.At<double>(0, 2) = b.Real;
        m.At<double>(1, 0) = a.Imaginary;
        m.At<double>(1, 1) = a.Real;
        m.At<double>(1, 2) = b.Imaginary;
        return m;
    }

    private static DenseTensor<float> ToNchwTensor(Mat floatRgb, int h, int w)
    {
        var channels = Cv2.Split(floatRgb);
        try
        {
            int area = h * w;
            var data = new float[area * 3];
            for (int c = 0; c < 3; c++)
            {
                channels[c].GetArray(out float[] values);
                Array.Copy(values, 0, data, c * area, area);
            }
            return new DenseTensor<float>(data, new[] { 1, 3, h, w });
        }
        finally
        {
            foreach (var ch in channels) ch.Dispose();
        }
    }

    public static float Cosine(float[] a, float[] b)
    {
        if (a.Length == 0 || b.Length == 0 || a.Length != b.Length) return 0;
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return (float)(dot / (Math.Sqrt(na) * Math.Sqrt(nb) + 1e-8));
    }
}
