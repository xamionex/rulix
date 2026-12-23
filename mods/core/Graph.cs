using System;
using System.Collections.Generic;
using System.Linq;

namespace Rulix
{
    public sealed class Expr
    {
        public string Kind = "";
        public Val Value;
        public string Text = "";
        public List<Expr> Args = new List<Expr>();

        /// <summary>Operands of every kind are kept in Args, in the order they are read.</summary>
        public static Expr Parse(object json)
        {
            var obj = MiniJson.AsObject(json);
            if (obj == null) return null;
            var expr = new Expr { Kind = MiniJson.Str(MiniJson.Field(obj, "kind")) };
            switch (expr.Kind)
            {
                case "number": expr.Value = Val.Number(MiniJson.Num(MiniJson.Field(obj, "value"))); break;
                case "bool": expr.Value = Val.Bool(MiniJson.Bool(MiniJson.Field(obj, "value"))); break;
                case "str": expr.Value = Val.Str(MiniJson.Str(MiniJson.Field(obj, "value"))); break;
                case "ident": expr.Text = MiniJson.Str(MiniJson.Field(obj, "name")); break;
                case "list": expr.AddAll(MiniJson.Field(obj, "items")); break;
                case "unary":
                    expr.Text = MiniJson.Str(MiniJson.Field(obj, "op"));
                    expr.Add(obj, "expr");
                    break;
                case "binary":
                    expr.Text = MiniJson.Str(MiniJson.Field(obj, "op"));
                    expr.Add(obj, "left");
                    expr.Add(obj, "right");
                    break;
                case "ternary":
                    expr.Add(obj, "cond");
                    expr.Add(obj, "then_expr");
                    expr.Add(obj, "else_expr");
                    break;
                case "call":
                    expr.Text = MiniJson.Str(MiniJson.Field(obj, "name"));
                    expr.AddAll(MiniJson.Field(obj, "args"));
                    break;
                default: throw new RuleException("unknown expression '" + expr.Kind + "'");
            }
            return expr;
        }

        private void Add(Dictionary<string, object> obj, string key)
        {
            Args.Add(Parse(MiniJson.Field(obj, key)) ?? throw new RuleException("missing expression"));
        }

        private void AddAll(object json)
        {
            foreach (var item in MiniJson.AsArray(json) ?? new List<object>())
                Args.Add(Parse(item) ?? throw new RuleException("missing expression"));
        }
    }

    public sealed class GraphNode
    {
        /// <summary>The name used for highlighting: the node id, with the function id in front inside functions.</summary>
        public string Path;
        public string Id;
        public string Kind;
        public string Function;
        public bool CallsFunction;
        public string Variable;
        public string Op;
        public int Branches;
        public Dictionary<string, Expr> Inputs = new Dictionary<string, Expr>();

        public Expr[] Arguments()
        {
            var args = new List<Expr>();
            while (Inputs.TryGetValue("arg" + args.Count, out var expr)) args.Add(expr);
            return args.ToArray();
        }
    }

    public sealed class Graph
    {
        private static readonly GraphNode[] None = new GraphNode[0];

        public Dictionary<string, GraphNode> Nodes = new Dictionary<string, GraphNode>();
        private readonly Dictionary<string, KeyValuePair<GraphNode, string>> _incoming = new Dictionary<string, KeyValuePair<GraphNode, string>>();
        private readonly Dictionary<string, List<GraphNode>> _outgoing = new Dictionary<string, List<GraphNode>>();

        private static string Key(string node, string port) { return node + "\u0001" + port; }

        public bool Incoming(GraphNode node, string port, out KeyValuePair<GraphNode, string> source)
        {
            return _incoming.TryGetValue(Key(node.Id, port), out source);
        }

        public IList<GraphNode> Outgoing(GraphNode node, string port)
        {
            return _outgoing.TryGetValue(Key(node.Id, port), out var list) ? (IList<GraphNode>)list : None;
        }

        public static Graph Parse(object json, string pathPrefix)
        {
            var graph = new Graph();
            var obj = MiniJson.AsObject(json);
            foreach (var pair in MiniJson.AsObject(MiniJson.Field(obj, "nodes")) ?? new Dictionary<string, object>())
            {
                var data = MiniJson.AsObject(pair.Value);
                var node = new GraphNode
                {
                    Id = pair.Key,
                    Path = pathPrefix + pair.Key,
                    Kind = MiniJson.Str(MiniJson.Field(data, "kind")),
                    Function = MiniJson.Str(MiniJson.Field(data, "function")),
                    CallsFunction = MiniJson.Str(MiniJson.Field(data, "call_kind")) == "function",
                    Variable = MiniJson.Str(MiniJson.Field(data, "variable")),
                    Op = MiniJson.Str(MiniJson.Field(data, "op_binary"), MiniJson.Str(MiniJson.Field(data, "op_unary"))),
                    Branches = Math.Max(1, (int)MiniJson.Num(MiniJson.Field(data, "branches"))),
                };
                foreach (var input in MiniJson.AsObject(MiniJson.Field(data, "inputs")) ?? new Dictionary<string, object>())
                    node.Inputs[input.Key] = Expr.Parse(input.Value);
                graph.Nodes[pair.Key] = node;
            }
            foreach (var item in MiniJson.AsArray(MiniJson.Field(obj, "links")) ?? new List<object>())
            {
                var link = MiniJson.AsObject(item);
                if (!graph.Nodes.TryGetValue(MiniJson.Str(MiniJson.Field(link, "from")), out var from)) continue;
                if (!graph.Nodes.TryGetValue(MiniJson.Str(MiniJson.Field(link, "to")), out var to)) continue;
                var fromPort = MiniJson.Str(MiniJson.Field(link, "from_port"));
                graph._incoming[Key(to.Id, MiniJson.Str(MiniJson.Field(link, "to_port")))] = new KeyValuePair<GraphNode, string>(from, fromPort);
                if (!graph._outgoing.TryGetValue(Key(from.Id, fromPort), out var list))
                    graph._outgoing[Key(from.Id, fromPort)] = list = new List<GraphNode>();
                list.Add(to);
            }
            return graph;
        }
    }

    public sealed class RuleFunction
    {
        public string Name;
        public List<string> Params;
        public Graph Graph;
        public GraphNode Entry;
    }

    public sealed class Rule
    {
        private static readonly string[] CosmeticKeys = { "pos", "next_id", "name", "id" };

        public string Id;
        public string Name;
        public bool Enabled;
        /// <summary>Everything that decides what the rule does. Moving nodes or renaming the rule leaves it unchanged.</summary>
        public string Canonical;
        public Graph Graph;
        public Dictionary<string, RuleFunction> Functions = new Dictionary<string, RuleFunction>();
        public List<GraphNode> Events = new List<GraphNode>();

        /// <summary>Set when a rule was stopped for running away. Cleared when the rule is edited or switched on again.</summary>
        public string StoppedBecause;

        public RuleFunction FindFunction(string key)
        {
            if (Functions.TryGetValue(key, out var function)) return function;
            return Functions.Values.FirstOrDefault(f => f.Name == key);
        }

        public static Rule Parse(object json)
        {
            var obj = MiniJson.AsObject(json);
            var script = MiniJson.AsObject(MiniJson.Field(obj, "script"));
            var rule = new Rule
            {
                Id = MiniJson.Str(MiniJson.Field(obj, "id")),
                Name = MiniJson.Str(MiniJson.Field(obj, "name")),
                Enabled = MiniJson.Bool(MiniJson.Field(obj, "enabled"), true),
                Graph = Graph.Parse(MiniJson.Field(script, "graph"), ""),
            };
            foreach (var pair in MiniJson.AsObject(MiniJson.Field(script, "functions")) ?? new Dictionary<string, object>())
            {
                var data = MiniJson.AsObject(pair.Value);
                var function = new RuleFunction
                {
                    Name = MiniJson.Str(MiniJson.Field(data, "name"), pair.Key),
                    Params = (MiniJson.AsArray(MiniJson.Field(data, "params")) ?? new List<object>()).Select(p => MiniJson.Str(p)).ToList(),
                    Graph = Graph.Parse(MiniJson.Field(data, "graph"), pair.Key + "/"),
                };
                function.Entry = function.Graph.Nodes.Values.FirstOrDefault(n => n.Kind == "function_entry");
                rule.Functions[pair.Key] = function;
            }
            rule.Events = rule.Graph.Nodes.Values.Where(n => n.Kind == "event").OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
            // Function names stay in, because expressions call functions by name.
            rule.Canonical = JsonWriter.Write(script, CosmeticKeys)
                + string.Join(",", rule.Functions.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key + "=" + f.Value.Name).ToArray());
            return rule;
        }
    }
}
