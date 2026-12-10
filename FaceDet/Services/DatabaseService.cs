using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FaceDet.Services;

public sealed class DatabaseService
{
    private readonly string _connectionString;

    public DatabaseService(string dbPath)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
        Initialize();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void Initialize()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Persons (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                CreatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Embeddings (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                PersonId INTEGER NOT NULL,
                Vector BLOB NOT NULL,
                SourcePath TEXT,
                CreatedAt TEXT NOT NULL,
                FOREIGN KEY(PersonId) REFERENCES Persons(Id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS ScanFiles (
                Kind TEXT NOT NULL,
                Path TEXT NOT NULL,
                MTime TEXT NOT NULL,
                PRIMARY KEY(Kind, Path)
            );
            CREATE TABLE IF NOT EXISTS ScanResults (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Kind TEXT NOT NULL,
                SourcePath TEXT NOT NULL,
                PersonId INTEGER NOT NULL,
                PersonName TEXT NOT NULL,
                Score REAL NOT NULL,
                PositionMs INTEGER NOT NULL,
                Extra TEXT,
                CreatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Settings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public long AddPerson(string name)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO Persons(Name, CreatedAt) VALUES ($n, $t); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        return (long)(cmd.ExecuteScalar() ?? 0);
    }

    public void RenamePerson(long id, string name)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Persons SET Name = $n WHERE Id = $id";
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void DeletePerson(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM Persons WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void AddEmbedding(long personId, float[] vector, string? sourcePath)
    {
        var blob = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, blob, 0, blob.Length);

        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO Embeddings(PersonId, Vector, SourcePath, CreatedAt) VALUES ($p, $v, $s, $t)";
        cmd.Parameters.AddWithValue("$p", personId);
        cmd.Parameters.AddWithValue("$v", blob);
        cmd.Parameters.AddWithValue("$s", sourcePath ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public List<PersonEntry> GetPersons()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.Id, p.Name, e.Vector, e.SourcePath
            FROM Persons p
            LEFT JOIN Embeddings e ON e.PersonId = p.Id
            ORDER BY p.Id, e.Id
            """;

        var order = new List<long>();
        var groups = new Dictionary<long, PersonGroup>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long id = reader.GetInt64(0);
            string name = reader.GetString(1);
            if (!groups.TryGetValue(id, out var group))
            {
                group = new PersonGroup(name);
                groups[id] = group;
                order.Add(id);
            }

            if (reader.IsDBNull(2))
                continue;

            var blob = (byte[])reader["Vector"];
            var vector = new float[blob.Length / sizeof(float)];
            Buffer.BlockCopy(blob, 0, vector, 0, blob.Length);
            group.Vectors.Add(vector);

            if (group.AvatarPath is null && !reader.IsDBNull(3))
            {
                string src = reader.GetString(3);
                if (!string.IsNullOrWhiteSpace(src))
                    group.AvatarPath = src;
            }
        }

        var result = new List<PersonEntry>();
        foreach (var id in order)
        {
            var group = groups[id];
            if (group.Vectors.Count == 0)
            {
                result.Add(new PersonEntry(id, group.Name, Array.Empty<float>(), 0, group.AvatarPath));
                continue;
            }

            int dim = group.Vectors[0].Length;
            if (group.Vectors.Any(v => v.Length != dim))
                continue;

            var avg = new float[dim];
            foreach (var v in group.Vectors)
                for (int i = 0; i < dim; i++)
                    avg[i] += v[i];

            for (int i = 0; i < dim; i++)
                avg[i] /= group.Vectors.Count;

            result.Add(new PersonEntry(id, group.Name, Normalize(avg), group.Vectors.Count, group.AvatarPath));
        }

        return result;
    }

    public string GetSetting(string key, string defaultValue)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Value FROM Settings WHERE Key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string ?? defaultValue;
    }

    public void SetSetting(string key, string value)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO Settings(Key, Value) VALUES ($k, $v) ON CONFLICT(Key) DO UPDATE SET Value = $v";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    public string? GetFileStamp(string kind, string path)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MTime FROM ScanFiles WHERE Kind = $k AND Path = $p";
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$p", path);
        return cmd.ExecuteScalar() as string;
    }

    public void SetFileStamp(string kind, string path, string stamp)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ScanFiles(Kind, Path, MTime) VALUES ($k, $p, $s)
            ON CONFLICT(Kind, Path) DO UPDATE SET MTime = $s
            """;
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$p", path);
        cmd.Parameters.AddWithValue("$s", stamp);
        cmd.ExecuteNonQuery();
    }

    public void AddScanResult(string kind, string sourcePath, long personId, string personName,
        float score, long positionMs, string? extra)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ScanResults(Kind, SourcePath, PersonId, PersonName, Score, PositionMs, Extra, CreatedAt)
            VALUES ($k, $p, $pid, $n, $s, $pos, $e, $t)
            """;
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$p", sourcePath);
        cmd.Parameters.AddWithValue("$pid", personId);
        cmd.Parameters.AddWithValue("$n", personName);
        cmd.Parameters.AddWithValue("$s", score);
        cmd.Parameters.AddWithValue("$pos", positionMs);
        cmd.Parameters.AddWithValue("$e", extra ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public List<(string Path, string Name, float Score, long PositionMs)> GetScanResults(string kind, string? sourcePath = null)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT SourcePath, PersonName, Score, PositionMs FROM ScanResults
            WHERE Kind = $k AND ($p IS NULL OR SourcePath = $p)
            ORDER BY Id
            """;
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$p", sourcePath ?? (object)DBNull.Value);

        var list = new List<(string, string, float, long)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetString(0), reader.GetString(1), (float)reader.GetDouble(2), reader.GetInt64(3)));
        return list;
    }

    private sealed class PersonGroup
    {
        public PersonGroup(string name) => Name = name;
        public string Name { get; }
        public List<float[]> Vectors { get; } = new();
        public string? AvatarPath { get; set; }
    }

    public static float[] Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var v in vector) sum += v * v;
        var norm = Math.Sqrt(sum);
        if (norm < 1e-8) return vector;
        for (int i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i] / norm);
        return vector;
    }
}
