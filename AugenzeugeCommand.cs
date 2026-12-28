using System;
using CommandSystem;

namespace Augenzeuge
{
    // Server console (LocalAdmin) only: show the status or reload the plugin.
    [CommandHandler(typeof(GameConsoleCommandHandler))]
    public sealed class AugenzeugeCommand : ICommand
    {
        public string Command => "augenzeuge";
        public string[] Aliases => new[] { "clipreport", "ccs" };
        public string Description => "Augenzeuge: augenzeuge status | augenzeuge reload";

        public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
        {
            AugenzeugePlugin plugin = AugenzeugePlugin.Instance;
            if (plugin == null)
            {
                response = "Augenzeuge is not active.";
                return false;
            }

            string sub = arguments.Count > 0 ? arguments.Array[arguments.Offset].ToLowerInvariant() : "status";
            if (sub == "reload")
            {
                plugin.Reload();
                response = "Reloaded, connecting. For the result, run: augenzeuge status";
                return true;
            }
            if (sub != "status")
            {
                response = Description;
                return false;
            }
            response = plugin.Tracker?.Status ?? $"SWITCHED OFF. {plugin.StopReason} Then run: augenzeuge reload";
            return plugin.Tracker != null;
        }
    }
}
