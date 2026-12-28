using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace Augenzeuge
{
    // The keys of plugin and backend do not match. Retrying is pointless, so the plugin switches itself off.
    internal sealed class KeyMismatchException : Exception
    {
        public KeyMismatchException(string message) : base(message) { }
    }

    internal sealed class Channel : IDisposable
    {
        private static readonly byte[] BackendKeys = Convert.FromBase64String(BuiltIn("BackendKey"));
        private static readonly byte[] BackendKey = Slice(BackendKeys, 0, 32); // X25519, for encryption
        private static readonly byte[] BackendSigner = Slice(BackendKeys, 32, 32); // Ed25519, for the signature on replies

        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        private readonly Identity _identity;
        private readonly X25519PrivateKeyParameters _key;

        public string Url { get; } = BuiltIn("BackendUrl").TrimEnd('/');
        public string ServerId => _identity.Id;
        // Key from an old connection code: with it the backend takes over the existing entry.
        public string OldKey => _identity.OldKey;

        public Channel(Identity identity)
        {
            _identity = identity;
            _key = new X25519PrivateKeyParameters(Convert.FromBase64String(identity.Key), 0);
        }

        public void Accepted() => _identity.ForgetOldKey();

        // Request and reply are signed together, so an old reply never fits a new request.
        private static bool SignedByBackend(string id, byte[] request, byte[] reply, byte[] signature)
        {
            using var sha = SHA256.Create();
            byte[] text = Concat(Utf8("ccs2|reply|" + id + "|"), sha.ComputeHash(request), reply);
            var signer = new Ed25519Signer();
            signer.Init(false, new Ed25519PublicKeyParameters(BackendSigner, 0));
            signer.BlockUpdate(text, 0, text.Length);
            return signer.VerifySignature(signature);
        }

        private static string BuiltIn(string name) =>
            typeof(Channel).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == name).Value;

        private static byte[] Agree(X25519PrivateKeyParameters key)
        {
            var agreement = new X25519Agreement();
            agreement.Init(key);
            var secret = new byte[agreement.AgreementSize];
            agreement.CalculateAgreement(new X25519PublicKeyParameters(BackendKey, 0), secret, 0);
            return secret;
        }

        public async Task<byte[]> Send(byte[] plain)
        {
            string id = ServerId;
            var once = new X25519PrivateKeyParameters(new SecureRandom());
            byte[] e = once.GeneratePublicKey().GetEncoded(), p = _key.GeneratePublicKey().GetEncoded();
            byte[] master = Hmac(Utf8("ccs2|x25519"), Agree(once), Agree(_key), e, p, BackendKey, Utf8(id));
            byte[] sendEnc = Hmac(master, Utf8("ccs2|c2s-enc")), sendMac = Hmac(master, Utf8("ccs2|c2s-mac"));
            byte[] recvEnc = Hmac(master, Utf8("ccs2|s2c-enc")), recvMac = Hmac(master, Utf8("ccs2|s2c-mac"));

            byte[] iv = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(iv);
            byte[] ct;
            using (Aes aes = NewAes(sendEnc, iv))
            using (ICryptoTransform enc = aes.CreateEncryptor())
                ct = enc.TransformFinalBlock(plain, 0, plain.Length);
            byte[] mac = Hmac(sendMac, Utf8("ccs2|c2s|" + id + "|"), iv, ct);

            byte[] request = Concat(iv, ct, mac);
            string body = "{\"v\":2,\"s\":" + JsonSerializer.Serialize(id) + ",\"e\":\"" + Convert.ToBase64String(e) + "\",\"p\":\"" + Convert.ToBase64String(p) + "\",\"d\":\"" + Convert.ToBase64String(request) + "\"}";
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage res = await _http.PostAsync(Url + "/api/plugin", content).ConfigureAwait(false);
            if ((int)res.StatusCode == 403)
            {
                string answer = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (answer.Contains("\"key\""))
                    throw new KeyMismatchException("The backend key (backend.key) does not match this plugin.");
                if (answer.Contains("\"identity\""))
                    throw new KeyMismatchException("The backend knows this server with a different key (identity.json).");
                throw new UnauthorizedAccessException("The request was rejected (403)."); // e.g. from a proxy in front
            }
            res.EnsureSuccessStatusCode();

            using JsonDocument doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
            byte[] d = Convert.FromBase64String(doc.RootElement.GetProperty("d").GetString());
            if (d.Length < 64)
                throw new InvalidDataException("Incomplete reply.");
            if (!doc.RootElement.TryGetProperty("g", out JsonElement g) || !SignedByBackend(id, request, d, g.GetBytesFromBase64()))
                throw new KeyMismatchException("The signature on the reply is wrong, it does not come from the real backend.");
            byte[] rIv = Slice(d, 0, 16), rCt = Slice(d, 16, d.Length - 48), rMac = Slice(d, d.Length - 32, 32);
            if (!SameBytes(rMac, Hmac(recvMac, Utf8("ccs2|s2c|" + id + "|"), iv, rIv, rCt)))
                throw new InvalidDataException("The reply does not come from the real backend (wrong key).");
            using (Aes aes = NewAes(recvEnc, rIv))
            using (ICryptoTransform dec = aes.CreateDecryptor())
                return dec.TransformFinalBlock(rCt, 0, rCt.Length);
        }

        public void Dispose() => _http.Dispose();

        private static Aes NewAes(byte[] key, byte[] iv)
        {
            Aes aes = Aes.Create();
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = key;
            aes.IV = iv;
            return aes;
        }

        internal static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        internal static byte[] Hmac(byte[] key, params byte[][] parts)
        {
            using var h = new HMACSHA256(key);
            return h.ComputeHash(Concat(parts));
        }

        internal static byte[] FromHex(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++)
                b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        private static byte[] Concat(params byte[][] parts)
        {
            var all = new List<byte>();
            foreach (byte[] p in parts)
                all.AddRange(p);
            return all.ToArray();
        }

        private static byte[] Slice(byte[] b, int offset, int count)
        {
            var r = new byte[count];
            Buffer.BlockCopy(b, offset, r, 0, count);
            return r;
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < a.Length && i < b.Length; i++)
                diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}
