using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Augenzeuge
{
    internal sealed class Identity
    {
        public string Id { get; set; }
        public string Key { get; set; }
        public string OldKey { get; set; }

        private string _file;

        public static Identity Load(string directory)
        {
            string file = Path.Combine(directory, "identity.json");
            // Never replace a broken file silently, or the server would show up as a new one unnoticed
            Identity me = File.Exists(file) ? JsonSerializer.Deserialize<Identity>(File.ReadAllText(file)) : null;
            if (me == null)
            {
                me = new Identity { Key = Convert.ToBase64String(new X25519PrivateKeyParameters(new SecureRandom()).GetEncoded()) };
                if (!me.TakeOldCode(directory))
                    me.Id = Guid.NewGuid().ToString("N").Substring(0, 16);
                me._file = file;
                me.Save();
            }
            me._file = file;
            return me;
        }

        public void ForgetOldKey()
        {
            if (OldKey == null)
                return;
            OldKey = null;
            Save();
        }

        private void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            File.WriteAllText(_file, JsonSerializer.Serialize(this));
        }

        // Up to 1.4 there were connection codes. Their ID stays so sessions and proofs still belong to it.
        private bool TakeOldCode(string directory)
        {
            foreach (string dir in new[] { directory, Path.Combine(Path.GetDirectoryName(directory), "ClipReport") })
                try
                {
                    string config = Path.Combine(dir, "config.yml");
                    string code = File.Exists(config) ? File.ReadAllLines(config).FirstOrDefault(x => x.StartsWith("connection_code:"))?.Substring(16).Trim().Trim('\'', '"') : null;
                    if (code == null || !code.StartsWith("CCS1-", StringComparison.Ordinal))
                        continue;
                    string b64 = code.Substring(5).Replace('-', '+').Replace('_', '/');
                    using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64.PadRight((b64.Length + 3) / 4 * 4, '='))));
                    Id = doc.RootElement.GetProperty("i").GetString();
                    OldKey = doc.RootElement.GetProperty("k").GetString();
                    return true;
                }
                catch (Exception)
                {
                    // unreadable code: treat it as a new server
                }
            return false;
        }
    }
}
