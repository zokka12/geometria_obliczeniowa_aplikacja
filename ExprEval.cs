using System;
using System.Collections.Generic;
using System.Globalization;

namespace projekt_bdot10k
{
    // Własny kalkulator wyrażeń używanych w stylach QGIS, np.
    //   "szerokoscNawierzchni"*0.9 + 2
    //   if ("szerokoscNawierzchni">9, -5, -"szerokoscNawierzchni"/2-0.5)
    //   CASE WHEN ("szerokosc">=0 and "szerokosc"<=1.49) THEN 1 WHEN ... END
    // Wyrażenie jest parsowane raz (metodą zejść rekurencyjnych) do delegata
    // i zapamiętywane. Wartość brakująca (NULL) zwraca null, a wtedy renderer
    // używa wartości stałej ze stylu (tak jak QGIS).
    public static class ExprEval
    {
        private static readonly Dictionary<string, Func<Feature, object>> cache =
            new Dictionary<string, Func<Feature, object>>();

        public static double? Number(string expr, Feature f)
        {
            object v = Eval(expr, f);
            return v is double d ? d : (double?)null;
        }

        public static object Eval(string expr, Feature f)
        {
            if (!cache.TryGetValue(expr, out Func<Feature, object> fn))
            {
                try { fn = new Parser(expr).ParseAll(); }
                catch { fn = x => null; }          // nieobsługiwane wyrażenie -> NULL
                cache[expr] = fn;
            }
            try { return fn(f); }
            catch { return null; }
        }

        // ------------------------------------------------------------------
        private enum T { Num, Str, QIdent, Ident, Op, LP, RP, Comma, End }

        private class Token
        {
            public T Type; public string Text; public double Value;
        }

        private class Parser
        {
            private readonly List<Token> toks = new List<Token>();
            private int pos;

            public Parser(string s) { Tokenize(s); }

            // ---------- analiza leksykalna ----------
            private void Tokenize(string s)
            {
                int i = 0;
                while (i < s.Length)
                {
                    char c = s[i];
                    if (char.IsWhiteSpace(c)) { i++; continue; }

                    if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
                    {
                        int st = i;
                        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                        toks.Add(new Token { Type = T.Num, Value = double.Parse(s.Substring(st, i - st), CultureInfo.InvariantCulture) });
                    }
                    else if (c == '"')
                    {
                        int st = ++i;
                        while (i < s.Length && s[i] != '"') i++;
                        toks.Add(new Token { Type = T.QIdent, Text = s.Substring(st, i - st) });
                        i++;
                    }
                    else if (c == '\'')
                    {
                        int st = ++i;
                        while (i < s.Length && s[i] != '\'') i++;
                        toks.Add(new Token { Type = T.Str, Text = s.Substring(st, i - st) });
                        i++;
                    }
                    else if (char.IsLetter(c) || c == '_' || c == '$')
                    {
                        int st = i;
                        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '$')) i++;
                        toks.Add(new Token { Type = T.Ident, Text = s.Substring(st, i - st) });
                    }
                    else if (c == '(') { toks.Add(new Token { Type = T.LP }); i++; }
                    else if (c == ')') { toks.Add(new Token { Type = T.RP }); i++; }
                    else if (c == ',') { toks.Add(new Token { Type = T.Comma }); i++; }
                    else
                    {
                        string two = i + 1 < s.Length ? s.Substring(i, 2) : "";
                        if (two == "<=" || two == ">=" || two == "<>" || two == "!=")
                        { toks.Add(new Token { Type = T.Op, Text = two }); i += 2; }
                        else { toks.Add(new Token { Type = T.Op, Text = c.ToString() }); i++; }
                    }
                }
                toks.Add(new Token { Type = T.End });
            }

            private Token Cur { get { return toks[pos]; } }
            private bool IsKw(string kw)
            {
                return Cur.Type == T.Ident && string.Equals(Cur.Text, kw, StringComparison.OrdinalIgnoreCase);
            }
            private bool IsOp(string op) { return Cur.Type == T.Op && Cur.Text == op; }

            public Func<Feature, object> ParseAll()
            {
                var e = Or();
                if (Cur.Type != T.End) throw new FormatException("nadmiarowe znaki");
                return e;
            }

            // ---------- składnia ----------
            private Func<Feature, object> Or()
            {
                var l = And();
                while (IsKw("or"))
                {
                    pos++;
                    var a = l; var b = And();
                    l = f =>
                    {
                        bool? x = ToBool(a(f)), y = ToBool(b(f));
                        if (x == true || y == true) return true;
                        if (x == null || y == null) return null;
                        return false;
                    };
                }
                return l;
            }

            private Func<Feature, object> And()
            {
                var l = Not();
                while (IsKw("and"))
                {
                    pos++;
                    var a = l; var b = Not();
                    l = f =>
                    {
                        bool? x = ToBool(a(f)), y = ToBool(b(f));
                        if (x == false || y == false) return false;
                        if (x == null || y == null) return null;
                        return true;
                    };
                }
                return l;
            }

            private Func<Feature, object> Not()
            {
                if (IsKw("not"))
                {
                    pos++;
                    var a = Not();
                    return f => { bool? x = ToBool(a(f)); return x == null ? null : (object)!x.Value; };
                }
                return Compare();
            }

            private Func<Feature, object> Compare()
            {
                var l = Add();
                if (Cur.Type == T.Op && (Cur.Text == "=" || Cur.Text == "!=" || Cur.Text == "<>" ||
                                         Cur.Text == "<" || Cur.Text == "<=" || Cur.Text == ">" || Cur.Text == ">="))
                {
                    string op = Cur.Text; pos++;
                    var a = l; var b = Add();
                    return f =>
                    {
                        object x = a(f), y = b(f);
                        if (x == null || y == null) return null;
                        int c;
                        if (x is double dx && y is double dy) c = dx.CompareTo(dy);
                        else c = string.Compare(Convert.ToString(x, CultureInfo.InvariantCulture),
                                                Convert.ToString(y, CultureInfo.InvariantCulture),
                                                StringComparison.OrdinalIgnoreCase);
                        switch (op)
                        {
                            case "=": return c == 0;
                            case "!=": case "<>": return c != 0;
                            case "<": return c < 0;
                            case "<=": return c <= 0;
                            case ">": return c > 0;
                            default: return c >= 0;
                        }
                    };
                }
                return l;
            }

            private Func<Feature, object> Add()
            {
                var l = Mul();
                while (IsOp("+") || IsOp("-"))
                {
                    bool plus = Cur.Text == "+"; pos++;
                    var a = l; var b = Mul();
                    l = f =>
                    {
                        object x = a(f), y = b(f);
                        if (x is double dx && y is double dy) return plus ? dx + dy : dx - dy;
                        return null;
                    };
                }
                return l;
            }

            private Func<Feature, object> Mul()
            {
                var l = Unary();
                while (IsOp("*") || IsOp("/") || IsOp("%"))
                {
                    string op = Cur.Text; pos++;
                    var a = l; var b = Unary();
                    l = f =>
                    {
                        object x = a(f), y = b(f);
                        if (!(x is double dx) || !(y is double dy)) return null;
                        if (op == "*") return dx * dy;
                        if (dy == 0) return null;
                        return op == "/" ? dx / dy : dx % dy;
                    };
                }
                return l;
            }

            private Func<Feature, object> Unary()
            {
                if (IsOp("-"))
                {
                    pos++;
                    var a = Unary();
                    return f => a(f) is double d ? -d : (object)null;
                }
                if (IsOp("+")) { pos++; return Unary(); }
                return Primary();
            }

            private Func<Feature, object> Primary()
            {
                Token t = Cur;
                switch (t.Type)
                {
                    case T.Num: pos++; { double v = t.Value; return f => v; }
                    case T.Str: pos++; { string s = t.Text; return f => s; }
                    case T.QIdent: pos++; return Attr(t.Text);
                    case T.LP:
                        {
                            pos++;
                            var e = Or();
                            Expect(T.RP);
                            return e;
                        }
                    case T.Ident:
                        {
                            string name = t.Text; pos++;
                            string low = name.ToLowerInvariant();
                            if (low == "case") return ParseCase();
                            if (low == "null") return f => null;
                            if (low == "true") return f => true;
                            if (low == "false") return f => false;
                            if (Cur.Type == T.LP) return ParseCall(low);
                            return Attr(name);          // atrybut bez cudzysłowu
                        }
                }
                throw new FormatException("nieoczekiwany znak");
            }

            private Func<Feature, object> ParseCall(string name)
            {
                Expect(T.LP);
                var args = new List<Func<Feature, object>>();
                if (Cur.Type != T.RP)
                {
                    args.Add(Or());
                    while (Cur.Type == T.Comma) { pos++; args.Add(Or()); }
                }
                Expect(T.RP);

                if (name == "if" && args.Count == 3)
                    return f => ToBool(args[0](f)) == true ? args[1](f) : args[2](f);
                if (name == "coalesce")
                    return f => { foreach (var a in args) { object v = a(f); if (v != null) return v; } return null; };

                // funkcje geometryczne (argument $geometry jest pomijany: liczymy dla bieżącego obiektu)
                if (name == "area") return f => GeoFunc.Area(f);
                if (name == "bounds_height") return f => f.Box.SpanX;   // zasięg północ-południe
                if (name == "bounds_width") return f => f.Box.SpanY;    // zasięg wschód-zachód
                if (name == "obroc_krzyz") return f => GeoFunc.CrossAngle(f);
                return f => null;
            }

            private Func<Feature, object> ParseCase()
            {
                var whens = new List<KeyValuePair<Func<Feature, object>, Func<Feature, object>>>();
                Func<Feature, object> els = f => null;
                while (IsKw("when"))
                {
                    pos++;
                    var cond = Or();
                    if (!IsKw("then")) throw new FormatException("brak THEN");
                    pos++;
                    var val = Or();
                    whens.Add(new KeyValuePair<Func<Feature, object>, Func<Feature, object>>(cond, val));
                }
                if (IsKw("else")) { pos++; els = Or(); }
                if (!IsKw("end")) throw new FormatException("brak END");
                pos++;
                return f =>
                {
                    foreach (var w in whens)
                        if (ToBool(w.Key(f)) == true) return w.Value(f);
                    return els(f);
                };
            }

            private void Expect(T type)
            {
                if (Cur.Type != type) throw new FormatException("oczekiwano " + type);
                pos++;
            }

            private static Func<Feature, object> Attr(string name)
            {
                return f =>
                {
                    string s;
                    if (!f.Attrs.TryGetValue(name, out s))
                    {
                        s = null;
                        foreach (var kv in f.Attrs)
                            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)) { s = kv.Value; break; }
                    }
                    if (string.IsNullOrEmpty(s)) return null;
                    if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                    return s;
                };
            }

            private static bool? ToBool(object o)
            {
                if (o is bool b) return b;
                if (o is double d) return d != 0;
                return null;
            }
        }
    }

    // Funkcje geometryczne używane w wyrażeniach stylów
    internal static class GeoFunc
    {
        // Pole obiektu: obrysy minus otwory (m2)
        public static double Area(Feature f)
        {
            double total = 0;
            foreach (Part p in f.Parts)
                for (int i = 0; i < p.Rings.Count; i++)
                {
                    double a = RingArea(p.Rings[i]);
                    total += i == 0 ? a : -a;
                }
            return total;
        }

        private static double RingArea(double[] r)
        {
            int n = r.Length / 2;
            if (n < 3) return 0;
            double x0 = r[0], y0 = r[1], s = 0;           // odejmujemy pierwszy punkt: mniejsze błędy numeryczne
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = r[2 * i] - x0, yi = r[2 * i + 1] - y0, xj = r[2 * j] - x0, yj = r[2 * j + 1] - y0;
                s += xj * yi - xi * yj;
            }
            return Math.Abs(s) / 2;
        }

        // Odpowiednik funkcji obroc_krzyz() z wtyczki: obrót krzyża zgodnie z osią budynku.
        // Oś = najdłuższy bok obrysu największej części. Wartość jest dobrana tak, by wyrażenie
        // ze stylu "-obroc_krzyz()+90" dawało azymut tej osi (stopnie od północy, zgodnie z zegarem).
        public static double CrossAngle(Feature f)
        {
            double[] best = null; double bestArea = -1;
            foreach (Part p in f.Parts)
                if (p.Rings.Count > 0)
                {
                    double a = RingArea(p.Rings[0]);
                    if (a > bestArea) { bestArea = a; best = p.Rings[0]; }
                }
            if (best == null) return 0;

            int n = best.Length / 2;
            double longest = -1, az = 0;
            for (int i = 0; i + 1 < n; i++)
            {
                double dx = best[2 * (i + 1)] - best[2 * i];          // X = północ
                double dy = best[2 * (i + 1) + 1] - best[2 * i + 1];  // Y = wschód
                double l = dx * dx + dy * dy;
                if (l > longest) { longest = l; az = Math.Atan2(dy, dx) * 180 / Math.PI; }
            }
            az = az % 180;
            if (az > 90) az -= 180;
            if (az <= -90) az += 180;
            return 90 - az;
        }
    }
}