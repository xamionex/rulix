using System;
using System.Collections.Generic;
using System.Linq;
using NetworkingCommon;
using ProjectMage;
using ProjectMage.Networking;
using ProjectMage.character.buffs;
using ProjectMage.gamestate;

namespace Rulix
{
    /// <summary>
    /// Gives effects and shows them to online friends. The game only tells the others about effects that it gave itself.
    /// Every game takes the health of its own player, and the host's game that of the monsters, so no effect hurts twice.
    /// </summary>
    internal static class OnlineEffects
    {
        /// <summary>Some effects, like poison and frost, only start after several hits. This is more than anyone can resist, so one Give Effect is enough.</summary>
        private const float FullBuild = 1000f;
        /// <summary>The game leaves the session when 4800 bytes wait to be sent. These messages have 24 bytes, so they go out long before that.</summary>
        private const int MostWaiting = 40;
        /// <summary>A rule can give an effect to every monster on every frame. For friends it is enough to hear about it this often.</summary>
        private const double QuietSeconds = 0.1;

        private sealed class Given
        {
            public double ToldAt;
            /// <summary>The power that friends don't know about yet.</summary>
            public float Untold;
        }

        /// <summary>The effects that rules gave. The game uses the same objects for every character in a slot, so this stays small.</summary>
        private static readonly Dictionary<CharBuff, Given> ByRules = new Dictionary<CharBuff, Given>();
        /// <summary>The friends who know about all of them.</summary>
        private static readonly HashSet<INetworkPlayer> Informed = new HashSet<INetworkPlayer>();
        private static readonly Random Random = new Random();
        /// <summary>True while the rules run for friends too.</summary>
        private static bool _shared;
        private static int _messages;

        private static double Now { get { return GameHost.Instance.Engine.Now; } }

        public static void Give(Character c, int buff, float power, float seconds)
        {
            var effect = c.buffs.buff[buff];
            bool isNew = effect.duration <= 0f;
            if (isNew && buff == CharBuffs.BUFF_CHAMELEON) PickDisguise(c);
            c.buffs.SetBuff(buff, power, seconds, Build(effect));
            if (!ByRules.TryGetValue(effect, out var given)) ByRules[effect] = given = new Given();
            if (!_shared) return;
            given.Untold = isNew ? power : given.Untold + power;
            // Players always get it right away, because their own game does the rest.
            if (!isNew && c.playerIdx < 0 && Now - given.ToldAt < Math.Min(QuietSeconds, seconds / 2.0)) return;
            NetworkMgr.Instance.WritePacket(Message(c, buff, given.Untold, seconds), SendNow());
            given.ToldAt = Now;
            given.Untold = 0f;
        }

        /// <summary>Call after the rules had their turn. They pause when someone joins, so here they go on with someone who doesn't know about the effects.</summary>
        public static void Update(bool rulesRun)
        {
            var friends = NetworkMgr.Instance.IsInLobby() ? NetworkMgr.Instance.RemotePlayers.Keys.ToArray() : new INetworkPlayer[0];
            Informed.IntersectWith(friends);
            _shared = rulesRun && friends.Length > 0;
            if (!_shared) return;
            foreach (var friend in friends.Where(f => !Informed.Contains(f)))
            {
                Informed.Add(friend);
                // The game itself tells everyone who joins about the effects of players.
                foreach (var c in Api.All.Where(c => Characters.Alive(c) && c.playerIdx < 0)) TellAll(friend, c);
            }
        }

        private static void TellAll(INetworkPlayer friend, Character c)
        {
            for (int i = 0; i < c.buffs.buff.Length; i++)
            {
                var effect = c.buffs.buff[i];
                if (effect.duration > 0f && ByRules.ContainsKey(effect))
                    NetworkMgr.Instance.WritePacket(friend, Message(c, i, effect.power - effect.powerUsed, effect.duration), SendNow());
            }
        }

        private static bool SendNow() { return ++_messages % MostWaiting == 0; }

        private static SetBuffPacket Message(Character c, int buff, float power, float seconds)
        {
            return new SetBuffPacket
            {
                packetType = (byte)PacketType.SetBuff,
                characterIndex = (ushort)c.ID,
                buff = (ushort)buff,
                val = power,
                duration = seconds,
                buildValue = Build(c.buffs.buff[buff]),
                aux = (short)(buff == CharBuffs.BUFF_CHAMELEON ? c.buffs.chameleonImg : -1),
            };
        }

        private static float Build(CharBuff effect) { return effect.threshhold ? FullBuild : 0f; }

        /// <summary>This effect makes someone look like an object of the map. The game picks one too, and friends only accept those that are on the map.</summary>
        private static void PickDisguise(Character c)
        {
            var objects = GameSessionMgr.gameSession.mapMgr.smashMgr.imgIdx;
            if (objects.Count > 0) c.buffs.chameleonImg = objects[Random.Next(objects.Count)];
        }
    }
}
