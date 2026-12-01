using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Kerf.Services
{
    /// <summary>
    /// Opens Kerf's official desktop auth portal and receives its Firebase token
    /// callback on a temporary loopback port.
    /// </summary>
    public sealed class KerfDesktopAuthClient
    {
        public const string PortalUrl = "https://kerf-70d15.web.app/auth/desktop";
        private const string ExpectedOrigin = "https://kerf-70d15.web.app";
        private const int MaximumRequestBytes = 1024 * 1024;
        private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);

        private sealed class LoopbackRequest
        {
            public string Method;
            public string Target;
            public string Origin;
            public string Body;
        }

        public async Task<AccountSession> SignInWithWebsiteAsync(CancellationToken cancellationToken)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                string state = CreateState();
                string authorizationUrl = PortalUrl + "?port=" + port.ToString(CultureInfo.InvariantCulture) +
                    "&state=" + Uri.EscapeDataString(state);

                cancellationToken.ThrowIfCancellationRequested();
                Process.Start(new ProcessStartInfo(authorizationUrl) { UseShellExecute = true });

                DateTime deadline = DateTime.UtcNow.Add(SignInTimeout);
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    TimeSpan remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero) throw new TimeoutException("Kerf sign-in expired. Start sign-in again to retry.");

                    Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();
                    Task timeoutTask = Task.Delay(remaining, cancellationToken);
                    Task completedTask = await Task.WhenAny(acceptTask, timeoutTask).ConfigureAwait(false);
                    if (completedTask != acceptTask)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new TimeoutException("Kerf sign-in expired. Start sign-in again to retry.");
                    }

                    using (TcpClient client = await acceptTask.ConfigureAwait(false))
                    {
                        LoopbackRequest request = null;
                        Exception readError = null;
                        try
                        {
                            request = await ReadRequestAsync(client.GetStream(), cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception exception)
                        {
                            readError = exception;
                        }
                        if (readError != null)
                        {
                            if (readError is OperationCanceledException) throw readError;
                            await WriteResponseAsync(client.GetStream(), 400, "Bad request", null).ConfigureAwait(false);
                            continue;
                        }

                        if (string.Equals(request.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteResponseAsync(client.GetStream(), 204, "", request.Origin).ConfigureAwait(false);
                            continue;
                        }

                        Uri requestUri;
                        if (!TryGetCallbackUri(request.Target, port, out requestUri) ||
                            (requestUri.AbsolutePath != "/callback" && requestUri.AbsolutePath != "/callback/"))
                        {
                            await WriteResponseAsync(client.GetStream(), 404, "Not found", request.Origin).ConfigureAwait(false);
                            continue;
                        }

                        if (!string.IsNullOrEmpty(request.Origin) &&
                            !string.Equals(request.Origin, ExpectedOrigin, StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteResponseAsync(client.GetStream(), 403, "Origin not allowed", request.Origin).ConfigureAwait(false);
                            continue;
                        }

                        Dictionary<string, object> values = ParseCallbackValues(requestUri, request.Body);
                        string returnedState = GetString(values, "state");
                        if (!FixedTimeEquals(state, returnedState))
                        {
                            await WriteResponseAsync(client.GetStream(), 403, "Sign-in state did not match", request.Origin).ConfigureAwait(false);
                            continue;
                        }

                        string error = GetString(values, "error");
                        if (!string.IsNullOrEmpty(error))
                        {
                            await WriteResponseAsync(client.GetStream(), 400, "Sign-in was not completed", request.Origin).ConfigureAwait(false);
                            throw new InvalidOperationException("Kerf sign-in was not completed: " + error);
                        }

                        string token = FirstString(values, "token", "idToken", "id_token");
                        string uid = FirstString(values, "uid", "localId", "user_id");
                        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(uid))
                        {
                            await WriteResponseAsync(client.GetStream(), 400, "Sign-in response was incomplete", request.Origin).ConfigureAwait(false);
                            continue;
                        }

                        AccountSession session = CreateSession(values, token, uid);
                        await WriteResponseAsync(client.GetStream(), 200, "Kerf Studio is connected. You can return to the app.", request.Origin).ConfigureAwait(false);
                        return session;
                    }
                }
            }
            finally
            {
                listener.Stop();
            }
        }

        private static string CreateState()
        {
            byte[] bytes = new byte[32];
            using (RandomNumberGenerator generator = RandomNumberGenerator.Create()) generator.GetBytes(bytes);
            var builder = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) builder.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        private static bool FixedTimeEquals(string expected, string actual)
        {
            if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(actual) || expected.Length != actual.Length) return false;
            int difference = 0;
            for (int i = 0; i < expected.Length; i++) difference |= expected[i] ^ actual[i];
            return difference == 0;
        }

        private static async Task<LoopbackRequest> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            using (var bytes = new MemoryStream())
            {
                byte[] chunk = new byte[4096];
                int headerEnd = -1;
                int contentLength = 0;
                string headerText = null;

                while (true)
                {
                    int read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false);
                    if (read <= 0) throw new IOException("The loopback connection closed before the request was complete.");
                    bytes.Write(chunk, 0, read);
                    if (bytes.Length > MaximumRequestBytes) throw new InvalidDataException("The loopback request was too large.");

                    byte[] current = bytes.ToArray();
                    if (headerEnd < 0)
                    {
                        headerEnd = FindHeaderEnd(current);
                        if (headerEnd >= 0)
                        {
                            headerText = Encoding.ASCII.GetString(current, 0, headerEnd);
                            contentLength = GetContentLength(headerText);
                            if (contentLength < 0 || contentLength > MaximumRequestBytes)
                                throw new InvalidDataException("The loopback request length was invalid.");
                        }
                    }

                    if (headerEnd >= 0 && bytes.Length >= headerEnd + 4 + contentLength) break;
                }

                byte[] requestBytes = bytes.ToArray();
                string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0) throw new InvalidDataException("The loopback request line was missing.");
                string[] requestParts = lines[0].Split(new[] { ' ' }, 3);
                if (requestParts.Length < 2) throw new InvalidDataException("The loopback request line was invalid.");

                var request = new LoopbackRequest
                {
                    Method = requestParts[0],
                    Target = requestParts[1],
                    Body = contentLength == 0 ? string.Empty : Encoding.UTF8.GetString(requestBytes, headerEnd + 4, contentLength)
                };
                for (int i = 1; i < lines.Length; i++)
                {
                    int separator = lines[i].IndexOf(':');
                    if (separator <= 0) continue;
                    string name = lines[i].Substring(0, separator).Trim();
                    if (string.Equals(name, "Origin", StringComparison.OrdinalIgnoreCase))
                        request.Origin = lines[i].Substring(separator + 1).Trim();
                }
                return request;
            }
        }

        private static int FindHeaderEnd(byte[] bytes)
        {
            for (int i = 0; i <= bytes.Length - 4; i++)
            {
                if (bytes[i] == 13 && bytes[i + 1] == 10 && bytes[i + 2] == 13 && bytes[i + 3] == 10) return i;
            }
            return -1;
        }

        private static int GetContentLength(string headers)
        {
            string[] lines = headers.Split(new[] { "\r\n" }, StringSplitOptions.None);
            for (int i = 1; i < lines.Length; i++)
            {
                int separator = lines[i].IndexOf(':');
                if (separator <= 0 || !string.Equals(lines[i].Substring(0, separator).Trim(), "Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                int length;
                return int.TryParse(lines[i].Substring(separator + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out length) ? length : -1;
            }
            return 0;
        }

        private static bool TryGetCallbackUri(string target, int port, out Uri callbackUri)
        {
            callbackUri = null;
            if (string.IsNullOrWhiteSpace(target) || !target.StartsWith("/", StringComparison.Ordinal)) return false;
            Uri baseUri = new Uri("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/", UriKind.Absolute);
            return Uri.TryCreate(baseUri, target, out callbackUri) &&
                string.Equals(callbackUri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
                callbackUri.Port == port;
        }

        private static Dictionary<string, object> ParseCallbackValues(Uri requestUri, string body)
        {
            var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            string query = requestUri.Query;
            if (query.StartsWith("?", StringComparison.Ordinal)) query = query.Substring(1);
            string[] pairs = query.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string pair in pairs)
            {
                int separator = pair.IndexOf('=');
                string key = DecodeComponent(separator < 0 ? pair : pair.Substring(0, separator));
                string value = DecodeComponent(separator < 0 ? string.Empty : pair.Substring(separator + 1));
                if (!values.ContainsKey(key)) values[key] = value;
            }

            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    var serializer = new JavaScriptSerializer { MaxJsonLength = MaximumRequestBytes, RecursionLimit = 32 };
                    object parsed = serializer.DeserializeObject(body);
                    Dictionary<string, object> payload = FindPayload(parsed, 0);
                    if (payload != null)
                    {
                        foreach (KeyValuePair<string, object> pair in payload)
                            if (!values.ContainsKey(pair.Key)) values[pair.Key] = pair.Value;
                    }
                }
                catch (ArgumentException)
                {
                    // The documented Kerf portal uses query parameters. Ignore an optional
                    // unrecognized body and continue with the query callback contract.
                }
            }
            return values;
        }

        private static Dictionary<string, object> FindPayload(object value, int depth)
        {
            if (depth > 8 || value == null) return null;
            var dictionary = value as Dictionary<string, object>;
            if (dictionary != null)
            {
                foreach (KeyValuePair<string, object> pair in dictionary)
                {
                    if (string.Equals(pair.Key, "token", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(pair.Key, "idToken", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(pair.Key, "id_token", StringComparison.OrdinalIgnoreCase)) return dictionary;
                }
                foreach (object nested in dictionary.Values)
                {
                    Dictionary<string, object> result = FindPayload(nested, depth + 1);
                    if (result != null) return result;
                }
            }
            var array = value as object[];
            if (array != null)
            {
                foreach (object nested in array)
                {
                    Dictionary<string, object> result = FindPayload(nested, depth + 1);
                    if (result != null) return result;
                }
            }
            return null;
        }

        private static string DecodeComponent(string value)
        {
            return Uri.UnescapeDataString((value ?? string.Empty).Replace("+", " "));
        }

        private static string GetString(IDictionary<string, object> values, string key)
        {
            object value;
            return values != null && values.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture)
                : null;
        }

        private static string FirstString(IDictionary<string, object> values, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                string value = GetString(values, keys[i]);
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
            return null;
        }

        private static AccountSession CreateSession(IDictionary<string, object> values, string token, string uid)
        {
            int expiresIn = 3600;
            int parsedExpires;
            string expiresText = FirstString(values, "expiresIn", "expires_in");
            if (!string.IsNullOrEmpty(expiresText) && int.TryParse(expiresText, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedExpires))
                expiresIn = Math.Max(60, parsedExpires);

            return new AccountSession
            {
                AccessToken = token,
                RefreshToken = FirstString(values, "refreshToken", "refresh_token"),
                ExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresIn),
                Account = new AccountProfile
                {
                    Id = uid,
                    Email = FirstString(values, "email"),
                    DisplayName = FirstString(values, "displayName", "display_name"),
                    PhotoUrl = FirstString(values, "photoURL", "photoUrl", "photo_url")
                }
            };
        }

        private static async Task WriteResponseAsync(NetworkStream stream, int statusCode, string message, string origin)
        {
            string statusText = statusCode == 204 ? "No Content" : statusCode == 200 ? "OK" : statusCode == 403 ? "Forbidden" : statusCode == 404 ? "Not Found" : "Bad Request";
            string bodyText = statusCode == 204 ? string.Empty :
                "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"referrer\" content=\"no-referrer\"><title>Kerf Studio</title></head>" +
                "<body style=\"margin:0;background:#181a1e;color:#f2f4f6;font:16px Segoe UI,Arial,sans-serif;display:grid;place-items:center;min-height:100vh\"><main style=\"max-width:440px;padding:32px;text-align:center\"><h1 style=\"font-size:24px\">Kerf Studio</h1><p>" +
                WebUtility.HtmlEncode(message) + "</p></main></body></html>";
            byte[] body = Encoding.UTF8.GetBytes(bodyText);
            var headers = new StringBuilder();
            headers.Append("HTTP/1.1 ").Append(statusCode.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(statusText).Append("\r\n");
            headers.Append("Content-Type: text/html; charset=utf-8\r\n");
            headers.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            headers.Append("Connection: close\r\nCache-Control: no-store\r\nPragma: no-cache\r\n");
            if (!string.IsNullOrEmpty(origin) && string.Equals(origin, ExpectedOrigin, StringComparison.OrdinalIgnoreCase))
            {
                headers.Append("Access-Control-Allow-Origin: ").Append(ExpectedOrigin).Append("\r\n");
                headers.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
                headers.Append("Access-Control-Allow-Headers: Content-Type\r\n");
                headers.Append("Access-Control-Allow-Private-Network: true\r\n");
                headers.Append("Vary: Origin\r\n");
            }
            headers.Append("\r\n");

            byte[] headerBytes = Encoding.ASCII.GetBytes(headers.ToString());
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length).ConfigureAwait(false);
            if (body.Length > 0) await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }
    }
}
