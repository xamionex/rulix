using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.NET.Common;

namespace Rulix
{
    /// <summary>Finds the keys and buttons that the game and the other mods react to, so the app can warn about rules that use the same ones.</summary>
    internal sealed class UsedKeys
    {
        private static readonly Regex AboutKeys = new Regex("key|bind|button|shortcut", RegexOptions.IgnoreCase);
        /// <summary>Controls that the games only use in menus.</summary>
        private static readonly Regex InMenus = new Regex("^(accept|cancel|y_option|x_option|cat_|menu_|page_)");

        private readonly Action<string> _log;
        private Task<KeyUse[]> _scan;

        public UsedKeys(Action<string> log) { _log = log; }

        /// <summary>Everything that is in use right now. Keys and settings can change while the game runs, so ask again now and then.</summary>
        public List<KeyUse> Find()
        {
            var found = GameControls().ToList();
            var withoutSettings = new List<BepInEx.PluginInfo>();
            foreach (var plugin in NetChainloader.Instance.Plugins.Values)
            {
                var settings = Settings(plugin).ToList();
                if (settings.Count == 0) withoutSettings.Add(plugin);
                found.AddRange(settings);
            }
            // The code of a mod doesn't change while the game runs. Reading it takes a moment, so it happens in the background.
            if (_scan == null) _scan = Task.Run(() => withoutSettings.SelectMany(Scan).ToArray());
            if (_scan.Status == TaskStatus.RanToCompletion) found.AddRange(_scan.Result);
            return found.Where(u => u.Key != "" || u.Button != "").ToList();
        }

        private static IEnumerable<KeyUse> GameControls()
        {
            foreach (var control in Api.Controls)
            {
                // The names look like key_p0_item_left.
                var name = control.configName.Substring(control.configName.IndexOf('_', 4) + 1);
                foreach (int code in control.keys.Distinct())
                    yield return new KeyUse
                    {
                        Key = code > 0 ? ((Keys)code).ToString() : "",
                        Button = Inputs.ButtonName(code) ?? "",
                        What = Readable(Api.ControlName(name)),
                        By = InMenus.IsMatch(name) ? "the menus of the game" : "the game",
                    };
            }
        }

        private static IEnumerable<KeyUse> Settings(BepInEx.PluginInfo plugin)
        {
            if (!(plugin.Instance is BasePlugin mod)) yield break;
            foreach (var pair in mod.Config)
            {
                var entry = pair.Value;
                bool isKeys = entry.SettingType.IsEnum && entry.SettingType.Name == nameof(Keys);
                if (!isKeys && entry.SettingType != typeof(string)) continue;
                bool aboutKeys = isKeys || AboutKeys.IsMatch(pair.Key.Section + " " + pair.Key.Key + " " + entry.Description?.Description);
                var use = KeySetting.Parse(entry.BoxedValue?.ToString() ?? "", aboutKeys, Inputs.IsKey, Inputs.ButtonName);
                if (use == null) continue;
                use.What = Readable(pair.Key.Key);
                use.By = plugin.Metadata.Name;
                yield return use;
            }
        }

        private IEnumerable<KeyUse> Scan(BepInEx.PluginInfo plugin)
        {
            try
            {
                return KeyScan.KeysIn(plugin.Location).Select(k => new KeyUse { Key = k, By = plugin.Metadata.Name }).ToArray();
            }
            catch (Exception e)
            {
                // This is only for a warning, so a mod that can't be read is no reason to stop.
                _log("Could not look for keys in " + plugin.Metadata.Name + ": " + e.Message);
                return new KeyUse[0];
            }
        }

        /// <summary>Makes "Zoom In" out of ZoomIn, and "Item left" out of item_left.</summary>
        private static string Readable(string name)
        {
            var words = Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ").Replace('_', ' ').Trim();
            return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + words.Substring(1);
        }
    }
}
