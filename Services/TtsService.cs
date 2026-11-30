using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;
namespace QuickAI.Services
{
    public class TtsService : IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly string _apiUrl;
        private readonly string _bearerToken;
        private readonly string _voice;
        private readonly double _speed;
        private readonly bool _isStreamMode;
        private CancellationTokenSource? _currentCts;
        private string? _currentSessionId;
        public bool IsSpeaking { get; private set; }
        public bool IsPaused { get; private set; }
        public event Action<TtsState>? StateChanged;
        public event Func<string, Task>? AudioReady;
        public TtsService(IConfiguration config)
        {
            var ttsSection = config.GetSection("App:Tts");
            _apiUrl = ttsSection["ApiUrl"] ?? "http://127.0.0.1:8000/tts/stream";
            string rawToken = ttsSection["BearerToken"] ?? "";
            _bearerToken = DecryptToken(rawToken);
            if (string.IsNullOrEmpty(_bearerToken)) _bearerToken = rawToken;
            _voice = ttsSection["Voice"] ?? "zf_002";
            if (!double.TryParse(ttsSection["Speed"], NumberStyles.Any, CultureInfo.InvariantCulture, out double speed))
            {
                speed = 1.0; 
            }
            _speed = speed;
            _isStreamMode = _apiUrl.Contains("/stream", StringComparison.OrdinalIgnoreCase);
            var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            };
            _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(120) };
            if (!string.IsNullOrEmpty(_bearerToken))
            {
                _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _bearerToken.Trim());
            }
        }
        private string DecryptToken(string encryptedBase64)
        {
            if (string.IsNullOrEmpty(encryptedBase64)) return "";
            try
            {
                byte[] encryptedBytes = Convert.FromBase64String(encryptedBase64);
                byte[] plainBytes = System.Security.Cryptography.ProtectedData.Unprotect(
                    encryptedBytes, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                return System.Text.Encoding.UTF8.GetString(plainBytes);
            }
            catch
            {
                return ""; 
            }
        }
        public async Task SpeakAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            await StopAsync();
            var sessionId = Guid.NewGuid().ToString("N");
            _currentSessionId = sessionId;
            _currentCts = new CancellationTokenSource();
            var token = _currentCts.Token;
            IsSpeaking = true;
            IsPaused = false;
            StateChanged?.Invoke(TtsState.Speaking);
            bool success = false;
            try
            {
                Console.WriteLine($"[TTS] Requesting: {_apiUrl} (Stream: {_isStreamMode}), Voice: {_voice}");
                if (_isStreamMode)
                {
                    success = await CallKokoroStreamAsync(text, sessionId, token);
                }
                else
                {
                    success = await CallKokoroOnceAsync(text, sessionId, token);
                }
            }
            catch (OperationCanceledException) 
            { 
                Console.WriteLine("[TTS] Canceled"); 
            }
            catch (Exception ex) 
            { 
                Console.WriteLine($"[TTS] Error: {ex.Message}"); 
                await EmitAsync("__ERROR__");
            }
            finally
            {
                // In stream mode, the playback-complete callback controls when the UI returns to Idle.
                if (!success || !_isStreamMode)
                {
                    if (_currentSessionId == sessionId) _currentSessionId = null;
                    IsSpeaking = false;
                    IsPaused = false;
                    StateChanged?.Invoke(TtsState.Idle);
                }
            }
        }
        private StringContent BuildRequestJson(string text)
        {
            var requestBody = new { text = text, voice = _voice, speed = _speed };
            return new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");
        }
        private async Task<bool> CallKokoroStreamAsync(string text, string sessionId, CancellationToken token)
        {
            // Read response headers first so audio can be forwarded as it streams in.
            using var request = new HttpRequestMessage(HttpMethod.Post, _apiUrl)
            {
                Content = BuildRequestJson(text)
            };
            using var response = await _httpClient.SendAsync(
                request, 
                HttpCompletionOption.ResponseHeadersRead, 
                token
            );
            response.EnsureSuccessStatusCode();
            int sampleRate = 24000;
            if (response.Headers.TryGetValues("X-Sample-Rate", out var values))
            {
                foreach (var v in values)
                {
                    if (int.TryParse(v, out var sr) && sr > 0) { sampleRate = sr; break; }
                }
            }
            await EmitAsync($"__STREAM_START__:{sampleRate}:{sessionId}");
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            byte[] buffer = new byte[16384];
            byte[] carry = Array.Empty<byte>();
            long totalBytes = 0;
            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
                if (read <= 0) break;
                byte[] merged;
                if (carry.Length > 0)
                {
                    merged = new byte[carry.Length + read];
                    Buffer.BlockCopy(carry, 0, merged, 0, carry.Length);
                    Buffer.BlockCopy(buffer, 0, merged, carry.Length, read);
                }
                else
                {
                    merged = new byte[read];
                    Buffer.BlockCopy(buffer, 0, merged, 0, read);
                }
                // Keep each PCM payload aligned to its 16-bit sample boundary.
                int evenLength = merged.Length - (merged.Length % 2);
                if (evenLength <= 0)
                {
                    carry = merged;
                    continue;
                }
                var payload = new byte[evenLength];
                Buffer.BlockCopy(merged, 0, payload, 0, evenLength);
                int rest = merged.Length - evenLength;
                carry = rest > 0 ? new byte[] { merged[^1] } : Array.Empty<byte>();
                totalBytes += payload.Length;
                string base64 = Convert.ToBase64String(payload);
                await EmitAsync($"__PCM_CHUNK__:{sessionId}:{base64}");
            }
            await EmitAsync($"__STREAM_END__:{sessionId}");
            return totalBytes > 0;
        }
        private async Task<bool> CallKokoroOnceAsync(string text, string sessionId, CancellationToken token)
        {
            using var content = BuildRequestJson(text);
            using var response = await _httpClient.PostAsync(_apiUrl, content, token);
            response.EnsureSuccessStatusCode();
            var audioBytes = await response.Content.ReadAsByteArrayAsync(token);
            if (audioBytes.Length == 0) return false;
            string base64 = Convert.ToBase64String(audioBytes);
            await EmitAsync($"__AUDIO__:{sessionId}:{base64}");
            return true;
        }
        private async Task EmitAsync(string message)
        {
            if (AudioReady != null)
                await AudioReady.Invoke(message);
        }
        public void NotifyPlaybackFinished(string? sessionId)
        {
            if (!string.IsNullOrEmpty(sessionId) && _currentSessionId != sessionId) return;
            _currentSessionId = null;
            IsSpeaking = false;
            IsPaused = false;
            StateChanged?.Invoke(TtsState.Idle);
        }
        public void Pause() { IsPaused = true; StateChanged?.Invoke(TtsState.Paused); }
        public void Resume() { IsPaused = false; StateChanged?.Invoke(TtsState.Speaking); }
        public void TogglePause() { if (IsPaused) Resume(); else Pause(); }
        public async Task StopAsync()
        {
            _currentCts?.Cancel(); 
            _currentCts?.Dispose(); 
            _currentCts = null;
            _currentSessionId = null;
            IsSpeaking = false; 
            IsPaused = false;
            StateChanged?.Invoke(TtsState.Idle);
            await EmitAsync("__STOP__");
        }
        public void Dispose() { _currentCts?.Cancel(); _currentCts?.Dispose(); _httpClient.Dispose(); }
    }
    public enum TtsState { Idle, Speaking, Paused }
}