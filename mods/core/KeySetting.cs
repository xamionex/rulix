using System;
using System.Linq;

namespace Rulix
{
    /// <summary>A key, a button or a combo that the game or another mod reacts to.</summary>
    public sealed class KeyUse
    {
        public string Key = "";
        public string Button = "";
        /// <summary>What it does. Empty when nobody knows, and then it is not sure that it does anything.</summary>
        public string What = "";
        public string By = "";
    }

    /// <summary>Reads keys out of the settings of other mods.</summary>
    public static class KeySetting
    {
        /// <summary>
        /// The keys in this value, or null when it is not a key setting. A setting that is empty or switched off has no keys.
        /// There are two formats: "LeftShift|T|-28|-17|1" is keyboard modifier, key, controller modifier, button and on or off.
        /// The other one has only key names, like "F4" or "LeftControl + M".
        /// </summary>
        /// <param name="aboutKeys">Whether the setting says that it is about keys. A word like "Left" alone could mean anything.</param>
        public static KeyUse Parse(string value, bool aboutKeys, Func<string, bool> isKey, Func<int, string> buttonName)
        {
            bool Known(string name) { return IsNone(name) || isKey(name); }

            var parts = value.Split('|').Select(p => p.Trim()).ToArray();
            if (parts.Length == 4 || parts.Length == 5)
            {
                if (!Known(parts[0]) || !Known(parts[1]) || !int.TryParse(parts[2], out int modifier) || !int.TryParse(parts[3], out int button)) return null;
                if (parts.Length == 5 && parts[4] == "0") return new KeyUse();
                return new KeyUse
                {
                    // Mods accept both Shift, Ctrl and Alt keys as a modifier, no matter which one is saved.
                    Key = IsNone(parts[1]) ? "" : Join(IsNone(parts[0]) ? "" : OneName(parts[0]), parts[1]),
                    Button = buttonName(button) == null ? "" : Join(buttonName(modifier) ?? "", buttonName(button)),
                };
            }
            var names = value.Split('+').Select(p => p.Trim()).ToArray();
            if (!aboutKeys || !names.All(Known)) return null;
            return new KeyUse { Key = string.Join("+", names.Where(n => !IsNone(n)).ToArray()) };
        }

        private static bool IsNone(string name) { return name.Length == 0 || name == "0" || name.Equals("none", StringComparison.OrdinalIgnoreCase); }

        private static string Join(string modifier, string name) { return modifier.Length == 0 ? name : modifier + "+" + name; }

        /// <summary>The same name for every way to write a key, to compare combos. Left and right count as one, and the number keys have two names.</summary>
        public static string OneName(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "leftshift":
                case "rightshift": return "Shift";
                case "leftcontrol":
                case "rightcontrol": return "Ctrl";
                case "leftalt":
                case "rightalt": return "Alt";
                default: return name.Length == 1 && char.IsDigit(name[0]) ? "D" + name : name;
            }
        }
    }
}
