using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Picmap.Live
{
    /// <summary>
    /// The little JSON the protocol needs, read into dictionaries, lists, doubles, strings, bools and nulls
    /// (Unity's JsonUtility reads no dictionaries, and a trigger's probabilities are one), and written back.
    /// </summary>
    public static class LiveJson
    {
        public static object Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;         // nothing sent yet: nothing, not an error
            int at = 0;
            object v = Value(text, ref at);
            return v;
        }

        static void Space(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static object Value(string s, ref int i)
        {
            Space(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON ends early");
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>();
                i++;
                Space(s, ref i);
                if (s[i] == '}') { i++; return d; }
                while (true)
                {
                    Space(s, ref i);
                    string key = Text(s, ref i);
                    Space(s, ref i);
                    if (s[i] != ':') throw new FormatException("':' expected at " + i);
                    i++;
                    d[key] = Value(s, ref i);
                    Space(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == '}') { i++; return d; }
                    throw new FormatException("',' or '}' expected at " + i);
                }
            }
            if (c == '[')
            {
                var l = new List<object>();
                i++;
                Space(s, ref i);
                if (s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Value(s, ref i));
                    Space(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == ']') { i++; return l; }
                    throw new FormatException("',' or ']' expected at " + i);
                }
            }
            if (c == '"') return Text(s, ref i);
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (s.Length - i >= 5 && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == start) throw new FormatException("unexpected '" + c + "' at " + i);
            return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string Text(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("'\"' expected at " + i);
            i++;
            var b = new StringBuilder();
            while (s[i] != '"')
            {
                char c = s[i++];
                if (c != '\\') { b.Append(c); continue; }
                char e = s[i++];
                switch (e)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u': b.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; break;
                    default: b.Append(e); break;
                }
            }
            i++;
            return b.ToString();
        }

        /// <summary>A value written as JSON (dictionaries, lists, strings, numbers, bools, null).</summary>
        public static string Write(object v)
        {
            var b = new StringBuilder();
            Write(b, v);
            return b.ToString();
        }

        static void Write(StringBuilder b, object v)
        {
            if (v == null) { b.Append("null"); return; }
            if (v is string s)
            {
                b.Append('"');
                foreach (char c in s)
                {
                    if (c == '"' || c == '\\') b.Append('\\').Append(c);
                    else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4"));
                    else b.Append(c);
                }
                b.Append('"');
                return;
            }
            if (v is bool t) { b.Append(t ? "true" : "false"); return; }
            if (v is IDictionary<string, object> d)
            {
                b.Append('{');
                bool first = true;
                foreach (var p in d)
                {
                    if (!first) b.Append(',');
                    first = false;
                    Write(b, p.Key);
                    b.Append(':');
                    Write(b, p.Value);
                }
                b.Append('}');
                return;
            }
            if (v is System.Collections.IEnumerable l)
            {
                b.Append('[');
                bool first = true;
                foreach (object o in l)
                {
                    if (!first) b.Append(',');
                    first = false;
                    Write(b, o);
                }
                b.Append(']');
                return;
            }
            b.Append(Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
        }

        // reading a parsed message's fields
        public static string Str(this Dictionary<string, object> d, string key, string or = "")
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : or;
        }

        public static double Num(this Dictionary<string, object> d, string key, double or = 0)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is double x ? x : or;
        }

        public static bool Bool(this Dictionary<string, object> d, string key, bool or = false)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is bool x ? x : or;
        }

        public static List<object> List(this Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as List<object> : null;
        }

        public static Dictionary<string, object> Obj(this Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }
    }
}
