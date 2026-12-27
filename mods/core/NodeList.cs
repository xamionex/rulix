using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Rulix
{
    public sealed class NodeInfo
    {
        public string Name;
        public bool IsEvent;
        public bool Returns;
        public int Params;
        /// <summary>How many of them have to be there. Rules from before a new setting existed don't have it when they call the function in a text.</summary>
        public int Required;
        public string[] Outputs;
        public bool Offline;
    }

    /// <summary>The nodes this game supports, read from the nodes.json that the app uses too.</summary>
    public sealed class NodeList
    {
        public readonly Dictionary<string, NodeInfo> Functions = new Dictionary<string, NodeInfo>();
        public readonly Dictionary<string, NodeInfo> Events = new Dictionary<string, NodeInfo>();

        public static NodeList Parse(string json, string game)
        {
            var list = new NodeList();
            var root = MiniJson.AsObject(MiniJson.Parse(json));
            list.Read(root, "events", game, list.Events);
            list.Read(root, "functions", game, list.Functions);
            return list;
        }

        public static NodeList Embedded(string game)
        {
            using (var stream = typeof(NodeList).Assembly.GetManifestResourceStream("nodes.json"))
            using (var reader = new StreamReader(stream))
                return Parse(reader.ReadToEnd(), game);
        }

        private void Read(Dictionary<string, object> root, string key, string game, Dictionary<string, NodeInfo> target)
        {
            foreach (var item in MiniJson.AsArray(MiniJson.Field(root, key)))
            {
                var obj = MiniJson.AsObject(item);
                var games = MiniJson.AsArray(MiniJson.Field(obj, "games"));
                if (games != null && !games.Contains(game)) continue;
                var settings = MiniJson.AsArray(MiniJson.Field(obj, "params")) ?? new List<object>();
                var info = new NodeInfo
                {
                    Name = MiniJson.Str(MiniJson.Field(obj, "name")),
                    IsEvent = key == "events",
                    Returns = MiniJson.Bool(MiniJson.Field(obj, "returns")),
                    Params = settings.Count,
                    Required = settings.Count(s => !MiniJson.Bool(MiniJson.Field(MiniJson.AsObject(s), "optional"))),
                    Outputs = (MiniJson.AsArray(MiniJson.Field(obj, "outputs")) ?? new List<object>()).Select(o => MiniJson.Str(o)).ToArray(),
                    Offline = MiniJson.Bool(MiniJson.Field(obj, "offline")),
                };
                target.Add(info.Name, info);
            }
        }
    }
}
