using Microsoft.Data.Sqlite;
using static PhotoExplorer.Infrastructure.SqliteDb;

namespace PhotoExplorer.Infrastructure;

/// <summary>
/// USB 直結（PTP / MTP）のカメラから取り込み済みのファイルを覚えておく。
/// 次につないだときに、取り込み済みの写真をもう一度カメラから読み込まないようにするため。
/// </summary>
public sealed class CameraImportHistory : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _lock = new();

    public CameraImportHistory(string databasePath)
    {
        _connection = Open(databasePath);
        Execute(_connection, """
            CREATE TABLE IF NOT EXISTS CameraImports (
                DeviceId   TEXT    NOT NULL,
                DevicePath TEXT    NOT NULL,
                Size       INTEGER NOT NULL,
                RunId      TEXT    NOT NULL,
                ImportedAt TEXT    NOT NULL,
                PRIMARY KEY (DeviceId, DevicePath, Size)
            );
            CREATE INDEX IF NOT EXISTS IX_CameraImports_RunId ON CameraImports(RunId);
            """);
    }

    /// <summary>取り込み済みのファイル（キーは DevicePath と Size）</summary>
    public HashSet<(string DevicePath, long Size)> LoadImported(string deviceId)
    {
        lock (_lock)
        {
            var set = new HashSet<(string, long)>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT DevicePath, Size FROM CameraImports WHERE DeviceId = @D";
            cmd.Parameters.AddWithValue("@D", deviceId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) set.Add((r.GetString(0), r.GetInt64(1)));
            return set;
        }
    }

    public void Record(string deviceId, string runId, IEnumerable<PortableMediaFile> files)
    {
        lock (_lock)
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO CameraImports (DeviceId, DevicePath, Size, RunId, ImportedAt)
                VALUES (@D, @P, @S, @R, @A)
                ON CONFLICT(DeviceId, DevicePath, Size) DO UPDATE SET RunId = excluded.RunId, ImportedAt = excluded.ImportedAt
                """;
            var pD = cmd.Parameters.Add("@D", SqliteType.Text);
            var pP = cmd.Parameters.Add("@P", SqliteType.Text);
            var pS = cmd.Parameters.Add("@S", SqliteType.Integer);
            var pR = cmd.Parameters.Add("@R", SqliteType.Text);
            var pA = cmd.Parameters.Add("@A", SqliteType.Text);
            cmd.Prepare();
            foreach (var f in files)
            {
                pD.Value = deviceId;
                pP.Value = f.DevicePath;
                pS.Value = f.Size;
                pR.Value = runId;
                pA.Value = Db(DateTime.Now);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>「元に戻す」で取り込みを取り消したら、次につないだときにもう一度取り込めるよう記録を消す</summary>
    public void ForgetRun(string runId)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM CameraImports WHERE RunId = @R";
            cmd.Parameters.AddWithValue("@R", runId);
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose() => _connection.Dispose();
}
