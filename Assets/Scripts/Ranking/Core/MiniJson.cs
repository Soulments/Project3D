using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

/// <summary>
/// 응답 해석용 최소 JSON 파서와 문자열 이스케이프 — 외부 패키지 없이 UnityEngine 비의존으로 유지하려고 직접 작성
/// (JsonUtility는 UnityEngine 의존이고 최상위 배열·null 구분이 불편하며, System.Text.Json/Newtonsoft는 이 프로젝트에 없다)
/// 파싱 결과: 객체 = Dictionary&lt;string, object&gt;, 배열 = List&lt;object&gt;, 문자열 = string, 숫자 = double, 불리언 = bool, null = null
/// 서버가 보낸 신뢰할 수 없는 입력이므로 깊이를 제한하고, 문법이 틀리면 FormatException을 던진다
/// </summary>
public static class MiniJson
{
    private const int MaxDepth = 32;

    public static object Parse(string json)
    {
        if (json == null) throw new FormatException("JSON이 null입니다.");
        var parser = new Parser(json);
        object value = parser.ParseValue(0);
        parser.SkipWhitespace();
        if (!parser.AtEnd) throw new FormatException("JSON 끝에 불필요한 문자가 있습니다.");
        return value;
    }

    /// <summary>JSON 문자열 리터럴(따옴표 포함)로 만든다</summary>
    public static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    // ── 타입 확인 접근자: 키가 없거나 타입이 다르면 FormatException ──────────────

    public static string GetString(IDictionary<string, object> obj, string key)
    {
        if (obj.TryGetValue(key, out object v) && v is string s) return s;
        throw new FormatException($"문자열 필드 '{key}'가 없거나 타입이 다릅니다.");
    }

    public static bool GetBool(IDictionary<string, object> obj, string key)
    {
        if (obj.TryGetValue(key, out object v) && v is bool b) return b;
        throw new FormatException($"불리언 필드 '{key}'가 없거나 타입이 다릅니다.");
    }

    public static double GetDouble(IDictionary<string, object> obj, string key)
    {
        if (obj.TryGetValue(key, out object v) && v is double d) return d;
        throw new FormatException($"숫자 필드 '{key}'가 없거나 타입이 다릅니다.");
    }

    public static int GetInt(IDictionary<string, object> obj, string key)
        => ToInt(GetDouble(obj, key), key);

    /// <summary>값이 null이거나 키가 없으면 null, 숫자면 정수로 — 그 외 타입은 FormatException</summary>
    public static int? GetNullableInt(IDictionary<string, object> obj, string key)
    {
        if (!obj.TryGetValue(key, out object v) || v == null) return null;
        if (v is double d) return ToInt(d, key);
        throw new FormatException($"정수 필드 '{key}'의 타입이 다릅니다.");
    }

    public static Dictionary<string, object> AsObject(object value, string what)
        => value as Dictionary<string, object> ?? throw new FormatException($"{what}가 JSON 객체가 아닙니다.");

    public static List<object> GetArray(IDictionary<string, object> obj, string key)
    {
        if (obj.TryGetValue(key, out object v) && v is List<object> list) return list;
        throw new FormatException($"배열 필드 '{key}'가 없거나 타입이 다릅니다.");
    }

    private static int ToInt(double d, string key)
    {
        if (d != Math.Floor(d) || d < int.MinValue || d > int.MaxValue)
            throw new FormatException($"필드 '{key}'가 정수가 아니거나 범위를 벗어났습니다.");
        return (int)d;
    }

    private sealed class Parser
    {
        private readonly string _s;
        private int _i;

        public Parser(string s) { _s = s; }

        public bool AtEnd => _i >= _s.Length;

        public void SkipWhitespace()
        {
            while (_i < _s.Length && (_s[_i] == ' ' || _s[_i] == '\t' || _s[_i] == '\n' || _s[_i] == '\r')) _i++;
        }

        public object ParseValue(int depth)
        {
            if (depth > MaxDepth) throw new FormatException("JSON 중첩이 너무 깊습니다.");
            SkipWhitespace();
            if (AtEnd) throw new FormatException("JSON이 예상보다 일찍 끝났습니다.");

            char c = _s[_i];
            switch (c)
            {
                case '{': return ParseObject(depth);
                case '[': return ParseArray(depth);
                case '"': return ParseString();
                case 't': ExpectWord("true"); return true;
                case 'f': ExpectWord("false"); return false;
                case 'n': ExpectWord("null"); return null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                    throw new FormatException($"위치 {_i}에 예상하지 못한 문자 '{c}'가 있습니다.");
            }
        }

        private Dictionary<string, object> ParseObject(int depth)
        {
            var result = new Dictionary<string, object>();
            _i++; // '{'
            SkipWhitespace();
            if (Peek('}')) { _i++; return result; }

            while (true)
            {
                SkipWhitespace();
                if (!Peek('"')) throw new FormatException($"위치 {_i}: 객체 키는 문자열이어야 합니다.");
                string key = ParseString();
                SkipWhitespace();
                if (!Peek(':')) throw new FormatException($"위치 {_i}: ':'가 필요합니다.");
                _i++;
                result[key] = ParseValue(depth + 1);
                SkipWhitespace();
                if (Peek(',')) { _i++; continue; }
                if (Peek('}')) { _i++; return result; }
                throw new FormatException($"위치 {_i}: ',' 또는 '}}'가 필요합니다.");
            }
        }

        private List<object> ParseArray(int depth)
        {
            var result = new List<object>();
            _i++; // '['
            SkipWhitespace();
            if (Peek(']')) { _i++; return result; }

            while (true)
            {
                result.Add(ParseValue(depth + 1));
                SkipWhitespace();
                if (Peek(',')) { _i++; continue; }
                if (Peek(']')) { _i++; return result; }
                throw new FormatException($"위치 {_i}: ',' 또는 ']'가 필요합니다.");
            }
        }

        private string ParseString()
        {
            _i++; // 여는 따옴표
            var sb = new StringBuilder();
            while (true)
            {
                if (AtEnd) throw new FormatException("문자열이 닫히지 않았습니다.");
                char c = _s[_i++];
                if (c == '"') return sb.ToString();
                if (c < 0x20) throw new FormatException("문자열 안에 이스케이프되지 않은 제어 문자가 있습니다.");
                if (c != '\\') { sb.Append(c); continue; }

                if (AtEnd) throw new FormatException("이스케이프가 끝나지 않았습니다.");
                char e = _s[_i++];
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
                        if (_i + 4 > _s.Length) throw new FormatException("\\u 이스케이프가 짧습니다.");
                        if (!int.TryParse(_s.Substring(_i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code))
                            throw new FormatException("\\u 이스케이프가 올바르지 않습니다.");
                        sb.Append((char)code);
                        _i += 4;
                        break;
                    default: throw new FormatException($"알 수 없는 이스케이프 '\\{e}'입니다.");
                }
            }
        }

        private double ParseNumber()
        {
            int start = _i;
            if (Peek('-')) _i++;
            int digitsStart = _i;
            while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
            if (_i == digitsStart) throw new FormatException($"위치 {start}: 숫자가 올바르지 않습니다.");
            // JSON은 선행 0을 허용하지 않는다 (0 단독은 허용)
            if (_s[digitsStart] == '0' && _i - digitsStart > 1) throw new FormatException($"위치 {start}: 숫자에 선행 0이 있습니다.");

            if (Peek('.'))
            {
                _i++;
                int fracStart = _i;
                while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                if (_i == fracStart) throw new FormatException($"위치 {start}: 소수부가 비어 있습니다.");
            }
            if (Peek('e') || Peek('E'))
            {
                _i++;
                if (Peek('+') || Peek('-')) _i++;
                int expStart = _i;
                while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                if (_i == expStart) throw new FormatException($"위치 {start}: 지수부가 비어 있습니다.");
            }

            string text = _s.Substring(start, _i - start);
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || double.IsInfinity(value))
                throw new FormatException($"위치 {start}: 숫자를 해석할 수 없습니다.");
            return value;
        }

        private void ExpectWord(string word)
        {
            if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0)
                throw new FormatException($"위치 {_i}: '{word}'가 필요합니다.");
            _i += word.Length;
        }

        private bool Peek(char c) => _i < _s.Length && _s[_i] == c;
    }
}
