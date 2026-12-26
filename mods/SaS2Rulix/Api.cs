global using Common;
global using ProjectMage.character;
global using ProjectMage.config;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bestiary.monsters;
using HarmonyLib;
using Menumancer.hud;
using NetworkingCommon;
using ProjectMage;
using ProjectMage.Networking;
using ProjectMage.character.buffs;
using ProjectMage.gamestate;
using ProjectMage.hit;
using ProjectMage.player;
using ProjectMage.sfx;

namespace Rulix
{
    /// <summary>Everything Rulix needs from Salt and Sacrifice.</summary>
    internal static class Api
    {
        public const string Game = "sas2";
        public const int BuffCount = CharBuffs.TOTAL_BUFFS;
        public static readonly HashSet<int> Debuffs = BuffNames.Debuffs(typeof(CharBuffs));
        private const int MonsterType = 1;
        private const string FlyingAnim = "fly", ThrownAnim = "jlift", BeatenAnim = "subdued";

        private delegate void PlaySoundCall(int bank, string sound, Vector2 loc, bool onGamePad, int gamePadIdx);

        private static readonly PlaySoundCall PlaySnd = AccessTools.MethodDelegate<PlaySoundCall>(
            AccessTools.Method(typeof(Sound), "PlaySnd", new[] { typeof(int), typeof(string), typeof(Vector2), typeof(bool), typeof(int) }));
        private static readonly Action<CharAnim, string, bool, bool> SetAnim = AccessTools.MethodDelegate<Action<CharAnim, string, bool, bool>>(
            AccessTools.Method(typeof(CharAnim), "SetAnim", new[] { typeof(string), typeof(bool), typeof(bool) }));
        private static readonly Func<CharAnim, string, int> CheckAnim = AccessTools.MethodDelegate<Func<CharAnim, string, int>>(AccessTools.Method(typeof(CharAnim), "CheckAnim", new[] { typeof(string) }));
        private static readonly Func<bool> InColosseum = AccessTools.MethodDelegate<Func<bool>>(AccessTools.PropertyGetter(typeof(ColosseumMgr), "IsActive"));
        private static readonly Func<int, int, bool> UsedByCoopPlayer = AccessTools.MethodDelegate<Func<int, int, bool>>(AccessTools.Method(typeof(GameStateManager), "IsGamepadUsedByCoopPlayer"));

        public static Character[] All { get { return CharMgr.character; } }
        public static bool Ready { get { return ProjectMage.loader.Loader.isLoadComplete; } }
        public static bool InWorld { get { return GameState.state == GameState.STATE_PLAYING && CharMgr.character != null && Player != null; } }

        public static Character Player
        {
            get
            {
                var player = PlayerMgr.player == null ? null : PlayerMgr.player[0];
                if (player == null || !player.active || player.charIdx < 0) return null;
                var c = CharMgr.character[player.charIdx];
                return c != null && c.exists ? c : null;
            }
        }

        public static bool IsEnemy(Character c)
        {
            return c.playerIdx < 0 && c.npcIdx < 0 && c.monsterIdx >= 0 && MonsterCatalog.monsterDef[c.monsterIdx].type == MonsterType;
        }

        public static bool IsBoss(Character c) { return c.IsMageOrBoss() && c.playerIdx < 0; }
        /// <summary>You or a friend.</summary>
        public static bool IsAnyPlayer(Character c) { return c.playerIdx > -1; }
        /// <summary>Mages, some bosses and monsters that can be devoured only get weak without health. The game handles them on its own.</summary>
        public static bool DiesWithoutHealth(Character c)
        {
            var monster = c.monsterIdx >= 0 ? MonsterCatalog.monsterDef[c.monsterIdx].gameMonster : null;
            return monster == null || !monster.mage && !monster.dieTierBig && !monster.devourable;
        }

        private static readonly Dictionary<int, KeyValuePair<int, int>> HitBy = new Dictionary<int, KeyValuePair<int, int>>();

        /// <summary>The game only remembers hits by players in lastHitBy, so hits by monsters are kept here, with the lastHitBy of that moment.</summary>
        public static void NoteHit(Character c, Character attacker) { HitBy[c.ID] = new KeyValuePair<int, int>(attacker == null ? -1 : attacker.ID, c.lastHitBy); }
        public static void ForgetHits(Character c) { HitBy.Remove(c.ID); }
        /// <summary>Make it look like this attacker hit last, which decides about the kill and the drops.</summary>
        public static void Blame(Character c, Character attacker)
        {
            c.lastHitBy = attacker == null ? -1 : attacker.ID;
            NoteHit(c, attacker);
        }

        public static int LastHitBy(Character c) { return HitBy.TryGetValue(c.ID, out var hit) && hit.Value == c.lastHitBy ? hit.Key : c.lastHitBy; }

        public static float MaxHp(Character c) { return c.stats.GetMaxHP(); }
        public static string MonsterName(Character c) { return c.monsterIdx >= 0 ? MonsterCatalog.monsterDef[c.monsterIdx].name : ""; }

        public static string MonsterTitle(Character c)
        {
            var titles = c.monsterIdx >= 0 ? MonsterCatalog.monsterDef[c.monsterIdx].title : null;
            return titles == null || string.IsNullOrEmpty(titles[Game1.language]) ? MonsterName(c) : titles[Game1.language];
        }

        public static bool MonsterExists(string name)
        {
            return MonsterCatalog.indexLookup.TryGetValue(name, out var idx) && MonsterCatalog.monsterDef[idx].type == MonsterType;
        }

        public static Character Spawn(string monster, Vector2 loc)
        {
            int face = Player != null && Player.loc.X > loc.X ? 1 : 0;
            int id = CharMgr.AddCharacter(loc, face, monster);
            if (id < 0) return null;
            var c = CharMgr.character[id];
            PutOnGround(c);
            // The game only tells the other players about monsters that it added itself. This message also has the state and the animation.
            NetworkEvents.OnCharacterSpawn(id, false, 0f);
            return c;
        }

        /// <summary>
        /// The game adds every monster as if it stands on the ground, and one that stands in the air stays stuck there.
        /// Like this it falls the way it does when it runs off a ledge.
        /// </summary>
        private static void PutOnGround(Character c)
        {
            if (c.state != Character.STATE_GROUNDED) return;
            float ground = CharCols.GetGround(c.loc + new Vector2(0f, -32f));
            // Others, like a mimic that waits as a chest, can't fall.
            if (ground - c.loc.Y > 30f && c.anim.animName == "idle")
            {
                c.state = Character.STATE_AIRBORNE;
                SetAnim(c.anim, FlyingAnim, false, true);
            }
            else c.loc.Y = ground;
        }

        public static void Kill(Character c, Character killer)
        {
            Blame(c, killer);
            c.hp = 0f;
            HitManager.DoDeath(c, killer);
        }

        public static void Damage(Character c, float amount, Character attacker)
        {
            if (attacker != c) Blame(c, attacker);
            HitManager.DealDamage(c, amount);
            if (c.hp <= 0f && c.dyingFrame <= 0f) HitManager.DoDeath(c, attacker);
        }

        public static void Teleport(Character c, Vector2 loc)
        {
            c.loc = loc;
            c.traj = default(Vector2);
            c.state = Character.STATE_AIRBORNE;
        }

        /// <summary>A boss waits in its arena until you come in. The game lets nobody hit it before that.</summary>
        private static bool WaitsForFight(Character c)
        {
            var arenas = GameSessionMgr.gameSession.mapMgr.arenas;
            int arena = c.boss ? arenas.GetArenaIdx(c) : -1;
            return arena > -1 && arenas.active != arena;
        }

        public static bool OnGround(Character c) { return c.state == Character.STATE_GROUNDED; }

        public static void Push(Character c, Vector2 speed)
        {
            // Someone who is beaten waits to be devoured. A throw would end that.
            if (WaitsForFight(c) || c.anim.animName == BeatenAnim) return;
            c.traj = speed;
            if (speed.Y < 0f && OnGround(c))
            {
                c.state = Character.STATE_AIRBORNE;
                // Someone who stands or runs goes right back to that speed, so players look like in a jump.
                if (c.playerIdx > -1 && Characters.Alive(c)) SetAnim(c.anim, FlyingAnim, false, true);
            }
            if (!IsEnemy(c) || IsBoss(c)) return;
            if (c.state == Character.STATE_HOVER)
            {
                // Those who fly have a speed of their own and always head for a place.
                c.hoverTraj = speed;
                c.hoverTarg = c.loc + speed;
            }
            else if (c.state == Character.STATE_AIRBORNE && CheckAnim(c.anim, ThrownAnim) >= 0)
            {
                // An enemy that walks goes right back to its walking speed, so it needs the animation that the game uses to throw them.
                if (speed.X != 0f) c.face = speed.X > 0f ? 0 : 1;
                SetAnim(c.anim, ThrownAnim, false, true);
            }
        }

        /// <summary>Some effects, like poison and frost, only start after several hits. This is more than anyone can resist, so one Give Effect is enough.</summary>
        private const float FullBuild = 1000f;

        public static void SetBuff(Character c, int buff, float power, float seconds)
        {
            c.buffs.SetBuff(buff, power, seconds, c.buffs.buff[buff].threshhold ? FullBuild : 0f);
        }

        public static void PlaySound(string name) { PlaySnd(Sound.sfxIdx, name, Player.loc, false, -1); }

        public static bool HasFocus { get { return Game1.Instance.IsActive; } }

        /// <summary>The controller of the first player, with nothing pressed when there is none.</summary>
        public static GamePadState Pad
        {
            get
            {
                int index = PlayerMgr.player[0].inputProfile.gamepadIdx;
                return index < 0 || UsedByCoopPlayer(0, index) ? default(GamePadState) : GlobalInputMgr.gps[index];
            }
        }

        /// <summary>The keys of the first player, as set in the options.</summary>
        public static InputMapping[] Controls { get { return PlayerMgr.player[0].inputProfile.inputMapping; } }
        /// <summary>The game still uses the name from Salt and Sanctuary for this one.</summary>
        public static string ControlName(string name) { return name == "switch_loadout" ? "ranged" : name; }

        /// <summary>Why rules have to stay off right now, or null.</summary>
        public static string PauseReason()
        {
            return InColosseum() ? "Rules are off in the Colosseum" : null;
        }

        /// <summary>The game's own co-op.</summary>
        public static ISession FindSession(Harmony harmony, Action<string> log) { return new GameSession(harmony); }

        public static IEnumerable<KeyValuePair<string, KeyValuePair<string, string>[]>> Choices()
        {
            KeyValuePair<string, string> Pair(string value, string label) { return new KeyValuePair<string, string>(value, label); }
            var monsters = MonsterCatalog.monsterDef.Where(m => m.type == MonsterType && !string.IsNullOrEmpty(m.name))
                .Select(m => Pair(m.name, m.title != null && !string.IsNullOrEmpty(m.title[0]) ? m.title[0] : m.name)).ToArray();
            yield return new KeyValuePair<string, KeyValuePair<string, string>[]>("monster", monsters);
            yield return new KeyValuePair<string, KeyValuePair<string, string>[]>("sound", SoundNames().Distinct().OrderBy(n => n).Select(n => Pair(n, n)).ToArray());
            yield return new KeyValuePair<string, KeyValuePair<string, string>[]>("item", Items.AllNames().Distinct().Select(n => Pair(n, Items.Title(n))).OrderBy(p => p.Value).ToArray());
            yield return new KeyValuePair<string, KeyValuePair<string, string>[]>("buff", BuffNames.Of(typeof(CharBuffs), "BUFF_", "DEBUFF_"));
        }

        private static IEnumerable<string> SoundNames()
        {
            var banks = Traverse.Create(typeof(Sound)).Field("soundMgr").Field("soundBank").GetValue() as IList;
            if (banks == null || Sound.sfxIdx < 0 || Sound.sfxIdx >= banks.Count) return new string[0];
            var sounds = Traverse.Create(banks[Sound.sfxIdx]).Field("soundBankSnd").GetValue() as IList;
            return (sounds ?? new object[0]).Cast<object>().Select(s => Traverse.Create(s).Field("name").GetValue<string>()).Where(n => !string.IsNullOrEmpty(n));
        }

        public static void DrawLines(string[] lines)
        {
            var viewport = Game1.Instance.GraphicsDevice.Viewport;
            float scale = viewport.Height / 1080f;
            SpriteTools.BeginAlpha();
            for (int i = 0; i < lines.Length; i++)
                Text.DrawText(new StringBuilder(lines[i]), new Vector2(viewport.Width / 2f, (120f + i * 44f) * scale), Color.White, 0.7f * scale, 1);
            SpriteTools.End();
        }
    }

    [HarmonyPatch]
    internal static class Hooks
    {
        [HarmonyPostfix, HarmonyPatch(typeof(GameState), "Update")]
        private static void Frame() { Plugin.Guard(h => h.Frame()); }

        [HarmonyPostfix, HarmonyPatch(typeof(CharMgr), "Update")]
        private static void World(float frameTime)
        {
            Plugin.Guard(h =>
            {
                h.WorldFrame(frameTime);
                h.UpdateKeys();
            });
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameState), "Draw")]
        private static void Draw() { Plugin.Guard(h => h.Draw()); }

        [HarmonyPostfix, HarmonyPatch(typeof(Character), "Init")]
        private static void Init(Character __instance)
        {
            Plugin.Guard(h =>
            {
                Api.ForgetHits(__instance);
                h.Characters.OnInit(__instance);
            });
        }

        /// <summary>How much the rules changed the last damage, so the number on the screen fits.</summary>
        private static float _changed = 1f;

        [HarmonyPrefix, HarmonyPatch(typeof(HitManager), "CalculateAndDealDamage")]
        private static void HitStarts(Character owner, Character targ)
        {
            _changed = 1f;
            Plugin.Guard(h => Api.NoteHit(targ, owner));
        }

        /// <summary>Hits by friends arrive here. The game remembers who it was only after the damage.</summary>
        [HarmonyPrefix, HarmonyPatch(typeof(NetworkEvents), "OnPacket", typeof(INetworkPlayer), typeof(CharacterDamagePacket))]
        private static void FriendHits(INetworkPlayer sender, CharacterDamagePacket damagePacket)
        {
            Plugin.Guard(h =>
            {
                if (damagePacket.characterIndex >= CharMgr.character.Length) return;
                var target = CharMgr.character[damagePacket.characterIndex];
                var player = NetworkMgr.Instance.GetRemotePlayer(sender, damagePacket.playerIndex);
                if (player != null && player.active && target.iteration == damagePacket.iteration && target.hp > 0f) Api.NoteHit(target, CharMgr.character[player.charIdx]);
            });
        }

        [HarmonyPrefix, HarmonyPatch(typeof(HitManager), "DealDamage")]
        private static void BeforeDamage(Character targ, ref float total)
        {
            float amount = total;
            Plugin.Guard(h => amount = h.Characters.BeforeDamage(targ, amount));
            _changed = total > 0f ? amount / total : 1f;
            total = amount;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(HitManager), "ShowDamage")]
        private static bool ShowDamage(ref float total)
        {
            total *= _changed;
            bool show = _changed > 0f;
            _changed = 1f;
            return show;
        }
    }
}
