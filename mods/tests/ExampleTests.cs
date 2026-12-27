using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rulix;

/// <summary>Plays the examples of the app in a made-up world and compares every word of what they do.</summary>
internal sealed class ExampleTests
{
    private const double Me = 1, Enemy = 2, Other = 3, FarEnemy = 4, Online = 7, Partner = 8, Boss = 9, OtherBoss = 19;
    private static readonly double[] Players = { Me, Online, Partner }, Bosses = { Boss, OtherBoss };

    /// <summary>
    /// One game with some of the examples. Everyone stands ten steps from the next one, only the far enemy doesn't.
    /// The filters of the starters work like in the real mods.
    /// </summary>
    private sealed class World : IRuleHost
    {
        public readonly Engine Engine;
        public readonly List<string> Logged = new List<string>();
        /// <summary>Everyone else has 10 of 100.</summary>
        public readonly Dictionary<double, double> Health = new Dictionary<double, double> { { Me, 50 } };
        public double Salt = 1000;
        /// <summary>Where the far enemy stands.</summary>
        public double FarX = 5000;
        /// <summary>What is left of someone's health in percent when it drops.</summary>
        public double Percent = 20;
        public double[] Enemies = { Enemy, Other, FarEnemy, Boss };
        /// <summary>Bosses that wait in their arena for the fight.</summary>
        public double[] Waiting = new double[0];
        /// <summary>Whether every Chance is true. Without a value it is up to luck.</summary>
        public bool? Lucky = true;
        private readonly List<string> _done = new List<string>();

        public World(string game, IEnumerable<Dictionary<string, object>> examples)
        {
            Engine = new Engine(NodeList.Embedded(game), this) { Random = new Random(1) };
            var world = new Dictionary<string, Func<Val[], Val>>
            {
                { "player", a => Me },
                { "enemy_list", a => Val.List(Enemies.Select(Val.Number)) },
                { "nearest_enemy", a => Enemies.Where(e => a[2].Truthy() || !Waiting.Contains(e)).DefaultIfEmpty(-1).First() },
                { "char_is", a => Is(a[0].AsNumber(), a[1].AsString()) },
                { "char_name", a => "monster" + a[0].Display() },
                { "char_title", a => "Monster " + a[0].Display() },
                { "char_x", a => a[0].AsNumber() == FarEnemy ? FarX : a[0].AsNumber() * 10 },
                { "char_y", a => 0.0 },
                { "char_hp", a => Health.TryGetValue(a[0].AsNumber(), out var health) ? health : 10.0 },
                { "char_max_hp", a => 100.0 },
                { "salt", a => Salt },
                { "level", a => 10.0 },
            };
            foreach (var name in Engine.MissingHandlers().ToArray())
                Engine.Handle(name, (a, e) =>
                {
                    if (world.TryGetValue(name, out var value)) return value(a);
                    _done.Add(string.Join(" ", new[] { name }.Concat(a.Select(v => v.AsString())).ToArray()));
                    return null;
                });
            Engine.Handle("chance", (a, e) =>
            {
                if (Lucky == null) return Engine.Random.NextDouble() * 100 < a[0].AsNumber();
                _done.Add("chance " + a[0].Display());
                return Lucky.Value;
            });
            Engine.Load(JsonWriter.Write(JsonWriter.Obj("rules", examples.Select(e => JsonWriter.Obj("id", Name(e), "name", Name(e), "enabled", true, "script", MiniJson.Field(e, "script"))).ToArray())));
        }

        private static bool Is(double who, string group)
        {
            switch (group)
            {
                case "anyone": return true;
                case "player": return Players.Contains(who);
                case "enemy": return !Players.Contains(who);
                case "boss": return Bosses.Contains(who);
                default: return "monster" + who == group;
            }
        }

        public bool Matches(string ev, Val[] settings, EventContext context)
        {
            if (ev == "signal") return settings[0].SameAs(context.Values["name"]);
            if (ev == "key_pressed") return settings.Any(s => s.SameAs(context.Values["pressed"]));
            if (settings.Length == 0) return true;
            if (!Is(context.Values["target"].AsNumber(), settings[0].AsString())) return false;
            if (ev == "hp_below") return context.Values["percent"].AsNumber() < settings[1].AsNumber();
            if (ev != "on_kill" && ev != "on_deal_damage" || context.Values["attacker"].AsNumber() == Me) return true;
            return settings.Length > 1 ? settings[1].Truthy() : ev == "on_kill";
        }

        public void Log(string message) { Logged.Add(message); }

        public World Wait(double seconds)
        {
            for (int i = 0; i < seconds * 10 - 0.5; i++) Engine.Update(0.1);
            return this;
        }

        /// <summary>What the rules did since the last question.</summary>
        public string Done()
        {
            var text = string.Join("|", _done);
            _done.Clear();
            return text;
        }

        public EventContext Happens(string ev, double target = Enemy, double amount = 100, double attacker = Me)
        {
            return Engine.Fire(ev, "target", target, "attacker", attacker, "killer", attacker, "amount", amount, "percent", Percent, "level", 10.0, "item", "sword", "x", 0.0, "y", 0.0);
        }

        /// <summary>Something happens, and this is what the rules make of it. What became of the damage is at the end.</summary>
        public string When(string ev, double target = Enemy, double amount = 100, double attacker = Me, double wait = 0)
        {
            var context = Happens(ev, target, amount, attacker);
            Wait(wait);
            if (context.Cancelled) _done.Add("cancelled");
            else if (context.Values["amount"].AsNumber() != amount) _done.Add("damage " + context.Values["amount"].Display());
            return Done();
        }

        public string Press(string keyOrButton)
        {
            Engine.Fire("key_pressed", "pressed", keyOrButton);
            return Done();
        }
    }

    private readonly List<Dictionary<string, object>> _examples;
    private readonly Action<string, string, string> _equal;

    public ExampleTests(string file, Action<string, string, string> equal)
    {
        _examples = MiniJson.AsArray(MiniJson.Parse(File.ReadAllText(file))).Select(MiniJson.AsObject).ToList();
        _equal = equal;
    }

    private static string Name(Dictionary<string, object> example) { return MiniJson.Str(MiniJson.Field(example, "name")); }

    private IEnumerable<Dictionary<string, object>> Of(string game) { return _examples.Where(e => MiniJson.AsArray(MiniJson.Field(e, "games"))?.Contains(game) ?? true); }

    private World Play(string game, string name) { return new World(game, Of(game).Where(e => Name(e) == name)); }

    /// <summary>The far enemy stands just inside and then just outside of the reach of a rule.</summary>
    private void Reaches(string game, string name, double reach, Func<World, string> start)
    {
        foreach (var inside in new[] { true, false })
        {
            var world = Play(game, name);
            world.FarX = inside ? reach - 1 : reach + 1;
            _equal(inside.ToString(), start(world).Split('|').Any(l => l.Split(' ')[1] == FarEnemy.ToString()).ToString(), name + " reaches " + reach + " far in " + game);
        }
    }

    /// <summary>The health in percent drops right to the limit of a rule, and then below it.</summary>
    private void StartsBelow(string game, string name, double percent)
    {
        var world = Play(game, name);
        world.Percent = percent;
        _equal("", world.When("hp_below", Me), name + " does not start at " + percent + "% in " + game);
        world.Percent = percent - 1;
        _equal("True", (world.When("hp_below", Me) != "").ToString(), name + " starts below " + percent + "% in " + game);
    }

    private static string Times(int count, string step) { return string.Join("|", Enumerable.Repeat(step, count)); }

    public void Run()
    {
        foreach (var game in new[] { "sas1", "sas2" })
        {
            All(game);
            Attack(game);
            Defense(game);
            Challenge(game);
            Champions(game);
            Salt(game);
            Tools(game);
            Effects(game);
        }
    }

    /// <summary>All examples at once, with everything that can happen. This only looks for mistakes.</summary>
    private void All(string game)
    {
        var world = new World(game, Of(game)) { Lucky = null };
        var starters = world.Engine.Rules.SelectMany(r => r.Events).Select(e => e.Function).Where(e => e != "signal" && e != "every" && e != "key_pressed").Distinct().ToArray();
        for (int i = 0; i < 80; i++)
        {
            foreach (var ev in starters)
                foreach (var target in new[] { Me, Enemy, Partner, Boss })
                    world.Happens(ev, target, 100, i % 3 == 0 ? -1 : Enemy);
            foreach (var key in new[] { "B", "J", "H", "T", "L3", "R3", "L3+R3" }) world.Press(key);
            world.Wait(i % 2 * 5 + 0.1);
        }
        _equal("", string.Join("|", world.Logged.Concat(world.Engine.Rules.Where(r => r.StoppedBecause != null).Select(r => r.Name))), "all examples run without mistakes in " + game);
    }

    private void Attack(string game)
    {
        _equal("heal 1 10", Play(game, "Life steal").When("on_deal_damage"), "Life steal");

        var berserker = Play(game, "Berserker");
        _equal("damage 150", berserker.When("before_damage"), "Berserker at half health");
        _equal("", berserker.When("before_damage", attacker: Partner), "Berserker is only for you");
        berserker.Health[Me] = 100;
        _equal("", berserker.When("before_damage"), "Berserker at full health");
        foreach (var name in new[] { "Life steal", "Executioner", "Bleeding" }) _equal("", Play(game, name).When("on_deal_damage", attacker: Online), name + " is not for the hits of friends");

        var executioner = Play(game, "Executioner");
        _equal("kill 2", executioner.When("on_deal_damage"), "Executioner");
        _equal("", executioner.When("on_deal_damage", Boss), "Executioner leaves bosses alone");
        executioner.Health[Enemy] = 20;
        _equal("", executioner.When("on_deal_damage"), "Executioner leaves healthy enemies alone");

        var bleeding = Play(game, "Bleeding");
        _equal("chance 20|" + Times(5, "damage 2 10"), bleeding.When("on_deal_damage", wait: 2.6), "Bleeding takes half of the damage");
        _equal("", bleeding.When("on_deal_damage", wait: 0.5), "Bleeding does not start from its own damage");
        _equal("chance 20", bleeding.When("on_deal_damage"), "Bleeding can start again when it is over");
        _equal("", Play(game, "Bleeding").When("on_deal_damage", Boss), "Bosses don't bleed");
        _equal("", Play(game, "Bleeding").When("on_deal_damage", amount: 4), "Bleeding does not start from a tick of fire");
        _equal("chance 20", Play(game, "Bleeding").When("on_deal_damage", amount: 6), "but from a weak hit");

        _equal("play_sound explode|damage 2 25|damage 3 25", Play(game, "Explosive kills").When("on_kill", attacker: Online), "Explosive kills");
        Reaches(game, "Explosive kills", 300, w => w.When("on_kill"));
    }

    private void Defense(string game)
    {
        var chance = Play(game, "Second chance");
        _equal("set_hp 1 50|message Second chance! 3|cancelled", chance.When("before_death", Me), "Second chance");
        _equal("", chance.When("before_death", Me, wait: 58), "Second chance is only there once a minute");
        _equal("set_hp 8 50|message Second chance! 3|cancelled", chance.Wait(3).When("before_death", Partner), "Second chance saves the one who would die");

        _equal("message Second wind 2|" + Times(10, "heal 1 3"), Play(game, "Second wind").When("hp_below", Me, wait: 9), "Second wind");
        StartsBelow(game, "Second wind", 25);

        var shield = Play(game, "Salt shield");
        _equal("give_salt -500|cancelled", shield.When("before_damage", Me), "Salt shield");
        _equal("", shield.When("before_damage", Me, 300), "Salt shield without enough salt");
        _equal("", shield.When("before_damage", Partner), "Your salt is only for you");

        var health = Play(game, "Buy health");
        _equal("give_salt -200|heal 1 25", health.Press("B"), "Buy health");
        health.Health[Me] = 98;
        _equal("give_salt -200|heal 1 25", health.Press("B"), "Buy health for a scratch");
        health.Salt = 199;
        _equal("message You need 200 salt 2", health.Press("B"), "Buy health without enough salt");
        health.Health[Me] = 100;
        _equal("message You are not hurt 2", health.Press("B"), "Buy health at full health");

        var distance = Play(game, "Keep your distance");
        _equal("push 2 -90 900", distance.When("on_hurt", Me, attacker: Enemy), "Keep your distance");
        _equal("", distance.When("on_hurt", Me, attacker: -1), "Keep your distance after a fall");

        // The angle goes a bit up, and those on the right fly to the right.
        const string wave = "play_sound holybolt|push 2 -86.19 1200|push 3 -82.41 1200|push 9 -61.93 1200";
        _equal(wave, Play(game, "Shockwave").Press("J"), "Shockwave");
        _equal(game == "sas1" ? wave : "", Play(game, "Shockwave").Press("L3"), "Shockwave on the left stick in " + game);
        _equal(wave, Play(game, "Shockwave").When("hp_below", Me), "Shockwave at low health");
        StartsBelow(game, "Shockwave", 25);
        Reaches(game, "Shockwave", 510, w => w.Press("J"));
    }

    private void Challenge(string game)
    {
        foreach (var target in new[] { Me, Enemy }) _equal("damage 200", Play(game, "Glass cannon").When("before_damage", target), "Glass cannon");

        var weak = Play(game, "Weak healing");
        _equal("set_hp 1 40", weak.When("on_heal", Me, 20), "Weak healing");
        weak.Health[Me] = 100;
        _equal("", weak.When("on_heal", Me, 90), "Weak healing lets you rest");

        _equal("chance 30|spawn_monster monster2 0 0", Play(game, "They come back").When("on_kill", attacker: Online, wait: 2.1), "They come back");
        _equal("", Play(game, "They come back").When("on_kill", Boss, wait: 2.1), "Bosses don't come back");

        var chaos = Play(game, "Chaos").Wait(29);
        _equal("", chaos.Done(), "Chaos takes its time");
        _equal("True", (chaos.Wait(2).Done() != "").ToString(), "but not more than 30 seconds");
        var rounds = Enumerable.Range(0, 100).Select(i => chaos.Wait(30).Done()).Distinct().OrderBy(r => r, StringComparer.Ordinal);
        _equal(string.Join("\n", "message Everybody jump! 3|push 2 -90 900|push 3 -90 900|push 4 -90 900|push 9 -90 900", "message Free salt! 3|give_salt 500",
            "message That hurts! 3|set_hp 1 25", "message Up you go! 3|push 1 -90 1200", "message You feel great! 3|set_hp 1 100"), string.Join("\n", rounds), "Chaos does one thing every time, and all of them sooner or later");
    }

    private void Champions(string game)
    {
        var world = Play(game, "Champions");
        world.Lucky = null;
        for (int i = 0; i < 500; i++) world.Happens("on_spawn", 100 + i);
        var glowing = world.Done().Split('|').Select(l => double.Parse(l.Split(' ')[1])).ToList();
        _equal("True", (glowing.Count > 20 && glowing.Count < 80).ToString(), "about one in ten is a champion, not " + glowing.Count + " of 500");
        double champion = glowing[0], other = Enumerable.Range(100, 500).First(i => !glowing.Contains(i));
        _equal("damage 50,", world.When("before_damage", champion) + "," + world.When("before_damage", other), "only a champion takes half of the damage");
        // In Sacrifice the glow of the game does this.
        _equal(game == "sas1" ? "damage 200" : "", world.When("before_damage", Me, attacker: champion), "a champion hits twice as hard in " + game);
        _equal("", world.When("before_damage", Me, attacker: other) + world.When("on_kill", other), "the others are as always");
        _equal("give_salt 500|message Champion defeated! 3", world.When("on_kill", champion, attacker: Online), "and pays more");
        _equal((game == "sas1" ? "chance 10|set_buff 2 17 1 3600" : "chance 10|set_buff 2 21 1 3600"), Play(game, "Champions").When("on_spawn"), "a champion glows");
        _equal("", Play(game, "Champions").When("on_spawn", Boss), "Bosses are no champions");
    }

    private void Salt(string game)
    {
        _equal("give_salt 100", Play(game, "Double salt").When("on_salt"), "Double salt");

        var counter = Play(game, "Kill counter");
        for (int i = 1; i <= 10; i++) _equal("message Kills: " + i + " 2" + (i == 10 ? "|give_salt 500" : ""), counter.When("on_kill", attacker: i % 2 == 0 ? Me : Online), "Kill counter");

        var multikill = Play(game, "Multikill");
        multikill.Wait(1);
        _equal("", multikill.When("on_kill", wait: 3), "the first kill");
        _equal("message Double kill! 2|give_salt 100", multikill.When("on_kill", wait: 3), "every quick kill counts from the last one");
        _equal("", multikill.When("on_kill", attacker: Online), "but only yours");
        _equal("message Triple kill! 2|give_salt 250", multikill.When("on_kill", wait: 3), "the third one");
        for (int i = 0; i < 2; i++) _equal("message Rampage! 2|give_salt 500", multikill.When("on_kill", wait: 3), "and all after that");
        _equal("", multikill.Wait(2).When("on_kill"), "after a break the counting starts again");

        var bounty = Play(game, "Bounty");
        _equal("", bounty.When("on_kill"), "no bounty yet");
        var offer = bounty.Wait(60.2).Done();
        double wanted = double.Parse(offer.Split(' ')[3]);
        _equal("message Bounty: Monster " + wanted + " 5", offer, "Bounty");
        _equal("", bounty.When("on_kill", wanted == Enemy ? Other : Enemy), "the wrong monster pays nothing");
        _equal("give_salt 200|message Bounty paid: 200 salt 3", bounty.When("on_kill", wanted, attacker: Online), "the right one pays twice its health");
        _equal("", bounty.When("on_kill", wanted), "but only once");
        bounty.Enemies = new[] { Other };
        _equal("message Bounty: Monster 3 5", bounty.Wait(60).Done(), "a bounty when there is only one enemy");
        bounty.Enemies = new double[0];
        _equal("", bounty.Wait(60).Done() + string.Join("|", bounty.Logged), "no bounty without enemies");

        var greed = Play(game, "Greed");
        _equal("give_salt 0,", greed.When("on_salt") + "," + greed.When("before_damage", Me), "nothing changes before the first kill");
        _equal("message Greed: 1% 2|message Greed: 2% 2", greed.When("on_kill") + "|" + greed.When("on_kill", attacker: Online), "every kill makes you greedier");
        _equal("give_salt 2,damage 102", greed.When("on_salt") + "," + greed.When("before_damage", Me), "more salt and more damage");
        greed.When("player_death", Me);
        _equal("", greed.When("before_damage", Me), "until you die");
    }

    private void Tools(string game)
    {
        foreach (var key in new[] { "H", "L3+R3" }) _equal("teleport 1 20 0|teleport 2 10 0", Play(game, "Swap places").Press(key), "Swap places");
        foreach (var key in new[] { "T", "R3" }) _equal("message 3 near you, the closest is on the right 4", Play(game, "Radar").Press(key), "Radar");
        var radar = Play(game, "Radar");
        radar.FarX = 2009;
        _equal("message 4 near you, the closest is on the right 4", radar.Press("T"), "Radar reaches 2000 far");
        radar.FarX = 2011;
        _equal("message 3 near you, the closest is on the right 4", radar.Press("T"), "and no more");
        radar.Enemies = new[] { Enemy };
        _equal("message 1 near you, the closest is on the right 4", radar.Press("T"), "Radar with one enemy");
        foreach (var name in new[] { "Swap places", "Radar" })
        {
            var empty = Play(game, name);
            empty.Enemies = new double[0];
            _equal(name == "Radar" ? "message No enemies near you 3" : "", empty.Press(name == "Radar" ? "T" : "H") + string.Join("|", empty.Logged), name + " without enemies");
            empty.Enemies = empty.Waiting = new[] { Boss };
            _equal(name == "Radar" ? "message 1 near you, the closest is on the right 4" : "", empty.Press(name == "Radar" ? "T" : "H") + string.Join("|", empty.Logged), name + " with a boss that still waits");
        }

        var timer = Play(game, "Boss timer").Wait(1);
        _equal("", timer.When("on_deal_damage", Enemy, wait: 10) + timer.When("on_kill", Enemy), "other enemies don't count");
        _equal("", timer.When("on_deal_damage", Boss, attacker: Online, wait: 10) + timer.When("on_deal_damage", Boss, wait: 10), "a boss fight");
        _equal("", timer.When("on_deal_damage", OtherBoss, wait: 5), "a second boss joins");
        _equal("message Boss down in 25 seconds 8", timer.When("on_kill", Boss, wait: 5), "the clock runs from the first hit");
        _equal("message Boss down in 10 seconds 8", timer.When("on_kill", OtherBoss, attacker: Online), "every boss has its own");
    }

    private void Effects(string game)
    {
        bool sas1 = game == "sas1";
        string poison = sas1 ? " 4 300 20" : " 1 200 10", weaker = sas1 ? " 4 30 20" : " 1 20 10";
        var venom = Play(game, "Venom").Wait(1);
        _equal("", venom.When("on_deal_damage", amount: 4) + venom.When("on_deal_damage", attacker: Online), "Venom does not start from a tick of fire, or for friends");
        _equal("set_buff 2" + poison, venom.When("on_deal_damage"), "Venom");
        _equal("", venom.When("on_deal_damage", amount: 10), "the ticks of the poison don't poison again");
        _equal("set_buff 3" + weaker, venom.When("on_deal_damage", Other, 10), "every enemy has its own time");
        _equal("set_buff 2" + weaker, venom.Wait(sas1 ? 21.1 : 11.1).When("on_deal_damage", amount: 10), "Venom starts again when the poison is over");

        _equal(sas1 ? "set_buff 2 1 300 1" : "set_buff 2 2 300 3", Play(game, "Burning revenge").When("on_hurt", Me, attacker: Enemy), "Burning revenge");

        string spread = sas1 ? " 4 50 20" : " 1 50 10";
        _equal("set_buff 2" + spread + "|set_buff 3" + spread, Play(game, "Plague").When("on_kill", attacker: Online), "Plague spares bosses and those far away");
        Reaches(game, "Plague", 400, w => w.When("on_kill"));

        _equal(sas1 ? "set_buff 1 8 0.5 30" : "set_buff 1 24 1 15", Play(game, "Fire weapon").When("on_kill"), "Fire weapon");
        foreach (var name in new[] { "Fire weapon", "Untouchable" }) _equal("", Play(game, name).When("on_kill", attacker: Online), name + " is only for your kills");

        var untouchable = Play(game, "Untouchable").Wait(1);
        _equal(sas1 ? Times(3, "set_buff 1 20 1 1") : "set_buff 1 22 1 2", untouchable.When("on_kill", wait: sas1 ? 1.9 : 1.5), "Untouchable");
        _equal(sas1 ? "" : "cancelled", untouchable.When("before_damage", Me), "nothing hurts you in Sacrifice, the effect of Sanctuary does that itself");
        _equal("", untouchable.When("before_damage", Partner) + untouchable.Wait(1).When("before_damage", Me), "but only you, and not for long");

        foreach (var who in new[] { Me, Partner })
            _equal("set_buff " + who + (sas1 ? " 7" : " 16") + " 1 10|message Last stand! 3", Play(game, "Last stand").When("hp_below", who), "Last stand");
        StartsBelow(game, "Last stand", 30);
        if (sas1) return;
        _equal("set_buff 2 3 0 5|set_buff 3 3 0 5|set_buff 9 3 0 5", Play(game, "Cold snap").When("hp_below", Me), "Cold snap");
        StartsBelow(game, "Cold snap", 40);
        Reaches(game, "Cold snap", 610, w => w.When("hp_below", Me));
    }
}
