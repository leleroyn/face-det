using System.Drawing;
using System.Drawing.Imaging;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace FaceDet.Services;

public sealed class SearchService
{
    private static readonly Color[] Palette =
    {
        Color.FromArgb(230, 60, 60),
        Color.FromArgb(40, 160, 90),
        Color.FromArgb(50, 110, 220),
        Color.FromArgb(220, 150, 40),
        Color.FromArgb(150, 80, 210),
        Color.FromArgb(30, 180, 190)
    };

    private readonly FaceService _face;
    private readonly DatabaseService _database;

    public SearchService(FaceService face, DatabaseService database)
    {
        _face = face;
        _database = database;
    }

    public async Task<List<MatchResult>> MatchAsync(Mat image, IReadOnlyList<PersonEntry> persons,
        float threshold, CancellationToken ct = default)
    {
        var faces = await _face.DetectAsync(image, ct);
        var candidates = persons.Where(p => p.SampleCount > 0 && p.Vector.Length > 0).ToList();
        if (candidates.Count == 0) return new List<MatchResult>();

        var matches = new List<MatchResult>();
        foreach (var face in faces)
        {
            ct.ThrowIfCancellationRequested();
            var embedding = await _face.GetEmbeddingAsync(image, face, ct);

            PersonEntry? best = null;
            float bestScore = 0;
            foreach (var person in candidates)
            {
                float score = FaceService.Cosine(embedding, person.Vector);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = person;
                }
            }

            if (best is not null && bestScore >= threshold)
                matches.Add(new MatchResult(face, best, bestScore));
        }

        return matches;
    }

    public string SaveAnnotated(Mat image, IReadOnlyList<MatchResult> matches, string outputPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        using var bitmap = image.ToBitmap();
        using var graphics = Graphics.FromImage(bitmap);
        using var font = new Font("Microsoft YaHei", 15, FontStyle.Bold);
        using var shadow = new Font("Microsoft YaHei", 15, FontStyle.Bold);

        for (int i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            var rect = match.Box.ToRect();
            var color = Palette[i % Palette.Length];
            using var pen = new Pen(color, 3);
            graphics.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);

            string label = $"{match.Person.Name} {match.Score:0.00}";
            int textY = Math.Max(0, rect.Y - 28);
            graphics.DrawString(label, shadow, Brushes.Black, rect.X + 2, textY + 2);
            using var brush = new SolidBrush(color);
            graphics.DrawString(label, font, brush, rect.X, textY);
        }

        bitmap.Save(outputPath, ImageFormat.Png);
        return outputPath;
    }

    public async Task SaveScanResultAsync(string kind, string sourcePath, MatchResult match,
        long positionMs = 0, string? extra = null)
    {
        await Task.CompletedTask;
        _database.AddScanResult(kind, sourcePath, match.Person.Id, match.Person.Name,
            match.Score, positionMs, extra);
    }
}
