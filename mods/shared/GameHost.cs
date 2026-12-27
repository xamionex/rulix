using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;

namespace Rulix
{
    /// <summary>Connects the engine with the running game. The parts that differ between the games are in Api.</summary>
    internal sealed class GameHost : IRuleHost
    {
        private const double ReportSeconds = 0.1;
        private const double KeyCheckSeconds = 3.0;
        private const int MaxMessages = 6;

        public static GameHost Instance;

        public readonly Engine Engine;
        public readonly Characters Characters;
        public readonly LiveLink Link;
        public readonly Progress Progress;
        private readonly SaveBackup _backup;
        private bool _savedCopy;

        private readonly Action<string> _log;
        private readonly Harmony _harmony;
        private Online _online;
        private double _nextOnline;
        private readonly string _rulesFile;
        private readonly string _keysFile;
        private readonly UsedKeys _usedKeys;
        private Dictionary<string, object> _keysMessage;
        private string _sentKeys;
        private string _keyProblem;
        private double _nextKeyCheck;
        private readonly List<KeyValuePair<string, double>> _messages = new List<KeyValuePair<string, double>>();
        private bool _inWorld;
        private bool _wantsChoices;
        private bool _panicHeld;
        private string _paused;
        private readonly StatusNotice _notice = new StatusNotice();
        private string _shownStatus;
        private string _sentState;
        private DateTime _nextReport;

        public bool InWorld { get { return _inWorld; } }
        public bool SwitchedOn = true;
        public string PanicKey = "F8";

        public GameHost(string folder, Harmony harmony, Action<string> log)
        {
            Instance = this;
            _log = log;
            _harmony = harmony;
            Directory.CreateDirectory(folder);
            _rulesFile = Path.Combine(folder, "rules.json");
            _keysFile = Path.Combine(folder, "keys.json");
            _usedKeys = new UsedKeys(log);
            Engine = new Engine(NodeList.Embedded(Api.Game), this);
            Characters = new Characters(this);
            Progress = new Progress(Engine);
            _backup = new SaveBackup(Path.Combine(folder, "backups"), Log);
            GameFunctions.Register(this);
            foreach (var name in Engine.MissingHandlers()) _log("Node without code: " + name);
            foreach (var name in Engine.UnknownHandlers()) _log("Code without node: " + name);
            Engine.TestValue = TestValue;
            if (File.Exists(_rulesFile)) LoadRules(File.ReadAllText(_rulesFile));
            Link = new LiveLink(Path.Combine(folder, "link.json"), log);
            Link.Start();
        }

        /// <summary>What the Test button uses for the outputs of a starter.</summary>
        private Val TestValue(string output)
        {
            switch (output)
            {
                case "target":
                case "attacker":
                case "killer": return Characters.Handle(Characters.NearestEnemy(Api.Player));
                case "item": return Items.Bag().Keys.FirstOrDefault() ?? "";
                case "amount": return 1.0;
                case "level": return Items.Level;
                default: return 0.0;
            }
        }

        public void Log(string message)
        {
            _log(message);
            Link?.Send(JsonWriter.Obj("type", "log", "text", message));
        }

        private void LoadRules(string json)
        {
            try
            {
                Engine.Load(json);
            }
            catch (Exception e) when (e is FormatException || e is InvalidCastException)
            {
                Log("The rules can't be read: " + e.Message);
            }
        }

        /// <summary>Called on every frame, also in menus.</summary>
        public void Frame()
        {
            for (var message = Link.Receive(); message != null; message = Link.Receive()) OnMessage(message);
            if (_inWorld && !Api.InWorld) LeaveWorld();
            UpdatePanicKey();
            UpdateOnline();
            if (Api.Ready) UpdateUsedKeys();
            if (_wantsChoices && Api.Ready)
            {
                _wantsChoices = false;
                if (_keysMessage != null) Link.Send(_keysMessage);
                foreach (var pair in Api.Choices())
                    Link.Send(JsonWriter.Obj("type", "choices", "of", pair.Key, "choices",
                        pair.Value.Select(c => new[] { c.Key, c.Value }).ToArray()));
            }
            if (DateTime.UtcNow < _nextReport) return;
            _nextReport = DateTime.UtcNow.AddSeconds(ReportSeconds);
            var report = Engine.TakeReport();
            if (report != null) Link.Send(report);
            SendState(false);
        }

        /// <summary>Called after the characters of the world moved.</summary>
        public void WorldFrame(double seconds)
        {
            if (!Api.InWorld) return;
            if (!_inWorld)
            {
                _inWorld = true;
                Engine.NewSession();
                Characters.Reset();
                Progress.Reset();
                _savedCopy = false;
                _notice.Told(StatusNotice.On);
            }
            var paused = Api.PauseReason() ?? _online?.PauseReason;
            if (paused != _paused)
            {
                _paused = paused;
                if (paused != null) Engine.StopAll();
            }
            TellStatus();
            Engine.Enabled = SwitchedOn && _paused == null;
            if (Engine.Enabled && !_savedCopy && Engine.Rules.Any(r => r.Enabled))
            {
                _savedCopy = true;
                _backup.Make(Items.SaveFile());
            }
            Characters.Update();
            if (Engine.Enabled) Progress.Update(seconds);
            else Progress.Reset();
            Engine.Update(seconds);
        }

        /// <summary>True when we play with someone whose game runs the rules for us.</summary>
        public bool HostRuns { get { return _online != null && _online.HostRuns && Api.PauseReason() == null; } }

        /// <summary>Says when the rules go off, and also when they are on again.</summary>
        private void TellStatus()
        {
            if (!SwitchedOn || !Engine.Rules.Any(r => r.Enabled))
            {
                _notice.Told(StatusNotice.On);
                return;
            }
            var status = _notice.Update(RealTime, HostRuns ? StatusNotice.On : _paused ?? StatusNotice.On, _online != null && _online.Checking);
            if (status == null) return;
            // The old status would contradict the new one.
            _messages.RemoveAll(m => m.Key == _shownStatus);
            _shownStatus = Show(status, status == StatusNotice.On ? 3 : 5);
        }

        private void LeaveWorld()
        {
            _inWorld = false;
            Engine.NewSession();
            _messages.Clear();
        }

        /// <summary>Compares the rules with the other players a few times a second.</summary>
        private void UpdateOnline()
        {
            // The first frame comes after every mod is loaded.
            if (_online == null) _online = new Online(Api.FindSession(_harmony, _log), PluginInfo.PluginVersion);
            if (RealTime < _nextOnline) return;
            _nextOnline = RealTime + 0.2;
            _online.Update(RealTime, Engine.Fingerprint, Engine.Rules.Any(r => r.Enabled), SwitchedOn);
        }

        /// <summary>Tells the app which keys are taken. The file is for when the game is closed.</summary>
        private void UpdateUsedKeys()
        {
            if (RealTime < _nextKeyCheck) return;
            _nextKeyCheck = RealTime + KeyCheckSeconds;
            List<KeyUse> used;
            try
            {
                used = _usedKeys.Find();
            }
            catch (Exception e)
            {
                // This is only for warnings, so a mod with strange settings must not switch the rules off.
                if (e.Message != _keyProblem) _log("Could not look for used keys: " + e.Message);
                _keyProblem = e.Message;
                return;
            }
            var message = JsonWriter.Obj("type", "keys", "used", used.Select(u => JsonWriter.Obj("key", u.Key, "button", u.Button, "what", u.What, "by", u.By)).ToArray());
            var text = JsonWriter.Write(message);
            if (text == _sentKeys) return;
            _sentKeys = text;
            _keysMessage = message;
            _keys.SetOthers(used.Select(u => u.Key));
            _buttons.SetOthers(used.Select(u => u.Button));
            Link.Send(message);
            try
            {
                File.WriteAllText(_keysFile, text);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _log("Could not save the used keys: " + e.Message);
            }
        }

        private void UpdatePanicKey()
        {
            bool held = Inputs.IsKey(PanicKey) && Inputs.KeyDown(PanicKey);
            if (held && !_panicHeld) Switch(!SwitchedOn);
            _panicHeld = held;
        }

        private void Switch(bool on)
        {
            SwitchedOn = on;
            if (!on) Engine.StopAll();
            _messages.RemoveAll(m => m.Key == _shownStatus);
            _notice.Told(StatusNotice.On);
            _shownStatus = Show(on ? StatusNotice.On : "Rules are off", 2);
        }

        private void OnMessage(Dictionary<string, object> message)
        {
            switch (MiniJson.Str(MiniJson.Field(message, "type")))
            {
                case "hello":
                    _wantsChoices = true;
                    SendState(true);
                    break;
                case "rules": LoadRules(JsonWriter.Write(message)); break;
                case "switch": Switch(MiniJson.Bool(MiniJson.Field(message, "on"))); break;
                case "test":
                    if (_inWorld) Engine.Test(MiniJson.Str(MiniJson.Field(message, "rule")), MiniJson.Str(MiniJson.Field(message, "node")));
                    break;
            }
        }

        private void SendState(bool always)
        {
            var state = JsonWriter.Obj("type", "state", "game", Api.Game, "version", PluginInfo.PluginVersion,
                "in_world", _inWorld, "on", SwitchedOn, "paused", _paused ?? "", "host_runs", HostRuns,
                "stopped", Engine.Rules.Where(r => r.StoppedBecause != null).ToDictionary(r => r.Id, r => (object)r.StoppedBecause));
            var text = JsonWriter.Write(state);
            if (!always && text == _sentState) return;
            _sentState = text;
            Link.Send(state);
        }

        /// <summary>Returns the text as it is on the screen.</summary>
        public string Show(string text, double seconds)
        {
            // The game fonts only have these characters for sure.
            text = new string(text.Take(200).Select(c => c >= ' ' && c <= '~' ? c : '?').ToArray());
            if (text.Length == 0) return text;
            _messages.RemoveAll(m => m.Key == text);
            if (_messages.Count >= MaxMessages) _messages.RemoveAt(0);
            _messages.Add(new KeyValuePair<string, double>(text, RealTime + Math.Max(0.1, Math.Min(60.0, seconds))));
            return text;
        }

        private static double RealTime { get { return System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency; } }

        public void Draw()
        {
            _messages.RemoveAll(m => m.Value <= RealTime);
            if (_messages.Count > 0) Api.DrawLines(_messages.Select(m => m.Key).ToArray());
        }

        public bool Matches(string ev, Val[] settings, EventContext context)
        {
            switch (ev)
            {
                case "signal": return settings[0].AsString() == context.Values["name"].AsString();
                case "on_item":
                    {
                        var wanted = settings[0].AsString();
                        return wanted == "anything" || wanted == context.Values["item"].AsString();
                    }
                case "key_pressed":
                    {
                        // Both have to be asked for on every frame. Rules from before there were buttons only have a key.
                        bool key = _keys.Pressed(settings[0].AsString());
                        return settings.Length > 1 && _buttons.Pressed(settings[1].AsString()) || key;
                    }
                case "hp_below":
                    {
                        // The values of the crossing are only known here, because every node has its own limit.
                        double limit = settings[1].AsNumber();
                        return context.Values["percent"].AsNumber() < limit && context.Values["before"].AsNumber() >= limit && Fits(context, settings[0]);
                    }
                case "on_kill": return Fits(context, settings[0]) && FromAllowedPlayer(context, settings, true);
                case "on_deal_damage": return Fits(context, settings[0]) && FromAllowedPlayer(context, settings, false);
                case "before_damage":
                    {
                        // Only the parts of a hit and the hit as a whole have this value. Rules from before the setting existed want the whole hit.
                        bool perType = settings.Length > 1 && settings[1].Truthy();
                        return (!context.Values.TryGetValue("per_type", out var part) || part.Truthy() == perType) && Fits(context, settings[0]);
                    }
                case "before_death":
                case "on_death":
                case "on_hurt":
                case "on_heal":
                case "on_spawn": return Fits(context, settings[0]);
                default: return true;
            }
        }

        private bool Fits(EventContext context, Val who)
        {
            var character = Characters.Find(context.Values["target"]);
            return character != null && Characters.Fits(character, who.AsString());
        }

        /// <summary>Rules that were saved before 0.2.1 don't have the setting, so they get the default from nodes.json.</summary>
        private bool FromAllowedPlayer(EventContext context, Val[] settings, bool byDefault)
        {
            bool online = settings.Length > 1 ? settings[1].Truthy() : byDefault;
            return online || Characters.HitByYou(Characters.Find(context.Values["target"]));
        }

        private readonly KeyTracker _keys = new KeyTracker(Inputs.KeyDown);
        private readonly KeyTracker _buttons = new KeyTracker(Inputs.ButtonDown);

        public void UpdateKeys()
        {
            // Without focus every key looks like it was let go, so Alt+Tab would start a rule that waits for that.
            if (!Engine.Listens("key_pressed") || !Api.HasFocus)
            {
                _keys.Reset();
                _buttons.Reset();
                return;
            }
            _keys.Update();
            _buttons.Update();
            Engine.Fire("key_pressed");
        }
    }
}
