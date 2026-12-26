using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Rulix
{
    internal static class BuffNames
    {
        /// <summary>Effect names from the constants of the game, for example DEBUFF_POISONED becomes Poisoned.</summary>
        public static KeyValuePair<string, string>[] Of(Type type, params string[] prefixes)
        {
            return type.GetFields().Where(f => f.IsLiteral && f.FieldType == typeof(int))
                .Select(f => new { Prefix = prefixes.FirstOrDefault(p => f.Name.StartsWith(p, StringComparison.Ordinal)), f.Name, Value = (int)f.GetRawConstantValue() })
                .Where(f => f.Prefix != null)
                .OrderBy(f => f.Value)
                .Select(f => new KeyValuePair<string, string>(f.Value.ToString(CultureInfo.InvariantCulture),
                    CultureInfo.InvariantCulture.TextInfo.ToTitleCase(f.Name.Substring(f.Prefix.Length).Replace('_', ' ').ToLowerInvariant())))
                .ToArray();
        }

        /// <summary>The effects that the game calls debuffs.</summary>
        public static HashSet<int> Debuffs(Type type)
        {
            return new HashSet<int>(type.GetFields().Where(f => f.IsLiteral && f.Name.Contains("DEBUFF_")).Select(f => (int)f.GetRawConstantValue()));
        }
    }
}
