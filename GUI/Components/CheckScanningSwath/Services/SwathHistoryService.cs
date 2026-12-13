using Microsoft.Data.Sqlite;
using System.IO;
using System.Text.Json;
using CheckScanningSwath.Models;

namespace CheckScanningSwath.Services
{
    public class SwathHistoryService : IDisposable
    {
        private readonly string _dbPath;
        private SqliteConnection? _connection;

        public SwathHistoryService(string? dbPath = null)
        {
            _dbPath = dbPath ?? Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "..", "database", "ISWCache.db");
            var dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            EnsureSchema();
        }

        private SqliteConnection GetConnection()
        {
            if (_connection == null)
            {
                _connection = new SqliteConnection($"Data Source={_dbPath}");
                _connection.Open();
                using var pragma = _connection.CreateCommand();
                pragma.CommandText = "PRAGMA journal_mode=WAL";
                pragma.ExecuteNonQuery();
            }
            return _connection;
        }

        private void EnsureSchema()
        {
            var conn = GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS swath_history (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    recipe TEXT NOT NULL,
                    wafer_size INTEGER NOT NULL DEFAULT 200,
                    created_at TEXT NOT NULL
                )";
            cmd.ExecuteNonQuery();
        }

        public long Save(string name, string recipeJson, int waferSize)
        {
            var conn = GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO swath_history (name, recipe, wafer_size, created_at)
                VALUES (@name, @recipe, @wafer_size, @created_at);
                SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@name", name);
            cmd.Parameters.AddWithValue("@recipe", recipeJson);
            cmd.Parameters.AddWithValue("@wafer_size", waferSize);
            cmd.Parameters.AddWithValue("@created_at", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"));
            return (long)cmd.ExecuteScalar()!;
        }

        public bool Update(long id, string recipeJson, int waferSize)
        {
            var conn = GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                UPDATE swath_history SET recipe = @recipe, wafer_size = @wafer_size, created_at = @created_at
                WHERE id = @id";
            cmd.Parameters.AddWithValue("@recipe", recipeJson);
            cmd.Parameters.AddWithValue("@wafer_size", waferSize);
            cmd.Parameters.AddWithValue("@created_at", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"));
            cmd.Parameters.AddWithValue("@id", id);
            return cmd.ExecuteNonQuery() > 0;
        }

        public List<SwathHistoryRecord> LoadAll()
        {
            var conn = GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, recipe, wafer_size, created_at FROM swath_history ORDER BY id DESC";
            var records = new List<SwathHistoryRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                records.Add(new SwathHistoryRecord
                {
                    Id = reader.GetInt64(0),
                    Name = reader.GetString(1),
                    Recipe = reader.GetString(2),
                    WaferSize = reader.GetInt32(3),
                    CreatedAt = reader.GetString(4)
                });
            }
            return records;
        }

        public bool Delete(long id)
        {
            var conn = GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM swath_history WHERE id = @id";
            cmd.Parameters.AddWithValue("@id", id);
            return cmd.ExecuteNonQuery() > 0;
        }

        public bool Rename(long id, string newName)
        {
            var conn = GetConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE swath_history SET name = @name WHERE id = @id";
            cmd.Parameters.AddWithValue("@name", newName);
            cmd.Parameters.AddWithValue("@id", id);
            return cmd.ExecuteNonQuery() > 0;
        }

        public void Dispose()
        {
            _connection?.Close();
            _connection?.Dispose();
            _connection = null;
        }
    }
}
