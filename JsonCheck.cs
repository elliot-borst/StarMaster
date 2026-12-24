using System;

namespace StarMaster {
    // v171: a strict JSON syntax check (no values kept) for the Screen Designer's saved layouts
    public static class JsonCheck {
        public static bool IsObject(string s) {
            if (s == null) return false; int i = 0; Ws(s, ref i);
            if (i >= s.Length || s[i] != '{') return false;
            if (!Value(s, ref i, 0)) return false; Ws(s, ref i); return i == s.Length;
        }
        static void Ws(string s, ref int i) { while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++; }
        static bool Value(string s, ref int i, int depth) {
            if (depth > 64) return false; Ws(s, ref i); if (i >= s.Length) return false;
            char ch = s[i];
            if (ch == '{' || ch == '[') {
                char end = ch == '{' ? '}' : ']'; i++; Ws(s, ref i);
                if (i < s.Length && s[i] == end) { i++; return true; }
                while (true) {
                    if (ch == '{') { Ws(s, ref i); if (!Str(s, ref i)) return false; Ws(s, ref i); if (i >= s.Length || s[i] != ':') return false; i++; }
                    if (!Value(s, ref i, depth + 1)) return false; Ws(s, ref i);
                    if (i >= s.Length) return false;
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == end) { i++; return true; }
                    return false;
                }
            }
            if (ch == '"') return Str(s, ref i);
            foreach (string w in new[] { "true", "false", "null" }) if (string.CompareOrdinal(s, i, w, 0, w.Length) == 0) { i += w.Length; return true; }
            return Num(s, ref i);
        }
        static bool Str(string s, ref int i) {
            if (i >= s.Length || s[i] != '"') return false; i++;
            while (i < s.Length) {
                char ch = s[i++];
                if (ch == '"') return true;
                if (ch < ' ') return false;
                if (ch == '\\') {
                    if (i >= s.Length) return false; char e = s[i++];
                    if (e == 'u') { if (i + 4 > s.Length) return false; for (int k = 0; k < 4; k++) if (Uri.IsHexDigit(s[i + k]) == false) return false; i += 4; }
                    else if ("\"\\/bfnrt".IndexOf(e) < 0) return false;
                }
            }
            return false;
        }
        static bool Digit(char c) { return c >= '0' && c <= '9'; }   // char.IsDigit takes other scripts' digits too
        static bool Num(string s, ref int i) {
            int st = i; if (i < s.Length && s[i] == '-') i++;
            int d = i; while (i < s.Length && Digit(s[i])) i++; if (i == d) return false;
            if (s[d] == '0' && i - d > 1) return false;
            if (i < s.Length && s[i] == '.') { i++; int f = i; while (i < s.Length && Digit(s[i])) i++; if (i == f) return false; }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E')) { i++; if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++; int x = i; while (i < s.Length && Digit(s[i])) i++; if (i == x) return false; }
            return i > st;
        }
    }
}
