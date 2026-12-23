using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Rulix
{
    /// <summary>A mistake in a rule. It stops the run and is shown on the node, never in the game.</summary>
    public sealed class RuleException : Exception
    {
        public RuleException(string message) : base(message) { }
    }

    public enum ValKind { Number, Bool, Str, List }

    public sealed class Val
    {
        public static readonly Val True = new Val { Kind = ValKind.Bool, BoolValue = true };
        public static readonly Val False = new Val { Kind = ValKind.Bool };

        public ValKind Kind;
        public double NumberValue;
        public bool BoolValue;
        public string StrValue;
        public List<Val> Items;

        public static Val Number(double value) { return new Val { Kind = ValKind.Number, NumberValue = value }; }
        public static Val Bool(bool value) { return value ? True : False; }
        public static Val Str(string value) { return new Val { Kind = ValKind.Str, StrValue = value ?? "" }; }
        public static Val List(IEnumerable<Val> items) { return new Val { Kind = ValKind.List, Items = items.ToList() }; }

        public static implicit operator Val(double value) { return Number(value); }
        public static implicit operator Val(bool value) { return Bool(value); }
        public static implicit operator Val(string value) { return Str(value); }

        public double AsNumber()
        {
            if (Kind == ValKind.Number) return NumberValue;
            if (Kind == ValKind.Bool) return BoolValue ? 1 : 0;
            throw new RuleException("expected a number, got " + Display());
        }

        public string AsString() { return Kind == ValKind.Str ? StrValue : Display(); }

        public List<Val> AsList()
        {
            if (Kind != ValKind.List) throw new RuleException("expected a list, got " + Display());
            return Items;
        }

        public bool Truthy()
        {
            switch (Kind)
            {
                case ValKind.Bool: return BoolValue;
                case ValKind.Number: return NumberValue != 0.0;
                case ValKind.Str: return StrValue.Length > 0;
                default: return Items.Count > 0;
            }
        }

        public string Display()
        {
            switch (Kind)
            {
                // Players read this, so the long tail of a fraction is left out.
                case ValKind.Number: return FormatNumber(Math.Round(NumberValue, Math.Abs(NumberValue) < 1 ? 4 : 2));
                case ValKind.Bool: return BoolValue ? "true" : "false";
                case ValKind.Str: return "\"" + StrValue + "\"";
                default: return "[" + string.Join(", ", Items.Select(i => i.Display()).ToArray()) + "]";
            }
        }

        public bool SameAs(Val other)
        {
            if (Kind != other.Kind) return false;
            switch (Kind)
            {
                case ValKind.Number: return NumberValue == other.NumberValue;
                case ValKind.Bool: return BoolValue == other.BoolValue;
                case ValKind.Str: return StrValue == other.StrValue;
                default:
                    if (Items.Count != other.Items.Count) return false;
                    for (int i = 0; i < Items.Count; i++)
                        if (!Items[i].SameAs(other.Items[i])) return false;
                    return true;
            }
        }

        public static string FormatNumber(double value)
        {
            if (value == 0.0) return "0";
            if (Math.Floor(value) == value && Math.Abs(value) < 1e15)
                return ((long)value).ToString(CultureInfo.InvariantCulture);
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
    }
}
