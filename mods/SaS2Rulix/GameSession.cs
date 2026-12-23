using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using NetworkingCommon;
using PlayFab.Party;
using ProjectMage;
using ProjectMage.player;

namespace Rulix
{
    /// <summary>
    /// Talks to the other players through the game's own connection, so it works for invites and passcodes alike.
    /// Our message looks like one of the game's messages with zero packets inside and our text after it.
    /// A game without Rulix reads the zero and is done, so nothing shows up and nothing breaks there.
    /// </summary>
    internal sealed class GameSession : ISession
    {
        private const byte EventsChannel = 1;
        /// <summary>Zero packets, the two bytes of the game's message counter that it never checks, and our mark.</summary>
        private static readonly byte[] Header = { 0, 0, 0, (byte)'R', (byte)'L', (byte)'X', (byte)'1' };

        private static GameSession _instance;
        private readonly Func<INetworkMgrImpl> _connection;

        public event Action<string, byte[]> Received;

        public GameSession(Harmony harmony)
        {
            _instance = this;
            var connection = AccessTools.StaticFieldRefAccess<INetworkMgrImpl>(AccessTools.Field(typeof(NetworkMgr), "networkMgrImpl"));
            _connection = () => connection();
            harmony.Patch(AccessTools.Method(typeof(NetworkMgrPlayFab), "OnDataMessageReceived"), prefix: new HarmonyMethod(typeof(GameSession), nameof(BeforeReceived)));
        }

        private static Dictionary<INetworkPlayer, NetworkMgr.RemotePlayerData> Remote { get { return NetworkMgr.Instance.RemotePlayers; } }

        public bool Active { get { return NetworkMgr.Instance.IsInLobby() && Remote.Count > 0; } }
        public bool IsHost { get { return NetworkMgr.Instance.IsHost(); } }

        public string Blocked
        {
            get
            {
                // Invalid means that the host didn't tell us yet who this is.
                bool coop = (IsHost || NetworkMgr.Instance.ActingFaction == PlayerFactions.None)
                    && Remote.Values.All(p => p.faction == PlayerFactions.None || p.faction == PlayerFactions.Invalid);
                return coop ? null : "Rules are off during invasions";
            }
        }

        public KeyValuePair<string, string>[] Others
        {
            get
            {
                return Remote.Keys.Select(p => new KeyValuePair<string, string>(p.UnqiueId, string.IsNullOrEmpty(p.DisplayName) ? "the other player" : p.DisplayName)).ToArray();
            }
        }

        public void Send(string to, byte[] data)
        {
            var player = Remote.Keys.FirstOrDefault(p => p.UnqiueId == to);
            if (player == null) return;
            var message = Header.Concat(data).ToArray();
            _connection().SendPacket(player, message, message.Length, EventsChannel);
        }

        /// <summary>The game can't keep strangers out for us. The rules stop when someone without them joins.</summary>
        public void SetRulesActive(bool active) { }

        /// <summary>The first byte is the channel, the rest is what Send made.</summary>
        internal static bool IsOurs(byte[] buffer)
        {
            return buffer != null && buffer.Length > Header.Length && buffer[0] == EventsChannel && !Header.Where((b, i) => buffer[i + 1] != b).Any();
        }

        private static bool BeforeReceived(PlayFabPlayer from, byte[] buffer)
        {
            if (!IsOurs(buffer)) return true;
            Plugin.Guard(host => _instance.Received?.Invoke(from.EntityKey.Id, buffer.Skip(Header.Length + 1).ToArray()));
            return false;
        }
    }
}
