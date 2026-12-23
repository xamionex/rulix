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
        private const double ForgetSeconds = 8.0;
        private const double GraceSeconds = 6.0;

        private sealed class Other
        {
            public double Joined;
            public double Heard = double.NegativeInfinity;
            public string Version;
            public string Rules;
            public bool On;
        }

        private readonly ISession _session;
        private readonly string _version;
        private readonly Dictionary<string, Other> _others = new Dictionary<string, Other>();
        private string _sent;
        private double _nextSend;
        private double _now;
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

        public static string Fingerprint(string canonicalRules)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(canonicalRules))).Replace("-", "");
        }

        /// <summary>Call often. The fingerprint must be the one of the rules that are loaded now.</summary>
        public void Update(double now, string fingerprint, bool anyRules, bool switchedOn)
        {
            _now = now;
            if (_session == null) return;
            bool active = anyRules && switchedOn;
            if (active != _toldActive)
            {
                _toldActive = active;
                _session.SetRulesActive(active);
            }
            HostRuns = false;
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
                _others[player.Key] = new Other { Joined = now };
                someoneNew = true;
            }
            Announce(present, fingerprint, switchedOn, someoneNew);
            PauseReason = _session.Blocked ?? present.Select(p => Difference(p.Value, _others[p.Key], fingerprint)).FirstOrDefault(r => r != null);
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

        private string Difference(string name, Other other, string fingerprint)
        {
            if (_now - other.Heard > ForgetSeconds)
                return _now - other.Joined < GraceSeconds ? "Rules are off: checking the rules of " + name : "Rules are off: " + name + " doesn't have Rulix";
            if (other.Version != _version) return "Rules are off: " + name + " has Rulix " + other.Version + " and you have " + _version;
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
            other.Heard = _now;
        }
    }
}
