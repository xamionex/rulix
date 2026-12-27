global using Microsoft.Xna.Framework;
global using Microsoft.Xna.Framework.Input;
global using ProjectTower.character;
global using ProjectTower.config;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using MapEdit;
using MonsterEdit.monsters;
using ProjectTower;
using ProjectTower.audio;
using ProjectTower.character.update;
using ProjectTower.game;
using ProjectTower.gamestate;
using ProjectTower.hit;
using ProjectTower.hud;
using ProjectTower.map;
using ProjectTower.texturesheet;

namespace Rulix
{
    /// <summary>Everything Rulix needs from Salt and Sanctuary.</summary>
    internal static class Api
    {
        public const string Game = "sas1";
        public const int BuffCount = CharBuffs.TOTAL_BUFFS;
        public static readonly HashSet<int> Debuffs = BuffNames.Debuffs(typeof(CharBuffs));
        private const int HumanType = 0, MonsterType = 1, MimicType = 8;
        private const int FireDamage = 2, LightningDamage = 3, PoisonDamage = 5;

        private delegate int AddCharacterCall(string monster, Vector2 loc, int face, int keyIdx, int team);
        private delegate void DamageCall(CharUpdate update, Vector2 loc, float amount, int attackType);
        private delegate void SetBuffCall(CharBuffs buffs, int stat, float value, float build);
        private delegate float BuffSpeedCall(CharBuffs buffs, int stat);

        private static readonly AddCharacterCall AddCharacter = AccessTools.MethodDelegate<AddCharacterCall>(
            AccessTools.Method(typeof(CharMgr), "AddCharacter", new[] { typeof(string), typeof(Vector2), typeof(int), typeof(int), typeof(int) }));
        private static readonly DamageCall ShowDamage = AccessTools.MethodDelegate<DamageCall>(
            AccessTools.Method(typeof(CharUpdate), "Damage", new[] { typeof(Vector2), typeof(float), typeof(int) }));
        private static readonly SetBuffCall SetBuffValue = AccessTools.MethodDelegate<SetBuffCall>(
            AccessTools.Method(typeof(CharBuffs), "SetBuff", new[] { typeof(int), typeof(float), typeof(float) }));
        private static readonly BuffSpeedCall SpeedOfBuff = AccessTools.MethodDelegate<BuffSpeedCall>(AccessTools.Method(typeof(CharBuffs), "GetMagicBuffVal"));
        private static readonly Action<Character, bool> Aggro = AccessTools.MethodDelegate<Action<Character, bool>>(AccessTools.Method(typeof(Character), "Aggro"));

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

        /// <summary>Chests, sacks, switches, traps and the crows that only fly away are characters too, but no enemies. A chest that bites is one.</summary>
        public static bool IsEnemy(Character c)
        {
            if (c.playerIdx > -1 || c.team != Character.TEAM_BAD_GUYS || c.npcIdx > -1 || c.monsterIdx < 0 || c.monsterIdx >= MonsterCatalog.catalog.Length) return false;
            int type = MonsterCatalog.catalog[c.monsterIdx].type;
            return type == HumanType || type == MonsterType || type == MimicType;
        }

        public static bool IsBoss(Character c) { return c.boss && c.playerIdx < 0; }
        /// <summary>You or a friend. SaSTogether shows friends as characters without a player and marks them with this flag.</summary>
        public static bool IsAnyPlayer(Character c) { return c.playerIdx > -1 || c.flag == "#sastogether-proxy"; }
        public static int LastHitBy(Character c) { return c.lastHitBy; }
        /// <summary>Make it look like this attacker hit last, which decides about the kill and the drops.</summary>
        public static void Blame(Character c, Character attacker)
        {
            c.lastHitBy = attacker == null ? -1 : attacker.ID;
            // The game freezes enemies until they notice someone, so they would not even die. Its own hits wake them too.
            if (IsEnemy(c)) Aggro(c, false);
        }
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
            Blame(c, killer);
            c.hp = 0f;
        }

        public static void Damage(Character c, float amount, Character attacker)
        {
            if (attacker != c) Blame(c, attacker);
            ShowDamage(c.update, c.loc - new Vector2(0f, 60f), amount, 0);
        }

        /// <summary>
        /// How much health the current hit takes right away, with all types of damage together.
        /// The game takes them one after the other in HitDamage.Damage. Poison and most of fire and lightning come later, as an effect.
        /// </summary>
        public static float DirectDamage(Character c, bool block)
        {
            float total = 0f;
            for (int type = 0; type < HitManager.hVal.Length; type++)
            {
                if (type == PoisonDamage || HitManager.hVal[type] <= 0f) continue;
                float part = c.stats.GetAdjustedDamage(HitManager.hVal[type], type);
                if (block) part = c.stats.GetBlockAdjustedDamage(part, type);
                if (type == FireDamage || type == LightningDamage) part *= 0.25f;
                total += Math.Max(0f, part);
            }
            return total;
        }

        public static void Teleport(Character c, Vector2 loc)
        {
            c.loc = loc;
            c.traj = default(Vector2);
            c.state = Character.STATE_AIR;
        }

        /// <summary>About the size of the screen around the player.</summary>
        private static bool InSight(Character c)
        {
            return Player != null && Math.Abs(c.loc.X - Player.loc.X) < 1200f && Math.Abs(c.loc.Y - Player.loc.Y) < 800f;
        }

        /// <summary>A boss waits in its arena until you come in. The game lets nobody hit it before that.</summary>
        public static bool WaitsForFight(Character c)
        {
            if (!c.boss) return false;
            int arena = Player == null ? -1 : GameStateManager.GetMainPlayer().camMgr.latestArenaIdx;
            return arena < 0 || !MapMgr.map.triggerMgr.arena[arena].bossCharIdx.Contains(c.ID);
        }

        public static bool OnGround(Character c) { return c.state == Character.STATE_GROUND; }

        public static void Push(Character c, Vector2 speed)
        {
            if (WaitsForFight(c)) return;
            if (IsEnemy(c) && !c.aggrod)
            {
                // Pushing everyone should not make the whole map come running.
                if (InSight(c)) Aggro(c, false);
                if (!c.aggrod) return;
            }
            c.traj = speed;
            if (speed.Y < 0f && OnGround(c))
            {
                c.state = Character.STATE_AIR;
                // Someone who stands or runs goes right back to that speed, so players look like in a jump.
                if (c.playerIdx > -1 && Characters.Alive(c)) c.anim.SetAnimation("fly");
            }
            if (!IsEnemy(c) || c.boss || OnGround(c)) return;
            // An enemy that walks or flies goes right back to the speed it wants. The game throws them with these animations, and not everyone has the first one.
            if (speed.X != 0f) c.face = speed.X > 0f ? 0 : 1;
            var monster = MonsterCatalog.catalog[c.monsterIdx];
            // Someone who just woke up is marked as flying a moment later.
            if (monster.hover || c.state == Character.STATE_HOVER)
            {
                // Those who fly brake hard, so the game gives them more speed when it throws them, and bats the most.
                c.traj *= monster.ai == 12 || monster.ai == 30 ? 3f : 1.5f;
                c.anim.SetAnimation("hit");
                return;
            }
            c.anim.SetAnimation("jhit");
            if (c.anim.animName != "jhit") c.anim.SetAnimation("jlift");
        }

        /// <summary>These count down their value in seconds. The others use it up as health, stamina or strength.</summary>
        private static readonly int[] TimedBuffs =
        {
            CharBuffs.CHAR_BUFF_LIGHT, CharBuffs.CHAR_BUFF_UPSIDE_DOWN, CharBuffs.CHAR_BUFF_ALL, CharBuffs.CHAR_BUFF_VISION, CharBuffs.CHAR_BUFF_TORCH, CharBuffs.CHAR_BUFF_WILL,
            CharBuffs.CHAR_BUFF_PHYS_DEF, CharBuffs.CHAR_BUFF_MAG_DEF, CharBuffs.CHAR_BUFF_MAG_ATK, CharBuffs.CHAR_DEBUFF_BLOODIED, CharBuffs.CHAR_BUFF_FOCUS,
        };

        /// <summary>Poison and drunkenness only start after several doses. This is more than anyone can resist, so one Give Effect is enough.</summary>
        private const float FullDose = 1000f;

        public static void SetBuff(Character c, int buff, float power, float seconds)
        {
            if (OnlineEffects.GiveToFriend(c, buff, power, seconds)) return;
            SetBuffValue(c.buffs, buff, TimedBuffs.Contains(buff) ? seconds : power, FullDose);
            // In the game this effect stays until something ends it. With a speed it counts down on its own, like poison does.
            if (buff == CharBuffs.CHAR_BUFF_UPSIDE_DOWN) SetRest(c.buffs, buff, seconds, 1f);
            OnlineEffects.Track(c, buff);
        }

        /// <summary>How much of an effect goes away per second. For those that count down in seconds the game doesn't use it.</summary>
        public static float BuffSpeed(Character c, int buff) { return SpeedOfBuff(c.buffs, buff); }

        /// <summary>For the copy of a character that another game runs. A new effect starts with its sound and its flames.</summary>
        public static void CopyBuff(Character c, int buff, float left, float speed, bool isNew)
        {
            if (isNew && left > 0f) SetBuffValue(c.buffs, buff, left, FullDose);
            SetRest(c.buffs, buff, left, speed);
        }

        /// <summary>Ends every effect of a copy at once.</summary>
        public static void ClearBuffs(Character c)
        {
            for (int buff = 0; buff < BuffCount; buff++) SetRest(c.buffs, buff, 0f, 0f);
            c.draw.weaponElem = 0f;
        }

        /// <summary>Sets how much is left of an effect and how much of that goes away per second.</summary>
        private static void SetRest(CharBuffs buffs, int buff, float left, float speed)
        {
            var all = Traverse.Create(buffs).Field("charbuffs").GetValue<Array>();
            var entry = all.GetValue(buff);
            var fields = Traverse.Create(entry);
            fields.Field("totalVal").SetValue(left);
            fields.Field("dps").SetValue(speed);
            fields.Field("buildup").SetValue(left > 0f ? FullDose : 0f);
            all.SetValue(entry, buff);
        }

        public static void PlaySound(string name) { Sound.PlaySnd(name); }

        public static bool HasFocus { get { return GameStateManager.activeFocus; } }

        /// <summary>The controller of the main player, with nothing pressed when there is none.</summary>
        public static GamePadState Pad
        {
            get
            {
                int index = Player == null ? -1 : GameStateManager.GetMainPlayer().gamepadIdx;
                // When both players of a local co-op have the same one, it belongs to the second.
                return index < 0 || GameStateManager.IsGamepadUsedByCoopPlayer(0, index) ? default(GamePadState) : GamePad.GetState((PlayerIndex)index, GamePadDeadZone.None);
            }
        }

        /// <summary>The keys of the main player, as set in the options.</summary>
        public static InputMapping[] Controls { get { return InputMgr.inputProfile[0].inputMapping; } }
        public static string ControlName(string name) { return name; }

        /// <summary>Why rules have to stay off right now, or null.</summary>
        public static string PauseReason() { return null; }

        /// <summary>The co-op session, or null when there is no co-op to talk through. Call when every mod is loaded.</summary>
        public static ISession FindSession(Harmony harmony, Action<string> log)
        {
            var session = Together.Find(harmony, log);
            if (session != null) OnlineEffects.Start(session, harmony, log);
            return session;
        }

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
        private static void Frame()
        {
            Plugin.Guard(h =>
            {
                h.Frame();
                if (!Api.InWorld) OnlineEffects.Forget();
            });
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameUpdate), "UpdateGame")]
        private static void World()
        {
            Plugin.Guard(h =>
            {
                h.WorldFrame(Game1.frameTime);
                h.UpdateKeys();
                if (Api.InWorld) OnlineEffects.Update(h.Engine.Enabled || h.HostRuns);
            });
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameDraw), "Draw")]
        private static void Draw() { Plugin.Guard(h => h.Draw()); }

        [HarmonyPostfix, HarmonyPatch(typeof(Character), "Init", typeof(string), typeof(int), typeof(Vector2), typeof(int), typeof(int), typeof(int))]
        private static void Init(Character __instance) { Plugin.Guard(h => h.Characters.OnInit(__instance)); }

        /// <summary>Damage calls ReduceHealth itself, and the rules must only see that once.</summary>
        private static bool _inDamage;

        /// <summary>The one who is being hit right now, and how much of the damage the rules for whole hits leave. 1 is all of it.</summary>
        private static Character _hit;
        private static double _left;

        // Goes last, because other mods change the strength of a hit here. SaSTogether also stops hits on friends here, their own game does those.
        [HarmonyPrefix, HarmonyPriority(Priority.Last), HarmonyPatch(typeof(HitDamage), "Damage")]
        private static void BeforeWholeHit(Character c, bool block, bool __runOriginal)
        {
            if (!__runOriginal) return;
            Plugin.Guard(h =>
            {
                float total = Api.DirectDamage(c, block);
                _left = total > 0f ? h.Characters.BeforeWholeHit(c, total) / (double)total : 1.0;
                _hit = c;
            });
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(HitDamage), "Damage")]
        private static void AfterWholeHit() { _hit = null; }

        private static float Before(Character c, float amount)
        {
            Plugin.Guard(h =>
            {
                // A rule can use the Damage node in the middle of a hit, and that is no part of it.
                bool partOfHit = c == _hit && !h.Characters.HurtByRule;
                amount = partOfHit ? h.Characters.BeforePartOfHit(c, WhatIsLeft(c, amount)) : h.Characters.BeforeDamage(c, amount);
            });
            return amount;
        }

        /// <summary>When a rule wants to take exactly all the health, rounding must not leave a tiny rest of it.</summary>
        private static float WhatIsLeft(Character c, float amount)
        {
            if (_left == 1.0) return amount;
            float part = (float)(amount * _left);
            return part > 0f && Math.Abs(c.hp - part) < 0.001f ? c.hp : part;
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
        private static bool BeforeLoss(Character ___c, ref float p)
        {
            // Copies only show an effect. The game that runs the character takes the health.
            if (___c == OnlineEffects.Showing) return false;
            if (!_inDamage) p = Before(___c, p);
            return true;
        }
    }
}
