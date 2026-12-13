using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Picmap
{
    /// <summary>
    /// A JSON text read into objects that keep it as it was written - the order of an object's keys, a number's own
    /// digits - and written back, so that a dataset.json can lose an entry of its maps or values and keep everything
    /// else (keys the viewer does not read included). An object is a JsonObject, an array a List&lt;object&gt;, a
    /// string a string, a number, true, false or null a JsonRaw (its text).
    /// </summary>
    static class PicmapJson
    {
        public sealed class JsonObject
        {
            public readonly List<KeyValuePair<string, object>> items = new List<KeyValuePair<string, object>>();

            public object this[string key]
            {
                get { int i = Find(key); return i >= 0 ? items[i].Value : null; }
                set { int i = Find(key); if (i >= 0) items[i] = new KeyValuePair<string, object>(key, value); else items.Add(new KeyValuePair<string, object>(key, value)); }
            }

            public bool Has(string key) { return Find(key) >= 0; }

            int Find(string key) { for (int i = 0; i < items.Count; i++) if (items[i].Key == key) return i; return -1; }

            /// <summary>The string at `key`, else null.</summary>
            public string Text(string key) { return this[key] as string; }
        }

        public sealed class JsonRaw
        {
            public readonly string text;
            public JsonRaw(string text) { this.text = text; }
            public static JsonRaw Number(long n) { return new JsonRaw(n.ToString(CultureInfo.InvariantCulture)); }
        }

        public static object Parse(string s)
        {
            int at = 0;
            object v = Value(s, ref at);
            Space(s, ref at);
            if (at != s.Length) throw new FormatException("text after the JSON value at " + at);
            return v;
        }

        static void Space(string s, ref int at) { while (at < s.Length && char.IsWhiteSpace(s[at])) at++; }

        static object Value(string s, ref int at)
        {
            Space(s, ref at);
            if (at >= s.Length) throw new FormatException("the JSON text ends too soon");
            char c = s[at];
            if (c == '{')
            {
                var o = new JsonObject();
                at++;
                Space(s, ref at);
                if (at < s.Length && s[at] == '}') { at++; return o; }
                while (true)
                {
                    Space(s, ref at);
                    string key = String(s, ref at);
                    Space(s, ref at);
                    Expect(s, ref at, ':');
                    o.items.Add(new KeyValuePair<string, object>(key, Value(s, ref at)));
                    Space(s, ref at);
                    if (at < s.Length && s[at] == ',') { at++; continue; }
                    Expect(s, ref at, '}');
                    return o;
                }
            }
            if (c == '[')
            {
                var a = new List<object>();
                at++;
                Space(s, ref at);
                if (at < s.Length && s[at] == ']') { at++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref at));
                    Space(s, ref at);
                    if (at < s.Length && s[at] == ',') { at++; continue; }
                    Expect(s, ref at, ']');
                    return a;
                }
            }
            if (c == '"') return String(s, ref at);
            int start = at;
            while (at < s.Length && (char.IsLetterOrDigit(s[at]) || s[at] == '-' || s[at] == '+' || s[at] == '.')) at++;
            if (at == start) throw new FormatException("an unexpected '" + c + "' at " + at);
            return new JsonRaw(s.Substring(start, at - start));
        }

        static void Expect(string s, ref int at, char c)
        {
            if (at >= s.Length || s[at] != c) throw new FormatException("'" + c + "' expected at " + at);
            at++;
        }

        static string String(string s, ref int at)
        {
            Expect(s, ref at, '"');
            var b = new StringBuilder();
            while (true)
            {
                if (at >= s.Length) throw new FormatException("a string not closed");
                char c = s[at++];
                if (c == '"') return b.ToString();
                if (c != '\\') { b.Append(c); continue; }
                if (at >= s.Length) throw new FormatException("a string not closed");
                char e = s[at++];
                switch (e)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        if (at + 4 > s.Length) throw new FormatException("a \\u escape cut short");
                        b.Append((char)int.Parse(s.Substring(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        at += 4;
                        break;
                    default: b.Append(e); break;          // \" \\ \/
                }
            }
        }

        /// <summary>The value as JSON text, one item a line, indented by one space a level.</summary>
        public static string Write(object v)
        {
            var b = new StringBuilder();
            Write(b, v, 0);
            return b.ToString();
        }

        static void Write(StringBuilder b, object v, int depth)
        {
            if (v == null) { b.Append("null"); return; }
            if (v is JsonRaw raw) { b.Append(raw.text); return; }
            if (v is string str) { Quote(b, str); return; }
            if (v is JsonObject o)
            {
                if (o.items.Count == 0) { b.Append("{}"); return; }
                b.Append("{\n");
                for (int i = 0; i < o.items.Count; i++)
                {
                    b.Append(' ', depth + 1);
                    Quote(b, o.items[i].Key);
                    b.Append(": ");
                    Write(b, o.items[i].Value, depth + 1);
                    b.Append(i + 1 < o.items.Count ? ",\n" : "\n");
                }
                b.Append(' ', depth).Append('}');
                return;
            }
            if (v is List<object> a)
            {
                if (a.Count == 0) { b.Append("[]"); return; }
                b.Append("[\n");
                for (int i = 0; i < a.Count; i++)
                {
                    b.Append(' ', depth + 1);
                    Write(b, a[i], depth + 1);
                    b.Append(i + 1 < a.Count ? ",\n" : "\n");
                }
                b.Append(' ', depth).Append(']');
                return;
            }
            throw new ArgumentException("not a JSON value: " + v.GetType().Name);
        }

        static void Quote(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else b.Append(c);
                        break;
                }
            }
            b.Append('"');
        }
    }
}
