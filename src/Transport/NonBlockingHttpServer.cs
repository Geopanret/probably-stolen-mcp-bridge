using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ProbablyStolen.MCP.Transport
{
    public sealed class HttpRequestData
    {
        public string Method;
        public string Path;
        public string Query;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Body;
    }

    public sealed class HttpResponseData
    {
        public int StatusCode;
        public string ReasonPhrase;
        public string ContentType;
        public string Body;
        public Dictionary<string, string> ExtraHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static HttpResponseData Json(int statusCode, string jsonBody, string reason = null)
        {
            return new HttpResponseData
            {
                StatusCode = statusCode,
                ReasonPhrase = reason ?? DefaultReason(statusCode),
                ContentType = "application/json; charset=utf-8",
                Body = jsonBody ?? string.Empty
            };
        }

        public static HttpResponseData Empty(int statusCode, string reason = null)
        {
            return new HttpResponseData
            {
                StatusCode = statusCode,
                ReasonPhrase = reason ?? DefaultReason(statusCode),
                ContentType = "text/plain; charset=utf-8",
                Body = string.Empty
            };
        }

        private static string DefaultReason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 202: return "Accepted";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 413: return "Payload Too Large";
                case 500: return "Internal Server Error";
                case 503: return "Service Unavailable";
                default: return "OK";
            }
        }
    }

    /// <summary>
    /// Zero-thread, non-blocking loopback-only HTTP/1.1 server driven by Unity Update().
    /// Supports both immediate responses (GET) and frame-spanning pending responses (POST coroutines)
    /// without blocking Unity's render loop or spawning background threads.
    /// </summary>
    public sealed class NonBlockingHttpServer
    {
        private const int MaxRequestBytes = 1024 * 1024; // 1 MiB
        private const double ReadTimeoutSeconds = 10.0;
        private const double PendingResponseTimeoutSeconds = 35.0;
        private const int MaxAcceptPerPoll = 16;

        private sealed class ClientConnection
        {
            public Socket Socket;
            public MemoryStream Buffer = new MemoryStream();
            public DateTime CreatedUtc = DateTime.UtcNow;
            public int HeaderEndIndex = -1;
            public int ExpectedBodyLength = -1;
            public bool IsChunked;
            public bool Dispatched;
            public bool Responded;
            public DateTime DispatchedUtc;
        }

        private readonly Action<HttpRequestData, Action<HttpResponseData>> _handleRequestAsync;
        private readonly Func<string> _getBearerToken;
        private readonly Action<string> _logInfo;
        private readonly Action<string> _logWarn;
        private readonly Action<string> _logError;

        private TcpListener _listener;
        private readonly List<ClientConnection> _clients = new List<ClientConnection>();
        private readonly byte[] _readChunk = new byte[8192];

        public bool IsListening => _listener != null;
        public int Port { get; private set; }

        public NonBlockingHttpServer(
            Func<HttpRequestData, HttpResponseData> handleRequest,
            Func<string> getBearerToken = null,
            Action<string> logInfo = null,
            Action<string> logWarn = null,
            Action<string> logError = null)
            : this((req, respond) => respond(handleRequest(req)), getBearerToken, logInfo, logWarn, logError)
        {
            if (handleRequest == null) throw new ArgumentNullException(nameof(handleRequest));
        }

        public NonBlockingHttpServer(
            Action<HttpRequestData, Action<HttpResponseData>> handleRequestAsync,
            Func<string> getBearerToken = null,
            Action<string> logInfo = null,
            Action<string> logWarn = null,
            Action<string> logError = null)
        {
            _handleRequestAsync = handleRequestAsync ?? throw new ArgumentNullException(nameof(handleRequestAsync));
            _getBearerToken = getBearerToken;
            _logInfo = logInfo;
            _logWarn = logWarn;
            _logError = logError;
        }

        public bool Start(int port)
        {
            Stop();
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start(32);
                listener.Server.Blocking = false;
                _listener = listener;
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _logInfo?.Invoke("MCP HTTP server listening on http://127.0.0.1:" + Port + "/mcp");
                return true;
            }
            catch (Exception ex)
            {
                _logError?.Invoke("Failed to start MCP HTTP server on 127.0.0.1:" + port + " - " + ex.Message);
                Stop();
                return false;
            }
        }

        public void Stop()
        {
            for (int i = 0; i < _clients.Count; i++)
            {
                CloseClient(_clients[i]);
            }
            _clients.Clear();

            if (_listener != null)
            {
                try { _listener.Stop(); } catch { }
                _listener = null;
                _logInfo?.Invoke("MCP HTTP server stopped.");
            }
            Port = 0;
        }

        public void PollOnce()
        {
            if (_listener == null) return;

            AcceptPendingClients();
            ProcessActiveClients();
        }

        private void AcceptPendingClients()
        {
            int accepted = 0;
            try
            {
                while (accepted < MaxAcceptPerPoll && _listener != null && _listener.Pending())
                {
                    Socket client = _listener.AcceptSocket();
                    client.Blocking = false;
                    client.NoDelay = true;
                    _clients.Add(new ClientConnection { Socket = client });
                    accepted++;
                }
            }
            catch (SocketException ex)
            {
                if (ex.SocketErrorCode != SocketError.WouldBlock)
                    _logWarn?.Invoke("Accept socket warning: " + ex.Message);
            }
            catch (Exception ex)
            {
                _logWarn?.Invoke("Accept client error: " + ex.Message);
            }
        }

        private void ProcessActiveClients()
        {
            DateTime now = DateTime.UtcNow;
            for (int i = _clients.Count - 1; i >= 0; i--)
            {
                ClientConnection conn = _clients[i];
                bool remove = false;

                try
                {
                    if (conn.Responded)
                    {
                        remove = true;
                    }
                    else if (conn.Dispatched)
                    {
                        if ((now - conn.DispatchedUtc).TotalSeconds > PendingResponseTimeoutSeconds)
                        {
                            SendAndComplete(conn, HttpResponseData.Json(504, "{\"error\":\"Gateway timeout waiting for game action\"}"));
                            remove = true;
                        }
                    }
                    else if ((now - conn.CreatedUtc).TotalSeconds > ReadTimeoutSeconds)
                    {
                        remove = true;
                    }
                    else
                    {
                        remove = PollClientRead(conn);
                    }
                }
                catch (Exception ex)
                {
                    _logWarn?.Invoke("Client processing error: " + ex.Message);
                    remove = true;
                }

                if (remove)
                {
                    CloseClient(conn);
                    _clients.RemoveAt(i);
                }
            }
        }

        private bool PollClientRead(ClientConnection conn)
        {
            Socket sock = conn.Socket;
            if (sock == null || !sock.Connected)
                return true;

            while (sock.Poll(0, SelectMode.SelectRead))
            {
                int available = sock.Available;
                if (available == 0)
                {
                    TryDispatchIfComplete(conn, forceComplete: true);
                    return conn.Responded || !conn.Dispatched;
                }

                int toRead = available > _readChunk.Length ? _readChunk.Length : available;
                SocketError err;
                int read = sock.Receive(_readChunk, 0, toRead, SocketFlags.None, out err);
                if (err == SocketError.WouldBlock)
                    break;
                if (err != SocketError.Success || read <= 0)
                    return true;

                if (conn.Buffer.Length + read > MaxRequestBytes)
                {
                    SendAndComplete(conn, HttpResponseData.Json(413, "{\"error\":\"Payload too large\"}"));
                    return true;
                }

                conn.Buffer.Write(_readChunk, 0, read);
            }

            TryDispatchIfComplete(conn, forceComplete: false);
            return conn.Responded;
        }

        private void TryDispatchIfComplete(ClientConnection conn, bool forceComplete)
        {
            if (conn.Dispatched) return;

            byte[] data = conn.Buffer.GetBuffer();
            int len = (int)conn.Buffer.Length;
            if (len == 0) return;

            if (conn.HeaderEndIndex < 0)
            {
                int sep = FindHeaderSeparator(data, len);
                if (sep < 0) return;

                conn.HeaderEndIndex = sep + 4;
                string headerText = Encoding.ASCII.GetString(data, 0, sep);
                ParseHeaderHints(headerText, conn);
            }

            int bodyStart = conn.HeaderEndIndex;
            int bodyBytesReceived = len - bodyStart;

            if (conn.IsChunked)
            {
                if (!TryDecodeChunkedBody(data, bodyStart, bodyBytesReceived, out string decodedBody))
                    return;
                DispatchParsedRequest(conn, decodedBody);
                return;
            }

            int expected = conn.ExpectedBodyLength >= 0 ? conn.ExpectedBodyLength : 0;
            if (bodyBytesReceived < expected && !forceComplete)
                return;

            int actualBodyLen = bodyBytesReceived < expected ? bodyBytesReceived : expected;
            string bodyText = actualBodyLen > 0
                ? Encoding.UTF8.GetString(data, bodyStart, actualBodyLen)
                : string.Empty;

            DispatchParsedRequest(conn, bodyText);
        }

        private void DispatchParsedRequest(ClientConnection conn, string bodyText)
        {
            conn.Dispatched = true;
            conn.DispatchedUtc = DateTime.UtcNow;

            byte[] data = conn.Buffer.GetBuffer();
            string headerText = Encoding.ASCII.GetString(data, 0, conn.HeaderEndIndex - 4);
            HttpRequestData req = ParseRequest(headerText, bodyText);

            if (req == null)
            {
                SendAndComplete(conn, HttpResponseData.Json(400, "{\"error\":\"Malformed HTTP request\"}"));
                return;
            }

            if (string.Equals(req.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                SendAndComplete(conn, HttpResponseData.Empty(204));
                return;
            }

            string expectedToken = _getBearerToken != null ? _getBearerToken() : string.Empty;
            if (!string.IsNullOrEmpty(expectedToken))
            {
                req.Headers.TryGetValue("Authorization", out string authHeader);
                string expectedHeader = "Bearer " + expectedToken;
                if (!string.Equals(authHeader, expectedHeader, StringComparison.Ordinal))
                {
                    SendAndComplete(conn, HttpResponseData.Json(401, "{\"error\":\"Unauthorized\"}"));
                    return;
                }
            }

            try
            {
                _handleRequestAsync(req, resp => SendAndComplete(conn, resp ?? HttpResponseData.Empty(204)));
            }
            catch (Exception ex)
            {
                _logError?.Invoke("Unhandled MCP request error: " + ex);
                SendAndComplete(conn, HttpResponseData.Json(500, "{\"error\":\"Internal server error\"}"));
            }
        }

        private void SendAndComplete(ClientConnection conn, HttpResponseData resp)
        {
            if (conn == null || conn.Responded) return;
            conn.Responded = true;
            SendResponse(conn.Socket, resp);
            CloseClient(conn);
        }

        private static HttpRequestData ParseRequest(string headerText, string bodyText)
        {
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;

            string[] reqLine = lines[0].Split(' ');
            if (reqLine.Length < 2) return null;

            string rawTarget = reqLine[1];
            string path = rawTarget;
            string query = string.Empty;
            int qIdx = rawTarget.IndexOf('?');
            if (qIdx >= 0)
            {
                path = rawTarget.Substring(0, qIdx);
                query = rawTarget.Substring(qIdx + 1);
            }

            var req = new HttpRequestData
            {
                Method = reqLine[0].Trim().ToUpperInvariant(),
                Path = path,
                Query = query,
                Body = bodyText ?? string.Empty
            };

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string key = lines[i].Substring(0, colon).Trim();
                string val = lines[i].Substring(colon + 1).Trim();
                req.Headers[key] = val;
            }

            return req;
        }

        private static void ParseHeaderHints(string headerText, ClientConnection conn)
        {
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string key = lines[i].Substring(0, colon).Trim();
                string val = lines[i].Substring(colon + 1).Trim();

                if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(val, out int parsed) && parsed >= 0)
                        conn.ExpectedBodyLength = parsed;
                }
                else if (key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                {
                    if (val.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
                        conn.IsChunked = true;
                }
            }
        }

        private static bool TryDecodeChunkedBody(byte[] data, int offset, int length, out string body)
        {
            body = null;
            var output = new MemoryStream();
            int pos = offset;
            int end = offset + length;

            while (pos < end)
            {
                int lineEnd = FindCrlf(data, pos, end);
                if (lineEnd < 0) return false;

                string sizeLine = Encoding.ASCII.GetString(data, pos, lineEnd - pos).Trim();
                int semi = sizeLine.IndexOf(';');
                if (semi >= 0) sizeLine = sizeLine.Substring(0, semi).Trim();

                if (!int.TryParse(sizeLine, System.Globalization.NumberStyles.HexNumber, null, out int chunkSize) || chunkSize < 0)
                    return false;

                pos = lineEnd + 2;
                if (chunkSize == 0)
                {
                    if (pos + 2 > end) return false;
                    body = Encoding.UTF8.GetString(output.ToArray());
                    return true;
                }

                if (pos + chunkSize + 2 > end) return false;
                output.Write(data, pos, chunkSize);
                pos += chunkSize + 2;
            }

            return false;
        }

        private static int FindHeaderSeparator(byte[] buffer, int length)
        {
            for (int i = 0; i <= length - 4; i++)
            {
                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private static int FindCrlf(byte[] buffer, int start, int end)
        {
            for (int i = start; i <= end - 2; i++)
            {
                if (buffer[i] == 13 && buffer[i + 1] == 10)
                    return i;
            }
            return -1;
        }

        private void SendResponse(Socket sock, HttpResponseData resp)
        {
            if (sock == null) return;
            try
            {
                byte[] bodyBytes = string.IsNullOrEmpty(resp.Body)
                    ? Array.Empty<byte>()
                    : Encoding.UTF8.GetBytes(resp.Body);

                var sb = new StringBuilder();
                sb.Append("HTTP/1.1 ").Append(resp.StatusCode).Append(' ').Append(resp.ReasonPhrase ?? "OK").Append("\r\n");
                sb.Append("Content-Type: ").Append(resp.ContentType ?? "application/json; charset=utf-8").Append("\r\n");
                sb.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
                sb.Append("Access-Control-Allow-Origin: *\r\n");
                sb.Append("Access-Control-Allow-Methods: GET, POST, DELETE, OPTIONS\r\n");
                sb.Append("Access-Control-Allow-Headers: Content-Type, Authorization, Mcp-Session-Id, Accept\r\n");
                sb.Append("Access-Control-Expose-Headers: Mcp-Session-Id\r\n");

                if (resp.ExtraHeaders != null)
                {
                    foreach (var kv in resp.ExtraHeaders)
                    {
                        sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
                    }
                }

                sb.Append("Connection: close\r\n\r\n");

                byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
                sock.Blocking = true;
                sock.SendTimeout = 5000;
                SendAll(sock, headerBytes);
                if (bodyBytes.Length > 0)
                    SendAll(sock, bodyBytes);
            }
            catch (Exception ex)
            {
                _logWarn?.Invoke("Failed to write HTTP response: " + ex.Message);
            }
        }

        private static void SendAll(Socket sock, byte[] data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                int sent = sock.Send(data, offset, data.Length - offset, SocketFlags.None);
                if (sent <= 0) break;
                offset += sent;
            }
        }

        private static void CloseClient(ClientConnection conn)
        {
            if (conn == null) return;
            try { conn.Socket?.Shutdown(SocketShutdown.Both); } catch { }
            try { conn.Socket?.Close(); } catch { }
            conn.Socket = null;
            try { conn.Buffer?.Dispose(); } catch { }
        }
    }
}
