global using Microsoft.Xna.Framework;
global using ProjectTower.character;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using MapEdit;
using Microsoft.Xna.Framework.Input;
using MonsterEdit.monsters;
using ProjectTower;
using ProjectTower.audio;
using ProjectTower.character.update;
using ProjectTower.game;
using ProjectTower.gamestate;
using ProjectTower.hud;
using ProjectTower.texturesheet;

namespace Rulix
{
    /// <summary>Everything Rulix needs from Salt and Sanctuary.</summary>
    internal static class Api
    {
        public const string Game = "sas1";
        public const int BuffCount = CharBuffs.TOTAL_BUFFS;

        private delegate int AddCharacterCall(string monster, Vector2 loc, int face, int keyIdx, int team);
        private delegate void DamageCall(CharUpdate update, Vector2 loc, float amount, int attackType);
        private delegate void SetBuffCall(CharBuffs buffs, int stat, float value, float build);

        private static readonly AddCharacterCall AddCharacter = AccessTools.MethodDelegate<AddCharacterCall>(
            AccessTools.Method(typeof(CharMgr), "AddCharacter", new[] { typeof(string), typeof(Vector2), typeof(int), typeof(int), typeof(int) }));
        private static readonly DamageCall ShowDamage = AccessTools.MethodDelegate<DamageCall>(
            AccessTools.Method(typeof(CharUpdate), "Damage", new[] { typeof(Vector2), typeof(float), typeof(int) }));
        private static readonly SetBuffCall SetBuffValue = AccessTools.MethodDelegate<SetBuffCall>(
            AccessTools.Method(typeof(CharBuffs), "SetBuff", new[] { typeof(int), typeof(float), typeof(float) }));

        public static Character[] All { get { return CharMgr.character; } }
        public static bool Ready { get { return ProjectTower.gamestate.Loader.loaded && MonsterCatalog.catalog != null; } }
        public static bool InWorld { get { return GameStateManager.gameState == 1 && CharMgr.character != null && Player != null; } }

        public static Character Player
        {
            get
            {
                var c = GameStateManager.GetMainCharacter();
                return c != null && c.exists ? c : null;
            }
        }

        public static bool IsEnemy(Character c) { return c.playerIdx < 0 && c.team == Character.TEAM_BAD_GUYS && c.npcIdx < 0; }
        public static bool IsBoss(Character c) { return c.boss && c.playerIdx < 0; }
        /// <summary>You or a friend. SaSTogether shows friends as characters without a player and marks them with this flag.</summary>
        public static bool IsAnyPlayer(Character c) { return c.playerIdx > -1 || c.flag == "#sastogether-proxy"; }
        public static int LastHitBy(Character c) { return c.lastHitBy; }
        public static bool DiesWithoutHealth(Character c) { return true; }
        public static float MaxHp(Character c) { return c.stats.GetMaxHP(); }

        public static string MonsterName(Character c)
        {
            return c.monsterIdx >= 0 && c.monsterIdx < MonsterCatalog.catalog.Length ? MonsterCatalog.catalog[c.monsterIdx].name : "";
        }

        public static string MonsterTitle(Character c)
        {
            if (c.monsterIdx < 0 || c.monsterIdx >= MonsterCatalog.catalog.Length) return "";
            var titles = MonsterCatalog.catalog[c.monsterIdx].title;
            return titles == null || string.IsNullOrEmpty(titles[Game1.language]) ? MonsterName(c) : titles[Game1.language];
        }

        // GetIdxFromString answers 0 for unknown names, so the name is compared here.
        public static bool MonsterExists(string name) { return MonsterCatalog.catalog.Any(m => m != null && m.name == name); }

        public static Character Spawn(string monster, Vector2 loc)
        {
            int face = Player != null && Player.loc.X > loc.X ? 1 : 0;
            int id = AddCharacter(monster, loc, face, -1, Character.TEAM_BAD_GUYS);
            return id < 0 ? null : CharMgr.character[id];
        }

        /// <summary>The game notices empty health on its next frame and does the rest.</summary>
        public static void Kill(Character c, Character killer)
        {
            c.lastHitBy = killer == null ? -1 : killer.ID;
            c.hp = 0f;
        }

        public static void Damage(Character c, float amount, Character attacker)
        {
            if (attacker != c) c.lastHitBy = attacker == null ? -1 : attacker.ID;
            ShowDamage(c.update, c.loc - new Vector2(0f, 60f), amount, 0);
        }

        public static void Teleport(Character c, Vector2 loc)
        {
            c.loc = loc;
            c.traj = default(Vector2);
            c.state = Character.STATE_AIR;
        }

        public static void Push(Character c, Vector2 speed)
        {
            c.traj = speed;
            if (speed.Y < 0f && c.state == Character.STATE_GROUND) c.state = Character.STATE_AIR;
        }

        public static void SetBuff(Character c, int buff, float power, float seconds)
        {
            SetBuffValue(c.buffs, buff, power, 1f);
            // Buffs from 14 on count down their value in seconds.
            if (buff >= CharBuffs.CHAR_BUFF_LIGHT) SetBuffValue(c.buffs, buff, seconds, 1f);
        }

        public static void PlaySound(string name) { Sound.PlaySnd(name); }

        public static bool KeyDown(string key) { return Enum.TryParse(key, true, out Keys k) && GameStateManager.activeFocus && Keyboard.GetState().IsKeyDown(k); }

        /// <summary>Why rules have to stay off right now, or null.</summary>
        public static string PauseReason() { return null; }

        /// <summary>The co-op session, or null when there is no co-op to talk through. Call when every mod is loaded.</summary>
        public static ISession FindSession(Harmony harmony, Action<string> log) { return Together.Find(harmony, log); }

        public static IEnumerable<KeyValuePair<string, KeyValuePair<string, string>[]>> Choices()
        {
            KeyValuePair<string, string> Pair(string value, string label) { return new KeyValuePair<string, string>(value, label); }
            var monsters = MonsterCatalog.catalog.Where(m => m != null && !string.IsNullOrEmpty(m.name))
                .Select(m => Pair(m.name, m.title != null && !string.IsNullOrEmpty(m.title[0]) ? m.title[0] : m.name)).ToArray();
            yield return new KeyValuePair<string, KeyValuePair<string, string>[]>("monster", monsters);
            var cues = Traverse.Create(typeof(Sound)).Field("sound").Field("bankCue").GetValue() as Array;
            var sounds = (cues ?? new object[0]).Cast<object>().Where(c => c != null).Select(c => Traverse.Create(c).Field("name").GetValue<string>())
                .Where(n => !string.IsNullOrEmpty(n)).OrderBy(n => n).Select(n => Pair(n, n)).ToArray();
            yield return new KeyValuePair<string, KeyValuePair<string, string>[]>("sound", sounds);
            yield return new KeyValuePair<string, KeyValuePair<string, string>[]>("item", Items.AllNames().Distinct().Select(n => Pair(n, Items.Title(n))).OrderBy(p => p.Value).ToArray());
            yield return new KeyValuePair<string, KeyValuePair<string, string>[]>("buff", BuffNames.Of(typeof(CharBuffs), "CHAR_BUFF_", "CHAR_DEBUFF_"));
        }

        public static void DrawLines(string[] lines)
        {
            float scale = ScrollManager.totalScreenSize.Y / 1080f;
            SpriteTools.BeginAlpha();
            for (int i = 0; i < lines.Length; i++)
                Text.DrawText(new StringBuilder(lines[i]), new Vector2(ScrollManager.totalScreenSize.X / 2f, (120f + i * 44f) * scale), Color.White, 0.7f * scale, 1);
            SpriteTools.End();
        }
    }

    [HarmonyPatch]
    internal static class Hooks
    {
        [HarmonyPostfix, HarmonyPatch(typeof(GameUpdate), "Update")]
        private static void Frame() { Plugin.Guard(h => h.Frame()); }

        [HarmonyPostfix, HarmonyPatch(typeof(GameUpdate), "UpdateGame")]
        private static void World()
        {
            Plugin.Guard(h =>
            {
                h.WorldFrame(Game1.frameTime);
                h.UpdateKeys();
            });
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameDraw), "Draw")]
        private static void Draw() { Plugin.Guard(h => h.Draw()); }

        [HarmonyPostfix, HarmonyPatch(typeof(Character), "Init", typeof(string), typeof(int), typeof(Vector2), typeof(int), typeof(int), typeof(int))]
        private static void Init(Character __instance) { Plugin.Guard(h => h.Characters.OnInit(__instance)); }

        /// <summary>Damage calls ReduceHealth itself, and the rules must only see that once.</summary>
        private static bool _inDamage;

        private static float Before(Character c, float amount)
        {
            Plugin.Guard(h => amount = h.Characters.BeforeDamage(c, amount));
            return amount;
        }

        // Hits come through Damage, which also shows the number.
        [HarmonyPrefix, HarmonyPatch(typeof(CharUpdate), "Damage", typeof(Vector2), typeof(float), typeof(int))]
        private static bool BeforeHit(Character ___c, ref float p)
        {
            if (p <= 0f) return true;
            p = Before(___c, p);
            _inDamage = p > 0f;
            return _inDamage;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(CharUpdate), "Damage", typeof(Vector2), typeof(float), typeof(int))]
        private static void AfterHit() { _inDamage = false; }

        // Poison, burning and falls only come through here.
        [HarmonyPrefix, HarmonyPatch(typeof(CharUpdate), "ReduceHealth")]
        private static void BeforeLoss(Character ___c, ref float p)
        {
            if (!_inDamage) p = Before(___c, p);
        }
    }
}
