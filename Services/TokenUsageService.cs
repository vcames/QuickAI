using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace QuickAI.Services
{
    /// <summary>Aggregated usage for one model on one day.</summary>
    public class DailyStat
    {
        public string Date { get; set; } = "";
        public string ModelName { get; set; } = "unknown";
        public int InputTokens { get; set; }
        public int OutputTokens { get; set; }
        public int TotalTokens { get; set; }
        public double Cost { get; set; }
        public string CostText { get; set; } = "";
    }

    /// <summary>Aggregated usage for one model in one month.</summary>
    public class MonthlyStat
    {
        public string Month { get; set; } = "";
        public string ModelName { get; set; } = "unknown";
        public int InputTokens { get; set; }
        public int OutputTokens { get; set; }
        public int TotalTokens { get; set; }
        public double Cost { get; set; }
        public string CostText { get; set; } = "";
    }

    /// <summary>Aggregated usage for one session and model.</summary>
    public class SessionStat
    {
        public string SessionId { get; set; } = "";
        public string SessionName { get; set; } = "";
        public string ModelName { get; set; } = "unknown";
        public int InputTokens { get; set; }
        public int OutputTokens { get; set; }
        public int TotalTokens { get; set; }
        public string LastActive { get; set; } = "";
        public double Cost { get; set; }
        public string CostText { get; set; } = "";
    }

    /// <summary>Aggregated usage for one model across the selected range.</summary>
    public class ModelStat
    {
        public string ModelName { get; set; } = "";
        public int InputTokens { get; set; }
        public int OutputTokens { get; set; }
        public int TotalTokens { get; set; }
        public double Cost { get; set; }
        public string CostText { get; set; } = "";
    }

    /// <summary>
    /// Stores per-turn token usage in data/token_usage.db. Rows carry the provider-reported
    /// split between prompt and completion tokens so cost can be recomputed whenever prices
    /// change; the cost itself is never frozen into the database.
    /// </summary>
    public class TokenUsageService : IDisposable
    {
        private readonly string _dbPath;
        private readonly SqliteConnection _conn;

        public TokenUsageService(string workDir)
        {
            string baseDir = AppContext.BaseDirectory;
            string dataDir = Path.Combine(baseDir, "data");
            if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir);
            _dbPath = Path.Combine(dataDir, "token_usage.db");
            _conn = new SqliteConnection($"Data Source={_dbPath}");
            _conn.Open();
            InitializeDatabase();
        }

        public string DatabasePath => _dbPath;

        private void InitializeDatabase()
        {
            // Token history is explicitly disposable, so a legacy schema is simply rebuilt
            // instead of being migrated column by column.
            bool rebuild = false;
            try
            {
                var probe = _conn.CreateCommand();
                probe.CommandText = "PRAGMA table_info(token_records)";
                bool hasTable = false;
                bool hasSource = false;
                using (var reader = probe.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        hasTable = true;
                        string columnName = reader.GetString(1);
                        if (string.Equals(columnName, "source", StringComparison.OrdinalIgnoreCase)) hasSource = true;
                    }
                }
                rebuild = hasTable && !hasSource;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TokenUsage] Schema probe failed: {ex.Message}");
            }

            if (rebuild)
            {
                var drop = _conn.CreateCommand();
                drop.CommandText = "DROP TABLE IF EXISTS token_records";
                drop.ExecuteNonQuery();
                Console.WriteLine("[TokenUsage] Legacy token schema detected; rebuilt the table from scratch.");
            }

            var cmd = _conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS token_records (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    session_id TEXT NOT NULL,
                    session_name TEXT NOT NULL,
                    model_name TEXT NOT NULL DEFAULT 'unknown',
                    record_date TEXT NOT NULL,
                    record_time TEXT NOT NULL,
                    input_tokens INTEGER NOT NULL DEFAULT 0,
                    output_tokens INTEGER NOT NULL DEFAULT 0,
                    total_tokens INTEGER NOT NULL DEFAULT 0,
                    cached_tokens INTEGER NOT NULL DEFAULT 0,
                    source TEXT NOT NULL DEFAULT 'api'
                );
                CREATE INDEX IF NOT EXISTS idx_date ON token_records(record_date);
                CREATE INDEX IF NOT EXISTS idx_session_id ON token_records(session_id);
                CREATE INDEX IF NOT EXISTS idx_model ON token_records(model_name);
            ";
            cmd.ExecuteNonQuery();
        }

        /// <summary>
        /// Records one conversational turn. <paramref name="source"/> is "api" when the
        /// provider reported the counts and "estimated" when they were reconstructed locally.
        /// </summary>
        public async Task RecordUsageAsync(
            string sessionId, string sessionName, string modelName,
            int input, int output, int total, int cached = 0, string source = "api")
        {
            try
            {
                var cmd = _conn.CreateCommand();
                var now = DateTime.Now;
                cmd.CommandText = @"
                    INSERT INTO token_records
                        (session_id, session_name, model_name, record_date, record_time,
                         input_tokens, output_tokens, total_tokens, cached_tokens, source)
                    VALUES (@session_id, @session_name, @model_name, @date, @time,
                            @input, @output, @total, @cached, @source)";

                string safeSessionId = string.IsNullOrEmpty(sessionId) ? "Unknown_" + now.ToString("yyyyMMdd_HHmmss") : sessionId;
                string safeSessionName = string.IsNullOrEmpty(sessionName) ? "Unsaved Session" : sessionName;
                string safeModelName = string.IsNullOrEmpty(modelName) ? "unknown" : modelName;

                cmd.Parameters.AddWithValue("@session_id", safeSessionId);
                cmd.Parameters.AddWithValue("@session_name", safeSessionName);
                cmd.Parameters.AddWithValue("@model_name", safeModelName);
                cmd.Parameters.AddWithValue("@date", now.ToString("yyyy-MM-dd"));
                cmd.Parameters.AddWithValue("@time", now.ToString("HH:mm:ss"));
                cmd.Parameters.AddWithValue("@input", input);
                cmd.Parameters.AddWithValue("@output", output);
                cmd.Parameters.AddWithValue("@total", total);
                cmd.Parameters.AddWithValue("@cached", cached);
                cmd.Parameters.AddWithValue("@source", string.IsNullOrEmpty(source) ? "api" : source);

                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TokenUsage] Failed to record: {ex.Message}");
            }
        }

        public List<DailyStat> GetDailyStats(DateTime start, DateTime end)
        {
            var cmd = _conn.CreateCommand();
            cmd.CommandText = @"
                SELECT record_date,
                       COALESCE(model_name, 'unknown') AS model_name,
                       SUM(input_tokens), SUM(output_tokens), SUM(total_tokens)
                FROM token_records
                WHERE record_date >= @start AND record_date <= @end
                GROUP BY record_date, model_name
                ORDER BY record_date DESC, SUM(total_tokens) DESC";
            cmd.Parameters.AddWithValue("@start", start.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("@end", end.ToString("yyyy-MM-dd"));

            var results = new List<DailyStat>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                results.Add(new DailyStat
                {
                    Date = reader.GetString(0),
                    ModelName = reader.GetString(1),
                    InputTokens = reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                    OutputTokens = reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                    TotalTokens = reader.IsDBNull(4) ? 0 : reader.GetInt32(4)
                });
            }
            return results;
        }

        public List<MonthlyStat> GetMonthlyStats(DateTime start, DateTime end)
        {
            var cmd = _conn.CreateCommand();
            cmd.CommandText = @"
                SELECT strftime('%Y-%m', record_date) AS month,
                       COALESCE(model_name, 'unknown') AS model_name,
                       SUM(input_tokens), SUM(output_tokens), SUM(total_tokens)
                FROM token_records
                WHERE record_date >= @start AND record_date <= @end
                GROUP BY month, model_name
                ORDER BY month DESC, SUM(total_tokens) DESC";
            cmd.Parameters.AddWithValue("@start", start.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("@end", end.ToString("yyyy-MM-dd"));

            var results = new List<MonthlyStat>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                results.Add(new MonthlyStat
                {
                    Month = reader.GetString(0),
                    ModelName = reader.GetString(1),
                    InputTokens = reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                    OutputTokens = reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                    TotalTokens = reader.IsDBNull(4) ? 0 : reader.GetInt32(4)
                });
            }
            return results;
        }

        public List<SessionStat> GetSessionStats(DateTime start, DateTime end)
        {
            var cmd = _conn.CreateCommand();
            cmd.CommandText = @"
                SELECT session_id, MAX(session_name),
                       COALESCE(model_name, 'unknown') AS model_name,
                       SUM(input_tokens), SUM(output_tokens), SUM(total_tokens),
                       MAX(record_date || ' ' || record_time)
                FROM token_records
                WHERE record_date >= @start AND record_date <= @end
                GROUP BY session_id, model_name
                ORDER BY SUM(total_tokens) DESC";
            cmd.Parameters.AddWithValue("@start", start.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("@end", end.ToString("yyyy-MM-dd"));

            var results = new List<SessionStat>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                results.Add(new SessionStat
                {
                    SessionId = reader.GetString(0),
                    SessionName = reader.GetString(1),
                    ModelName = reader.GetString(2),
                    InputTokens = reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                    OutputTokens = reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                    TotalTokens = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                    LastActive = reader.GetString(6)
                });
            }
            return results;
        }

        public List<ModelStat> GetModelStats(DateTime start, DateTime end)
        {
            var cmd = _conn.CreateCommand();
            cmd.CommandText = @"
                SELECT COALESCE(model_name, 'unknown') AS model_name,
                       SUM(input_tokens), SUM(output_tokens), SUM(total_tokens)
                FROM token_records
                WHERE record_date >= @start AND record_date <= @end
                GROUP BY model_name
                ORDER BY SUM(total_tokens) DESC";
            cmd.Parameters.AddWithValue("@start", start.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("@end", end.ToString("yyyy-MM-dd"));

            var results = new List<ModelStat>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                results.Add(new ModelStat
                {
                    ModelName = reader.GetString(0),
                    InputTokens = reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                    OutputTokens = reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                    TotalTokens = reader.IsDBNull(3) ? 0 : reader.GetInt32(3)
                });
            }
            return results;
        }

        /// <summary>Counts rows that still hold locally estimated rather than reported values.</summary>
        public int CountEstimatedRecords(DateTime start, DateTime end)
        {
            try
            {
                var cmd = _conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT COUNT(*) FROM token_records
                    WHERE record_date >= @start AND record_date <= @end AND source <> 'api'";
                cmd.Parameters.AddWithValue("@start", start.ToString("yyyy-MM-dd"));
                cmd.Parameters.AddWithValue("@end", end.ToString("yyyy-MM-dd"));
                var value = cmd.ExecuteScalar();
                return value == null || value == DBNull.Value ? 0 : Convert.ToInt32(value);
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>Distinct model names that appear in the stored history.</summary>
        public List<string> GetKnownModelNames()
        {
            var results = new List<string>();
            try
            {
                var cmd = _conn.CreateCommand();
                cmd.CommandText = "SELECT DISTINCT COALESCE(model_name, 'unknown') FROM token_records ORDER BY model_name";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0)) results.Add(reader.GetString(0));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TokenUsage] Failed to list models: {ex.Message}");
            }
            return results;
        }

        public void ClearAllRecords()
        {
            var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM token_records";
            cmd.ExecuteNonQuery();

            var resetCmd = _conn.CreateCommand();
            resetCmd.CommandText = "DELETE FROM sqlite_sequence WHERE name='token_records'";
            resetCmd.ExecuteNonQuery();

            Console.WriteLine("[TokenUsage] All records cleared.");
        }

        public void Dispose() => _conn?.Dispose();
    }
}
