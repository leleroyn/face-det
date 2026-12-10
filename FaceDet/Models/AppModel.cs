using System.Globalization;
using FaceDet.Services;

namespace FaceDet;

public sealed class AppModel
{
    public string DataDir { get; }
    public string ModelsDir { get; }
    public string ThumbsDir { get; }
    public string ExportsDir { get; }
    public string DbPath { get; }

    public DatabaseService Database { get; }
    public FaceService Face { get; }
    public SearchService Search { get; }

    public float Threshold { get; private set; }

    public AppModel()
    {
        DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FaceDet");
        ModelsDir = Path.Combine(DataDir, "models");
        ThumbsDir = Path.Combine(DataDir, "thumbs");
        ExportsDir = Path.Combine(DataDir, "exports");
        DbPath = Path.Combine(DataDir, "facedet.db");

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(ModelsDir);
        Directory.CreateDirectory(ThumbsDir);
        Directory.CreateDirectory(ExportsDir);

        Database = new DatabaseService(DbPath);
        Threshold = float.Parse(Database.GetSetting("threshold", "0.35"), CultureInfo.InvariantCulture);

        Face = new FaceService(ModelsDir);
        Search = new SearchService(Face, Database);
    }

    public void SetThreshold(float value)
    {
        Threshold = Math.Clamp(value, 0.05f, 0.95f);
        Database.SetSetting("threshold", Threshold.ToString(CultureInfo.InvariantCulture));
    }
}
