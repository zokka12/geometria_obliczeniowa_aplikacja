using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace projekt_bdot10k
{
    // Filtr warstwy stylu, np. polozenie = "na powierzchni gruntu"
    public class StyleFilter
    {
        public string Attr { get; set; }
        public List<string> In { get; set; } = new List<string>();
    }

    // Jedna warstwa symbolu (np. linia, wypełnienie, znak punktowy).
    // Właściwości są wczytywane z JSON-a, a pola (Pen, Brush...) to dane robocze rysowania.
    public class SymLayer : IDisposable
    {
        public string Class { get; set; }
        public int Pass { get; set; }
        public Dictionary<string, string> Props { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Dd { get; set; }     // wyrażenia z atrybutów (outlineWidth, offset, size...)
        public string Svg { get; set; }                         // symbol SVG (etap 3)
        public List<SymLayer> Sub { get; set; }                 // zagnieżdżony symbol (etap 3)

        // --- dane robocze (pola, więc JSON je pomija) ---
        public Pen PenObj;
        public Brush BrushObj;
        public Font FontObj;
        public float SizePx;
        private int stamp = -1;
        private double curScale;
        private readonly Dictionary<int, Pen> penCache = new Dictionary<int, Pen>();

        public string P(string key, string def)
        {
            return Props.TryGetValue(key, out string v) && v != null ? v : def;
        }

        public double Num(string key)
        {
            return double.TryParse(P(key, "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
        }

        // Przelicza rozmiary z jednostek stylu na piksele dla aktualnej skali.
        // Wywoływane raz na jedno rysowanie mapy (stamp), potem pióra i pędzle są gotowe.
        public void Prepare(double scale, int paintStamp)
        {
            if (stamp == paintStamp) return;
            stamp = paintStamp;
            curScale = scale;
            ReleaseResources();

            switch (Class)
            {
                case "SimpleLine":
                    PenObj = BuildLinePen(StyleManager.ToPx(Num("line_width"), P("line_width_unit", "MM"), scale));
                    break;
                case "SimpleFill": PrepareFill(scale); break;
                case "SimpleMarker": PrepareMarker(scale); break;
                case "SvgMarker":
                    SizePx = Math.Max(StyleManager.ToPx(Num("size"), P("size_unit", "MM"), scale), 2f);
                    break;
                case "FontMarker": PrepareFontMarker(scale); break;
            }
        }

        private void ReleaseResources()
        {
            PenObj?.Dispose(); PenObj = null;
            BrushObj?.Dispose(); BrushObj = null;
            FontObj?.Dispose(); FontObj = null;
            foreach (Pen p in penCache.Values) p.Dispose();
            penCache.Clear();
            SizePx = 0;
        }

        public void Dispose()
        {
            ReleaseResources();
            if (Sub != null) foreach (SymLayer s in Sub) s.Dispose();
        }

        // ---------- linie ----------
        // Pióro dla zadanej grubości w pikselach (grubość stała albo z wyrażenia).
        private Pen BuildLinePen(float widthPx)
        {
            if (P("line_style", "solid") == "no") return null;
            Color? c = StyleManager.ParseColor(P("line_color", null));
            if (c == null) return null;

            float pw = Math.Max(widthPx, 1f);                 // minimum: linia włosowa 1 px
            var pen = new Pen(c.Value, pw);

            switch (P("capstyle", "flat"))
            {
                case "round": pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; break;
                case "square": pen.StartCap = LineCap.Square; pen.EndCap = LineCap.Square; break;
                default: pen.StartCap = LineCap.Flat; pen.EndCap = LineCap.Flat; break;
            }
            switch (P("joinstyle", "round"))
            {
                case "bevel": pen.LineJoin = LineJoin.Bevel; break;
                case "miter": pen.LineJoin = LineJoin.Miter; break;
                default: pen.LineJoin = LineJoin.Round; break;
            }

            // Kreskowanie. GDI+ podaje długości kresek jako wielokrotności grubości pióra,
            // dlatego dzielimy przez pw.
            if (P("use_custom_dash", "0") == "1" && P("customdash", null) != null)
            {
                var arr = new List<float>();
                foreach (string part in P("customdash", "").Split(';'))
                    if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                        arr.Add(Math.Max(StyleManager.ToPx(v, P("customdash_unit", "MM"), curScale) / pw, 0.05f));
                if (arr.Count == 1) arr.Add(arr[0]);
                if (arr.Count % 2 == 1) arr.RemoveAt(arr.Count - 1);
                if (arr.Count >= 2) { pen.DashStyle = DashStyle.Custom; pen.DashPattern = arr.ToArray(); }
            }
            else if (P("line_style", "solid") == "dash") pen.DashStyle = DashStyle.Dash;
            else if (P("line_style", "solid") == "dot") pen.DashStyle = DashStyle.Dot;

            return pen;
        }

        // Pióro dla konkretnego obiektu: jeśli styl ma wyrażenie na grubość
        // (np. "szerokoscNawierzchni"*0.9+2), liczymy je z atrybutów obiektu.
        // Pióra o tej samej grubości są współdzielone (cache), więc nie powstają dla każdego obiektu.
        public Pen GetLinePen(Feature f)
        {
            if (Dd == null || !Dd.TryGetValue("outlineWidth", out string expr)) return PenObj;
            double? v = ExprEval.Number(expr, f);
            if (v == null) return PenObj;                   // brak atrybutu: wartość stała ze stylu

            float w = StyleManager.ToPx(v.Value, P("line_width_unit", "MM"), curScale);
            int key = (int)Math.Round(Math.Max(w, 1f) * 4);
            if (!penCache.TryGetValue(key, out Pen pen))
            {
                pen = BuildLinePen(w);
                if (pen != null) penCache[key] = pen;
            }
            return pen;
        }

        // Przesunięcie równoległe linii w pikselach (stałe lub z wyrażenia)
        public float GetOffsetPx(Feature f)
        {
            double v = Num("offset");
            if (Dd != null && Dd.TryGetValue("offset", out string expr))
            {
                double? r = ExprEval.Number(expr, f);
                if (r != null) v = r.Value;
            }
            if (v == 0) return 0;
            return StyleManager.ToPx(v, P("offset_unit", "MM"), curScale);
        }

        // ---------- wypełnienia ----------
        private void PrepareFill(double scale)
        {
            Color? fc = StyleManager.ParseColor(P("color", null));
            if (P("style", "solid") == "solid" && fc != null) BrushObj = new SolidBrush(fc.Value);

            if (P("outline_style", "solid") != "no")
            {
                Color? oc = StyleManager.ParseColor(P("outline_color", null));
                if (oc != null)
                {
                    float ow = StyleManager.ToPx(Num("outline_width"), P("outline_width_unit", "MM"), scale);
                    PenObj = new Pen(oc.Value, Math.Max(ow, 1f)) { LineJoin = LineJoin.Round };
                }
            }
        }

        // ---------- znaczniki ----------
        private void PrepareMarker(double scale)
        {
            SizePx = Math.Max(StyleManager.ToPx(Num("size"), P("size_unit", "MM"), scale), 2f);
            Color? fc = StyleManager.ParseColor(P("color", null));
            if (fc != null) BrushObj = new SolidBrush(fc.Value);
            if (P("outline_style", "solid") != "no")
            {
                Color? oc = StyleManager.ParseColor(P("outline_color", null));
                if (oc != null)
                {
                    float ow = StyleManager.ToPx(Num("outline_width"), P("outline_width_unit", "MM"), scale);
                    PenObj = new Pen(oc.Value, Math.Max(ow, 1f));
                }
            }
        }

        // Znak tekstowy (np. litera P na parkingu)
        private void PrepareFontMarker(double scale)
        {
            SizePx = Math.Max(StyleManager.ToPx(Num("size"), P("size_unit", "MM"), scale), 2f);
            Color? c = StyleManager.ParseColor(P("color", null));
            if (c != null) BrushObj = new SolidBrush(c.Value);
            try { FontObj = new Font(P("font", "Arial"), SizePx, FontStyle.Regular, GraphicsUnit.Pixel); }
            catch (ArgumentException) { FontObj = null; }
        }

        // Wartość liczbowa ze stylu przeliczona na piksele (odstępy, interwały, przesunięcia wzorów)
        public float Px(string key, string unitKey)
        {
            return StyleManager.ToPx(Num(key), P(unitKey, "MapUnit"), curScale);
        }

        // Rozmiar znacznika w pikselach (stały lub z wyrażenia, np. "szerokosc"*1.3)
        public float GetMarkerSize(Feature f)
        {
            if (Dd != null && Dd.TryGetValue("size", out string expr))
            {
                double? v = ExprEval.Number(expr, f);
                if (v != null)
                    return Math.Max(StyleManager.ToPx(v.Value, P("size_unit", "MM"), curScale), 2f);
            }
            return SizePx;
        }

        // Kąt obrotu znacznika w stopniach (zgodnie z ruchem wskazówek zegara)
        public float GetAngle(Feature f)
        {
            if (Dd != null && Dd.TryGetValue("angle", out string expr))
            {
                double? v = ExprEval.Number(expr, f);
                if (v != null) return (float)v.Value;
            }
            return (float)Num("angle");
        }

        // Przesunięcie znacznika "x,y" w pikselach
        public void GetMarkerOffset(out float ox, out float oy)
        {
            ox = 0; oy = 0;
            string[] p = P("offset", "0,0").Split(',');
            if (p.Length < 2) return;
            double x, y;
            if (!double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)) return;
            if (!double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) return;
            string unit = P("offset_unit", "MM");
            ox = StyleManager.ToPx(x, unit, curScale);
            oy = StyleManager.ToPx(y, unit, curScale);
        }

        // Kotwica: poziomo 0=lewo 1=środek 2=prawo, pionowo 0=góra 1=środek 2=dół
        public int AnchorH { get { return Props.ContainsKey("horizontal_anchor_point") ? (int)Num("horizontal_anchor_point") : 1; } }
        public int AnchorV { get { return Props.ContainsKey("vertical_anchor_point") ? (int)Num("vertical_anchor_point") : 1; } }
    }

    // Jeden wielokąt/łamana z przerysowanego symbolu SVG (współrzędne w układzie symbolu)
    public class SvgShape
    {
        public int[] Fill { get; set; }       // R,G,B,A lub null
        public int[] Stroke { get; set; }
        public double Sw { get; set; }
        public bool Closed { get; set; }
        public double[] Pts { get; set; }     // x0,y0,x1,y1,...

        public PointF[] Pf;                   // dane robocze
        public Brush FillBrush;
    }

    // Symbol SVG przerysowany do własnego formatu: lista kształtów + rozmiar ramki (viewBox).
    // Program nie zawiera parsera SVG, tylko rysuje te kształty przez GDI+.
    public class SvgSymbol : IDisposable
    {
        public double[] Box { get; set; }     // 0,0,szerokość,wysokość
        public bool Clip { get; set; }        // zawartość wystaje poza ramkę: obcinamy jak QGIS
        public List<SvgShape> Shapes { get; set; } = new List<SvgShape>();

        private readonly Dictionary<long, Pen> pens = new Dictionary<long, Pen>();
        private int penStamp = -1;

        // Rysuje symbol: (x,y) = punkt zaczepienia na ekranie, size = szerokość w pikselach,
        // angle = obrót w stopniach, (ox,oy) = przesunięcie, ha/va = kotwica.
        public void Draw(Graphics g, float x, float y, float size, float angle,
                         float ox, float oy, int ha, int va, int stamp)
        {
            if (Shapes.Count == 0 || Box == null || Box[2] <= 0 || size <= 0) return;
            if (stamp != penStamp) { ClearPens(); penStamp = stamp; }

            float bw = (float)Box[2], bh = (float)Box[3];
            float k = size / bw;                                   // skala symbol -> piksele
            float ax = ha == 0 ? 0 : (ha == 1 ? -size / 2 : -size);
            float ay = va == 0 ? 0 : (va == 1 ? -bh * k / 2 : -bh * k);

            GraphicsState st = g.Save();
            try
            {
                g.TranslateTransform(x + ox, y + oy);
                if (angle != 0) g.RotateTransform(angle);
                g.TranslateTransform(ax, ay);
                g.ScaleTransform(k, k);
                if (Clip) g.SetClip(new RectangleF(0, 0, bw, bh));

                for (int i = 0; i < Shapes.Count; i++)
                {
                    SvgShape s = Shapes[i];
                    if (s.Pf == null)
                    {
                        s.Pf = new PointF[s.Pts.Length / 2];
                        for (int j = 0; j < s.Pf.Length; j++)
                            s.Pf[j] = new PointF((float)s.Pts[2 * j], (float)s.Pts[2 * j + 1]);
                    }
                    if (s.Fill != null && s.Pf.Length >= 3)
                    {
                        if (s.FillBrush == null)
                            s.FillBrush = new SolidBrush(Color.FromArgb(s.Fill[3], s.Fill[0], s.Fill[1], s.Fill[2]));
                        g.FillPolygon(s.FillBrush, s.Pf);
                    }
                    if (s.Stroke != null && s.Pf.Length >= 2)
                    {
                        Pen pen = GetPen(i, s, k);
                        if (s.Closed && s.Pf.Length >= 3) g.DrawPolygon(pen, s.Pf);
                        else g.DrawLines(pen, s.Pf);
                    }
                }
            }
            finally { g.Restore(st); }
        }

        // Pióra są liczone w układzie symbolu; grubość nie schodzi poniżej 1 piksela ekranu
        private Pen GetPen(int index, SvgShape s, float k)
        {
            float w = (float)Math.Max(s.Sw, 1.0 / k);
            long key = index * 1000003L + (long)Math.Round(w * 1000);
            if (!pens.TryGetValue(key, out Pen pen))
            {
                pen = new Pen(Color.FromArgb(s.Stroke[3], s.Stroke[0], s.Stroke[1], s.Stroke[2]), w)
                { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
                pens[key] = pen;
            }
            return pen;
        }

        private void ClearPens()
        {
            foreach (Pen p in pens.Values) p.Dispose();
            pens.Clear();
        }

        public void Dispose()
        {
            ClearPens();
            foreach (SvgShape s in Shapes) { s.FillBrush?.Dispose(); s.FillBrush = null; }
        }
    }

    // Jedna warstwa mapy ze stylem: klasa GML, filtr, zakres skal, kategorie -> symbole.
    public class StyleLayer
    {
        public string Id { get; set; }
        public string Class { get; set; }
        public StyleFilter Filter { get; set; }
        public bool CurrentOnly { get; set; }
        public double MinScale { get; set; }       // 0 = bez ograniczenia
        public double MaxScale { get; set; }
        public bool SymbolLevels { get; set; }
        public string Attr { get; set; }           // atrybut kategoryzujący (kodKarto10k)
        public Dictionary<string, string> Categories { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> Labels { get; set; } = new Dictionary<string, string>();   // kod -> opis słowny
        public string Default { get; set; }
        public Dictionary<string, List<SymLayer>> Symbols { get; set; } = new Dictionary<string, List<SymLayer>>();

        // Warstwa widoczna, gdy mianownik skali < MinScale i >= MaxScale
        public bool VisibleAt(double denom)
        {
            if (MinScale > 0 && denom >= MinScale) return false;
            if (MaxScale > 0 && denom < MaxScale) return false;
            return true;
        }

        // Czy obiekt należy do tej warstwy stylu (wersja aktualna + filtr położenia)
        public bool Matches(Feature f)
        {
            if (CurrentOnly && f.Attrs.TryGetValue("koniecWersjiObiektu", out string end) && !string.IsNullOrEmpty(end))
                return false;
            if (Filter != null && Filter.Attr != null)
            {
                // brak atrybutu traktujemy jak "na powierzchni gruntu"
                string v = f.Attrs.TryGetValue(Filter.Attr, out string val) && !string.IsNullOrEmpty(val)
                    ? val : "na powierzchni gruntu";
                bool ok = false;
                foreach (string s in Filter.In)
                    if (string.Equals(s, v, StringComparison.OrdinalIgnoreCase)) { ok = true; break; }
                if (!ok) return false;
            }
            return true;
        }

        // Symbol dla obiektu: po kodzie kartograficznym, w razie braku symbol domyślny
        public List<SymLayer> Resolve(Feature f)
        {
            string symId = Default;
            if (Attr != null && f.Attrs.TryGetValue(Attr, out string code) && Categories.TryGetValue(code, out string s))
                symId = s;
            if (symId == null) return null;
            return Symbols.TryGetValue(symId, out var list) ? list : null;
        }
    }

    public class StyleFile
    {
        public List<StyleLayer> Layers { get; set; } = new List<StyleLayer>();
        public Dictionary<string, SvgSymbol> Svgs { get; set; } = new Dictionary<string, SvgSymbol>();
    }

    public class StyleManager : IDisposable
    {
        public const double ScreenDpi = 96.0;          // założone DPI ekranu (px na cal)

        public List<StyleLayer> Layers = new List<StyleLayer>();
        public Dictionary<string, SvgSymbol> Svgs = new Dictionary<string, SvgSymbol>();

        public static StyleManager Load(string path)
        {
            var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            StyleFile file = JsonSerializer.Deserialize<StyleFile>(File.ReadAllText(path), opt);
            return new StyleManager { Layers = file.Layers, Svgs = file.Svgs };
        }

        public void Dispose()
        {
            foreach (StyleLayer sl in Layers)
                foreach (List<SymLayer> list in sl.Symbols.Values)
                    foreach (SymLayer s in list) s.Dispose();
            foreach (SvgSymbol sv in Svgs.Values) sv.Dispose();
        }

        // "r,g,b,a" lub "r,g,b,a,rgb:..." (format QGIS)
        public static Color? ParseColor(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            string[] p = s.Split(',');
            if (p.Length < 3) return null;
            if (!int.TryParse(p[0], out int r) || !int.TryParse(p[1], out int g) || !int.TryParse(p[2], out int b))
                return null;
            int a = 255;
            if (p.Length >= 4 && int.TryParse(p[3], out int aa)) a = aa;
            return Color.FromArgb(Clamp(a), Clamp(r), Clamp(g), Clamp(b));
        }

        private static int Clamp(int v) { return Math.Max(0, Math.Min(255, v)); }

        // Rozmiar ze stylu -> piksele.
        // MapUnit = metry w terenie (rosną razem ze skalą widoku),
        // MM = milimetry na mapie (stały rozmiar na ekranie).
        public static float ToPx(double v, string unit, double pxPerMeter)
        {
            switch (unit)
            {
                case "MapUnit": return (float)(v * pxPerMeter);
                case "Point": return (float)(v * ScreenDpi / 72.0);
                case "Pixel": return (float)v;
                default: return (float)(v * ScreenDpi / 25.4);
            }
        }
    }
}