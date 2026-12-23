using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Rulix
{
    /// <summary>
    /// Minimal JSON reader for rules, the node list and the live link. Produces Dictionary<string, object>,
    /// List<object>, string, double, bool and null.
    /// </summary>
    public static class MiniJson
    {
        public static object Parse(string json)
        {
            var parser = new Parser(json ?? "");
            return parser.ParseDocument();
        }

        public static Dictionary<string, object> AsObject(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static List<object> AsArray(object value)
        {
            return value as List<object>;
        }

        public static object Field(Dictionary<string, object> obj, string key)
        {
            if (obj == null) return null;
            object value;
            return obj.TryGetValue(key, out value) ? value : null;
        }

        public static string Str(object value, string fallback = "")
        {
            return value as string ?? fallback;
        }

        public static double Num(object value, double fallback = 0.0)
        {
            if (value is double) return (double)value;
            if (value is bool) return ((bool)value) ? 1.0 : 0.0;
            return fallback;
        }

        public static bool Bool(object value, bool fallback = false)
        {
            if (value is bool) return (bool)value;
            if (value is double) return (double)value != 0.0;
            return fallback;
        }

        private sealed class Parser
        {
            private readonly string _text;
            private int _pos;

            public Parser(string text)
            {
                _text = text;
            }

            public object ParseDocument()
            {
                SkipWhitespace();
                var value = ParseValue();
                SkipWhitespace();
                if (_pos < _text.Length)
                    throw Error("trailing characters after JSON value");
                return value;
            }

            private object ParseValue()
            {
                SkipWhitespace();
                if (_pos >= _text.Length) throw Error("unexpected end of JSON");
                char c = _text[_pos];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                if (MatchLiteral("true")) return true;
                if (MatchLiteral("false")) return false;
                if (MatchLiteral("null")) return null;
                throw Error("unexpected character '" + c + "'");
            }

            private bool MatchLiteral(string literal)
            {
                if (_pos + literal.Length > _text.Length) return false;
                if (string.CompareOrdinal(_text, _pos, literal, 0, literal.Length) != 0) return false;
                _pos += literal.Length;
                return true;
            }

            private Dictionary<string, object> ParseObject()
            {
                var result = new Dictionary<string, object>();
                _pos++;
                SkipWhitespace();
                if (TryConsume('}')) return result;
                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _text.Length || _text[_pos] != '"')
                        throw Error("expected object key");
                    var key = ParseString();
                    SkipWhitespace();
                    if (!TryConsume(':')) throw Error("expected ':' after object key");
                    var value = ParseValue();
                    result[key] = value;
                    SkipWhitespace();
                    if (TryConsume('}')) break;
                    if (!TryConsume(',')) throw Error("expected ',' or '}' in object");
                }
                return result;
            }

            private List<object> ParseArray()
            {
                var result = new List<object>();
                _pos++;
                SkipWhitespace();
                if (TryConsume(']')) return result;
                while (true)
                {
                    result.Add(ParseValue());
                    SkipWhitespace();
                    if (TryConsume(']')) break;
                    if (!TryConsume(',')) throw Error("expected ',' or ']' in array");
                }
                return result;
            }

            private string ParseString()
            {
                _pos++;
                var sb = new StringBuilder();
                while (_pos < _text.Length)
                {
                    char c = _text[_pos++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }
                    if (_pos >= _text.Length) throw Error("unterminated string escape");
                    char esc = _text[_pos++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_pos + 4 > _text.Length) throw Error("short unicode escape");
                            var hex = _text.Substring(_pos, 4);
                            _pos += 4;
                            int code;
                            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                throw Error("invalid unicode escape");
                            sb.Append((char)code);
                            break;
                        default:
                            throw Error("unknown escape '\\" + esc + "'");
                    }
                }
                throw Error("unterminated string");
            }

            private double ParseNumber()
            {
                int start = _pos;
                if (_pos < _text.Length && _text[_pos] == '-') _pos++;
                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if ((c >= '0' && c <= '9') || c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-')
                        _pos++;
                    else
                        break;
                }
                var text = _text.Substring(start, _pos - start);
                double value;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                    throw Error("invalid number '" + text + "'");
                return value;
            }

            private bool TryConsume(char c)
            {
                if (_pos < _text.Length && _text[_pos] == c)
                {
                    _pos++;
                    return true;
                }
                return false;
            }

            private void SkipWhitespace()
            {
                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _pos++;
                    else break;
                }
            }

            private FormatException Error(string message)
            {
                return new FormatException(message + " at offset " + _pos);
            }
        }
    }
}
