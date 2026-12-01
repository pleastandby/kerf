using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Kerf.Services
{
    /// <summary>
    /// Firebase Auth operations used by the Kerf desktop client. Interactive sign-in
    /// normally runs through the Kerf website; email/password REST sign-in is available
    /// for headless integrations.
    /// </summary>
    public interface IKerfAccountClient
    {
        Task<AccountSession> SignInWithEmailPasswordAsync(string email, string password, CancellationToken cancellationToken);
        Task<AccountSession> RefreshSessionAsync(string refreshToken, AccountProfile account, CancellationToken cancellationToken);
        Task<AccountProfile> GetCurrentAccountAsync(string accessToken, CancellationToken cancellationToken);
        Task<IList<AccountNotification>> GetNotificationsAsync(string accessToken, CancellationToken cancellationToken);
        Task<AccountRelease> GetLatestReleaseAsync(string accessToken, CancellationToken cancellationToken);
        Task SignOutAsync(string accessToken, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Client for Firebase web-auth configuration used by Kerf's website.
    /// Reads the client API key from runtime configuration (KERF_FIREBASE_API_KEY
    /// or %LOCALAPPDATA%\KerfStudio\firebase.key) instead of embedding keys in source.
    /// </summary>
    public sealed class KerfAccountClient : IKerfAccountClient
    {
        public const string WebsiteAuthUrl = "https://kerf-70d15.web.app/auth/desktop";
        public const string ApiKeyEnvironmentVariable = "KERF_FIREBASE_API_KEY";
        public const string IdentityToolkitBaseUrl = "https://identitytoolkit.googleapis.com/v1/";
        public const string SecureTokenEndpoint = "https://securetoken.googleapis.com/v1/token";
        private const int RequestTimeoutMilliseconds = 20000;
        private readonly string _configuredApiKey;

        public KerfAccountClient(string apiKey = null)
        {
            _configuredApiKey = ResolveApiKey(apiKey);
        }

        public string FirebaseApiKey
        {
            get { return _configuredApiKey; }
        }

        public bool IsConfigured
        {
            get { return !string.IsNullOrWhiteSpace(_configuredApiKey); }
        }

        private static string ResolveApiKey(string explicitKey)
        {
            if (!string.IsNullOrWhiteSpace(explicitKey)) return explicitKey.Trim();

            string envKey = Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(envKey)) return envKey.Trim();

            try
            {
                string keyPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KerfStudio",
                    "firebase.key");
                if (File.Exists(keyPath))
                {
                    string fileKey = File.ReadAllText(keyPath, Encoding.UTF8);
                    if (!string.IsNullOrWhiteSpace(fileKey)) return fileKey.Trim();
                }
            }
            catch { }

            return string.Empty;
        }

        private string RequireApiKey()
        {
            if (string.IsNullOrWhiteSpace(_configuredApiKey))
            {
                throw new InvalidOperationException(
                    "Firebase client configuration is missing. Set " + ApiKeyEnvironmentVariable + " or sign in through Kerf's website.");
            }
            return _configuredApiKey;
        }

        public async Task<AccountSession> SignInWithEmailPasswordAsync(string email, string password, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(email)) throw new ArgumentException("An email address is required.", "email");
            if (string.IsNullOrEmpty(password)) throw new ArgumentException("A password is required.", "password");
            string apiKey = RequireApiKey();

            var payload = new Dictionary<string, object>
            {
                { "email", email.Trim() },
                { "password", password },
                { "returnSecureToken", true }
            };
            Dictionary<string, object> response = await PostJsonAsync(
                IdentityToolkitBaseUrl + "accounts:signInWithPassword?key=" + Uri.EscapeDataString(apiKey),
                payload,
                cancellationToken).ConfigureAwait(false);
            return CreateSession(response, null);
        }

        public async Task<AccountSession> RefreshSessionAsync(string refreshToken, AccountProfile account, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(refreshToken)) throw new ArgumentException("A refresh token is required.", "refreshToken");
            string apiKey = RequireApiKey();
            string body = "grant_type=refresh_token&refresh_token=" + WebUtility.UrlEncode(refreshToken);
            Dictionary<string, object> response = await PostAsync(
                SecureTokenEndpoint + "?key=" + Uri.EscapeDataString(apiKey),
                "application/x-www-form-urlencoded",
                Encoding.UTF8.GetBytes(body),
                cancellationToken).ConfigureAwait(false);
            return CreateSession(response, account);
        }

        public async Task<AccountProfile> GetCurrentAccountAsync(string accessToken, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(accessToken)) throw new ArgumentException("An ID token is required.", "accessToken");
            string apiKey = RequireApiKey();
            var payload = new Dictionary<string, object> { { "idToken", accessToken } };
            Dictionary<string, object> response = await PostJsonAsync(
                IdentityToolkitBaseUrl + "accounts:lookup?key=" + Uri.EscapeDataString(apiKey),
                payload,
                cancellationToken).ConfigureAwait(false);

            object usersValue;
            object[] users = response.TryGetValue("users", out usersValue) ? usersValue as object[] : null;
            if (users == null || users.Length == 0) throw new InvalidOperationException("Kerf did not return an account profile.");
            var user = users[0] as Dictionary<string, object>;
            if (user == null) throw new InvalidOperationException("Kerf returned an invalid account profile.");
            return new AccountProfile
            {
                Id = FirstString(user, "localId", "uid"),
                DisplayName = FirstString(user, "displayName", "display_name"),
                Email = FirstString(user, "email"),
                PhotoUrl = FirstString(user, "photoUrl", "photoURL")
            };
        }

        public Task<IList<AccountNotification>> GetNotificationsAsync(string accessToken, CancellationToken cancellationToken)
        {
            throw CreateOnlineFeaturesNotConfiguredException("Notifications");
        }

        public Task<AccountRelease> GetLatestReleaseAsync(string accessToken, CancellationToken cancellationToken)
        {
            throw CreateOnlineFeaturesNotConfiguredException("Release updates");
        }

        public Task SignOutAsync(string accessToken, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            KerfAccountSessionStore.Clear();
            return Task.FromResult<object>(null);
        }

        private static async Task<Dictionary<string, object>> PostJsonAsync(string url, IDictionary<string, object> payload, CancellationToken cancellationToken)
        {
            var serializer = new JavaScriptSerializer();
            byte[] bytes = Encoding.UTF8.GetBytes(serializer.Serialize(payload));
            return await PostAsync(url, "application/json; charset=utf-8", bytes, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<Dictionary<string, object>> PostAsync(string url, string contentType, byte[] body, CancellationToken cancellationToken)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = contentType;
            request.Accept = "application/json";
            request.Timeout = RequestTimeoutMilliseconds;
            request.ReadWriteTimeout = RequestTimeoutMilliseconds;
            request.ContentLength = body.Length;

            using (cancellationToken.Register(delegate { try { request.Abort(); } catch { } }))
            {
                WebException webException = null;
                try
                {
                    using (Stream requestStream = await request.GetRequestStreamAsync().ConfigureAwait(false))
                        await requestStream.WriteAsync(body, 0, body.Length, cancellationToken).ConfigureAwait(false);

                    using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                        return DeserializeObject(reader.ReadToEnd());
                }
                catch (WebException exception)
                {
                    webException = exception;
                }

                string details = await ReadWebErrorAsync(webException.Response).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException(string.IsNullOrEmpty(details) ? "Kerf authentication failed. Please try again." : details, webException);
            }
        }

        private static async Task<string> ReadWebErrorAsync(WebResponse response)
        {
            if (response == null) return null;
            using (response)
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                string body = await reader.ReadToEndAsync().ConfigureAwait(false);
                try
                {
                    Dictionary<string, object> parsed = DeserializeObject(body);
                    object errorValue;
                    if (parsed.TryGetValue("error", out errorValue))
                    {
                        var error = errorValue as Dictionary<string, object>;
                        if (error != null) return FirstString(error, "message", "status");
                        return Convert.ToString(errorValue, CultureInfo.InvariantCulture);
                    }
                }
                catch (ArgumentException) { }
                return null;
            }
        }

        private static Dictionary<string, object> DeserializeObject(string json)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 32 };
            object value = serializer.DeserializeObject(json);
            var result = value as Dictionary<string, object>;
            if (result == null) throw new InvalidOperationException("Kerf returned an invalid authentication response.");
            return result;
        }

        private static AccountSession CreateSession(IDictionary<string, object> response, AccountProfile previousAccount)
        {
            string token = FirstString(response, "idToken", "id_token");
            if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Kerf did not return an ID token.");

            int expiresIn = 3600;
            int parsedExpires;
            string expiresText = FirstString(response, "expiresIn", "expires_in");
            if (!string.IsNullOrEmpty(expiresText) && int.TryParse(expiresText, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedExpires))
                expiresIn = Math.Max(60, parsedExpires);

            AccountProfile profile = previousAccount ?? new AccountProfile();
            string uid = FirstString(response, "localId", "user_id", "uid");
            string email = FirstString(response, "email");
            string displayName = FirstString(response, "displayName", "display_name");
            string photoUrl = FirstString(response, "photoUrl", "photoURL", "photo_url");
            if (!string.IsNullOrEmpty(uid)) profile.Id = uid;
            if (!string.IsNullOrEmpty(email)) profile.Email = email;
            if (!string.IsNullOrEmpty(displayName)) profile.DisplayName = displayName;
            if (!string.IsNullOrEmpty(photoUrl)) profile.PhotoUrl = photoUrl;

            return new AccountSession
            {
                AccessToken = token,
                RefreshToken = FirstString(response, "refreshToken", "refresh_token"),
                ExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresIn),
                Account = profile
            };
        }

        private static string FirstString(IDictionary<string, object> values, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                object value;
                if (values.TryGetValue(keys[i], out value) && value != null)
                {
                    string text = Convert.ToString(value, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
            }
            return null;
        }

        private static InvalidOperationException CreateOnlineFeaturesNotConfiguredException(string feature)
        {
            return new InvalidOperationException(feature + " are not available until the Kerf website publishes their API endpoints.");
        }
    }

    public sealed class AccountSession
    {
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
        public AccountProfile Account { get; set; }
    }

    public sealed class AccountProfile
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string Email { get; set; }
        public string PhotoUrl { get; set; }
    }

    public sealed class AccountNotification
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public string Url { get; set; }
    }

    public sealed class AccountRelease
    {
        public string Version { get; set; }
        public string Title { get; set; }
        public string Notes { get; set; }
        public DateTime PublishedAtUtc { get; set; }
        public string DownloadUrl { get; set; }
    }
}
