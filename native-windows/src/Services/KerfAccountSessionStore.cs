using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Kerf.Services
{
    /// <summary>
    /// Persists Kerf account tokens encrypted for the current Windows user.
    /// </summary>
    public static class KerfAccountSessionStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("KerfStudio.AccountSession.v1");

        public static AccountSession Load()
        {
            string path = GetSessionPath();
            if (!File.Exists(path)) return null;

            byte[] encrypted = File.ReadAllBytes(path);
            byte[] plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            string json = Encoding.UTF8.GetString(plain);
            return new JavaScriptSerializer().Deserialize<AccountSession>(json);
        }

        public static void Save(AccountSession session)
        {
            if (session == null) throw new ArgumentNullException("session");
            if (string.IsNullOrWhiteSpace(session.AccessToken)) throw new ArgumentException("The account session has no ID token.", "session");

            string directory = Path.GetDirectoryName(GetSessionPath());
            Directory.CreateDirectory(directory);

            string json = new JavaScriptSerializer().Serialize(session);
            byte[] plain = Encoding.UTF8.GetBytes(json);
            byte[] encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            string path = GetSessionPath();
            string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporaryPath, encrypted);
                if (File.Exists(path)) File.Replace(temporaryPath, path, null);
                else File.Move(temporaryPath, path);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }

        public static void Clear()
        {
            string path = GetSessionPath();
            if (File.Exists(path)) File.Delete(path);
        }

        private static string GetSessionPath()
        {
            string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localData, "KerfStudio", "account.session");
        }
    }
}
