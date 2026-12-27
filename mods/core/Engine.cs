using System;
using System.Collections.Generic;
using System.Linq;

namespace Rulix
{
    /// <summary>The game side of the engine. Everything runs on the game thread.</summary>
    public interface IRuleHost
    {
        /// <summary>Whether an event fits the settings of an event node, for example "only bosses".</summary>
        bool Matches(string ev, Val[] settings, EventContext context);
        void Log(string message);
    }

    public delegate Val NodeHandler(Val[] args, EventContext ev);

    /// <summary>Runs the rules. Mistakes in rules end up in the reports and never throw into the game.</summary>
    public sealed class Engine
    {
        public const int MaxStepsPerFrame = 60000;
        public const int MaxRunsPerRule = 256;
        public const int MaxStartsPerSecond = 3000;
        public const int MaxNesting = 8;

        public readonly NodeList Nodes;
        public Random Random = new Random();
        public bool Enabled = true;
        /// <summary>Seconds of game time since the mod loaded. Stands still while the game is paused.</summary>
        public double Now { get; private set; }

        public List<Rule> Rules { get; private set; } = new List<Rule>();
        public readonly Dictionary<string, Val> Variables = new Dictionary<string, Val>();

        private readonly IRuleHost _host;
        private readonly Dictionary<string, NodeHandler> _handlers = new Dictionary<string, NodeHandler>();
        private readonly Dictionary<string, List<KeyValuePair<Rule, GraphNode>>> _listeners = new Dictionary<string, List<KeyValuePair<Rule, GraphNode>>>();
        private readonly List<Run> _runs = new List<Run>();
        private readonly Dictionary<string, double> _timers = new Dictionary<string, double>();
        private readonly Dictionary<string, int> _steps = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _starts = new Dictionary<string, int>();
        private double _startsReset;
        private int _nesting;

        private readonly HashSet<string> _touched = new HashSet<string>();
        private readonly Dictionary<string, string> _errors = new Dictionary<string, string>();
        /// <summary>The last logged message per node, so an error that happens on every frame is one line.</summary>
        private readonly Dictionary<string, string> _logged = new Dictionary<string, string>();
        /// <summary>Rules whose On Start still has to run.</summary>
        private readonly List<Rule> _unstarted = new List<Rule>();

        public Engine(NodeList nodes, IRuleHost host)
        {
            Nodes = nodes;
            _host = host;
            CoreFunctions.Register(this);
        }

        public void Handle(string name, NodeHandler handler) { _handlers[name] = handler; }

        /// <summary>Nodes from the list that nothing implements. Has to be empty in a release.</summary>
        public IEnumerable<string> MissingHandlers() { return Nodes.Functions.Keys.Where(n => !_handlers.ContainsKey(n)); }

        /// <summary>Handlers that the node list does not know, usually a typo.</summary>
        public IEnumerable<string> UnknownHandlers() { return _handlers.Keys.Where(n => !Nodes.Functions.ContainsKey(n)); }

        /// <summary>Replace the rules. Rules that did not change keep running, the others start fresh.</summary>
        public void Load(string json)
        {
            var root = MiniJson.AsObject(MiniJson.Parse(json));
            var old = Rules.ToDictionary(r => r.Id);
            var rules = new List<Rule>();
            foreach (var item in MiniJson.AsArray(MiniJson.Field(root, "rules")) ?? new List<object>())
            {
                try
                {
                    var rule = Rule.Parse(item);
                    if (rules.Any(r => r.Id == rule.Id)) continue;
                    if (old.TryGetValue(rule.Id, out var before) && before.Enabled && rule.Enabled && before.Canonical == rule.Canonical)
                    {
                        before.Name = rule.Name;
                        rule = before;
                    }
                    rules.Add(rule);
                }
                catch (RuleException e)
                {
                    var id = MiniJson.Str(MiniJson.Field(MiniJson.AsObject(item), "id"));
                    _errors[id + "\n"] = e.Message;
                }
            }
            Rules = rules;
            _runs.RemoveAll(run => !rules.Contains(run.Rule));
            foreach (var key in _timers.Keys.Where(k => !rules.Any(r => k.StartsWith(r.Id + "\n", StringComparison.Ordinal) && old.ContainsValue(r))).ToList())
                _timers.Remove(key);
            _logged.Clear();
            _unstarted.RemoveAll(r => !rules.Contains(r));
            _unstarted.AddRange(rules.Where(r => r.Enabled && !old.ContainsValue(r)));
            _listeners.Clear();
            foreach (var rule in rules.Where(r => r.Enabled))
            {
                CheckNames(rule);
                foreach (var node in rule.Events)
                {
                    if (!_listeners.TryGetValue(node.Function, out var list)) _listeners[node.Function] = list = new List<KeyValuePair<Rule, GraphNode>>();
                    list.Add(new KeyValuePair<Rule, GraphNode>(rule, node));
                }
            }
        }

        private void CheckNames(Rule rule)
        {
            foreach (var graph in rule.Functions.Values.Select(f => f.Graph).Concat(new[] { rule.Graph }))
                foreach (var node in graph.Nodes.Values)
                {
                    bool known = node.Kind == "event" ? Nodes.Events.ContainsKey(node.Function)
                        : node.CallsFunction || (node.Kind != "call" && node.Kind != "query") || Nodes.Functions.ContainsKey(node.Function);
                    if (!known) Report(rule, node, "this game or this version of the mod does not have '" + node.Function + "'");
                }
        }

        /// <summary>Text that is the same for two players exactly when their switched on rules do the same thing.</summary>
        public string CanonicalRules()
        {
            return string.Join("\n", Rules.Where(r => r.Enabled).Select(r => r.Canonical).OrderBy(c => c, StringComparer.Ordinal).ToArray());
        }

        /// <summary>The same on two computers when their switched on rules do the same.</summary>
        public string Fingerprint
        {
            get
            {
                if (_fingerprintOf != Rules) _fingerprint = Online.Fingerprint(CanonicalRules());
                _fingerprintOf = Rules;
                return _fingerprint;
            }
        }
        private string _fingerprint;
        private object _fingerprintOf;

        public bool Listens(string ev) { return Enabled && _listeners.ContainsKey(ev); }

        /// <summary>
        /// Start every rule that waits for this event. They run right now up to their first Wait.
        /// The returned context holds the values after the rules had a chance to change them.
        /// </summary>
        public EventContext Fire(string ev, params object[] values)
        {
            var context = new EventContext { Name = ev, Open = true };
            for (int i = 0; i + 1 < values.Length; i += 2) context.Values[(string)values[i]] = ToVal(values[i + 1]);
            Fire(context, null);
            return context;
        }

        private void Fire(EventContext context, GraphNode only)
        {
            if (!Listens(context.Name))
            {
                context.Open = false;
                return;
            }
            _nesting++;
            try
            {
                foreach (var pair in _listeners[context.Name].ToArray())
                    if (only == null || pair.Value == only) StartOn(pair.Key, pair.Value, context);
            }
            finally
            {
                _nesting--;
                context.Open = false;
            }
        }

        private void StartOn(Rule rule, GraphNode node, EventContext context)
        {
            if (rule.StoppedBecause != null) return;
            try
            {
                if (context.Name != "every" && !_host.Matches(context.Name, Run.Settings(this, rule, node, context), context)) return;
                Start(rule, node, context);
            }
            catch (RuleException e)
            {
                Report(rule, node, e.Message);
            }
            catch (Exception e)
            {
                Fault(rule, node, e);
            }
        }

        private void Start(Rule rule, GraphNode node, EventContext context)
        {
            if (_nesting > MaxNesting)
            {
                Stop(rule, node, "it keeps triggering itself");
                return;
            }
            _starts.TryGetValue(rule.Id, out var starts);
            _starts[rule.Id] = starts + 1;
            if (starts >= MaxStartsPerSecond)
            {
                Stop(rule, node, "it started more than " + MaxStartsPerSecond + " times in a second");
                return;
            }
            if (_runs.Count(r => r.Rule == rule) >= MaxRunsPerRule)
            {
                Report(rule, node, "already running " + MaxRunsPerRule + " times, so this start was skipped");
                return;
            }
            Advance(new Run(this, rule, node, context));
        }

        private void Advance(Run run)
        {
            try
            {
                if (run.Advance(Now) && run.Rule.StoppedBecause == null) _runs.Add(run);
            }
            catch (RunawayException e)
            {
                Stop(run.Rule, run.Current, e.Message);
            }
            catch (RuleException e)
            {
                Report(run.Rule, run.Current, e.Message);
            }
            catch (Exception e)
            {
                Fault(run.Rule, run.Current, e);
            }
        }

        /// <summary>The Test button: run one event node now, with zero for every value the event would have.</summary>
        public void Test(string ruleId, string nodeId)
        {
            var rule = Rules.FirstOrDefault(r => r.Id == ruleId);
            var node = rule?.Events.FirstOrDefault(n => n.Id == nodeId);
            if (node == null || !Enabled || !rule.Enabled || !Nodes.Events.TryGetValue(node.Function, out var info)) return;
            var context = new EventContext { Name = node.Function, Open = true };
            foreach (var output in info.Outputs) context.Values[output] = TestValue?.Invoke(output) ?? 0.0;
            Start(rule, node, context);
            context.Open = false;
        }

        /// <summary>Lets the game fill test values, for example the nearest enemy as target.</summary>
        public Func<string, Val> TestValue;

        public void Update(double seconds)
        {
            Now += seconds;
            _steps.Clear();
            if (Now >= _startsReset)
            {
                _starts.Clear();
                _startsReset = Now + 1.0;
            }
            if (!Enabled) return;
            foreach (var run in _runs.Where(r => r.WakeAt <= Now).ToArray())
            {
                // An earlier run may have stopped this rule in the same frame.
                if (_runs.Remove(run)) Advance(run);
            }
            foreach (var rule in _unstarted.ToArray())
                foreach (var node in rule.Events.Where(n => n.Function == "rules_started"))
                    Fire(new EventContext { Name = "rules_started", Open = true }, node);
            _unstarted.Clear();
            UpdateTimers();
            Fire("tick", "seconds", seconds);
        }

        private void UpdateTimers()
        {
            if (!_listeners.TryGetValue("every", out var list)) return;
            foreach (var pair in list.ToArray())
            {
                if (pair.Key.StoppedBecause != null) continue;
                var key = pair.Key.Id + "\n" + pair.Value.Path;
                var context = new EventContext { Name = "every" };
                double period;
                try
                {
                    period = Math.Max(0.0, Run.Settings(this, pair.Key, pair.Value, context)[0].AsNumber());
                }
                catch (Exception e) when (e is RuleException || e is IndexOutOfRangeException)
                {
                    Report(pair.Key, pair.Value, e.Message);
                    continue;
                }
                if (!_timers.TryGetValue(key, out var last)) _timers[key] = last = Now;
                if (Now - last < period) continue;
                _timers[key] = Now - last > period * 2 ? Now : last + period;
                Fire(context, pair.Value);
            }
        }

        internal Val Invoke(Run run, string name, Val[] args, bool wantValue)
        {
            if (!Nodes.Functions.TryGetValue(name, out var info) || !_handlers.TryGetValue(name, out var handler))
                throw new RuleException("this game or this version of the mod does not have '" + name + "'");
            if (args.Length < info.Required || args.Length > info.Params) throw new RuleException("'" + name + "' expects " + info.Params + " value(s), got " + args.Length);
            if (wantValue && !info.Returns) throw new RuleException("'" + name + "' has no value");
            var result = handler(args, run.Event);
            if (run.Event.Changed) run.TakeEventValues();
            if (result == null && wantValue) throw new RuleException("'" + name + "' found nothing");
            return result;
        }

        internal void Step(Rule rule)
        {
            _steps.TryGetValue(rule.Id, out var steps);
            _steps[rule.Id] = steps + 1;
            if (steps >= MaxStepsPerFrame) throw new RunawayException("it did too much in one frame. Endless loops need a Wait");
        }

        internal void Touch(Rule rule, GraphNode node) { _touched.Add(rule.Id + "\n" + node.Path); }

        private void Stop(Rule rule, GraphNode node, string reason)
        {
            rule.StoppedBecause = reason;
            _runs.RemoveAll(r => r.Rule == rule);
            Report(rule, node, "Rule stopped: " + reason);
        }

        public void StopAll()
        {
            _runs.Clear();
            _timers.Clear();
        }

        /// <summary>Forget everything that belongs to one play session, when a character is loaded or left.</summary>
        public void NewSession()
        {
            StopAll();
            Variables.Clear();
            foreach (var rule in Rules) rule.StoppedBecause = null;
            _unstarted.Clear();
            _unstarted.AddRange(Rules.Where(r => r.Enabled));
        }

        private void Report(Rule rule, GraphNode node, string message)
        {
            var key = rule.Id + "\n" + node.Path;
            _errors[key] = message;
            if (_logged.TryGetValue(key, out var last) && last == message) return;
            _logged[key] = message;
            _host.Log("Rule '" + rule.Name + "', node " + node.Path + " (" + node.Function + "): " + message);
        }

        private void Fault(Rule rule, GraphNode node, Exception e)
        {
            Report(rule, node, "the game could not do this: " + e.GetType().Name + " " + e.Message);
            _host.Log(e.ToString());
        }

        /// <summary>Nodes that ran and errors since the last call, for highlighting in the app. Null when nothing happened.</summary>
        public Dictionary<string, object> TakeReport()
        {
            if (_touched.Count == 0 && _errors.Count == 0) return null;
            var report = JsonWriter.Obj(
                "type", "live",
                "ran", _touched.Select(t => t.Split('\n')).ToArray(),
                "errors", _errors.Select(e => e.Key.Split('\n').Concat(new[] { e.Value }).ToArray()).ToArray());
            _touched.Clear();
            _errors.Clear();
            return report;
        }

        public static Val ToVal(object value)
        {
            if (value is Val val) return val;
            if (value is string text) return text;
            if (value is bool flag) return flag;
            return Convert.ToDouble(value);
        }
    }

    internal sealed class RunawayException : Exception
    {
        public RunawayException(string message) : base(message) { }
    }
}
