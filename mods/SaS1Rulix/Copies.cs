using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace Rulix
{
    /// <summary>
    /// Finds the characters that SaSTogether puts in for those of another game. The host's game runs the monsters, and every game runs its own players.
    /// All others only have copies of them, so this also knows by which number the games call the same character.
    /// </summary>
    internal sealed class Copies
    {
        /// <summary>So many can play at one PC. The first is number 0.</summary>
        public const int PlayersPerGame = 2;

        private readonly IDictionary _peers;
        private readonly Dictionary<int, int> _monsters;
        private readonly Func<Character, bool> _isShared;
        private readonly Func<Character, int> _monsterNumber, _ownNumber;
        private readonly Func<int, Character> _own;
        private readonly MethodInfo _hostId;
        private readonly FieldInfo _slots, _puppet, _character, _visible;

        /// <summary>Fails when this version of SaSTogether doesn't have one of the things we need.</summary>
        public Copies(Assembly mod, IDictionary peers)
        {
            _peers = peers;
            var session = Together.Class(mod, "Session.SessionManager");
            var puppet = Together.Class(mod, "Sync.Puppet");
            var shared = Together.Class(mod, "World.Shared");
            var game = Together.Class(mod, "Core.GameAccess");
            var aboutCharacter = new[] { typeof(Character) };
            _hostId = Together.Need(AccessTools.PropertyGetter(session, "HostId"), "HostId");
            _slots = Together.Need(AccessTools.Field(Together.Class(mod, "Session.Peer"), "Slots"), "Slots");
            _puppet = Together.Need(AccessTools.Field(Together.Class(mod, "Session.PeerSlot"), "Puppet"), "Puppet");
            _character = Together.Need(AccessTools.Field(puppet, "Character"), "Character");
            _visible = Together.Need(AccessTools.Field(puppet, "Visible"), "Visible");
            _monsters = Together.Need(AccessTools.Field(Together.Class(mod, "World.WorldGuest"), "KeyToSlot")?.GetValue(null) as Dictionary<int, int>, "KeyToSlot");
            _isShared = AccessTools.MethodDelegate<Func<Character, bool>>(Together.Need(AccessTools.Method(shared, "IsShared", aboutCharacter), "IsShared"));
            _monsterNumber = AccessTools.MethodDelegate<Func<Character, int>>(Together.Need(AccessTools.Method(shared, "KeyOf", aboutCharacter), "KeyOf"));
            _ownNumber = AccessTools.MethodDelegate<Func<Character, int>>(Together.Need(AccessTools.Method(game, "LocalSlotOf", aboutCharacter), "LocalSlotOf"));
            _own = AccessTools.MethodDelegate<Func<int, Character>>(Together.Need(AccessTools.Method(game, "LocalCharacter", new[] { typeof(int) }), "LocalCharacter"));
        }

        public bool IsHost(string friend) { return _hostId.Invoke(null, null).ToString() == friend; }

        /// <summary>For the host. Null for characters that every game has on its own, like the people in a sanctuary.</summary>
        public int? MonsterNumber(Character c) { return _isShared(c) ? _monsterNumber(c) : (int?)null; }

        /// <summary>For everyone but the host. Null when the monster is too far away or not there yet.</summary>
        public Character Monster(int number) { return _monsters.TryGetValue(number, out int slot) ? Api.All[slot] : null; }

        /// <summary>A player at this PC, or null.</summary>
        public Character Own(int number) { return _own(number); }

        /// <summary>-1 for everyone who doesn't play at this PC.</summary>
        public int OwnNumber(Character c) { return _ownNumber(c); }

        /// <summary>The copy of a player at another PC. Null while it is not in the world.</summary>
        public Character Friend(string friend, int number)
        {
            var id = ulong.Parse(friend);
            var puppet = _peers.Contains(id) ? Puppet(_peers[id], number) : null;
            var c = puppet != null && (bool)_visible.GetValue(puppet) ? (Character)_character.GetValue(puppet) : null;
            return c != null && IsStandIn(c) ? c : null;
        }

        /// <summary>
        /// True for the copy of a player at another PC. For a guest it is not one of the characters of the game.
        /// For the host it is, and when the host rests the game can put a monster in its place. SaSTogether only notices that a moment later.
        /// </summary>
        public static bool IsStandIn(Character c) { return Api.All[c.ID] != c || c.playerIdx < 0 && Api.IsAnyPlayer(c); }

        /// <summary>True when this character is only the copy of a player at another PC.</summary>
        public bool IsFriend(Character c, out string friend, out int number)
        {
            foreach (DictionaryEntry peer in _peers)
                for (number = 0; number < PlayersPerGame; number++)
                {
                    if (_character.GetValue(Puppet(peer.Value, number)) != c) continue;
                    friend = peer.Key.ToString();
                    return true;
                }
            friend = null;
            number = -1;
            return false;
        }

        private object Puppet(object peer, int number) { return _puppet.GetValue(((Array)_slots.GetValue(peer)).GetValue(number)); }
    }
}
