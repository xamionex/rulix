using System;
using System.Collections.Generic;
using System.Linq;

namespace Rulix
{
    /// <summary>
    /// Decides when a key, a button or a combo like "L3+R3" starts a rule.
    /// One that is part of a bigger combo starts when it is let go, and only if the bigger one was not pressed in the meantime.
    /// That way L3, R3 and both together can start three rules, and a rule on T stays quiet when a mod uses Shift+T.
    /// </summary>
    public sealed class KeyTracker
    {
        private sealed class Combo
        {
            public HashSet<string> Parts;
            public List<HashSet<string>> Bigger;
            /// <summary>A rule asked for it since the last update. The others are forgotten.</summary>
            public bool Asked;
            public bool Down;
            /// <summary>It went down, but a bigger combo can still follow.</summary>
            public bool Waiting;
            public bool Pressed;
        }

        private readonly Func<string, bool> _isDown;
        private readonly Dictionary<string, Combo> _combos = new Dictionary<string, Combo>(StringComparer.OrdinalIgnoreCase);
        private List<HashSet<string>> _others = new List<HashSet<string>>();
        private bool _changed;

        /// <param name="isDown">Whether the key or button with this name is down. Throws a RuleException for a name that does not exist.</param>
        public KeyTracker(Func<string, bool> isDown) { _isDown = isDown; }

        /// <summary>The names in a combo. An empty text and "none" have no names.</summary>
        public static HashSet<string> Parts(string combo)
        {
            var parts = combo.Split('+').Select(p => p.Trim()).Where(p => p.Length > 0 && !p.Equals("none", StringComparison.OrdinalIgnoreCase));
            return new HashSet<string>(parts, StringComparer.OrdinalIgnoreCase);
        }

        private static HashSet<string> Named(IEnumerable<string> parts) { return new HashSet<string>(parts.Select(KeySetting.OneName), StringComparer.OrdinalIgnoreCase); }

        /// <summary>Combos that other mods react to.</summary>
        public void SetOthers(IEnumerable<string> combos)
        {
            _others = combos.Select(Parts).ToList();
            _changed = true;
        }

        /// <summary>Look at the keys. Call this once per frame, before the rules ask.</summary>
        public void Update()
        {
            foreach (var unused in _combos.Where(c => !c.Value.Asked).Select(c => c.Key).ToArray())
            {
                _combos.Remove(unused);
                _changed = true;
            }
            if (_changed)
                foreach (var combo in _combos.Values)
                    combo.Bigger = _combos.Values.Select(c => c.Parts).Concat(_others).Where(p => Named(p).IsProperSupersetOf(Named(combo.Parts))).ToList();
            _changed = false;
            foreach (var combo in _combos.Values)
            {
                bool down = combo.Parts.All(_isDown);
                bool waiting = (combo.Waiting || down && !combo.Down) && !combo.Bigger.Any(b => b.All(_isDown));
                combo.Pressed = waiting && (!down || combo.Bigger.Count == 0);
                combo.Waiting = waiting && !combo.Pressed;
                combo.Down = down;
                combo.Asked = false;
            }
        }

        /// <summary>Whether this combo was pressed in this frame. Every combo has to be asked for on every frame.</summary>
        public bool Pressed(string combo)
        {
            if (!_combos.TryGetValue(combo, out var known))
            {
                var parts = Parts(combo);
                if (parts.Count == 0) return false;
                // Keys that were held before the rule started to listen are not a press.
                // Count looks at every name, so a mistake in any of them shows right away.
                _combos[combo] = known = new Combo { Parts = parts, Down = parts.Count(_isDown) == parts.Count };
                _changed = true;
            }
            known.Asked = true;
            return known.Pressed;
        }

        /// <summary>Forget what is held, for when nobody listened for a while.</summary>
        public void Reset() { _combos.Clear(); }
    }
}
