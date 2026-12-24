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
        private const double SafeSeconds = 1.0;

        private sealed class Slot
        {
            /// <summary>Counts how often the slot was used, so a handle never points to the next character in the same slot.</summary>
            public int Generation = 1;
            public bool Fresh = true;
            public bool Seen;
            public bool Dying;
            public float Hp;
            /// <summary>Until this time of the engine nothing can kill the character, because a rule just saved it.</summary>
            public double SafeUntil;
        }

        private readonly GameHost _host;
        private readonly Slot[] _slots;

        public Character LastSpawned;
        /// <summary>True while a Damage node hurts someone. Before Damage ignores that, or it would start itself.</summary>
        public bool HurtByRule;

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
            _slots[c.ID].SafeUntil = 0.0;
        }

        public void Reset()
        {
            foreach (var slot in _slots)
            {
                slot.Fresh = true;
                slot.SafeUntil = 0.0;
            }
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
            int id = Api.LastHitBy(c);
            if (id < 0 || id >= Api.All.Length || id == c.ID) return null;
            var attacker = Api.All[id];
            return attacker != null && attacker.exists ? attacker : null;
        }

        /// <summary>True when the last hit came from the player at this PC and not from a friend.</summary>
        public bool HitByYou(Character c)
        {
            var attacker = LastAttacker(c);
            return attacker != null && attacker == Api.Player;
        }

        /// <summary>Called by the game right before someone loses health. Returns how much it should be after the rules had their say.</summary>
        public float BeforeDamage(Character c, float amount)
        {
            var engine = _host.Engine;
            if (amount <= 0f || !engine.Enabled || !_host.InWorld || !Alive(c)) return amount;
            if (!HurtByRule && engine.Listens("before_damage"))
            {
                var hit = engine.Fire("before_damage", "target", Handle(c), "attacker", Handle(LastAttacker(c)), "amount", amount, "x", c.loc.X, "y", c.loc.Y);
                amount = hit.Cancelled ? 0f : (float)hit.Values["amount"].AsNumber();
            }
            if (amount < c.hp || !Alive(c) || !Api.DiesWithoutHealth(c)) return amount;
            var slot = _slots[c.ID];
            if (engine.Now >= slot.SafeUntil)
            {
                if (!engine.Listens("before_death")) return amount;
                float hp = c.hp;
                var death = engine.Fire("before_death", "target", Handle(c), "killer", Handle(LastAttacker(c)), "x", c.loc.X, "y", c.loc.Y);
                if (!death.Cancelled || !Alive(c)) return amount;
                slot.SafeUntil = engine.Now + SafeSeconds;
                // Health that the rule set or gave back stays.
                if (c.hp != hp) return 0f;
            }
            return Math.Max(0f, c.hp - 1f);
        }

        private void Hurt(Character c, float before)
        {
            double amount = before - c.hp;
            var attacker = LastAttacker(c);
            Fire("on_hurt", c, "attacker", Handle(attacker), "amount", amount);
            if (attacker != null && Api.IsAnyPlayer(attacker) && c != attacker) Fire("on_deal_damage", c, "amount", amount);
            if (!_host.Engine.Listens("hp_below")) return;
            double max = Math.Max(1.0, Api.MaxHp(c));
            _host.Engine.Fire("hp_below", "target", Handle(c), "percent", c.hp / max * 100.0, "before", before / max * 100.0);
        }

        private void Died(Character c)
        {
            var killer = LastAttacker(c);
            Fire("on_death", c, "killer", Handle(killer));
            if (c == Api.Player) Fire("player_death", c, "killer", Handle(killer));
            else if (killer != null && Api.IsAnyPlayer(killer)) Fire("on_kill", c);
        }
    }
}
