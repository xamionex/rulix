using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Rulix
{
    /// <summary>
    /// Talks to the other players through SaSTogether, which keeps its classes to itself, so everything is looked up by name.
    /// Our packets have their own type number, and SaSTogether ignores numbers it doesn't know.
    /// </summary>
    internal sealed class Together : ISession
    {
        /// <summary>SaSTogether counts up from 1 and is at 49, so this leaves it a lot of room.</summary>
        private const byte RulesPacket = 240, EffectsPacket = 241;
        private const string Unsupported = "Rules are off: this version of SaSTogether doesn't work with Rulix online";

        private static Together _instance;

        private readonly Func<bool> _inSession;
        private readonly Func<bool> _isHost;
        private readonly IDictionary _peers;
        private readonly FieldInfo _peerId, _verified, _peerInvades, _weInvade;
        private readonly MethodInfo _peerName, _send, _bitsLeft, _readBytes, _setCheatState;
        private readonly bool _works;

        public event Action<string, byte[]> Received;
        public event Action<string, byte[]> ReceivedEffects;

        /// <summary>Null when this version of SaSTogether is too different for that.</summary>
        public Copies Copies { get; private set; }

        /// <summary>Null without SaSTogether. Call when every mod is loaded.</summary>
        public static Together Find(Harmony harmony, Action<string> log)
        {
            var session = AccessTools.AllTypes().FirstOrDefault(t => t.FullName == "SaSTogether.Session.SessionManager");
            return session == null ? null : _instance = new Together(session, harmony, log);
        }

        private Together(Type session, Harmony harmony, Action<string> log)
        {
            var mod = session.Assembly;
            _inSession = AccessTools.MethodDelegate<Func<bool>>(AccessTools.PropertyGetter(session, "InSession"));
            try
            {
                var peer = Class(mod, "Session.Peer");
                var transport = Class(mod, "Networking.SteamTransport");
                var reader = Class(mod, "Networking.BitReader");
                _isHost = AccessTools.MethodDelegate<Func<bool>>(Need(AccessTools.PropertyGetter(session, "IsHost"), "IsHost"));
                _peers = Need(AccessTools.Field(session, "Peers")?.GetValue(null) as IDictionary, "Peers");
                _peerId = Need(AccessTools.Field(peer, "Id"), "Id");
                _verified = Need(AccessTools.Field(peer, "Verified"), "Verified");
                _peerInvades = Need(AccessTools.Field(peer, "IsInvader"), "IsInvader");
                _peerName = Need(AccessTools.PropertyGetter(peer, "DisplayName"), "DisplayName");
                _weInvade = Need(AccessTools.Field(Class(mod, "World.Invasion"), "IsInvading"), "IsInvading");
                _send = Need(AccessTools.Method(transport, "Send", new[] { _peerId.FieldType, typeof(byte[]), typeof(int), typeof(bool) }), "Send");
                _bitsLeft = Need(AccessTools.PropertyGetter(reader, "BitsRemaining"), "BitsRemaining");
                _readBytes = Need(AccessTools.Method(reader, "ReadBytes", new[] { typeof(int) }), "ReadBytes");
                _setCheatState = Need(AccessTools.Method(Class(mod, "Api.MatchmakingGuard"), "SetCheatState"), "SetCheatState");
                harmony.Patch(Need(AccessTools.Method(session, "Dispatch"), "Dispatch"), prefix: new HarmonyMethod(typeof(Together), nameof(BeforeDispatch)));
                _works = true;
            }
            catch (Exception e)
            {
                log("Rules stay off online, this version of SaSTogether is different: " + e.Message);
                return;
            }
            try
            {
                Copies = new Copies(mod, _peers);
            }
            catch (Exception e)
            {
                log("Friends don't see the effects of rules, this version of SaSTogether is different: " + e.Message);
            }
        }

        internal static Type Class(Assembly mod, string name) { return mod.GetType("SaSTogether." + name, true); }
        internal static T Need<T>(T member, string name) where T : class { return member ?? throw new MissingMemberException(name); }

        public bool Active { get { return _inSession(); } }
        public bool IsHost { get { return _works && _isHost(); } }

        public string Blocked
        {
            get
            {
                if (!_works) return Unsupported;
                bool invasion = (bool)_weInvade.GetValue(null) || _peers.Values.Cast<object>().Any(p => (bool)_peerInvades.GetValue(p));
                return invasion ? "Rules are off during invasions" : null;
            }
        }

        public KeyValuePair<string, string>[] Others
        {
            get
            {
                if (!_works) return new KeyValuePair<string, string>[0];
                return _peers.Keys.Cast<ulong>().Select(id => new KeyValuePair<string, string>(id.ToString(), (string)_peerName.Invoke(_peers[id], null))).ToArray();
            }
        }

        public void Send(string player, byte[] data) { Send(RulesPacket, player, data); }
        public void SendEffects(string player, byte[] data) { Send(EffectsPacket, player, data); }

        private void Send(byte number, string player, byte[] data)
        {
            var to = ulong.Parse(player);
            // A peer is only sure to understand us once SaSTogether checked their version.
            if (!_works || !_peers.Contains(to) || !(bool)_verified.GetValue(_peers[to])) return;
            var packet = new byte[data.Length + 1];
            packet[0] = number;
            data.CopyTo(packet, 1);
            _send.Invoke(null, new[] { _peerId.GetValue(_peers[to]), packet, packet.Length, true });
        }

        public void SetRulesActive(bool active)
        {
            if (_works) _setCheatState.Invoke(null, new object[] { "Rulix", active, "Rulix rules" });
        }

        /// <summary>Takes our packets before SaSTogether looks at them.</summary>
        private static bool BeforeDispatch(object __0, object __1, object __2)
        {
            int number = Convert.ToInt32(__1);
            if (number != RulesPacket && number != EffectsPacket) return true;
            Plugin.Guard(host => _instance.Take(number, __0.ToString(), __2));
            return false;
        }

        private void Take(int number, string sender, object reader)
        {
            if (!ulong.TryParse(sender, out ulong from) || !_peers.Contains(from) || !(bool)_verified.GetValue(_peers[from])) return;
            var data = (byte[])_readBytes.Invoke(reader, new object[] { (int)_bitsLeft.Invoke(reader, null) / 8 });
            if (number == EffectsPacket) ReceivedEffects?.Invoke(sender, data);
            else Received?.Invoke(sender, data);
        }
    }
}
