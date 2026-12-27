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
            /// <summary>The health at the last event. Set Health moves it along, because that is neither healing nor damage.</summary>
            public float Hp;
            /// <summary>The health that was left at the end of the last frame, for On Low Health.</summary>
            public float Left;
            /// <summary>How often a rule gave health. This also shows when the number stayed the same.</summary>
            public int Given;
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

        public Character NearestEnemy(Character to) { return to == null ? null : NearestEnemy(to.loc.X, to.loc.Y, false); }

        public Character NearestEnemy(double x, double y, bool waitingBosses)
        {
            return Enemies().Where(c => waitingBosses || !Api.WaitsForFight(c)).OrderBy(c => (c.loc.X - x) * (c.loc.X - x) + (c.loc.Y - y) * (c.loc.Y - y)).FirstOrDefault();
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
                // Rules can change the health again while they run below. The next frame sees that, so nothing counts twice.
                float hp = c.hp, change = hp - slot.Hp;
                bool wasDying = slot.Dying, isNew = slot.Fresh || !slot.Seen;
                slot.Fresh = false;
                slot.Seen = true;
                slot.Dying = c.dyingFrame > 0f;
                // Slow healing is a tiny step on every frame. It adds up here until it is enough for an event.
                bool changed = Math.Abs(change) > SmallestChange;
                if (isNew || changed) slot.Hp = hp;
                if (isNew || !_host.Engine.Enabled) slot.Left = hp;
                if (!_host.Engine.Enabled) continue;
                if (isNew)
                {
                    if (!slot.Dying) Fire("on_spawn", c);
                    continue;
                }
                if (changed && change < 0f) Hurt(c, -change);
                else if (changed && !wasDying) _host.Engine.Fire("on_heal", "target", Handle(c), "amount", change);
                LookAtHealth(c, slot);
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
        public float BeforeDamage(Character c, float amount) { return BeforeDeath(c, AskRules(c, amount, null)); }

        /// <summary>For a hit that the game splits into types like physical and fire. This gets all of them together and comes before the parts.</summary>
        public float BeforeWholeHit(Character c, float amount) { return AskRules(c, amount, false); }

        /// <summary>For one type of damage of such a hit. The rules that wanted the whole hit had their say already.</summary>
        public float BeforePartOfHit(Character c, float amount) { return BeforeDeath(c, AskRules(c, amount, true)); }

        /// <summary>The last value says which rules start, those that want every type on its own or the others. Null is for damage that has no parts, so it starts both.</summary>
        private float AskRules(Character c, float amount, bool? perType)
        {
            var engine = _host.Engine;
            if (amount <= 0f || HurtByRule || !engine.Listens("before_damage") || !_host.InWorld || !Alive(c)) return amount;
            var values = new List<object> { "target", Handle(c), "attacker", Handle(LastAttacker(c)), "amount", amount, "x", c.loc.X, "y", c.loc.Y };
            if (perType != null) values.AddRange(new object[] { "per_type", perType });
            var hit = engine.Fire("before_damage", values.ToArray());
            return hit.Cancelled ? 0f : (float)hit.Values["amount"].AsNumber();
        }

        private float BeforeDeath(Character c, float amount)
        {
            var engine = _host.Engine;
            if (amount < c.hp || !engine.Enabled || !_host.InWorld || !Alive(c) || !Api.DiesWithoutHealth(c)) return amount;
            var slot = _slots[c.ID];
            if (engine.Now >= slot.SafeUntil)
            {
                if (!engine.Listens("before_death")) return amount;
                int given = slot.Given;
                var death = engine.Fire("before_death", "target", Handle(c), "killer", Handle(LastAttacker(c)), "x", c.loc.X, "y", c.loc.Y);
                if (!death.Cancelled || !Alive(c)) return amount;
                slot.SafeUntil = engine.Now + SafeSeconds;
                // Health that the rule gave stays.
                if (slot.Given != given) return 0f;
            }
            return Math.Max(0f, c.hp - 1f);
        }

        public void SetHealth(Character c, float hp)
        {
            _slots[c.ID].Given++;
            _slots[c.ID].Hp += hp - c.hp;
            c.hp = hp;
        }

        public void Heal(Character c, float amount)
        {
            _slots[c.ID].Given++;
            c.hp = Math.Max(c.hp, Math.Min(Api.MaxHp(c), c.hp + amount));
        }

        private void Hurt(Character c, double amount)
        {
            var attacker = LastAttacker(c);
            Fire("on_hurt", c, "attacker", Handle(attacker), "amount", amount);
            if (attacker != null && Api.IsAnyPlayer(attacker) && c != attacker) Fire("on_deal_damage", c, "amount", amount);
        }

        /// <summary>Starts On Low Health. This comes after the other events of the frame, so a heal that a rule takes back in part is still no loss.</summary>
        private void LookAtHealth(Character c, Slot slot)
        {
            float before = slot.Left, left = c.hp;
            if (Math.Abs(left - before) <= SmallestChange) return;
            slot.Left = left;
            if (left > before || !_host.Engine.Listens("hp_below")) return;
            double max = Math.Max(1.0, Api.MaxHp(c));
            _host.Engine.Fire("hp_below", "target", Handle(c), "percent", left / max * 100.0, "before", before / max * 100.0);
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
