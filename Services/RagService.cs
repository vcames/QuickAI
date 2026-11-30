using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
namespace QuickAI.Services
{
    public class RagService : IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly string _dbPath;
        private readonly string _embeddingApiUrl;
        private readonly string _embeddingToken;
        private readonly int _topK;
        private readonly int _chunkRounds;
        private readonly IConfiguration _config;
        private bool _isInitialized = false;
        private readonly object _initLock = new object();
        public RagService(IConfiguration config)
        {
            _config = config;
            var ragSection = config.GetSection("App:Rag");
            _embeddingApiUrl = ragSection["EmbeddingApiUrl"] ?? "http://127.0.0.1:8000/embeddings";
            string rawToken = ragSection["EmbeddingApiKey"] ?? "";
            _embeddingToken = DecryptToken(rawToken);
            if (string.IsNullOrEmpty(_embeddingToken)) _embeddingToken = rawToken;
            _topK = int.TryParse(ragSection["TopK"], out var k) ? k : 3;
            _chunkRounds = int.TryParse(ragSection["ChunkRounds"], out var r) ? r : 5;
            var workDir = config["App:WorkDir"] ?? "chatlog";
            _dbPath = Path.Combine(AppContext.BaseDirectory, workDir, "rag_vectors.db");
            var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (message, cert, chain, errors) => true
            };
            _httpClient = new HttpClient(handler);
            if (!string.IsNullOrEmpty(_embeddingToken))
            {
                _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {_embeddingToken}");
            }
        }
        // Create the database lazily so merely constructing the service does not create files.
        private void EnsureInitialized()
        {
            if (_isInitialized) return;
            lock (_initLock)
            {
                if (_isInitialized) return;
                var dir = Path.GetDirectoryName(_dbPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False;");
                conn.Open();
                var createTableCmd = conn.CreateCommand();
                createTableCmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS chunks (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        file_path TEXT NOT NULL,
                        chunk_index INTEGER NOT NULL,
                        content TEXT NOT NULL,
                        embedding TEXT NOT NULL,
                        created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
                        UNIQUE(file_path, chunk_index)
                    )";
                createTableCmd.ExecuteNonQuery();
                var createIndexCmd = conn.CreateCommand();
                createIndexCmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_file_path ON chunks(file_path)";
                createIndexCmd.ExecuteNonQuery();
                _isInitialized = true;
            }
        }
        private List<(int index, string text)> SplitIntoChunks(string content, string filePath)
        {
            // Keep conversation turns together and split other documents by paragraph and length.
            bool isConversation = content.Contains("[USER]") || content.Contains("[AI]");
            if (isConversation)
            {
                var chunks = new List<(int, string)>();
                var currentChunk = new StringBuilder();
                int roundCount = 0, chunkIndex = 0;
                foreach (var line in content.Split('\n'))
                {
                    currentChunk.AppendLine(line);
                    if (line.Trim() == "[/AI]" || line.Trim() == "[/USER]")
                    {
                        roundCount++;
                        if (roundCount >= _chunkRounds * 2)
                        {
                            chunks.Add((chunkIndex++, currentChunk.ToString()));
                            currentChunk.Clear();
                            roundCount = 0;
                        }
                    }
                }
                if (currentChunk.Length > 0) chunks.Add((chunkIndex, currentChunk.ToString()));
                return chunks;
            }
            else
            {
                var chunks = new List<(int, string)>();
                var currentChunk = new StringBuilder();
                int chunkIndex = 0;
                int maxChunkLength = 800;
                var paragraphs = Regex.Split(content, @"(\n\s*\n|(?=^#{1,3}\s))", RegexOptions.Multiline);
                foreach (var para in paragraphs)
                {
                    if (string.IsNullOrWhiteSpace(para)) continue;
                    if (currentChunk.Length + para.Length > maxChunkLength && currentChunk.Length > 0)
                    {
                        chunks.Add((chunkIndex++, currentChunk.ToString().Trim()));
                        currentChunk.Clear();
                    }
                    if (para.Length > maxChunkLength)
                    {
                        for (int i = 0; i < para.Length; i += maxChunkLength)
                        {
                            chunks.Add((chunkIndex++, para.Substring(i, Math.Min(maxChunkLength, para.Length - i)).Trim()));
                        }
                    }
                    else
                    {
                        currentChunk.Append(para);
                    }
                }
                if (currentChunk.Length > 0) chunks.Add((chunkIndex, currentChunk.ToString().Trim()));
                return chunks;
            }
        }
        private async Task<float[]> GetEmbeddingAsync(string text, bool isQuery = true)
        {
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<float>();
            string prefix = isQuery ? "query: " : "passage: ";
            string finalText = prefix + text;
            var requestBody = JsonSerializer.Serialize(new { input = finalText, model = "multilingual-e5-small" });
            var content = new StringContent(requestBody, Encoding.UTF8, "application/json");
            var response = await _httpClient.PostAsync(_embeddingApiUrl, content);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync();
            var doc = JsonDocument.Parse(json);
            var embeddingArray = doc.RootElement.GetProperty("data")[0].GetProperty("embedding");
            return embeddingArray.EnumerateArray().Select(e => e.GetSingle()).ToArray();
        }
        public void ResetDatabase()
        {
            try 
            { 
                bool logicalClearSuccess = false;
                try 
                {
                    var connString = $"Data Source={_dbPath};Pooling=False;";
                    using var conn = new SqliteConnection(connString);
                    conn.Open();
                    conn.CreateCommand().CommandText = "PRAGMA busy_timeout = 10000;";
                    conn.CreateCommand().ExecuteNonQuery();
                    conn.CreateCommand().CommandText = "DELETE FROM chunks";
                    conn.CreateCommand().ExecuteNonQuery();
                    conn.CreateCommand().CommandText = "DELETE FROM sqlite_sequence WHERE name='chunks'";
                    conn.CreateCommand().ExecuteNonQuery();
                    conn.CreateCommand().CommandText = "VACUUM";
                    conn.CreateCommand().ExecuteNonQuery();
                    logicalClearSuccess = true;
                    Console.WriteLine("[RAG] ✅ Database logically cleared and vacuumed.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[RAG] ⚠️ Logical clear failed (DB locked?): {ex.Message}");
                }
                try
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    System.Threading.Thread.Sleep(1000); 
                    if (File.Exists(_dbPath)) 
                    {
                        if (logicalClearSuccess)
                        {
                            File.Delete(_dbPath);
                            Console.WriteLine($"[RAG] ✅ Database file physically deleted.");
                        }
                        else
                        {
                            string backupPath = _dbPath + ".old";
                            if (File.Exists(backupPath)) File.Delete(backupPath);
                            File.Move(_dbPath, backupPath);
                            Console.WriteLine($"[RAG] ✅ Database file renamed to .old (bypassing lock).");
                        }
                        _isInitialized = false; 
                    }
                }
                catch (Exception ex) 
                { 
                    Console.WriteLine($"[RAG] ℹ️ Info: Logical clear succeeded. Physical deletion skipped (file temporarily in use). Details: {ex.Message}"); 
                }
            } 
            catch (Exception ex) 
            { 
                Console.WriteLine($"[RAG] ❌ Failed to reset DB: {ex.Message}"); 
            }
        }
        public async Task<int> IndexFileAsync(string filePath)
        {
            // Generate embeddings for new chunks and persist them with their source file metadata.
            EnsureInitialized();
            var content = await File.ReadAllTextAsync(filePath, Encoding.UTF8);
            content = Regex.Replace(content, @"\s*\[RAG_REFS\]\s*.*?\s*\[/RAG_REFS\]", "", RegexOptions.Singleline);
            var rawChunks = SplitIntoChunks(content, filePath);
            var chunks = rawChunks.Where(c => c.text.Trim().Length > 10).ToList();
            Console.WriteLine($"[RAG] Processing {Path.GetFileName(filePath)}: {chunks.Count} valid chunks found.");
            int insertedCount = 0;
            using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False;");
            conn.Open();
            foreach (var (index, chunkText) in chunks)
            {
                if (IsChunkExists(conn, filePath, index)) 
                {
                    Console.WriteLine($"[RAG] ⏭️ Skipped existing chunk {index} in {Path.GetFileName(filePath)}");
                    continue;
                }
                try
                {
                    var embedding = await GetEmbeddingAsync(chunkText, isQuery: false);
                    if (embedding.Length == 0) 
                    {
                        Console.WriteLine($"[RAG] ⚠️ Empty embedding for chunk {index} in {Path.GetFileName(filePath)}");
                        continue;
                    }
                    InsertChunk(conn, filePath, index, chunkText, embedding);
                    insertedCount++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[RAG] ❌ Error indexing chunk {index} in {Path.GetFileName(filePath)}: {ex.Message}");
                }
            }
            return insertedCount;
        }
        public async Task<int> RebuildIndexAsync(string workDir)
        {
            EnsureInitialized();
            ResetDatabase();
            var mdFiles = Directory.GetFiles(workDir, "*.md", SearchOption.AllDirectories).ToList();
            var kbDir = _config["App:Rag:KnowledgeBaseDir"];
            if (!string.IsNullOrEmpty(kbDir) && Directory.Exists(kbDir))
            {
                mdFiles.AddRange(Directory.GetFiles(kbDir, "*.md", SearchOption.AllDirectories));
            }
            mdFiles = mdFiles.Where(f => Path.GetFileName(f) != "qwen.md").Distinct().ToList();
            Console.WriteLine($"[RAG] Starting rebuild. Found {mdFiles.Count} files to process.");
            int totalInsertedChunks = 0;
            foreach (var file in mdFiles)
            {
                try
                {
                    int inserted = await IndexFileAsync(file);
                    totalInsertedChunks += inserted;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[RAG] Failed to index {file}: {ex.Message}");
                }
            }
            Console.WriteLine($"[RAG] Rebuild completed. Total newly inserted chunks: {totalInsertedChunks}.");
            return totalInsertedChunks;
        }
        private bool IsChunkExists(SqliteConnection conn, string filePath, int index)
        {
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM chunks WHERE file_path = @path AND chunk_index = @idx";
            cmd.Parameters.AddWithValue("@path", filePath);
            cmd.Parameters.AddWithValue("@idx", index);
            return Convert.ToInt64(cmd.ExecuteScalar() ?? 0) > 0;
        }
        private void InsertChunk(SqliteConnection conn, string filePath, int index, string content, float[] embedding)
        {
            var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO chunks (file_path, chunk_index, content, embedding) VALUES (@path, @idx, @content, @embedding)";
            cmd.Parameters.AddWithValue("@path", filePath);
            cmd.Parameters.AddWithValue("@idx", index);
            cmd.Parameters.AddWithValue("@content", content);
            cmd.Parameters.AddWithValue("@embedding", SerializeVector(embedding));
            cmd.ExecuteNonQuery();
        }
        public async Task<List<string>> SearchAsync(string query)
        {
            EnsureInitialized();
            var queryEmbedding = await GetEmbeddingAsync(query);
            using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False;");
            conn.Open();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT content, embedding FROM chunks";
            var results = new List<(string content, float similarity)>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var dbEmbedding = ParseVector(reader.GetString(1));
                results.Add((reader.GetString(0), CosineSimilarity(queryEmbedding, dbEmbedding)));
            }
            return results.OrderByDescending(r => r.similarity)
                          .Take(_topK).Where(r => r.similarity > 0.3).Select(r => r.content).ToList();
        }
        public async Task<List<(string content, string fileName, DateTime lastWrite)>> SearchWithMetadataAsync(string query)
        {
            EnsureInitialized();
            var queryEmbedding = await GetEmbeddingAsync(query);
            if (queryEmbedding.Length == 0) return new List<(string, string, DateTime)>();
            using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False;");
            conn.Open();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT content, embedding, file_path, created_at FROM chunks";
            var results = new List<(string content, string fileName, DateTime lastWrite, float similarity)>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var dbEmbedding = ParseVector(reader.GetString(1));
                results.Add((reader.GetString(0), Path.GetFileName(reader.GetString(2)), reader.GetDateTime(3), CosineSimilarity(queryEmbedding, dbEmbedding)));
            }
            return results.OrderByDescending(r => r.similarity).Take(_topK).Where(r => r.similarity > 0.3)
                          .Select(r => (r.content, r.fileName, r.lastWrite)).ToList();
        }
        private float CosineSimilarity(float[] a, float[] b)
        {
            float dot = 0, magA = 0, magB = 0;
            for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; magA += a[i] * a[i]; magB += b[i] * b[i]; }
            return dot / (float)(Math.Sqrt(magA) * Math.Sqrt(magB) + 1e-9);
        }
        private string SerializeVector(float[] vec) => "[" + string.Join(",", vec.Select(v => v.ToString("F6"))) + "]";
        private float[] ParseVector(string str) => str.Trim('[', ']').Split(',').Select(float.Parse).ToArray();
        public bool IsFileIndexed(string filePath)
        {
            if (!File.Exists(_dbPath)) return false;
            EnsureInitialized();
            using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False;");
            conn.Open();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM chunks WHERE file_path = @path";
            cmd.Parameters.AddWithValue("@path", filePath);
            return Convert.ToInt64(cmd.ExecuteScalar() ?? 0) > 0;
        }
        public void DeleteFileIndex(string filePath)
        {
            EnsureInitialized();
            using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False;");
            conn.Open();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM chunks WHERE file_path = @path";
            cmd.Parameters.AddWithValue("@path", filePath);
            cmd.ExecuteNonQuery();
        }
        public void ClearIndex()
        {
            EnsureInitialized();
            ResetDatabase();
        }
        public (int count, long sizeMb) GetStats()
        {
            if (!File.Exists(_dbPath)) return (0, 0);
            EnsureInitialized();
            using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False;");
            conn.Open();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM chunks";
            return (Convert.ToInt32(cmd.ExecuteScalar() ?? 0), new FileInfo(_dbPath).Length / (1024 * 1024));
        }
        private string DecryptToken(string encryptedBase64)
        {
            if (string.IsNullOrEmpty(encryptedBase64)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encryptedBase64), null, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
        public void Dispose() => _httpClient?.Dispose();
    }
}