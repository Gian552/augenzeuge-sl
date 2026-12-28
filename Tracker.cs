using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using Mirror.LiteNetLib4Mirror;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Augenzeuge
{
    internal sealed class Tracker : IDisposable
    {
        private const float PollInterval = 0.25f, BeatInterval = 3f, PingInterval = 2f;
        private const int MaxQueued = 5000, MaxPerBeat = 1000;

        private sealed class Watch
        {
            public string ClientId = Guid.NewGuid().ToString("N");
            public Player Player;
            public string TargetId;
            public string TargetRole;
            public float NextPing;
            public Marker Marker;
        }

        private readonly Config _config;
        private readonly float _scale;
        private readonly Suspects _suspects;
        private readonly ProofStore _proofs;
        private readonly List<string> _open = new List<string>(); // proofs requested by the website
        private readonly string _boot = Guid.NewGuid().ToString("N");
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        // A list instead of a dictionary: players are destroyed after a round change and no longer work as keys
        private readonly List<Watch> _watches = new List<Watch>();
        private readonly List<Dictionary<string, object>> _queue = new List<Dictionary<string, object>>();
        private List<Dictionary<string, object>> _batch; // in flight or not yet acknowledged
        private readonly Channel _channel;
        private Task<byte[]> _request;
        private long _requestSent;
        private long _offset = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); // server time = _clock + _offset
        private long _seq;
        private float _nextPoll, _nextBeat;
        private bool _connected;
        private string _lastError;
        private bool _stopped;
        private readonly Action<string> _onKeyMismatch;

        public Tracker(Config config, string directory, Action<string> onKeyMismatch)
        {
            _onKeyMismatch = onKeyMismatch;
            _config = config;
            _scale = Mathf.Clamp(config.MarkerScale, 0.75f, 1.5f);
            _channel = new Channel(Identity.Load(directory));
            _proofs = new ProofStore(directory, _channel.ServerId);
            _suspects = new Suspects(config.ReportOnJoin, IdOf);
            StaticUnityMethods.OnUpdate += Update;
            PlayerEvents.Death += OnDeath;
        }

        // Time of the report server in ms. Keeps marker and logs in line even if the local clock is wrong.
        private long Now => _offset + _clock.ElapsedMilliseconds;

        public string Status =>
            _connected ? $"Connected to {_channel.Url}. Overwatch sessions: {_watches.Count}, with marker: {_watches.Count(w => w.Marker != null)}. Confirmed cheaters online: {_suspects.Count}. Stored login proofs: {_proofs.Count}."
            : $"Not connected to {_channel.Url}. {_lastError}";

        public void Dispose()
        {
            _stopped = true;
            StaticUnityMethods.OnUpdate -= Update;
            PlayerEvents.Death -= OnDeath;
            _suspects.Dispose();
            foreach (Watch w in _watches)
                w.Marker?.Destroy();
            _watches.Clear();
            _channel.Dispose();
        }

        private void Update()
        {
            try
            {
                if (_request != null && _request.IsCompleted)
                    FinishRequest();
                if (_stopped)
                    return;

                float time = Time.realtimeSinceStartup;
                if (time >= _nextPoll)
                {
                    _nextPoll = time + PollInterval;
                    PollOverwatch();
                }
                long now = Now;
                foreach (Watch w in _watches)
                    w.Marker?.Update(now);

                if (_request == null && time >= _nextBeat)
                {
                    _nextBeat = time + BeatInterval;
                    StartRequest();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                _nextPoll = _nextBeat = Time.realtimeSinceStartup + BeatInterval;
            }
        }

        // ---------------------------------------------------------------- Watching

        private bool IsTracked(Player p) =>
            p != null && !p.IsDestroyed && !p.IsHost && (p.IsPlayer && p.IsReady && !string.IsNullOrEmpty(p.UserId) || _config.IncludeDummies && p.IsDummy);

        // Did Northwood sign this player's login? In offline mode the ID can be chosen freely.
        private static bool IsAuthenticated(Player p) => p.IsPlayer && p.IsReady && CentralAuth.PlayerAuthenticationManager.OnlineMode;

        private static string IdOf(Player p) => p == null || p.IsDestroyed || p.IsHost ? null : p.IsDummy ? "dummy-" + p.PlayerId + "@test" : p.UserId;

        // Round trip in ms, as in the game's Overwatch menu. Dummies have no ping.
        private static int? PingOf(Player p)
        {
            if (p == null || p.IsDestroyed || !p.IsPlayer)
                return null;
            int id = p.ConnectionToClient.connectionId;
            return LiteNetLib4MirrorServer.Peers.TryGetValue(id, out var peer) && peer != null ? peer.Ping * 2 : (int?)null;
        }

        private void PollOverwatch()
        {
            foreach (Watch w in _watches.ToArray())
            {
                if (IsTracked(w.Player) && w.Player.IsOverwatchEnabled)
                    continue;
                _watches.Remove(w);
                w.Marker?.Destroy();
                Queue("ow-", ("c", w.ClientId));
                _nextBeat = 0f;
            }

            foreach (Player p in Player.List)
            {
                if (!IsTracked(p) || !p.IsOverwatchEnabled)
                    continue;
                Watch w = _watches.Find(x => ReferenceEquals(x.Player, p));
                if (w == null)
                {
                    _watches.Add(w = new Watch { Player = p });
                    QueueStart(w);
                }

                Player target = p.CurrentlySpectating;
                if (target == p)
                    target = null;
                string id = IdOf(target) ?? "", role = target?.Role.ToString();
                int? ping = PingOf(target);
                bool same = id == (w.TargetId ?? "") && (id == "" || role == w.TargetRole);
                if (ping != null && (!same || Time.realtimeSinceStartup >= w.NextPing))
                {
                    w.NextPing = Time.realtimeSinceStartup + PingInterval;
                    Queue("ping", ("c", w.ClientId), ("u", id), ("p", ping.Value));
                }
                if (same)
                    continue;
                w.TargetId = id;
                w.TargetRole = role;
                Queue("spec", ("c", w.ClientId), ("u", id == "" ? null : id), ("n", id == "" ? null : target.Nickname), ("r", id == "" ? null : role), ("i", id == "" ? null : (object)target.PlayerId));
            }
        }

        private void QueueStart(Watch w)
        {
            Queue("ow+", ("c", w.ClientId), ("u", IdOf(w.Player)), ("n", w.Player.Nickname), ("a", IsAuthenticated(w.Player)));
            _nextBeat = 0f; // announce right away so the marker shows up quickly
        }

        private void OnDeath(PlayerDeathEventArgs ev)
        {
            if (!IsTracked(ev.Player))
                return;
            Player a = ev.Attacker;
            string info = ev.DamageHandler is PlayerStatsSystem.FirearmDamageHandler gun ? gun.WeaponType.ToString() : ev.DamageHandler.GetType().Name.Replace("DamageHandler", "");
            Queue("kill", ("u", IdOf(ev.Player)), ("n", ev.Player.Nickname), ("a", IdOf(a)), ("an", IdOf(a) == null ? null : a.Nickname), ("i", info));
        }

        private void Queue(string type, params (string, object)[] fields)
        {
            // Offline for long: old details are dropped, joins and leaves never
            if (_queue.Count >= MaxQueued)
            {
                int i = _queue.FindIndex(x => !((string)x["e"]).StartsWith("ow"));
                if (i >= 0)
                    _queue.RemoveAt(i);
            }
            var e = new Dictionary<string, object> { ["e"] = type, ["t"] = Now };
            foreach ((string k, object v) in fields)
                e[k] = v;
            _queue.Add(e);
        }

        // ---------------------------------------------------------------- Sending

        private void StartRequest()
        {
            if (_batch == null)
            {
                _batch = _queue.Take(MaxPerBeat).ToList();
                _queue.RemoveRange(0, _batch.Count);
                _seq++;
            }

            var players = new List<object>();
            foreach (Player p in Player.List)
                if (IsTracked(p))
                    players.Add(new Dictionary<string, object> { ["u"] = IdOf(p), ["n"] = p.Nickname, ["d"] = p.IsPlayer && p.DoNotTrack, ["a"] = IsAuthenticated(p), ["k"] = IsAuthenticated(p) ? _proofs.CommitFor(p, Now) : null });

            _proofs.Cleanup(Now);
            object[] proofs = _open.Select(_proofs.Open).Where(x => x != null).ToArray();
            _open.Clear();

            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
            {
                ["t"] = Now, ["boot"] = _boot, ["seq"] = _seq,
                ["name"] = Server.ServerListName, ["port"] = (int)Server.Port, ["max"] = Server.MaxPlayers, ["version"] = GameCore.Version.VersionString,
                ["players"] = players, ["active"] = _watches.Select(w => w.ClientId).ToArray(), ["events"] = _batch, ["proofs"] = proofs, ["old"] = _channel.OldKey,
            });
            Channel channel = _channel;
            _requestSent = _clock.ElapsedMilliseconds;
            _request = Task.Run(() => channel.Send(plain));
        }

        private void FinishRequest()
        {
            Task<byte[]> request = _request;
            _request = null;
            if (request.IsFaulted || request.IsCanceled)
            {
                Exception e = request.Exception?.GetBaseException();
                if (e is KeyMismatchException)
                {
                    _onKeyMismatch(e.Message); // cleans up this tracker
                    return;
                }
                Fail(e == null || e is TaskCanceledException ? "Timed out" : e.Message);
                return; // _batch stays and goes out again next time with the same number
            }

            using JsonDocument doc = JsonDocument.Parse(request.Result);
            JsonElement root = doc.RootElement;
            long received = _clock.ElapsedMilliseconds, roundTrip = received - _requestSent;
            string error = root.TryGetProperty("error", out JsonElement problem) ? problem.GetString() : null;
            bool clockWrong = error == "clock";
            if (!_connected || clockWrong || roundTrip < 500)
                _offset = root.GetProperty("now").GetInt64() + roundTrip / 2 - received;
            if (clockWrong)
            {
                _nextBeat = 0f; // the clock is in sync now, try again right away
                return;
            }

            if (error != null)
            {
                _suspects.Clear();
                Fail(error == "blocked" ? "This server was blocked by the website operator." : error);
                return;
            }

            _channel.Accepted();
            if (root.TryGetProperty("fresh", out JsonElement fresh) && fresh.GetBoolean())
                foreach (Watch w in _watches.Where(w => w.Marker != null).ToArray())
                {
                    // The server was deleted over there and just created again: nobody there knows the old markers
                    w.Marker.Destroy();
                    _watches.Remove(w);
                }

            _batch = null;
            if (_queue.Any(x => (string)x["e"] == "ow+"))
                _nextBeat = 0f;
            if (!_connected)
            {
                _connected = true;
                _lastError = null;
                Logger.Info($"Connected to {_channel.Url} (encrypted, server ID {_channel.ServerId}).");
            }

            if (root.TryGetProperty("open", out JsonElement open) && open.GetArrayLength() > 0)
            {
                foreach (JsonElement k in open.EnumerateArray())
                    _open.Add(k.GetString());
                _nextBeat = Mathf.Min(_nextBeat, Time.realtimeSinceStartup + 0.5f);
            }

            if (root.TryGetProperty("flags", out JsonElement flags))
                _suspects.Update(flags, Player.List.Where(IsTracked).ToArray(), Now);

            foreach (JsonProperty s in root.GetProperty("sessions").EnumerateObject())
            {
                Watch w = _watches.FirstOrDefault(x => x.ClientId == s.Name);
                if (w == null || w.Marker != null)
                    continue;
                w.Marker = new Marker(w.Player, Channel.FromHex(s.Value.GetProperty("key").GetString()),
                    s.Value.GetProperty("start").GetInt64(), s.Value.GetProperty("slot").GetInt32(), Now, _scale);
            }
        }

        private void Fail(string error)
        {
            if (_connected || _lastError != error)
                Logger.Warn($"Not connected to {_channel.Url}: {error} Retrying every {BeatInterval:0} seconds.");
            _connected = false;
            _lastError = error;
        }
    }
}
