using System;
using System.Collections.Generic;
using System.Linq;

namespace Rulix
{
    /// <summary>Functions that work the same in every game.</summary>
    internal static class CoreFunctions
    {
        private const int MaxListItems = 10000;
        private const int MaxText = 4000;
        private const double MaxDamage = 1e9;

        public static void Register(Engine engine)
        {
            double Rand() { return engine.Random.NextDouble(); }

            engine.Handle("change_damage", (a, e) =>
            {
                e.NeedOpen("before_damage");
                var amount = a[0].AsNumber();
                if (double.IsNaN(amount) || double.IsInfinity(amount)) throw new RuleException("the damage is not a normal number");
                e.Values["amount"] = Math.Max(0.0, Math.Min(MaxDamage, amount));
                e.Changed = true;
                return null;
            });
            engine.Handle("cancel", (a, e) =>
            {
                e.NeedOpen("before_");
                e.Cancelled = true;
                return null;
            });

            engine.Handle("rand", (a, e) => a[0].AsNumber() + Rand() * (a[1].AsNumber() - a[0].AsNumber()));
            engine.Handle("rand_int", (a, e) =>
            {
                double lo = Math.Ceiling(Math.Min(a[0].AsNumber(), a[1].AsNumber())), hi = Math.Floor(Math.Max(a[0].AsNumber(), a[1].AsNumber()));
                return lo + Math.Floor(Rand() * Math.Max(1.0, hi - lo + 1.0));
            });
            engine.Handle("chance", (a, e) => Rand() * 100.0 < a[0].AsNumber());
            engine.Handle("random_item", (a, e) =>
            {
                var items = a[0].AsList();
                if (items.Count == 0) throw new RuleException("the list is empty");
                return items[engine.Random.Next(items.Count)];
            });
            engine.Handle("shuffle", (a, e) => Val.List(a[0].AsList().OrderBy(i => engine.Random.Next()).ToList()));

            engine.Handle("abs", (a, e) => Math.Abs(a[0].AsNumber()));
            engine.Handle("round", (a, e) => Math.Round(a[0].AsNumber(), MidpointRounding.AwayFromZero));
            engine.Handle("floor", (a, e) => Math.Floor(a[0].AsNumber()));
            engine.Handle("ceil", (a, e) => Math.Ceiling(a[0].AsNumber()));
            engine.Handle("pow", (a, e) => Math.Pow(a[0].AsNumber(), a[1].AsNumber()));
            engine.Handle("sqrt", (a, e) => Math.Sqrt(Math.Max(0.0, a[0].AsNumber())));
            engine.Handle("clamp", (a, e) => Math.Max(a[1].AsNumber(), Math.Min(a[2].AsNumber(), a[0].AsNumber())));
            engine.Handle("min", (a, e) => Math.Min(a[0].AsNumber(), a[1].AsNumber()));
            engine.Handle("max", (a, e) => Math.Max(a[0].AsNumber(), a[1].AsNumber()));
            engine.Handle("sin", (a, e) => Math.Sin(a[0].AsNumber() * Math.PI / 180.0));
            engine.Handle("cos", (a, e) => Math.Cos(a[0].AsNumber() * Math.PI / 180.0));
            engine.Handle("dist", (a, e) =>
            {
                double dx = a[2].AsNumber() - a[0].AsNumber(), dy = a[3].AsNumber() - a[1].AsNumber();
                return Math.Sqrt(dx * dx + dy * dy);
            });
            engine.Handle("angle_to", (a, e) =>
                Math.Atan2(a[3].AsNumber() - a[1].AsNumber(), a[2].AsNumber() - a[0].AsNumber()) * 180.0 / Math.PI);

            engine.Handle("list_len", (a, e) => a[0].AsList().Count);
            engine.Handle("list_get", (a, e) =>
            {
                var items = a[0].AsList();
                var index = (int)a[1].AsNumber();
                if (index < 0 || index >= items.Count) throw new RuleException("the list has no item " + index);
                return items[index];
            });
            engine.Handle("list_add", (a, e) =>
            {
                if (a[0].AsList().Count >= MaxListItems) throw new RuleException("the list is full");
                return Val.List(a[0].AsList().Concat(new[] { a[1] }));
            });
            engine.Handle("list_remove", (a, e) => Val.List(a[0].AsList().Where(i => !i.SameAs(a[1]))));
            engine.Handle("list_has", (a, e) => a[0].AsList().Any(i => i.SameAs(a[1])));

            engine.Handle("text", (a, e) => a[0].AsString());
            engine.Handle("text_has", (a, e) => a[0].AsString().IndexOf(a[1].AsString(), StringComparison.OrdinalIgnoreCase) >= 0);

            engine.Handle("time", (a, e) => engine.Now);

            engine.Handle("get_var", (a, e) => engine.Variables.TryGetValue(a[0].AsString(), out var value) ? value : a[1]);
            engine.Handle("set_var", (a, e) => Store(engine.Variables, a[0].AsString(), a[1]));
            engine.Handle("change_var", (a, e) =>
            {
                engine.Variables.TryGetValue(a[0].AsString(), out var value);
                return Store(engine.Variables, a[0].AsString(), (value == null ? 0.0 : value.AsNumber()) + a[1].AsNumber());
            });

            engine.Handle("send_signal", (a, e) =>
            {
                engine.Fire("signal", "name", a[0], "value", a[1]);
                return null;
            });
        }

        private static Val Store(Dictionary<string, Val> variables, string name, Val value)
        {
            if (name.Length == 0) throw new RuleException("the variable needs a name");
            if (value.Kind == ValKind.Str && value.StrValue.Length > MaxText) throw new RuleException("the text is too long");
            if (variables.Count >= MaxListItems && !variables.ContainsKey(name)) throw new RuleException("too many variables");
            return variables[name] = value;
        }
    }
}
