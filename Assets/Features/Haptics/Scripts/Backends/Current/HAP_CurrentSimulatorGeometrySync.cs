#if AUTD3_SDK_CURRENT
using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AUTD3;
using Core.Logging;
using Features.Haptics.Debug;

#nullable enable

namespace Features.Haptics.Backends.Current
{
    /// <summary>
    /// Unity の <see cref="Geometry"/> を <c>autd3-simulator</c> の WebSocket エンドポイント (<c>/ws</c>) へ自動送信し、
    /// シミュレータ側のデバイス台数および配置・姿勢を同期するヘルパークラス。
    /// </summary>
    public static class HAP_CurrentSimulatorGeometrySync
    {
        private const int DefaultSimulatorHttpPort = 8081;
        private const int ReceiveBufferSize = 4096;
        private const int PrefixInspectBytes = 128;

        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromMilliseconds(300);

        /// <summary>
        /// 指定した <see cref="Geometry"/> を <c>autd3-simulator</c> へ同期します。
        /// 接続・同期に失敗した場合は警告ログを出力して <c>false</c> を返し、UDP 接続処理は継続できるようにします。
        /// </summary>
        public static async Task<bool> SyncAsync(Geometry geometry, string linkTarget, CancellationToken lifecycleToken)
        {
            if (geometry == null || geometry.IsEmpty)
            {
                return false;
            }

            Uri wsUri = BuildWebSocketUri(linkTarget);

            try
            {
                using var ws = new ClientWebSocket();
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleToken))
                {
                    connectCts.CancelAfter(ConnectTimeout);
                    await ws.ConnectAsync(wsUri, connectCts.Token).ConfigureAwait(false);
                }

                var receiveBuffer = new byte[ReceiveBufferSize];

                // 接続直後に送信される初期 Geometry メッセージを受信してから set_geometry を送る
                using (var initCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleToken))
                {
                    initCts.CancelAfter(SyncTimeout);
                    await WaitForGeometryMessageAsync(ws, receiveBuffer, initCts.Token).ConfigureAwait(false);
                }

                string geometryJson = geometry.ToJson();
                string payload = $"{{\"type\":\"set_geometry\",\"devices\":{geometryJson}}}";
                byte[] sendBytes = Encoding.UTF8.GetBytes(payload);

                using (var sendCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleToken))
                {
                    sendCts.CancelAfter(SyncTimeout);
                    await ws.SendAsync(new ArraySegment<byte>(sendBytes), WebSocketMessageType.Text, true, sendCts.Token).ConfigureAwait(false);
                }

                // set_geometry 反映後の応答を待機する（同一構成等で返信が来ない場合はタイムアウトを許容）
                try
                {
                    using var ackCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleToken);
                    ackCts.CancelAfter(SyncTimeout);
                    await WaitForGeometryMessageAsync(ws, receiveBuffer, ackCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!lifecycleToken.IsCancellationRequested)
                {
                    // 同一ジオメトリ等で再配信が発生しないケースがあるため非致命として続行する
                }

                await CloseQuietlyAsync(ws).ConfigureAwait(false);

                AppLogger.Log(null, HAP_LogTriggers.TagLinkService,
                    $"[CurrentBackend] Synced {geometry.NumDevices} device(s) geometry to autd3-simulator ({wsUri}).");
                return true;
            }
            catch (OperationCanceledException) when (lifecycleToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning(null, HAP_LogTriggers.TagLinkService,
                    $"[CurrentBackend] Failed to auto-sync geometry to autd3-simulator ({wsUri}): {ex.Message}. Proceeding with UDP open.");
                return false;
            }
        }

        private static async Task WaitForGeometryMessageAsync(ClientWebSocket ws, byte[] buffer, CancellationToken token)
        {
            var segment = new ArraySegment<byte>(buffer);
            var prefixBuffer = new byte[PrefixInspectBytes];

            while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                int prefixLength = 0;
                WebSocketReceiveResult result;

                do
                {
                    result = await ws.ReceiveAsync(segment, token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    if (result.MessageType == WebSocketMessageType.Text && prefixLength < PrefixInspectBytes && result.Count > 0)
                    {
                        int toCopy = Math.Min(result.Count, PrefixInspectBytes - prefixLength);
                        Buffer.BlockCopy(buffer, 0, prefixBuffer, prefixLength, toCopy);
                        prefixLength += toCopy;
                    }
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text && prefixLength > 0)
                {
                    string head = Encoding.UTF8.GetString(prefixBuffer, 0, prefixLength);
                    if (head.Contains("\"type\":\"geometry\"", StringComparison.Ordinal) ||
                        head.Contains("\"type\": \"geometry\"", StringComparison.Ordinal))
                    {
                        return;
                    }
                }
            }
        }

        private static async Task CloseQuietlyAsync(ClientWebSocket ws)
        {
            if (ws.State != WebSocketState.Open)
            {
                return;
            }

            try
            {
                using var closeCts = new CancellationTokenSource(CloseTimeout);
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, closeCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // クローズ時のタイムアウトや切断競合は無視する
            }
        }

        private static Uri BuildWebSocketUri(string linkTarget)
        {
            string host = ExtractHost(linkTarget);
            if (string.IsNullOrEmpty(host) ||
                string.Equals(host, "::1", StringComparison.Ordinal) ||
                string.Equals(host, "127.0.0.1", StringComparison.Ordinal) ||
                string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                host = "127.0.0.1";
            }
            else if (host.IndexOf(':') >= 0 && !host.StartsWith("[", StringComparison.Ordinal))
            {
                host = $"[{host}]";
            }

            return new Uri($"ws://{host}:{DefaultSimulatorHttpPort}/ws");
        }

        private static string ExtractHost(string linkTarget)
        {
            if (string.IsNullOrWhiteSpace(linkTarget))
            {
                return string.Empty;
            }

            string trimmed = linkTarget.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                int closeBracket = trimmed.IndexOf(']');
                if (closeBracket > 1)
                {
                    return trimmed.Substring(1, closeBracket - 1);
                }
                return string.Empty;
            }

            int colonIdx = trimmed.IndexOf(':');
            if (colonIdx > 0 && trimmed.IndexOf(':', colonIdx + 1) < 0)
            {
                return trimmed.Substring(0, colonIdx);
            }

            return trimmed;
        }
    }
}
#endif

