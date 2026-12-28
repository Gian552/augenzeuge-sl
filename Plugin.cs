using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using LabApi.Features.Console;
using LabApi.Loader;
using LabApi.Loader.Features.Plugins;

namespace Augenzeuge
{
    public sealed class Config
    {
        [Description("Size of the color marker. 1 = normal, allowed range is 0.75 to 1.5.")]
        public float MarkerScale { get; set; } = 1f;

        [Description("When a player with a published case joins, automatically send a report to the staff (Remote Admin and the server's Discord webhook).")]
        public bool ReportOnJoin { get; set; } = true;

        [Description("For testing only: treat dummies like real players.")]
        public bool IncludeDummies { get; set; } = false;
    }

    public sealed class AugenzeugePlugin : Plugin<Config>
    {
        public static AugenzeugePlugin Instance { get; private set; }

        public override string Name => "Augenzeuge";
        public override string Description => "Color marker for Overwatch clips, plus a notice to the staff when confirmed cheaters join.";
        public override string Author => "gian";
        public override Version Version => new Version(1, 8, 0);
        public override Version RequiredApiVersion => new Version(2, 0, 0);

        internal Tracker Tracker { get; private set; }

        // Why the plugin switched itself off; null while it is running.
        internal string StopReason { get; private set; }

        public override void Enable()
        {
            if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "ClipReport"))
            {
                Logger.Error("The old plugin ClipReport.dll is still installed. Please delete it and restart the server, Augenzeuge replaces it.");
                return;
            }
            Instance = this;
            TakeOver();
            Start();
        }

        private void Start()
        {
            StopReason = null;
            Tracker = new Tracker(Config, this.GetConfigDirectory().FullName, Stop);
        }

        // Wrong key: no markers, no data and no retries until a restart or "augenzeuge reload".
        private void Stop(string reason)
        {
            StopReason = reason;
            Tracker?.Dispose();
            Tracker = null;
            Logger.Error($"WRONG KEY: {reason} Augenzeuge is now switched off. Check the key, then run “augenzeuge reload” or restart the server.");
        }

        // Reads the config again and reconnects from scratch.
        internal void Reload()
        {
            Tracker?.Dispose();
            Tracker = null;
            LoadConfigs();
            Start();
        }

        // Takes over settings and proofs from its predecessor ClipReport.
        private void TakeOver()
        {
            try
            {
                DirectoryInfo dir = this.GetConfigDirectory();
                string old = Path.Combine(dir.Parent.FullName, "ClipReport"), config = Path.Combine(old, "config.yml"), proofs = Path.Combine(old, "proofs.jsonl"), target = Path.Combine(dir.FullName, "proofs.jsonl");
                if (File.Exists(Path.Combine(dir.FullName, "identity.json")) || File.Exists(target) || !File.Exists(config))
                    return;
                string[] lines = File.ReadAllLines(config);
                string Value(string key) => lines.FirstOrDefault(x => x.StartsWith(key + ":"))?.Substring(key.Length + 1).Trim().Trim('\'', '"');
                if (float.TryParse(Value("marker_scale"), NumberStyles.Float, CultureInfo.InvariantCulture, out float scale))
                    Config.MarkerScale = scale;
                Config.IncludeDummies = Value("include_dummies") == "true";
                dir.Create();
                if (File.Exists(proofs) && !File.Exists(target))
                    File.Copy(proofs, target);
                SaveConfig();
                Logger.Info("Settings taken over from ClipReport.");
            }
            catch (Exception e)
            {
                Logger.Warn("Could not take over the settings from ClipReport: " + e.Message);
            }
        }

        public override void Disable()
        {
            Tracker?.Dispose();
            Tracker = null;
            Instance = null;
        }
    }
}
