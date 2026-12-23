using System;
using System.Collections.Generic;
using System.Linq;

namespace Rulix
{
    /// <summary>Follows the bag, the salt, the money and the level of the player and turns gains into events.</summary>
    internal sealed class Progress
    {
        /// <summary>Counting a full bag takes a moment, so it is not done on every frame.</summary>
        private const double SecondsBetweenChecks = 0.2;

        private readonly Engine _engine;
        private Dictionary<string, int> _bag;
        private double? _salt, _money;
        private int? _level;
        private double _wait;

        public Progress(Engine engine) { _engine = engine; }

        /// <summary>Forget the last values, so another character is not mistaken for a gain.</summary>
        public void Reset()
        {
            _bag = null;
            _salt = _money = null;
            _level = null;
        }

        /// <summary>Do something that a rule asked for. What it gives doesn't count as a gain, or "On Salt Gained, Give Salt" would never end.</summary>
        public void ByRule(Action action)
        {
            double salt = Items.Salt, money = Items.Money;
            var bag = _bag == null ? null : Items.Bag();
            action();
            _salt += Items.Salt - salt;
            _money += Items.Money - money;
            if (bag == null) return;
            foreach (var item in Items.Bag())
            {
                bag.TryGetValue(item.Key, out int had);
                if (item.Value == had) continue;
                _bag.TryGetValue(item.Key, out int seen);
                _bag[item.Key] = seen + item.Value - had;
            }
        }

        public void Update(double seconds)
        {
            _wait -= seconds;
            if (_wait > 0) return;
            _wait = SecondsBetweenChecks;
            CheckBag();
            Gained("on_salt", Items.Salt, ref _salt);
            Gained("on_money", Items.Money, ref _money);
            int? before = _level;
            _level = Items.Level;
            if (before != null && _level > before && _engine.Listens("on_level_up")) _engine.Fire("on_level_up", "level", (double)_level.Value);
        }

        private void CheckBag()
        {
            if (!_engine.Listens("on_item"))
            {
                _bag = null;
                return;
            }
            var before = _bag;
            _bag = Items.Bag();
            if (before == null) return;
            foreach (var item in _bag.ToArray())
            {
                before.TryGetValue(item.Key, out int had);
                if (item.Value > had) _engine.Fire("on_item", "item", item.Key, "amount", (double)(item.Value - had));
            }
        }

        private void Gained(string ev, double now, ref double? last)
        {
            double? before = last;
            last = now;
            if (before != null && now > before && _engine.Listens(ev)) _engine.Fire(ev, "amount", now - before.Value);
        }
    }
}
