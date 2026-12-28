using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using Logger = LabApi.Features.Console.Logger;

namespace Augenzeuge
{
    internal sealed class Suspects : IDisposable
    {
        private const long Away = 5 * 60000; // away for less = round change or reconnect, no new report

        private sealed class Case
        {
            public int Count;
            public string Cheat, Url;
        }

        private readonly bool _report;
        private readonly Func<Player, string> _idOf;
        private readonly Dictionary<string, long> _reported = new Dictionary<string, long>(); // ID -> last seen online
        private Dictionary<string, Case> _cases = new Dictionary<string, Case>();

        public Suspects(bool report, Func<Player, string> idOf)
        {
            _report = report;
            _idOf = idOf;
            PlayerEvents.RaPlayerListAddingPlayer += OnList;
            PlayerEvents.RequestedRaPlayerInfo += OnInfo;
        }

        public int Count => _cases.Count;

        public void Dispose()
        {
            PlayerEvents.RaPlayerListAddingPlayer -= OnList;
            PlayerEvents.RequestedRaPlayerInfo -= OnInfo;
        }

        public void Clear() => _cases.Clear();

        // Reply from the website: everyone online right now who has a published case.
        public void Update(JsonElement flags, IEnumerable<Player> online, long now)
        {
            var next = new Dictionary<string, Case>();
            foreach (JsonProperty f in flags.EnumerateObject())
                next[f.Name] = new Case { Count = f.Value.GetProperty("n").GetInt32(), Cheat = f.Value.GetProperty("cheat").GetString(), Url = f.Value.GetProperty("url").GetString() };
            _cases = next;

            foreach (string id in _reported.Where(x => now - x.Value > Away).Select(x => x.Key).ToArray())
                _reported.Remove(id);
            if (!_report)
                return;
            foreach (Player p in online)
            {
                string id = _idOf(p);
                if (id == null || !next.TryGetValue(id, out Case c))
                    continue;
                bool known = _reported.ContainsKey(id);
                _reported[id] = now;
                if (!known)
                    Report(p, id, c);
            }
        }

        private static void Report(Player p, string id, Case c)
        {
            if (!ReferenceHub.TryGetHostHub(out ReferenceHub host))
                return;
            string reason = $"A confirmed cheater joined ({Describe(c)}). Evidence: {c.Url}";
            var ev = new PlayerReportingPlayerEventArgs(host, p.ReferenceHub, reason);
            PlayerEvents.OnReportingPlayer(ev);
            if (!ev.IsAllowed)
                return;
            reason = ev.Reason;
            string nick = p.Nickname;
            uint netId = p.NetworkId;
            Logger.Warn($"{nick} ({id}): {reason}");

            // The same message the game sends to the Remote Admin when a player files a report
            string text = "0!<align=center><color=red><u>AUGENZEUGE</u></color></align>\n<color=yellow>Confirmed cheater joined:</color>\n"
                + $"({p.PlayerId}) {Plain(nick)} ({id})\n<color=yellow>Case:</color>\n{Describe(c)}\n<color=yellow>Evidence:</color>\n{c.Url}";
            foreach (ReferenceHub hub in ReferenceHub.AllHubs)
                if (hub.Mode != CentralAuth.ClientInstanceMode.Unverified && hub.Mode != CentralAuth.ClientInstanceMode.DedicatedServer && hub.Mode != CentralAuth.ClientInstanceMode.Dummy && PermissionsHandler.IsPermitted(hub.serverRoles.Permissions, PlayerPermissions.AdminChat))
                    hub.encryptedChannelManager.TrySendMessageToClient(text, EncryptedChannelManager.EncryptedChannel.AdminChat);

            const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            MethodInfo submit = typeof(CheaterReport).GetMethod("SubmitReport", hidden);
            if (submit != null && typeof(CheaterReport).GetField("SendReportsByWebhooks", hidden)?.GetValue(null) is true)
                Task.Run(() =>
                {
                    try
                    {
                        submit.Invoke(null, new object[] { "augenzeuge@server", id, reason, netId, "Augenzeuge (automatic)", nick, false });
                    }
                    catch (Exception e)
                    {
                        Logger.Warn("Sending the report to Discord failed: " + e.GetBaseException().Message);
                    }
                });
            PlayerEvents.OnReportedPlayer(new PlayerReportedPlayerEventArgs(host, p.ReferenceHub, reason));
        }

        private bool Find(Player p, out Case c)
        {
            c = null;
            string id = p == null ? null : _idOf(p);
            return id != null && _cases.TryGetValue(id, out c);
        }

        private void OnList(PlayerRaPlayerListAddingPlayerEventArgs ev)
        {
            if (Find(ev.Target, out _))
                ev.Prefix = "<color=red>[CHEATER]</color> " + ev.Prefix;
        }

        private void OnInfo(PlayerRequestedRaPlayerInfoEventArgs ev)
        {
            if (Find(ev.Target, out Case c))
                ev.InfoBuilder.Append($"\n<color=red>Confirmed cheater: {Describe(c)}</color>\n<color=white>Evidence: {c.Url}</color>");
        }

        private static string Describe(Case c) => c.Count == 1 ? c.Cheat : $"{c.Cheat}, {c.Count} cases";

        private static string Plain(string s) => s.Replace('<', '(').Replace('>', ')');
    }
}
