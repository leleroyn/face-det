using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace FaceDet.Services;

/// <summary>
/// 应用内下载 buffalo_sc 模型权重（与 scripts/prepare-models.ps1 同源同校验），
/// 完成后 FaceService 会在下次识别时自动懒加载。
/// </summary>
public sealed class ModelService
{
    private const string Url =
        "https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_sc.zip";

    private static readonly (string Name, string Sha256)[] Expected =
    {
        ("det_500m.onnx",  "5e4447f50245bbd7966bd6c0fa52938c61474a04ec7def48753668a9d8b4ea3a"),
        ("w600k_mbf.onnx", "9cc6e4a75f0e2bf0b1aed94578f144d15175f357bdc05e815e5c4a02b319eb4f"),
    };

    public static bool IsReady(string modelsDir) =>
        Expected.All(m => File.Exists(Path.Combine(modelsDir, m.Name)));

    // 单次下载尝试：支持 Range 续传（重试时从已下载字节继续）。
    private static async Task DownloadZipAsync(string zipPath,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        long existing = File.Exists(zipPath) ? new FileInfo(zipPath).Length : 0;

        using var http = new HttpClient();
        http.Timeout = TimeSpan.FromMinutes(30);
        using var req = new HttpRequestMessage(HttpMethod.Get, Url);
        if (existing > 0)
            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        // 206 = 服务器接受续传；200 = 不支持 Range，从头下载
        bool resume = resp.StatusCode == System.Net.HttpStatusCode.PartialContent && existing > 0;
        long total = resp.Content.Headers.ContentLength ?? -1;
        if (resume) total += existing;

        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Open(zipPath, resume ? FileMode.Append : FileMode.Create);
        var buf = new byte[81920];
        long done = resume ? existing : 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            progress?.Report((done, total));
        }
    }

    /// <summary>下载、校验并安装模型。progress 参数为 (已下载字节, 总字节)，总长未知时传 -1。</summary>
    public static async Task DownloadAsync(string modelsDir,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct = default)
    {
        Directory.CreateDirectory(modelsDir);
        string zipPath = Path.Combine(Path.GetTempPath(), "facedet_buffalo_sc.zip");

        // GitHub CDN 偶发断流：下载失败自动重试，并支持从已下载部分续传
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await DownloadZipAsync(zipPath, progress, ct);
                last = null;
                break;
            }
            catch (Exception ex) when (attempt < 3 && ex is not OperationCanceledException)
            {
                last = ex;
                progress?.Report((0, 0));
                await Task.Delay(2000 * attempt, ct);
            }
            catch (OperationCanceledException) { throw; }
        }
        if (last != null)
            throw new InvalidOperationException($"下载失败（已重试 3 次）：{last.Message}", last);

        progress?.Report((0, 0)); // 进入校验/解压阶段

        string tmpDir = Path.Combine(Path.GetTempPath(), "facedet_buffalo_" + Guid.NewGuid().ToString("N"));
        try
        {
            ZipFile.ExtractToDirectory(zipPath, tmpDir);
            foreach (var (name, sha) in Expected)
            {
                var found = Directory.GetFiles(tmpDir, name, SearchOption.AllDirectories);
                if (found.Length == 0)
                    throw new InvalidOperationException($"压缩包中未找到 {name}");

                string hex;
                using (var fs = File.OpenRead(found[0]))
                using (var sha256 = SHA256.Create())
                    hex = Convert.ToHexString(sha256.ComputeHash(fs)).ToLowerInvariant();
                if (hex != sha)
                    throw new InvalidOperationException($"{name} SHA-256 校验失败，文件可能损坏或被篡改");

                // 先写临时名再原子替换，避免下载中断留下半截 onnx
                string target = Path.Combine(modelsDir, name);
                string tmpFile = target + ".tmp";
                File.Copy(found[0], tmpFile, overwrite: true);
                if (File.Exists(target)) File.Delete(target);
                File.Move(tmpFile, target);
            }
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { /* 清理失败不影响结果 */ }
            try { File.Delete(zipPath); } catch { /* 同上 */ }
        }
    }
}
