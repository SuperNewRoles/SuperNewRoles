using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SuperNewRoles.AiAssist.MiniJson;

// ゲームの中には System.Text.Json 8 が無い（6 しかなく、MOD は 8 を参照してビルドされる）ので、
// AIアシストで使うぶんだけの小さな JSON を自前で持つ。使い方は System.Text.Json.Nodes に合わせてある。

public abstract class JsonNode
{
    public virtual JsonNode this[string key]
    {
        get => throw new InvalidOperationException("オブジェクトではありません");
        set => throw new InvalidOperationException("オブジェクトではありません");
    }

    public virtual JsonNode this[int index]
    {
        get => throw new InvalidOperationException("配列ではありません");
        set => throw new InvalidOperationException("配列ではありません");
    }

    public T GetValue<T>()
    {
        if (this is JsonValue v && v.TryGetValue(out T result)) return result;
        throw new InvalidOperationException($"{typeof(T).Name} として読めません");
    }

    public string ToJsonString()
    {
        var sb = new StringBuilder();
        Write(sb);
        return sb.ToString();
    }

    internal abstract void Write(StringBuilder sb);

    public override string ToString() => ToJsonString();

    public static JsonNode Parse(string json)
    {
        var p = new Parser(json);
        p.SkipSpace();
        var node = p.ReadValue();
        p.SkipSpace();
        if (!p.End) throw new FormatException("JSON の後ろに余計な文字があります");
        return node;
    }

    public static implicit operator JsonNode(string v) => v == null ? null : new JsonValue(v);
    public static implicit operator JsonNode(bool v) => new JsonValue(v);
    public static implicit operator JsonNode(int v) => new JsonValue((long)v);
    public static implicit operator JsonNode(long v) => new JsonValue(v);
    public static implicit operator JsonNode(byte v) => new JsonValue((long)v);
    public static implicit operator JsonNode(float v) => new JsonValue((double)v);
    public static implicit operator JsonNode(double v) => new JsonValue(v);

    internal static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    internal static void WriteNode(StringBuilder sb, JsonNode node)
    {
        if (node == null) sb.Append("null");
        else node.Write(sb);
    }

    private sealed class Parser
    {
        private readonly string s;
        private int i;
        public Parser(string text) { s = text ?? ""; }
        public bool End => i >= s.Length;

        public void SkipSpace()
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        public JsonNode ReadValue()
        {
            if (End) throw new FormatException("JSON が途中で終わっています");
            char c = s[i];
            if (c == '{') return ReadObject();
            if (c == '[') return ReadArray();
            if (c == '"') return new JsonValue(ReadString());
            if (Match("true")) return new JsonValue(true);
            if (Match("false")) return new JsonValue(false);
            if (Match("null")) return null;
            return ReadNumber();
        }

        private bool Match(string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) return false;
            i += word.Length;
            return true;
        }

        private JsonObject ReadObject()
        {
            var obj = new JsonObject();
            i++; // {
            SkipSpace();
            if (!End && s[i] == '}') { i++; return obj; }
            while (true)
            {
                SkipSpace();
                if (End || s[i] != '"') throw new FormatException("キーがありません");
                string key = ReadString();
                SkipSpace();
                if (End || s[i] != ':') throw new FormatException(": がありません");
                i++;
                SkipSpace();
                obj[key] = ReadValue();
                SkipSpace();
                if (End) throw new FormatException("} がありません");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return obj; }
                throw new FormatException(", か } がありません");
            }
        }

        private JsonArray ReadArray()
        {
            var arr = new JsonArray();
            i++; // [
            SkipSpace();
            if (!End && s[i] == ']') { i++; return arr; }
            while (true)
            {
                SkipSpace();
                arr.Add(ReadValue());
                SkipSpace();
                if (End) throw new FormatException("] がありません");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return arr; }
                throw new FormatException(", か ] がありません");
            }
        }

        private string ReadString()
        {
            i++; // "
            var sb = new StringBuilder();
            while (true)
            {
                if (End) throw new FormatException("文字列が閉じていません");
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (End) throw new FormatException("文字列が閉じていません");
                char e = s[i++];
                switch (e)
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
                        if (i + 4 > s.Length) throw new FormatException("\\u が途中で終わっています");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: throw new FormatException("知らないエスケープです");
                }
            }
        }

        private JsonNode ReadNumber()
        {
            int start = i;
            if (i < s.Length && (s[i] == '-' || s[i] == '+')) i++;
            bool isFloat = false;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsDigit(c)) { i++; continue; }
                if (c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-') { isFloat = true; i++; continue; }
                break;
            }
            string text = s.Substring(start, i - start);
            if (text.Length == 0) throw new FormatException("読めない値があります");
            if (!isFloat && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return new JsonValue(l);
            return new JsonValue(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture));
        }
    }
}

public sealed class JsonValue : JsonNode
{
    // string / bool / long / double のどれか
    private readonly object value;

    internal JsonValue(object v) { value = v; }

    public bool TryGetValue<T>(out T result)
    {
        result = default;
        Type t = typeof(T);
        object v = value;
        try
        {
            if (t == typeof(string))
            {
                if (v is string str) { result = (T)(object)str; return true; }
                return false;
            }
            if (t == typeof(bool))
            {
                if (v is bool b) { result = (T)(object)b; return true; }
                return false;
            }
            if (v is not long && v is not double) return false;
            double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            if (t == typeof(double)) { result = (T)(object)d; return true; }
            if (t == typeof(float)) { result = (T)(object)(float)d; return true; }
            // 整数として読むときは、小数部分があれば読めないことにする（System.Text.Json と同じ）
            if (Math.Floor(d) != d) return false;
            if (t == typeof(int)) { result = (T)(object)checked((int)d); return true; }
            if (t == typeof(long)) { result = (T)(object)checked((long)d); return true; }
            if (t == typeof(byte)) { result = (T)(object)checked((byte)d); return true; }
        }
        catch (OverflowException) { }
        return false;
    }

    internal override void Write(StringBuilder sb)
    {
        switch (value)
        {
            case string s: WriteString(sb, s); break;
            case bool b: sb.Append(b ? "true" : "false"); break;
            case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); break;
            case double d:
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                break;
            default: sb.Append("null"); break;
        }
    }

    // 文字列はそのまま（引用符なし）、ほかは JSON の書き方で返す（System.Text.Json と同じ）
    public override string ToString() => value is string s ? s : ToJsonString();
}

public sealed class JsonObject : JsonNode, IEnumerable<KeyValuePair<string, JsonNode>>
{
    private readonly List<KeyValuePair<string, JsonNode>> items = new();

    public int Count => items.Count;

    public override JsonNode this[string key]
    {
        get
        {
            foreach (var kv in items) if (kv.Key == key) return kv.Value;
            return null;
        }
        set
        {
            for (int n = 0; n < items.Count; n++)
            {
                if (items[n].Key == key) { items[n] = new(key, value); return; }
            }
            items.Add(new(key, value));
        }
    }

    public IEnumerator<KeyValuePair<string, JsonNode>> GetEnumerator() => items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal override void Write(StringBuilder sb)
    {
        sb.Append('{');
        for (int n = 0; n < items.Count; n++)
        {
            if (n > 0) sb.Append(',');
            WriteString(sb, items[n].Key);
            sb.Append(':');
            WriteNode(sb, items[n].Value);
        }
        sb.Append('}');
    }
}

public sealed class JsonArray : JsonNode, IEnumerable<JsonNode>
{
    private readonly List<JsonNode> items = new();

    public JsonArray() { }
    public JsonArray(params JsonNode[] values) { if (values != null) items.AddRange(values); }

    public int Count => items.Count;
    public void Add(JsonNode node) => items.Add(node);

    public override JsonNode this[int index]
    {
        get => items[index];
        set => items[index] = value;
    }

    public IEnumerator<JsonNode> GetEnumerator() => items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal override void Write(StringBuilder sb)
    {
        sb.Append('[');
        for (int n = 0; n < items.Count; n++)
        {
            if (n > 0) sb.Append(',');
            WriteNode(sb, items[n]);
        }
        sb.Append(']');
    }
}
