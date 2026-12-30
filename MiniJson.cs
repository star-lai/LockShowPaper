// SPDX-License-Identifier: MIT
// Copyright (c) 2026 star (LockShowPaper)
// MiniJson.cs —— 极简 JSON 解析/序列化（零第三方依赖，够用即可）
using System;
using System.Collections.Generic;
using System.Text;

namespace Mini
{
    public class JVal
    {
        public string Str;
        public double Num;
        public bool Bool;
        public Dictionary<string, JVal> Obj = new Dictionary<string, JVal>();
        public List<JVal> Arr = new List<JVal>();
        public JVal Child;      // for arrays of arrays
        public bool IsObj { get { return Obj != null && Obj.Count > 0 || Obj != null && Arr == null && Str == null && Num == 0; } }
        public bool IsArr { get { return Arr != null && Arr.Count > 0 || Arr != null && Obj == null && Str == null && Num == 0; } }

        public string GetStr(string key, string def)
        {
            JVal v;
            if (Obj != null && Obj.TryGetValue(key, out v) && v.Str != null) return v.Str;
            return def;
        }
        public int GetInt(string key, int def)
        {
            JVal v;
            if (Obj != null && Obj.TryGetValue(key, out v)) return (int)Math.Round(v.Num);
            return def;
        }
        public bool GetBool(string key, bool def)
        {
            JVal v;
            if (Obj != null && Obj.TryGetValue(key, out v)) return v.Bool;
            return def;
        }
        public JVal GetObj(string key)
        {
            JVal v;
            if (Obj != null && Obj.TryGetValue(key, out v)) return v;
            return null;
        }
    }

    public static class Json
    {
        public static JVal Parse(string s)
        {
            int i = 0;
            JVal v = ParseVal(s, ref i);
            return v;
        }

        static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static JVal ParseVal(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return new JVal();
            char c = s[i];
            if (c == '{') return ParseObj(s, ref i);
            if (c == '[') return ParseArr(s, ref i);
            if (c == '"') return new JVal { Str = ParseStr(s, ref i) };
            if (c == 't') { i += 4; return new JVal { Bool = true }; }
            if (c == 'f') { i += 5; return new JVal { Bool = false }; }
            if (c == 'n') { i += 4; return new JVal { Str = null }; }
            // number
            int st = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '-' || s[i] == '+' ||
                   s[i] == '.' || s[i] == 'e' || s[i] == 'E')) i++;
            double d;
            double.TryParse(s.Substring(st, i - st), out d);
            return new JVal { Num = d };
        }

        static JVal ParseObj(string s, ref int i)
        {
            JVal o = new JVal();
            i++; // {
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; break; }
                if (i < s.Length && s[i] == ',') { i++; continue; }
                string key = ParseStr(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                JVal v = ParseVal(s, ref i);
                o.Obj[key] = v;
            }
            return o;
        }

        static JVal ParseArr(string s, ref int i)
        {
            JVal a = new JVal();
            i++; // [
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; break; }
                if (i < s.Length && s[i] == ',') { i++; continue; }
                JVal v = ParseVal(s, ref i);
                a.Arr.Add(v);
            }
            return a;
        }

        static string ParseStr(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length || s[i] != '"') return "";
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < s.Length && s[i] != '"')
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    i++;
                    switch (s[i])
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case '/': sb.Append('/'); break;
                        case '\\': sb.Append('\\'); break;
                        case '"': sb.Append('"'); break;
                        case 'u':
                            if (i + 4 < s.Length)
                            {
                                sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16));
                                i += 4;
                            }
                            break;
                        default: sb.Append(s[i]); break;
                    }
                    i++;
                }
                else { sb.Append(s[i]); i++; }
            }
            i++; // closing quote
            return sb.ToString();
        }
    }
}
