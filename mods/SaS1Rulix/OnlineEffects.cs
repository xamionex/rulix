using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MonsterEdit.monsters;
using ProjectTower;
using ProjectTower.character.def;
using ProjectTower.character.draw;

namespace Rulix
{
    /// <summary>
    /// Shows the effects of rules to friends in Salt and Sanctuary. SaSTogether only sends the particles that belong to a monster, so no flames, and nothing about players.
    /// Every game tells the others which effects its own characters have, and hears the same about its copies of theirs.
    /// The game never updates a copy, so this does it for as long as there is something to see. Only the game that runs a character takes its health.
    /// </summary>
    internal static class OnlineEffects
    {
        /// <summary>A rule can give an effect to every monster on every frame. For friends it is enough to hear about all of them this often.</summary>
        private const double QuietSeconds = 0.1;
        /// <summary>After this time friends hear about an effect again. Someone could have joined since then, or came close enough to see the monster.</summary>
        private const double RepeatSeconds = 2.0;
        /// <summary>Lightning is over after a quarter of a second. The news about an end waits this long after the last note, so friends still see all of it.</summary>
        private const double EndSeconds = 0.4;
        /// <summary>An effect is over when there is no news about it for this long. The news about its end gets lost when the rules pause, or when the host rests and other monsters take the places of the old ones.</summary>
        private const double LostSeconds = 5.0;
        /// <summary>Light and glowing weapons take a moment to fade after their effect.</summary>
        private const double FadeSeconds = 3.0;
        /// <summary>One packet should fit into about 1000 bytes.</summary>
        private const int NotesPerPacket = 1000 / Note.Size;
        /// <summary>The parts of a body that are the weapon.</summary>
        private const int FirstWeaponPart = 256, LastWeaponPart = 383;
        /// <summary>How many particles per second the game makes on each of them. It makes 4 for every picture of an animation, and shows 30 pictures per second.</summary>
        private const float WeaponParticles = 120f;

        /// <summary>The particles of these belong to the character, so SaSTogether already shows them on monsters.</summary>
        private static readonly int[] SeenOnMonsters =
        {
            CharBuffs.CHAR_BUFF_FASTER_HEAL, CharBuffs.CHAR_BUFF_HEAL, CharBuffs.CHAR_BUFF_PROTECT, CharBuffs.CHAR_BUFF_LIGHT, CharBuffs.CHAR_BUFF_FAST_HEAL,
            CharBuffs.CHAR_BUFF_VISION, CharBuffs.CHAR_BUFF_WILL, CharBuffs.CHAR_BUFF_HEAL_MANA, CharBuffs.CHAR_BUFF_SLOW_MANA,
        };

        private enum Who : byte
        {
            /// <summary>A monster, which only the host's game runs.</summary>
            Monster,
            /// <summary>A player of the game that sent the note.</summary>
            Sender,
            /// <summary>A player of the game that gets the note. A rule of the host gave them the effect, and their own game has to do it.</summary>
            Receiver,
        }

        /// <summary>One effect of one character, as it is sent.</summary>
        private struct Note
        {
            public const int Size = 15;

            public Who Who;
            /// <summary>The number of the monster, or which player of that PC.</summary>
            public int Number;
            public byte Buff;
            /// <summary>A rule gave it since the last note.</summary>
            public bool IsNew;
            /// <summary>What is left of the effect, and how much of that goes away per second. For the receiver these are the power and the seconds from the rule.</summary>
            public float Left, Speed;

            /// <summary>Notes come from another computer, so nothing in them is sure.</summary>
            public bool IsValid
            {
                get
                {
                    return Who <= Who.Receiver && (Who == Who.Monster || Number >= 0 && Number < Copies.PlayersPerGame) && Buff < Api.BuffCount
                        && !float.IsNaN(Left) && !float.IsInfinity(Left) && !float.IsNaN(Speed) && !float.IsInfinity(Speed);
                }
            }

            public void Write(BinaryWriter to)
            {
                to.Write((byte)Who);
                to.Write(Number);
                to.Write(Buff);
                to.Write(IsNew);
                to.Write(Left);
                to.Write(Speed);
            }

            public static Note Read(BinaryReader from)
            {
                return new Note
                {
                    Who = (Who)from.ReadByte(),
                    Number = from.ReadInt32(),
                    Buff = from.ReadByte(),
                    IsNew = from.ReadBoolean(),
                    Left = from.ReadSingle(),
                    Speed = from.ReadSingle(),
                };
            }
        }

        /// <summary>A note about a copy and who sent it.</summary>
        private sealed class News
        {
            public string From;
            public Note Note;
            /// <summary>How long it waits for the copy.</summary>
            public double Until;
        }

        /// <summary>What there is to see on a copy.</summary>
        private sealed class Sight
        {
            /// <summary>The last news about it, which also says how to find the copy.</summary>
            public News Last;
            /// <summary>When each effect is over without more news. Only for those from rules, because the game gives Torch to everyone who holds one.</summary>
            public readonly Dictionary<int, double> Ends = new Dictionary<int, double>();
            /// <summary>How long the copy still needs updates.</summary>
            public double Until;
        }

        private sealed class Given
        {
            public double ToldAt;
            /// <summary>A rule gave it since the last note.</summary>
            public bool IsNew;
            /// <summary>What the rule gave. A short effect can be over before the first note is sent.</summary>
            public float Left, Speed;
        }

        private static Together _session;
        private static Action<string> _log;
        /// <summary>True while the rules run for everyone in the session.</summary>
        private static bool _shared;
        /// <summary>The effects that rules gave to our own characters, by the character and the effect.</summary>
        private static readonly Dictionary<int, Given> ByRules = new Dictionary<int, Given>();
        private static double _toldAt;
        /// <summary>News that came before their copy did, only the last one about each effect. A new monster can need a moment.</summary>
        private static readonly Dictionary<string, News> Waiting = new Dictionary<string, News>();
        /// <summary>The copies that have something to show.</summary>
        private static readonly Dictionary<Character, Sight> Shown = new Dictionary<Character, Sight>();

        /// <summary>How many particles are due on each part of a weapon. The rest below 1 stays for the next frame.</summary>
        private static float _weaponParticles;

        /// <summary>The copy whose effects run right now, or null.</summary>
        public static Character Showing { get; private set; }

        private static double Now { get { return GameHost.Instance.Engine.Now; } }

        public static void Start(Together session, Harmony harmony, Action<string> log)
        {
            if (session.Copies == null) return;
            _session = session;
            _log = log;
            session.ReceivedEffects += (from, data) => Guard(() => Receive(from, data));
            Guard(() =>
            {
                foreach (var name in new[] { "DrawLight", "DrawBubbleGlows" })
                    harmony.Patch(AccessTools.Method(typeof(CharDrawEffects), name), prefix: new HarmonyMethod(typeof(OnlineEffects), nameof(BeforeGlow)),
                        finalizer: new HarmonyMethod(typeof(OnlineEffects), nameof(AfterGlow)));
            });
        }

        /// <summary>Rules work without this, so a problem in here must not stop them.</summary>
        private static void Guard(Action action)
        {
            if (_session == null) return;
            try
            {
                action();
            }
            catch (Exception e)
            {
                _session = null;
                Forget();
                _log("Friends don't see the effects of rules until the game restarts: " + e);
            }
        }

        /// <summary>Call when the world is gone.</summary>
        public static void Forget()
        {
            _shared = false;
            ByRules.Clear();
            Waiting.Clear();
            foreach (var c in Shown.Keys.ToArray()) Leave(c);
        }

        /// <summary>Passes an effect on to the game of a friend. False when this is no friend, so our own game has to do it.</summary>
        public static bool GiveToFriend(Character c, int buff, float power, float seconds)
        {
            bool isFriend = false;
            Guard(() =>
            {
                if (!Api.IsAnyPlayer(c) || !_session.Copies.IsFriend(c, out var friend, out int number)) return;
                isFriend = true;
                Send(friend, new[] { new Note { Who = Who.Receiver, Number = number, Buff = (byte)buff, Left = power, Speed = seconds } });
            });
            return isFriend;
        }

        /// <summary>Remembers that a rule gave this effect to one of our own characters.</summary>
        public static void Track(Character c, int buff)
        {
            if (_session == null) return;
            int key = c.ID * Api.BuffCount + buff;
            if (!ByRules.TryGetValue(key, out var given)) ByRules[key] = given = new Given();
            given.IsNew = true;
            given.Left = c.buffs.GetMagicBuffFrame(buff);
            given.Speed = Api.BuffSpeed(c, buff);
        }

        /// <summary>Call after the rules had their turn.</summary>
        public static void Update(bool rulesRun)
        {
            Guard(() =>
            {
                _shared = rulesRun && _session.Active;
                Tell();
                foreach (var news in Waiting.ToArray())
                    if (Copy(news.Value) || Now >= news.Value.Until) Waiting.Remove(news.Key);
                _weaponParticles = _weaponParticles % 1f + WeaponParticles * Game1.frameTime;
                foreach (var shown in Shown.ToArray()) Show(shown.Key, shown.Value);
            });
        }

        private static void Tell()
        {
            if (Now - _toldAt < QuietSeconds) return;
            var notes = new List<Note>();
            foreach (var pair in ByRules.ToArray())
            {
                var c = Api.All[pair.Key / Api.BuffCount];
                var given = pair.Value;
                int buff = pair.Key % Api.BuffCount;
                bool isNew = given.IsNew;
                float left = isNew ? given.Left : c.buffs.GetMagicBuffFrame(buff);
                float speed = isNew ? given.Speed : Api.BuffSpeed(c, buff);
                bool isOver = !isNew && (!c.exists || left <= 0f);
                if (!isNew && Now - given.ToldAt < (isOver ? EndSeconds : RepeatSeconds)) continue;
                given.IsNew = false;
                given.ToldAt = Now;
                if (isOver) ByRules.Remove(pair.Key);
                // The game turns this one into poison, so a cure ended that too.
                if (isOver && buff == CharBuffs.CHAR_DEBUFF_DRUNK) Track(c, CharBuffs.CHAR_DEBUFF_POISON);
                if (!_shared || !IsOurs(c, out var who, out int number)) continue;
                if (who == Who.Monster && SeenOnMonsters.Contains(buff)) continue;
                notes.Add(new Note { Who = who, Number = number, Buff = (byte)buff, IsNew = isNew, Left = Math.Max(0f, left), Speed = speed });
            }
            if (notes.Count == 0) return;
            _toldAt = Now;
            foreach (var friend in _session.Others) Send(friend.Key, notes);
        }

        /// <summary>False for characters that another game runs, or that every game has on its own.</summary>
        private static bool IsOurs(Character c, out Who who, out int number)
        {
            who = Who.Sender;
            number = _session.Copies.OwnNumber(c);
            if (number >= 0) return true;
            who = Who.Monster;
            var monster = _session.IsHost ? _session.Copies.MonsterNumber(c) : null;
            number = monster ?? 0;
            return monster != null;
        }

        private static void Send(string friend, ICollection<Note> notes)
        {
            for (int sent = 0; sent < notes.Count; sent += NotesPerPacket)
            {
                var data = new MemoryStream();
                var writer = new BinaryWriter(data);
                foreach (var note in notes.Skip(sent).Take(NotesPerPacket)) note.Write(writer);
                _session.SendEffects(friend, data.ToArray());
            }
        }

        private static void Receive(string from, byte[] data)
        {
            if (!_shared) return;
            bool isHost = _session.Copies.IsHost(from);
            var reader = new BinaryReader(new MemoryStream(data));
            for (int i = 0; i < data.Length / Note.Size; i++)
            {
                var note = Note.Read(reader);
                // Only the host has rules and monsters. Everyone else can only talk about themselves.
                if (!note.IsValid || !isHost && note.Who != Who.Sender) continue;
                if (note.Who == Who.Receiver)
                {
                    var player = _session.Copies.Own(note.Number);
                    if (player != null) Api.SetBuff(player, note.Buff, note.Left, note.Speed);
                    continue;
                }
                var about = string.Join(" ", from, note.Who, note.Number, note.Buff);
                note.IsNew |= Waiting.TryGetValue(about, out var last) && last.Note.IsNew;
                Waiting[about] = new News { From = from, Note = note, Until = Now + RepeatSeconds };
            }
        }

        private static Character Find(News news)
        {
            return news.Note.Who == Who.Monster ? _session.Copies.Monster(news.Note.Number) : _session.Copies.Friend(news.From, news.Note.Number);
        }

        /// <summary>Gives the effect to the copy. False while there is none.</summary>
        private static bool Copy(News news)
        {
            var c = Find(news);
            if (c == null) return false;
            var note = news.Note;
            Api.CopyBuff(c, note.Buff, note.Left, note.Speed, note.IsNew);
            if (!Shown.TryGetValue(c, out var sight)) Shown[c] = sight = new Sight();
            sight.Last = news;
            sight.Ends[note.Buff] = Now + LostSeconds;
            sight.Until = Now + FadeSeconds;
            return true;
        }

        private static void Show(Character c, Sight sight)
        {
            if (Now >= sight.Until || Find(sight.Last) != c)
            {
                Leave(c);
                return;
            }
            foreach (var effect in sight.Ends.ToArray())
            {
                if (Now < effect.Value && c.buffs.GetMagicBuffFrame(effect.Key) > 0f)
                {
                    sight.Until = Now + FadeSeconds;
                    continue;
                }
                Api.CopyBuff(c, effect.Key, 0f, 0f, false);
                sight.Ends.Remove(effect.Key);
            }
            bool isMonster = sight.Last.Note.Who == Who.Monster;
            int id = c.ID;
            float hp = c.hp, stamina = c.stamina, lostHp = c.hpCapDmg, lostStamina = c.spCapDmg, showHp = c.update.showHP, damage = c.update.dmgVal;
            // SaSTogether already sends the numbers of monsters, and the game shows none for someone without health.
            if (isMonster) c.hp = 0f;
            // The game adds up the damage numbers of everyone with the same ID. For a guest all friends have 0, and often the guest too.
            if (Api.All[id] != c) c.ID = ~RuntimeHelpers.GetHashCode(c);
            Showing = c;
            try
            {
                c.buffs.Update();
                if (!isMonster) ShowOnWeapon(c);
            }
            finally
            {
                Showing = null;
                c.ID = id;
                c.hp = hp;
                c.stamina = stamina;
                c.hpCapDmg = lostHp;
                c.spCapDmg = lostStamina;
                if (!isMonster)
                {
                    c.update.showHP = showHp;
                    c.update.dmgVal = damage;
                }
            }
        }

        /// <summary>SaSTogether can take the same copy again when a friend comes back, so nothing may stay on it. A monster can become a real one, for example to die, and then the game does the rest.</summary>
        private static void Leave(Character c)
        {
            Shown.Remove(c);
            if (Copies.IsStandIn(c)) Api.ClearBuffs(c);
        }

        /// <summary>The flames, sparks or drops along a weapon. The game makes them while it moves a character, which it doesn't do with copies.</summary>
        private static void ShowOnWeapon(Character c)
        {
            int buff = c.buffs.GetMagicBuff();
            bool isHidden = c.draw.consumableIdx > -1 && c.anim.animName != "buff";
            if (buff == 0 || !c.equipment.active || isHidden) return;
            var monster = MonsterCatalog.catalog[c.monsterIdx];
            var body = CharDefMgr.charDefList[monster.defIdx];
            var keys = body.animation[c.anim.anim].keyFrame;
            int picture = c.anim.key >= 0 && c.anim.key < keys.Length ? keys[c.anim.key].frameRef : -1;
            if (picture < 0 || picture >= body.frame.Length) return;
            var frame = body.frame[picture];
            for (int i = 0; i < frame.parts; i++)
            {
                var part = frame.GetPart(i);
                if (part.idx < FirstWeaponPart || part.idx > LastWeaponPart) continue;
                // The game does nothing when the first number is the time of the last call, so this is any other one.
                for (int k = 0; k < (int)_weaponParticles; k++) c.trigs.effects.UpdateMagicBuff(c.trigs.trigDelta + 0.5f, part, c.face, false, -1, monster.scale, c.loc, body, frame, i, 0f, c, buff);
            }
        }

        /// <summary>The game draws light and shields only for a player of this PC, so a friend counts as the first one for a moment.</summary>
        private static void BeforeGlow(Character ___c, out bool __state)
        {
            __state = Shown.ContainsKey(___c) && Copies.IsStandIn(___c) && Api.Player != null;
            if (__state) ___c.playerIdx = Api.Player.playerIdx;
        }

        private static void AfterGlow(Character ___c, bool __state) { if (__state) ___c.playerIdx = -1; }
    }
}
