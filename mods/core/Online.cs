using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Rulix
{
    /// <summary>The co-op session of the game, or of the mod that adds co-op to it.</summary>
    public interface ISession
    {
        bool Active { get; }
        bool IsHost { get; }
        /// <summary>Why rules can't run in this session no matter what the others have, or null.</summary>
        string Blocked { get; }
        /// <summary>Everyone else in the session, with the name to show.</summary>
        KeyValuePair<string, string>[] Others { get; }
        void Send(string to, byte[] data);
        event Action<string, byte[]> Received;
        /// <summary>Tell the co-op mod that rules are active, so it keeps strangers out.</summary>
        void SetRulesActive(bool active);
    }

    /// <summary>
    /// Lets rules run in co-op only when everyone has the same ones.
    /// Every player tells the others the fingerprint of their rules every few seconds and right after a change.
    /// The host's game then runs the rules for everyone, because the host's game also runs the monsters.
    /// </summary>
    public sealed class Online
    {
        private const double SendSeconds = 2.0;
        /// <summary>Someone who joins can be in a loading screen for a while.</summary>
        private const double GraceSeconds = 15.0;
        /// <summary>A longer gap between two updates means that our own game stood still, and then nobody could answer.</summary>
        private const double LongestStep = 0.5;

        private sealed class Other
        {
            public double Joined;
            /// <summary>
            /// Stays true until the player leaves, because games go silent while they load or are in the background.
            /// Nothing is missed that way. A game sends its rules again as soon as they change.
            /// </summary>
            public bool Heard;
            public string Version;
            public string Rules;
            public bool On;
        }

        private readonly ISession _session;
        private readonly string _version;
        private readonly Dictionary<string, Other> _others = new Dictionary<string, Other>();
        private string _sent;
        private double _nextSend;
        /// <summary>Seconds in which this game was running.</summary>
        private double _now;
        private double _lastUpdate;
        private bool _toldActive;

        public Online(ISession session, string version)
        {
            _session = session;
            _version = version;
            if (session != null) session.Received += OnReceived;
        }

        /// <summary>Why rules are not running in this game right now, or null when they may run.</summary>
        public string PauseReason { get; private set; }

        /// <summary>True while the rules match and the host's game runs them for us.</summary>
        public bool HostRuns { get; private set; }

        /// <summary>True while the rules only wait for the first answer of someone who just joined.</summary>
        public bool Checking { get; private set; }

        public static string Fingerprint(string canonicalRules)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(canonicalRules))).Replace("-", "");
        }

        /// <summary>Call often. The fingerprint must be the one of the rules that are loaded now.</summary>
        public void Update(double now, string fingerprint, bool anyRules, bool switchedOn)
        {
            _now += Math.Max(0.0, Math.Min(LongestStep, now - _lastUpdate));
            _lastUpdate = now;
            if (_session == null) return;
            bool active = anyRules && switchedOn;
            if (active != _toldActive)
            {
                _toldActive = active;
                _session.SetRulesActive(active);
            }
            HostRuns = Checking = false;
            if (!_session.Active)
            {
                _others.Clear();
                _sent = null;
                PauseReason = null;
                return;
            }
            var present = _session.Others;
            foreach (var gone in _others.Keys.Where(id => present.All(p => p.Key != id)).ToArray()) _others.Remove(gone);
            bool someoneNew = false;
            foreach (var player in present.Where(p => !_others.ContainsKey(p.Key)))
            {
                _others[player.Key] = new Other { Joined = _now };
                someoneNew = true;
            }
            Announce(present, fingerprint, switchedOn, someoneNew);
            // A real difference is more useful to know than that someone else did not answer yet.
            var waiting = present.Where(p => !_others[p.Key].Heard).ToArray();
            PauseReason = _session.Blocked
                ?? present.Except(waiting).Select(p => Difference(p.Value, _others[p.Key], fingerprint, _version)).FirstOrDefault(r => r != null)
                ?? Silent(waiting);
            if (PauseReason != null || _session.IsHost) return;
            HostRuns = true;
            PauseReason = "The host's game runs the rules";
        }

        private void Announce(KeyValuePair<string, string>[] present, string fingerprint, bool switchedOn, bool someoneNew)
        {
            var text = JsonWriter.Write(JsonWriter.Obj("version", _version, "rules", fingerprint, "on", switchedOn));
            if (!someoneNew && text == _sent && _now < _nextSend) return;
            _sent = text;
            _nextSend = _now + SendSeconds;
            var data = Encoding.UTF8.GetBytes(text);
            foreach (var player in present) _session.Send(player.Key, data);
        }

        private string Silent(KeyValuePair<string, string>[] waiting)
        {
            if (waiting.Length == 0) return null;
            var late = waiting.Where(p => _now - _others[p.Key].Joined >= GraceSeconds).ToArray();
            Checking = late.Length == 0;
            return Checking ? "Rules are off: checking the rules of " + waiting[0].Value : "Rules are off: no answer from " + late[0].Value + ". Do they have Rulix?";
        }

        private static string Difference(string name, Other other, string fingerprint, string version)
        {
            if (other.Version != version) return "Rules are off: " + name + " has Rulix " + other.Version + " and you have " + version;
            if (other.Rules != fingerprint) return "Rules are off: " + name + " has different rules";
            return other.On ? null : "Rules are off: " + name + " switched them off";
        }

        /// <summary>This comes from another computer, so anything unexpected is ignored.</summary>
        private void OnReceived(string from, byte[] data)
        {
            if (data.Length > 4096 || !_others.TryGetValue(from, out var other)) return;
            Dictionary<string, object> message;
            try
            {
                message = MiniJson.Parse(Encoding.UTF8.GetString(data)) as Dictionary<string, object>;
            }
            catch (FormatException)
            {
                return;
            }
            if (message == null) return;
            // The version ends up on the screen, so its length is limited.
            var version = MiniJson.Str(MiniJson.Field(message, "version")) ?? "";
            other.Version = version.Length > 20 ? version.Substring(0, 20) : version;
            other.Rules = MiniJson.Str(MiniJson.Field(message, "rules"));
            other.On = MiniJson.Bool(MiniJson.Field(message, "on"));
            other.Heard = true;
        }
    }
}
