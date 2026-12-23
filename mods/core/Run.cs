using System;
using System.Collections.Generic;

namespace Rulix
{
    /// <summary>What started a run. Values are the outputs of the event node.</summary>
    public sealed class EventContext
    {
        public string Name;
        public Dictionary<string, Val> Values = new Dictionary<string, Val>();
        /// <summary>True while the game still waits for the event, so rules can change its values.</summary>
        public bool Open;
        /// <summary>A rule decided that this must not happen. Only for events that start before something happens.</summary>
        public bool Cancelled;
        /// <summary>A rule just changed a value, so its variables have to follow.</summary>
        internal bool Changed;

        /// <summary>Check that a rule may still decide about this event.</summary>
        public void NeedOpen(string starter)
        {
            if (!Name.StartsWith(starter, StringComparison.Ordinal)) throw new RuleException(starter == "before_" ? "this only works in a rule that starts with a Before node" : "this only works in a rule that starts with Before Damage");
            if (!Open) throw new RuleException("it is too late for this. Use it before the first Wait");
        }
    }

    /// <summary>
    /// One execution of a rule, from an event to the end of its chain.
    /// Nodes are iterators on an explicit stack, so a Wait anywhere pauses the run and the game goes on.
    /// </summary>
    public sealed class Run
    {
        private const int MaxDepth = 64;

        private enum Flow { Normal, Break, Continue, Return }

        public readonly Rule Rule;
        public readonly EventContext Event;
        public double WakeAt;
        /// <summary>The node being executed, to know where an error belongs.</summary>
        public GraphNode Current;

        private readonly Engine _engine;
        private readonly Stack<IEnumerator<object>> _stack = new Stack<IEnumerator<object>>();
        private readonly List<Dictionary<string, Val>> _scopes = new List<Dictionary<string, Val>>();
        private Flow _flow;
        private Val _returned;
        private int _depth;

        public Run(Engine engine, Rule rule, GraphNode start, EventContext ev)
        {
            _engine = engine;
            Rule = rule;
            Event = ev;
            Current = start;
            // Event outputs are also plain variables, so "target" works inside any expression.
            _scopes.Add(new Dictionary<string, Val>(ev.Values));
            _engine.Touch(rule, start);
            _stack.Push(Links(rule.Graph, start, "exec_out", null));
        }

        /// <summary>Run until the next wait. Returns false when the run is finished.</summary>
        public bool Advance(double now)
        {
            while (_stack.Count > 0)
            {
                var top = _stack.Peek();
                if (!top.MoveNext())
                {
                    _stack.Pop();
                    continue;
                }
                if (top.Current is IEnumerator<object> child) _stack.Push(child);
                else
                {
                    WakeAt = now + Math.Max(0.0, (double)top.Current);
                    return true;
                }
            }
            return false;
        }

        /// <summary>The value an event setting has. Settings are read before the event starts anything.</summary>
        public static Val[] Settings(Engine engine, Rule rule, GraphNode node, EventContext ev)
        {
            var run = new Run(engine, rule, ev, node);
            var args = node.Arguments();
            var values = new Val[args.Length];
            for (int i = 0; i < args.Length; i++) values[i] = run.Eval(args[i]);
            return values;
        }

        private Run(Engine engine, Rule rule, EventContext ev, GraphNode node)
        {
            _engine = engine;
            Rule = rule;
            Event = ev;
            Current = node;
            _scopes.Add(new Dictionary<string, Val>(ev.Values));
        }

        /// <summary>Read the values of the event again after a rule changed them.</summary>
        internal void TakeEventValues()
        {
            foreach (var pair in Event.Values) _scopes[0][pair.Key] = pair.Value;
            Event.Changed = false;
        }

        private Val Lookup(string name)
        {
            for (int i = _scopes.Count - 1; i >= 0; i--)
                if (_scopes[i].TryGetValue(name, out var value)) return value;
            throw new RuleException("unknown variable '" + name + "'");
        }

        private void Assign(string name, Val value)
        {
            for (int i = _scopes.Count - 1; i >= 0; i--)
            {
                if (!_scopes[i].ContainsKey(name)) continue;
                _scopes[i][name] = value;
                return;
            }
            throw new RuleException("unknown variable '" + name + "'");
        }

        private IEnumerator<object> Links(Graph graph, GraphNode from, string port, RuleFunction function)
        {
            foreach (var target in graph.Outgoing(from, port))
            {
                yield return Exec(graph, target, function);
                if (_flow != Flow.Normal) yield break;
            }
        }

        private void Enter(GraphNode node)
        {
            _engine.Step(Rule);
            Current = node;
            _engine.Touch(Rule, node);
        }

        private IEnumerator<object> Exec(Graph graph, GraphNode node, RuleFunction function)
        {
            Enter(node);
            switch (node.Kind)
            {
                case "call":
                    {
                        var args = InputArgs(graph, node, function);
                        Current = node;
                        if (!node.CallsFunction)
                        {
                            _engine.Invoke(this, node.Function, args, false);
                            break;
                        }
                        var target = PrepareCall(node.Function, args);
                        yield return Links(target.Graph, target.Entry, "exec_out", target);
                        FinishCall();
                        break;
                    }
                case "let":
                    _scopes[_scopes.Count - 1][node.Variable] = Input(graph, node, "value", function);
                    break;
                case "set":
                    Assign(node.Variable, Input(graph, node, "value", function));
                    break;
                case "change":
                    {
                        var delta = Input(graph, node, "value", function).AsNumber();
                        Assign(node.Variable, Lookup(node.Variable).AsNumber() + delta);
                        break;
                    }
                case "if":
                    {
                        var port = "else";
                        for (int i = 0; i < node.Branches; i++)
                        {
                            if (!Input(graph, node, "cond" + i, function).Truthy()) continue;
                            port = "then" + i;
                            break;
                        }
                        yield return Links(graph, node, port, function);
                        if (_flow != Flow.Normal) yield break;
                        break;
                    }
                case "repeat":
                    {
                        var count = Math.Truncate(Input(graph, node, "count", function).AsNumber());
                        for (double i = 0; i < count; i++)
                        {
                            _engine.Step(Rule);
                            _scopes.Add(new Dictionary<string, Val> { { "index", i } });
                            yield return Links(graph, node, "body", function);
                            if (LoopEnds()) break;
                        }
                        if (_flow != Flow.Normal) yield break;
                        break;
                    }
                case "while":
                    while (Input(graph, node, "cond", function).Truthy())
                    {
                        _scopes.Add(new Dictionary<string, Val>());
                        yield return Links(graph, node, "body", function);
                        if (LoopEnds()) break;
                    }
                    if (_flow != Flow.Normal) yield break;
                    break;
                case "for_each":
                    foreach (var item in Input(graph, node, "list", function).AsList().ToArray())
                    {
                        _engine.Step(Rule);
                        _scopes.Add(new Dictionary<string, Val> { { node.Variable, item } });
                        yield return Links(graph, node, "body", function);
                        if (LoopEnds()) break;
                    }
                    if (_flow != Flow.Normal) yield break;
                    break;
                case "wait":
                    yield return Input(graph, node, "seconds", function).AsNumber();
                    break;
                case "break":
                    _flow = Flow.Break;
                    yield break;
                case "continue":
                    _flow = Flow.Continue;
                    yield break;
                case "return":
                    _returned = Input(graph, node, "value", function);
                    _flow = Flow.Return;
                    yield break;
                default:
                    throw new RuleException("'" + node.Kind + "' can't be run as a step");
            }
            yield return Links(graph, node, "exec_out", function);
        }

        /// <summary>Close one pass of a loop. A Return stays set, so the callers up to the function stop as well.</summary>
        private bool LoopEnds()
        {
            _scopes.RemoveAt(_scopes.Count - 1);
            if (_flow == Flow.Return) return true;
            bool ends = _flow == Flow.Break;
            _flow = Flow.Normal;
            return ends;
        }

        private RuleFunction PrepareCall(string key, Val[] args)
        {
            var function = Rule.FindFunction(key);
            if (function == null) throw new RuleException("unknown function '" + key + "'");
            if (function.Entry == null) throw new RuleException("function '" + function.Name + "' has no Function Entry node");
            if (args.Length != function.Params.Count)
                throw new RuleException("function '" + function.Name + "' expects " + function.Params.Count + " value(s), got " + args.Length);
            if (_depth >= MaxDepth) throw new RuleException("function '" + function.Name + "' calls itself too deeply");
            var scope = new Dictionary<string, Val>();
            for (int i = 0; i < args.Length; i++) scope[function.Params[i]] = args[i];
            _scopes.Add(scope);
            _depth++;
            _returned = null;
            return function;
        }

        private Val FinishCall()
        {
            _scopes.RemoveAt(_scopes.Count - 1);
            _depth--;
            _flow = Flow.Normal;
            var value = _returned;
            _returned = null;
            return value;
        }

        /// <summary>A function used as a value has to answer right away, so it can't wait.</summary>
        private Val CallForValue(string key, Val[] args)
        {
            var function = PrepareCall(key, args);
            var stack = new Stack<IEnumerator<object>>();
            stack.Push(Links(function.Graph, function.Entry, "exec_out", function));
            while (stack.Count > 0)
            {
                var top = stack.Peek();
                if (!top.MoveNext()) stack.Pop();
                else if (top.Current is IEnumerator<object> child) stack.Push(child);
                else throw new RuleException("function '" + function.Name + "' is used as a value, so it can't Wait");
            }
            return FinishCall() ?? throw new RuleException("function '" + function.Name + "' did not return a value");
        }

        private Val[] InputArgs(Graph graph, GraphNode node, RuleFunction function)
        {
            var args = new Val[node.Arguments().Length];
            for (int i = 0; i < args.Length; i++) args[i] = Input(graph, node, "arg" + i, function);
            return args;
        }

        private Val Input(Graph graph, GraphNode node, string port, RuleFunction function)
        {
            if (graph.Incoming(node, port, out var source)) return Output(graph, source.Key, source.Value, function);
            if (!node.Inputs.TryGetValue(port, out var expr)) throw new RuleException("input '" + port + "' is empty");
            return Eval(expr);
        }

        private Val Output(Graph graph, GraphNode node, string port, RuleFunction function)
        {
            var caller = Current;
            Enter(node);
            var value = OutputValue(graph, node, port, function);
            Current = caller;
            return value;
        }

        private Val OutputValue(Graph graph, GraphNode node, string port, RuleFunction function)
        {
            switch (node.Kind)
            {
                case "event":
                    if (Event.Values.TryGetValue(port.Substring(3), out var output)) return output;
                    throw new RuleException("this event has no '" + port.Substring(3) + "'");
                case "function_entry":
                    if (function != null && int.TryParse(port.Substring(5), out var index) && index < function.Params.Count)
                        return Lookup(function.Params[index]);
                    throw new RuleException("unknown parameter '" + port + "'");
                case "const_number":
                case "const_bool":
                case "const_string": return Input(graph, node, "value", function);
                case "var": return Lookup(node.Variable);
                case "unary": return Unary(node.Op, Input(graph, node, "value", function));
                case "binary":
                    if (node.Op == "and")
                        return Input(graph, node, "left", function).Truthy() && Input(graph, node, "right", function).Truthy();
                    if (node.Op == "or")
                        return Input(graph, node, "left", function).Truthy() || Input(graph, node, "right", function).Truthy();
                    return Binary(node.Op, Input(graph, node, "left", function), Input(graph, node, "right", function));
                case "ternary":
                    return Input(graph, node, Input(graph, node, "cond", function).Truthy() ? "then" : "else", function);
                case "query":
                    {
                        var args = InputArgs(graph, node, function);
                        Current = node;
                        return _engine.Invoke(this, node.Function, args, true);
                    }
                case "value_call": return CallForValue(node.Function, InputArgs(graph, node, function));
            }
            throw new RuleException("'" + node.Kind + "' has no value");
        }

        private Val Eval(Expr expr)
        {
            _engine.Step(Rule);
            switch (expr.Kind)
            {
                case "ident": return Lookup(expr.Text);
                case "list": return Val.List(EvalAll(expr.Args));
                case "unary": return Unary(expr.Text, Eval(expr.Args[0]));
                case "binary":
                    if (expr.Text == "and") return Eval(expr.Args[0]).Truthy() && Eval(expr.Args[1]).Truthy();
                    if (expr.Text == "or") return Eval(expr.Args[0]).Truthy() || Eval(expr.Args[1]).Truthy();
                    return Binary(expr.Text, Eval(expr.Args[0]), Eval(expr.Args[1]));
                case "ternary": return Eval(Eval(expr.Args[0]).Truthy() ? expr.Args[1] : expr.Args[2]);
                case "call":
                    {
                        var args = EvalAll(expr.Args);
                        return Rule.FindFunction(expr.Text) != null ? CallForValue(expr.Text, args) : _engine.Invoke(this, expr.Text, args, true);
                    }
                default: return expr.Value;
            }
        }

        private Val[] EvalAll(List<Expr> exprs)
        {
            var values = new Val[exprs.Count];
            for (int i = 0; i < values.Length; i++) values[i] = Eval(exprs[i]);
            return values;
        }

        private static Val Unary(string op, Val value)
        {
            return op == "not" ? Val.Bool(!value.Truthy()) : Val.Number(-value.AsNumber());
        }

        private static Val Binary(string op, Val left, Val right)
        {
            switch (op)
            {
                case "eq": return left.SameAs(right);
                case "ne": return !left.SameAs(right);
                case "add":
                    // Joining text makes messages like "Kills: " + count possible.
                    if (left.Kind == ValKind.Str || right.Kind == ValKind.Str) return left.AsString() + right.AsString();
                    break;
            }
            double a = left.AsNumber(), b = right.AsNumber();
            switch (op)
            {
                case "add": return a + b;
                case "sub": return a - b;
                case "mul": return a * b;
                case "div":
                    if (b == 0.0) throw new RuleException("division by zero");
                    return a / b;
                case "mod":
                    if (b == 0.0) throw new RuleException("division by zero");
                    return a % b;
                case "lt": return a < b;
                case "le": return a <= b;
                case "gt": return a > b;
                case "ge": return a >= b;
            }
            throw new RuleException("unknown operator '" + op + "'");
        }
    }
}
