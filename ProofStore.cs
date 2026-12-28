using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using CentralAuth;
using LabApi.Features.Wrappers;
using Org.BouncyCastle.Crypto.Parameters;
using Logger = LabApi.Features.Console.Logger;

namespace Augenzeuge
{
    internal sealed class ProofStore
    {
        private const long Day = 86400000, Keep = 14 * Day; // same as logRetentionDays on the website

        public sealed class Entry
        {
            public string K { get; set; }
            public string Nonce { get; set; }
            public string Token { get; set; }
            public string R { get; set; }
            public string A { get; set; }
            public string E { get; set; }
            public long T { get; set; }
            public bool Dnt { get; set; }
        }

        private readonly string _file, _serverId;
        private readonly object _lock = new object();
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();
        private readonly Dictionary<Player, (SignedToken token, string commit)> _players = new Dictionary<Player, (SignedToken, string)>();
        private long _nextCleanup;

        public ProofStore(string directory, string serverId)
        {
            _serverId = serverId;
            Directory.CreateDirectory(directory);
            _file = Path.Combine(directory, "proofs.jsonl");
            if (File.Exists(_file))
                foreach (string line in File.ReadAllLines(_file))
                    try
                    {
                        Entry e = JsonSerializer.Deserialize<Entry>(line);
                        _entries[e.K] = e;
                    }
                    catch (Exception)
                    {
                        // truncated last line after a crash
                    }
        }

        public int Count
        {
            get { lock (_lock) return _entries.Count; }
        }

        // Hash of this player's token. The proof is built in the background on the first call.
        public string CommitFor(Player p, long now)
        {
            SignedToken signed = p.ReferenceHub.authManager.AuthenticationResponse.SignedAuthToken;
            if (signed?.token == null || signed.signature == null || !(ServerConsole.PublicKey is ECPublicKeyParameters key))
                return null;
            if (_players.TryGetValue(p, out var known) && ReferenceEquals(known.token, signed))
                return known.commit;

            var nonce = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(nonce);
            string commit = Proof.Commit(nonce, signed.token);
            _players[p] = (signed, commit);
            bool dnt = p.DoNotTrack;
            Task.Run(() =>
            {
                try
                {
                    Proof.Result r = Proof.Create(signed.token, signed.signature, key, _serverId + "|" + commit);
                    var e = new Entry { K = commit, Nonce = Convert.ToBase64String(nonce), Token = signed.token, R = r.R, A = r.A, E = r.E, T = now, Dnt = dnt };
                    lock (_lock)
                    {
                        _entries[commit] = e;
                        File.AppendAllText(_file, JsonSerializer.Serialize(e) + "\n");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn("Could not create the login proof: " + ex.Message);
                }
            });
            return commit;
        }

        // Answers a request from the website; null while the proof is still being computed.
        public Dictionary<string, object> Open(string commit)
        {
            lock (_lock)
                if (_entries.TryGetValue(commit, out Entry e))
                    return new Dictionary<string, object> { ["k"] = e.K, ["nonce"] = e.Nonce, ["token"] = e.Token, ["r"] = e.R, ["a"] = e.A, ["e"] = e.E };
            return _players.Values.Any(x => x.commit == commit) ? null : new Dictionary<string, object> { ["k"] = commit, ["missing"] = true };
        }

        public void Cleanup(long now)
        {
            if (now < _nextCleanup)
                return;
            _nextCleanup = now + Day / 24;
            foreach (Player p in _players.Keys.Where(p => p.IsDestroyed).ToArray())
                _players.Remove(p);
            lock (_lock)
            {
                string[] old = _entries.Values.Where(e => now - e.T > (e.Dnt ? Day : Keep)).Select(e => e.K).ToArray();
                if (old.Length == 0)
                    return;
                foreach (string k in old)
                    _entries.Remove(k);
                string tmp = _file + ".tmp";
                File.WriteAllLines(tmp, _entries.Values.Select(e => JsonSerializer.Serialize(e)));
                File.Delete(_file);
                File.Move(tmp, _file);
            }
        }
    }
}
