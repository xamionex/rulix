using System;
using System.Collections.Generic;
using System.Linq;

namespace Rulix
{
    /// <summary>
    /// Follows every character of the world and turns changes into events.
    /// Comparing with the last frame catches every cause, also poison, falls and scripts.
    /// </summary>
    internal sealed class Characters
    {
        private const int SlotRange = 1024;
        private const float SmallestChange = 0.01f;

        private sealed class Slot
        {
            /// <summary>Counts how often the slot was used, so a handle never points to the next character in the same slot.</summary>
            public int Generation = 1;
            public bool Fresh = true;
            public bool Seen;
            public bool Dying;
            public float Hp;
        }

        private readonly GameHost _host;
        private readonly Slot[] _slots;

        public Character LastSpawned;

        public Characters(GameHost host)
        {
            _host = host;
            _slots = Enumerable.Range(0, SlotRange).Select(i => new Slot()).ToArray();
        }

        /// <summary>The number that stands for a character in rules. -1 is nobody.</summary>
        public double Handle(Character c) { return c == null ? -1 : _slots[c.ID].Generation * SlotRange + c.ID; }

        /// <summary>The character behind a handle, or null when it is gone.</summary>
        public Character Find(Val handle)
        {
            double number = handle.AsNumber();
            if (number < 0 || number > int.MaxValue) return null;
            int slot = (int)number % SlotRange;
            if (slot >= Api.All.Length || _slots[slot].Generation != (int)number / SlotRange) return null;
            var c = Api.All[slot];
            return c != null && c.exists ? c : null;
        }

        /// <summary>Called when the game puts a new character into a slot.</summary>
        public void OnInit(Character c)
        {
            if (c.ID < 0 || c.ID >= Api.All.Length || !ReferenceEquals(Api.All[c.ID], c)) return;
            _slots[c.ID].Generation++;
            _slots[c.ID].Fresh = true;
        }

        public void Reset()
        {
            foreach (var slot in _slots) slot.Fresh = true;
            LastSpawned = null;
        }

        public static bool Alive(Character c) { return c != null && c.exists && c.dyingFrame <= 0f && c.hp > 0f; }

        public IEnumerable<Character> Enemies() { return Api.All.Where(c => Alive(c) && Api.IsEnemy(c)); }

        public Character NearestEnemy(Character to) { return to == null ? null : NearestEnemy(to.loc.X, to.loc.Y); }

        public Character NearestEnemy(double x, double y)
        {
            return Enemies().OrderBy(c => (c.loc.X - x) * (c.loc.X - x) + (c.loc.Y - y) * (c.loc.Y - y)).FirstOrDefault();
        }

        public static bool Fits(Character c, string who)
        {
            switch (who)
            {
                case "anyone": return true;
                case "player": return c.playerIdx > -1;
                case "enemy": return Api.IsEnemy(c);
                case "boss": return Api.IsBoss(c);
                default: return Api.MonsterName(c) == who;
            }
        }

        public void Update()
        {
            for (int i = 0; i < Api.All.Length; i++)
            {
                var c = Api.All[i];
                var slot = _slots[i];
                if (c == null || !c.exists)
                {
                    slot.Seen = false;
                    continue;
                }
                float before = slot.Hp;
                bool wasDying = slot.Dying, isNew = slot.Fresh || !slot.Seen;
                slot.Fresh = false;
                slot.Seen = true;
                slot.Hp = c.hp;
                slot.Dying = c.dyingFrame > 0f;
                if (!_host.Engine.Enabled) continue;
                if (isNew)
                {
                    if (!slot.Dying) Fire("on_spawn", c);
                    continue;
                }
                if (c.hp < before - SmallestChange) Hurt(c, before);
                else if (c.hp > before + SmallestChange && !wasDying) _host.Engine.Fire("on_heal", "target", Handle(c), "amount", c.hp - before);
                if (slot.Dying && !wasDying) Died(c);
            }
        }

        private void Fire(string ev, Character c, params object[] more)
        {
            if (!_host.Engine.Listens(ev)) return;
            _host.Engine.Fire(ev, new object[] { "target", Handle(c), "x", c.loc.X, "y", c.loc.Y }.Concat(more).ToArray());
        }

        private Character LastAttacker(Character c)
        {
            if (c.lastHitBy < 0 || c.lastHitBy >= Api.All.Length || c.lastHitBy == c.ID) return null;
            var attacker = Api.All[c.lastHitBy];
            return attacker != null && attacker.exists ? attacker : null;
        }

        private void Hurt(Character c, float before)
        {
            double amount = before - c.hp;
            var attacker = LastAttacker(c);
            Fire("on_hurt", c, "attacker", Handle(attacker), "amount", amount);
            if (attacker != null && attacker == Api.Player && c != attacker) Fire("on_deal_damage", c, "amount", amount);
            if (!_host.Engine.Listens("hp_below")) return;
            double max = Math.Max(1.0, Api.MaxHp(c));
            _host.Engine.Fire("hp_below", "target", Handle(c), "percent", c.hp / max * 100.0, "before", before / max * 100.0);
        }

        private void Died(Character c)
        {
            var killer = LastAttacker(c);
            Fire("on_death", c, "killer", Handle(killer));
            if (c == Api.Player) Fire("player_death", c, "killer", Handle(killer));
            else if (killer != null && killer == Api.Player) Fire("on_kill", c);
        }
    }
}
