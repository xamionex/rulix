using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.NET.Common;
using HarmonyLib;

namespace Rulix
{
    [BepInPlugin(PluginInfo.PluginGuid, PluginInfo.PluginName, PluginInfo.PluginVersion)]
    public sealed class Plugin : BasePlugin
    {
        private static Plugin _instance;
        private static bool _failed;

        public override void Load()
        {
            _instance = this;
            var key = Config.Bind("General", "SwitchKey", "F8", "This key switches all rules off and on again.");
            var on = Config.Bind("General", "StartSwitchedOn", true, "Set to false to start the game with all rules off.");
            new GameHost(Path.Combine(Paths.ConfigPath, "Rulix"), HarmonyInstance, text => Log.LogInfo(text)) { PanicKey = key.Value, SwitchedOn = on.Value };
            HarmonyInstance.PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo(PluginInfo.PluginName + " v" + PluginInfo.PluginVersion + " loaded.");
        }

        /// <summary>Run our code from a game hook. A bug in the mod switches the mod off and leaves the game running.</summary>
        internal static void Guard(Action<GameHost> action)
        {
            if (_failed || GameHost.Instance == null) return;
            try
            {
                action(GameHost.Instance);
            }
            catch (Exception e)
            {
                _failed = true;
                _instance.Log.LogError("Rulix is off until the game restarts: " + e);
            }
        }
    }
}
