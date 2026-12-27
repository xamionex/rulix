using System;
using System.Linq;

namespace Rulix
{
    /// <summary>The nodes that act on the game. Their names, inputs and texts are in nodes.json.</summary>
    internal static class GameFunctions
    {
        private const double MaxSpeed = 10000;
        private const float MostItems = 999;
        /// <summary>The upward speed for a push to the side. The games throw like that too.</summary>
        private const double Hop = 200;

        public static void Register(GameHost host)
        {
            var engine = host.Engine;
            var characters = host.Characters;

            Character Need(Val handle)
            {
                return characters.Find(handle) ?? throw new RuleException("this character is gone");
            }

            // Acting on someone who is already gone is normal after a Wait, so it does nothing instead of failing.
            void Do(string name, Action<Character, Val[]> action)
            {
                engine.Handle(name, (a, e) =>
                {
                    var c = characters.Find(a[0]);
                    if (c != null) action(c, a);
                    return null;
                });
            }

            void Get(string name, Func<Character, Val> value) { engine.Handle(name, (a, e) => value(Need(a[0]))); }

            engine.Handle("spawn_monster", (a, e) =>
            {
                var name = a[0].AsString();
                if (!Api.MonsterExists(name)) throw new RuleException("there is no monster called '" + name + "'");
                characters.LastSpawned = Api.Spawn(name, Place(a[1], a[2]));
                if (characters.LastSpawned == null) throw new RuleException("there are too many characters in the world");
                return null;
            });
            engine.Handle("last_spawned", (a, e) => characters.Handle(Characters.Alive(characters.LastSpawned) ? characters.LastSpawned : null));

            Do("kill", (c, a) =>
            {
                if (Characters.Alive(c)) Api.Kill(c, Api.Player);
            });
            Do("damage", (c, a) =>
            {
                var amount = Finite(a[1]);
                if (amount <= 0 || !Characters.Alive(c)) return;
                characters.HurtByRule = true;
                try
                {
                    Api.Damage(c, amount, Api.Player);
                }
                finally
                {
                    characters.HurtByRule = false;
                }
            });
            Do("heal", (c, a) =>
            {
                var amount = Finite(a[1]);
                if (amount > 0f && Characters.Alive(c)) characters.Heal(c, amount);
            });
            Do("set_hp", (c, a) =>
            {
                if (!Characters.Alive(c)) return;
                var hp = Finite(a[1]);
                if (hp <= 0f) Api.Kill(c, Api.Player);
                else characters.SetHealth(c, Math.Min(Api.MaxHp(c), hp));
            });
            Do("teleport", (c, a) => Api.Teleport(c, Place(a[1], a[2])));
            Do("push", (c, a) =>
            {
                double angle = Finite(a[1]) * Math.PI / 180.0, speed = Math.Max(-MaxSpeed, Math.Min(MaxSpeed, Finite(a[2])));
                // Straight up has a tiny rest to the side, and that would turn everyone around.
                double x = Math.Round(Math.Cos(angle) * speed, 2), y = Math.Round(Math.Sin(angle) * speed, 2);
                // Those who stand on the ground need a small hop to go sideways, or their feet stop them right away.
                if (Api.OnGround(c)) y = Math.Min(y, -Math.Min(Hop, Math.Abs(x)));
                Api.Push(c, new Vector2((float)x, (float)y));
            });
            Do("set_buff", (c, a) =>
            {
                int buff = (int)Finite(a[1]);
                if (buff < 0 || buff >= Api.BuffCount) throw new RuleException("there is no effect " + buff);
                Api.SetBuff(c, buff, Finite(a[2]), Finite(a[3]));
                // Like with the Damage node, it is your kill when an enemy dies from this.
                if (Api.IsEnemy(c) && Api.Debuffs.Contains(buff)) Api.Blame(c, Api.Player);
            });

            engine.Handle("player", (a, e) => characters.Handle(Api.Player));
            engine.Handle("enemy_list", (a, e) => Val.List(characters.Enemies().Select(c => Val.Number(characters.Handle(c)))));
            engine.Handle("nearest_enemy", (a, e) => characters.Handle(characters.NearestEnemy(a[0].AsNumber(), a[1].AsNumber(), a.Length > 2 && a[2].Truthy())));
            engine.Handle("is_alive", (a, e) => Characters.Alive(characters.Find(a[0])));
            engine.Handle("char_is", (a, e) =>
            {
                var c = characters.Find(a[0]);
                return c != null && Characters.Fits(c, a[1].AsString());
            });
            Get("char_name", c => Api.MonsterName(c));
            Get("char_title", c => Api.MonsterTitle(c));
            Get("char_x", c => c.loc.X);
            Get("char_y", c => c.loc.Y);
            Get("char_hp", c => c.hp);
            Get("char_max_hp", c => Api.MaxHp(c));
            // Both games use 1 for right and 0 for left.
            Get("char_facing", c => c.face == 1 ? 1.0 : -1.0);

            string Item(Val name)
            {
                var item = name.AsString();
                return Items.Exists(item) ? item : throw new RuleException("there is no item called '" + item + "'");
            }

            engine.Handle("give_item", (a, e) =>
            {
                var item = Item(a[0]);
                var count = Count(a[1]);
                host.Progress.ByRule(() => Items.Give(item, count));
                return null;
            });
            engine.Handle("take_item", (a, e) =>
            {
                var item = Item(a[0]);
                var count = Count(a[1]);
                host.Progress.ByRule(() => Items.Take(item, count));
                return null;
            });
            engine.Handle("item_count", (a, e) => Items.Bag().TryGetValue(Item(a[0]), out int count) ? count : 0);
            engine.Handle("item_title", (a, e) => Items.Title(Item(a[0])));
            // The games only have whole numbers of these. The rest waits for the next change, or many small amounts would add up to nothing.
            double salt = 0, money = 0;
            double Whole(ref double rest, Val amount)
            {
                rest += Finite(amount);
                double whole = Math.Truncate(rest);
                rest -= whole;
                return whole;
            }

            engine.Handle("give_salt", (a, e) =>
            {
                var amount = Whole(ref salt, a[0]);
                host.Progress.ByRule(() => Items.ChangeSalt(amount));
                return null;
            });
            engine.Handle("salt", (a, e) => Items.Salt);
            engine.Handle("give_money", (a, e) =>
            {
                var amount = Whole(ref money, a[0]);
                host.Progress.ByRule(() => Items.ChangeMoney(amount));
                return null;
            });
            engine.Handle("money", (a, e) => Items.Money);
            engine.Handle("level", (a, e) => Items.Level);

            engine.Handle("message", (a, e) =>
            {
                host.Show(a[0].AsString(), a[1].AsNumber());
                return null;
            });
            engine.Handle("play_sound", (a, e) =>
            {
                Api.PlaySound(a[0].AsString());
                return null;
            });
            engine.Handle("log", (a, e) =>
            {
                host.Log(a[0].AsString());
                return null;
            });
        }

        private static int Count(Val value) { return (int)Math.Max(0f, Math.Min(MostItems, Finite(value))); }

        private static float Finite(Val value)
        {
            var number = (float)value.AsNumber();
            if (float.IsNaN(number) || float.IsInfinity(number)) throw new RuleException("the number is too big");
            return number;
        }

        private static Vector2 Place(Val x, Val y) { return new Vector2(Finite(x), Finite(y)); }
    }
}
