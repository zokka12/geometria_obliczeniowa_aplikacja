using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace projekt_bdot10k
{
    // Rysowanie warstw symboli ze styles.json:
    //   linie i wypełnienia  : SimpleLine, SimpleFill
    //   znaki punktowe       : SimpleMarker, SvgMarker, FontMarker
    //   znaki w poligonie    : CentroidFill (znak w środku), PointPatternFill (siatka znaków),
    //                          LinePatternFill (kreskowanie)
    //   znaki wzdłuż linii   : MarkerLine
    public class SymbolRenderer
    {
        // Kierunek dodatniego offsetu: 1 = na lewo od kierunku biegu linii, -1 = na prawo.
        public const float OffsetSign = 1f;

        // Maksymalna liczba znaków wzoru w jednym poligonie (zabezpieczenie wydajności)
        private const int MaxPatternMarkers = 40000;

        public Dictionary<string, SvgSymbol> Svgs;        // symbole SVG ze styles.json

        private readonly ViewTransform view;
        private static readonly StringFormat centered =
            new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        public SymbolRenderer(ViewTransform view)
        {
            this.view = view;
        }

        public void Draw(Graphics g, Layer layer, Feature f, SymLayer s, int stamp)
        {
            s.Prepare(view.Scale, stamp);

            foreach (Part part in f.Parts)
            {
                try
                {
                    switch (s.Class)
                    {
                        case "SimpleLine": DrawLine(g, layer, f, s, part); break;
                        case "SimpleFill": DrawFill(g, layer, s, part); break;
                        case "SimpleMarker":
                        case "SvgMarker":
                        case "FontMarker":
                            if (layer.Type == GeomType.Point)
                                DrawMarker(g, f, s, PointOnScreen(part.Rings[0]), stamp, 0f);
                            break;
                        case "CentroidFill":
                            if (layer.Type == GeomType.Polygon) DrawCentroidFill(g, f, s, part, stamp);
                            break;
                        case "PointPatternFill":
                            if (layer.Type == GeomType.Polygon) DrawPointPattern(g, f, s, part, stamp);
                            break;
                        case "LinePatternFill":
                            if (layer.Type == GeomType.Polygon) DrawLinePattern(g, f, s, part, stamp);
                            break;
                        case "MarkerLine":
                            if (layer.Type != GeomType.Point) DrawMarkerLine(g, layer, f, s, part, stamp);
                            break;
                    }
                }
                catch (Exception ex) when (ex is OverflowException || ex is OutOfMemoryException ||
                                           ex is ArgumentException || ex is System.Runtime.InteropServices.ExternalException)
                {
                    // pojedynczy obiekt o skrajnych współrzędnych nie przerywa rysowania mapy
                }
            }
        }

        private PointF PointOnScreen(double[] p)
        {
            return new PointF(view.ToScreenX(p[1]), view.ToScreenY(p[0]));
        }

        // =====================================================================
        // LINIE I WYPEŁNIENIA
        // =====================================================================
        private void DrawLine(Graphics g, Layer layer, Feature f, SymLayer s, Part part)
        {
            Pen pen = s.GetLinePen(f);                 // grubość może zależeć od atrybutu
            if (pen == null) return;
            float off = s.GetOffsetPx(f) * OffsetSign;  // przesunięcie równoległe w pikselach

            foreach (double[] ring in part.Rings)
            {
                PointF[] pts = ToScreen(ring);
                if (layer.Type == GeomType.Polygon)
                {
                    if (pts.Length >= 3) g.DrawPolygon(pen, pts);
                }
                else if (pts.Length >= 2)
                {
                    if (Math.Abs(off) > 0.01f) pts = OffsetLine(pts, off);
                    g.DrawLines(pen, pts);
                }
            }
        }

        private void DrawFill(Graphics g, Layer layer, SymLayer s, Part part)
        {
            if (layer.Type != GeomType.Polygon) return;
            if (s.BrushObj == null && s.PenObj == null) return;

            using (GraphicsPath path = BuildPath(part))
            {
                if (path.PointCount == 0) return;
                if (s.BrushObj != null) g.FillPath(s.BrushObj, path);
                if (s.PenObj != null) g.DrawPath(s.PenObj, path);
            }
        }

        // Ścieżka poligonu na ekranie; otwory = kolejne pierścienie (tryb Alternate)
        private GraphicsPath BuildPath(Part part)
        {
            var path = new GraphicsPath(FillMode.Alternate);
            foreach (double[] ring in part.Rings)
            {
                PointF[] pts = ToScreen(ring);
                if (pts.Length >= 3) path.AddPolygon(pts);
            }
            return path;
        }

        // =====================================================================
        // ZNACZNIKI (jeden punkt na ekranie)
        // =====================================================================
        // Rysuje znacznik dowolnego rodzaju; rot = dodatkowy obrót (np. kierunek linii)
        private void DrawMarker(Graphics g, Feature f, SymLayer m, PointF c, int stamp, float rot)
        {
            switch (m.Class)
            {
                case "SimpleMarker": DrawSimpleMarker(g, f, m, c, rot); break;
                case "SvgMarker": DrawSvgMarker(g, f, m, c, stamp, rot); break;
                case "FontMarker": DrawFontMarker(g, f, m, c, rot); break;
            }
        }

        // Rysuje wszystkie warstwy podsymbolu (znacznika) w jednym punkcie
        private void DrawMarkerSymbol(Graphics g, Feature f, List<SymLayer> sub, PointF c, int stamp, float rot)
        {
            foreach (SymLayer m in sub)
            {
                m.Prepare(view.Scale, stamp);
                DrawMarker(g, f, m, c, stamp, rot);
            }
        }

        private void DrawSimpleMarker(Graphics g, Feature f, SymLayer s, PointF c, float rot)
        {
            float size = s.GetMarkerSize(f);
            float r = size / 2f;
            float ox, oy;
            s.GetMarkerOffset(out ox, out oy);
            float angle = s.GetAngle(f) + rot;
            // kotwica: poziomo 0=lewo 1=środek 2=prawo, pionowo 0=góra 1=środek 2=dół
            float ax = s.AnchorH == 0 ? r : (s.AnchorH == 2 ? -r : 0);
            float ay = s.AnchorV == 0 ? r : (s.AnchorV == 2 ? -r : 0);

            GraphicsState st = g.Save();
            try
            {
                g.TranslateTransform(c.X, c.Y);
                if (Math.Abs(angle) > 0.01f) g.RotateTransform(angle);
                g.TranslateTransform(ox + ax, oy + ay);

                switch (s.P("name", "circle"))
                {
                    case "circle":
                        if (s.BrushObj != null) g.FillEllipse(s.BrushObj, -r, -r, size, size);
                        if (s.PenObj != null) g.DrawEllipse(s.PenObj, -r, -r, size, size);
                        break;
                    case "triangle":
                        var tri = new[] { new PointF(0, -r), new PointF(r, r), new PointF(-r, r) };
                        if (s.BrushObj != null) g.FillPolygon(s.BrushObj, tri);
                        if (s.PenObj != null) g.DrawPolygon(s.PenObj, tri);
                        break;
                    case "line":                               // kreska prostopadła do kierunku linii
                        if (s.PenObj != null) g.DrawLine(s.PenObj, 0, -r, 0, r);
                        break;
                    default:
                        if (s.BrushObj != null) g.FillRectangle(s.BrushObj, -r, -r, size, size);
                        if (s.PenObj != null) g.DrawRectangle(s.PenObj, -r, -r, size, size);
                        break;
                }
            }
            finally { g.Restore(st); }
        }

        // Znak punktowy z przerysowanego symbolu SVG: rozmiar, obrót, przesunięcie i kotwica ze stylu
        private void DrawSvgMarker(Graphics g, Feature f, SymLayer s, PointF c, int stamp, float rot)
        {
            SvgSymbol sym;
            if (s.Svg == null || Svgs == null || !Svgs.TryGetValue(s.Svg, out sym)) return;
            float ox, oy;
            s.GetMarkerOffset(out ox, out oy);
            sym.Draw(g, c.X, c.Y, s.GetMarkerSize(f), s.GetAngle(f) + rot, ox, oy, s.AnchorH, s.AnchorV, stamp);
        }

        // Znak tekstowy (litera) wyśrodkowany w punkcie
        private void DrawFontMarker(Graphics g, Feature f, SymLayer s, PointF c, float rot)
        {
            if (s.FontObj == null || s.BrushObj == null) return;
            float ox, oy;
            s.GetMarkerOffset(out ox, out oy);
            GraphicsState st = g.Save();
            try
            {
                g.TranslateTransform(c.X, c.Y);
                float angle = s.GetAngle(f) + rot;
                if (Math.Abs(angle) > 0.01f) g.RotateTransform(angle);
                g.DrawString(s.P("chr", "?"), s.FontObj, s.BrushObj, ox, oy, centered);
            }
            finally { g.Restore(st); }
        }

        // =====================================================================
        // POLIGONY: znak w środku, siatka znaków, kreskowanie
        // =====================================================================
        // CentroidFill: znak w środku poligonu (np. krzyż na kościele)
        private void DrawCentroidFill(Graphics g, Feature f, SymLayer s, Part part, int stamp)
        {
            if (s.Sub == null || part.Rings.Count == 0) return;
            double cx, cy;
            InteriorPoint(part, out cx, out cy);
            var c = new PointF(view.ToScreenX(cy), view.ToScreenY(cx));
            DrawMarkerSymbol(g, f, s.Sub, c, stamp, 0f);
        }

        // PointPatternFill: znaki w siatce wypełniają poligon (las, sad, łąka, szuwary...).
        // Siatka jest zakotwiczona w początku układu współrzędnych terenowych, więc wzór
        // nie "pływa" przy przesuwaniu mapy, a rysujemy tylko widoczny fragment.
        private void DrawPointPattern(Graphics g, Feature f, SymLayer s, Part part, int stamp)
        {
            if (s.Sub == null) return;
            float dx = s.Px("distance_x", "distance_x_unit");
            float dy = s.Px("distance_y", "distance_y_unit");
            if (dx < 3f || dy < 3f) return;                      // zbyt gęsto: pomijamy wzór
            float dispX = s.Px("displacement_x", "displacement_x_unit");
            float dispY = s.Px("displacement_y", "displacement_y_unit");
            float offX = s.Px("offset_x", "offset_x_unit");
            float offY = s.Px("offset_y", "offset_y_unit");

            using (GraphicsPath path = BuildPath(part))
            {
                if (path.PointCount == 0) return;
                RectangleF b = path.GetBounds();
                float x0 = Math.Max(b.Left, -dx), x1 = Math.Min(b.Right, view.Width + dx);
                float y0 = Math.Max(b.Top, -dy), y1 = Math.Min(b.Bottom, view.Height + dy);
                if (x1 <= x0 || y1 <= y0) return;

                // Kotwica siatki w początku układu terenowego, liczona na double i sprowadzona do
                // przedziału [0, krok), żeby przy dużym zbliżeniu wzór się nie "trząsł".
                // sx/sy = bezwzględny numer pierwszej kolumny/wiersza (od niego zależy parzystość przesunięć).
                double gxD = (0 - view.CenterY) * view.Scale + view.Width / 2.0 + offX;
                double gyD = -(0 - view.CenterX) * view.Scale + view.Height / 2.0 + offY;
                double kx = Math.Floor(gxD / dx), ky = Math.Floor(gyD / dy);
                float gx = (float)(gxD - kx * dx), gy = (float)(gyD - ky * dy);
                long sx = (long)kx, sy = (long)ky;
                int i0 = (int)Math.Floor((x0 - gx) / dx), i1 = (int)Math.Ceiling((x1 - gx) / dx);
                int j0 = (int)Math.Floor((y0 - gy) / dy), j1 = (int)Math.Ceiling((y1 - gy) / dy);
                if ((long)(i1 - i0 + 1) * (j1 - j0 + 1) > MaxPatternMarkers) return;

                GraphicsState st = g.Save();
                try
                {
                    g.SetClip(path, CombineMode.Intersect);      // znaki tylko wewnątrz poligonu
                    for (int j = j0; j <= j1; j++)
                        for (int i = i0; i <= i1; i++)
                        {
                            float x = gx + i * dx + (((sy + j) & 1) != 0 ? dispX : 0);
                            float y = gy + j * dy + (((sx + i) & 1) != 0 ? dispY : 0);
                            if (x < x0 - dx || x > x1 + dx || y < y0 - dy || y > y1 + dy) continue;
                            DrawMarkerSymbol(g, f, s.Sub, new PointF(x, y), stamp, 0f);
                        }
                }
                finally { g.Restore(st); }
            }
        }

        // LinePatternFill: równoległe linie (kreskowanie) wewnątrz poligonu
        private void DrawLinePattern(Graphics g, Feature f, SymLayer s, Part part, int stamp)
        {
            if (s.Sub == null || s.Sub.Count == 0) return;
            float d = s.Px("distance", "distance_unit");
            if (d < 2f) return;
            SymLayer line = s.Sub[0];
            line.Prepare(view.Scale, stamp);
            Pen pen = line.GetLinePen(f);
            if (pen == null) return;

            double a = s.Num("angle") * Math.PI / 180;           // 0 = linie poziome
            float ux = (float)Math.Cos(a), uy = (float)-Math.Sin(a);   // kierunek linii
            float nx = -uy, ny = ux;                                   // normalna

            using (GraphicsPath path = BuildPath(part))
            {
                if (path.PointCount == 0) return;
                RectangleF b = path.GetBounds();
                float x0 = Math.Max(b.Left, 0), x1 = Math.Min(b.Right, view.Width);
                float y0 = Math.Max(b.Top, 0), y1 = Math.Min(b.Bottom, view.Height);
                if (x1 <= x0 || y1 <= y0) return;

                // zakres rzutów narożników na normalną
                float tmin = float.MaxValue, tmax = float.MinValue;
                foreach (var p in new[] { new PointF(x0, y0), new PointF(x1, y0), new PointF(x0, y1), new PointF(x1, y1) })
                {
                    float t = p.X * nx + p.Y * ny;
                    tmin = Math.Min(tmin, t); tmax = Math.Max(tmax, t);
                }
                // kotwica linii w początku układu (double, sprowadzona do przedziału [0, d))
                double t0D = ((0 - view.CenterY) * view.Scale + view.Width / 2.0) * nx +
                             (-(0 - view.CenterX) * view.Scale + view.Height / 2.0) * ny;
                float t0 = (float)(t0D - Math.Floor(t0D / d) * d);
                int k0 = (int)Math.Ceiling((tmin - t0) / d), k1 = (int)Math.Floor((tmax - t0) / d);
                if (k1 - k0 > 5000) return;
                float L = (float)Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)) + 2;
                float cxm = (x0 + x1) / 2, cym = (y0 + y1) / 2;
                float tc = cxm * nx + cym * ny;

                GraphicsState st = g.Save();
                try
                {
                    g.SetClip(path, CombineMode.Intersect);
                    for (int k = k0; k <= k1; k++)
                    {
                        float t = t0 + k * d;
                        float px = cxm + nx * (t - tc), py = cym + ny * (t - tc);
                        g.DrawLine(pen, px - ux * L, py - uy * L, px + ux * L, py + uy * L);
                    }
                }
                finally { g.Restore(st); }
            }
        }

        // =====================================================================
        // LINIE: znaczniki wzdłuż linii (podkłady torów, ogrodzenia, skarpy, linie energetyczne)
        // =====================================================================
        private void DrawMarkerLine(Graphics g, Layer layer, Feature f, SymLayer s, Part part, int stamp)
        {
            if (s.Sub == null) return;
            string placement = s.P("placement", "interval");
            bool rotate = s.P("rotate", "1") == "1";
            float interval = s.Px("interval", "interval_unit");
            float along = s.Px("offset_along_line", "offset_along_line_unit");
            float perp = s.Px("offset", "offset_unit") * OffsetSign;

            foreach (double[] ring in part.Rings)
            {
                PointF[] pts = ToScreen(ring);
                if (layer.Type == GeomType.Polygon && pts.Length >= 3 &&
                    (pts[0].X != pts[pts.Length - 1].X || pts[0].Y != pts[pts.Length - 1].Y))
                {
                    Array.Resize(ref pts, pts.Length + 1);          // obrys poligonu traktujemy jak zamkniętą linię
                    pts[pts.Length - 1] = pts[0];
                }
                if (pts.Length < 2) continue;
                if (Math.Abs(perp) > 0.01f) pts = OffsetLine(pts, perp);

                switch (placement)
                {
                    case "firstvertex": PlaceAtVertex(g, f, s, pts, 0, rotate, stamp); break;
                    case "lastvertex": PlaceAtVertex(g, f, s, pts, pts.Length - 1, rotate, stamp); break;
                    case "vertex":
                        for (int i = 0; i < pts.Length; i++) PlaceAtVertex(g, f, s, pts, i, rotate, stamp);
                        break;
                    default: WalkInterval(g, f, s, pts, interval, along, rotate, stamp); break;
                }
            }
        }

        private static float SegAngle(PointF a, PointF b)
        {
            return (float)(Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI);
        }

        private void PlaceAtVertex(Graphics g, Feature f, SymLayer s, PointF[] pts, int i, bool rotate, int stamp)
        {
            PointF p = pts[i];
            if (p.X < -60 || p.Y < -60 || p.X > view.Width + 60 || p.Y > view.Height + 60) return;
            float ang = 0;
            if (rotate) ang = i < pts.Length - 1 ? SegAngle(pts[i], pts[i + 1]) : SegAngle(pts[i - 1], pts[i]);
            DrawMarkerSymbol(g, f, s.Sub, p, stamp, ang);
        }

        // Znaczniki co 'interval' pikseli wzdłuż łamanej, od odległości 'along'
        private void WalkInterval(Graphics g, Feature f, SymLayer s, PointF[] pts,
                                  float interval, float along, bool rotate, int stamp)
        {
            if (interval < 2f) return;                            // zbyt gęsto
            int n = pts.Length;
            var cum = new double[n];
            for (int i = 1; i < n; i++)
            {
                double dx = pts[i].X - pts[i - 1].X, dy = pts[i].Y - pts[i - 1].Y;
                cum[i] = cum[i - 1] + Math.Sqrt(dx * dx + dy * dy);
            }
            double total = cum[n - 1];
            if (total < 1e-3) return;

            double start = along;
            if (start < 0) start = ((start % interval) + interval) % interval;
            if ((total - start) / interval > 20000) return;

            int seg = 0;
            for (double d = start; d <= total + 1e-6; d += interval)
            {
                while (seg < n - 2 && cum[seg + 1] < d) seg++;
                double len = cum[seg + 1] - cum[seg];
                double t = len > 1e-9 ? (d - cum[seg]) / len : 0;
                float x = (float)(pts[seg].X + t * (pts[seg + 1].X - pts[seg].X));
                float y = (float)(pts[seg].Y + t * (pts[seg + 1].Y - pts[seg].Y));
                if (x < -60 || y < -60 || x > view.Width + 60 || y > view.Height + 60) continue;
                float ang = rotate ? SegAngle(pts[seg], pts[seg + 1]) : 0;
                DrawMarkerSymbol(g, f, s.Sub, new PointF(x, y), stamp, ang);
            }
        }

        // =====================================================================
        // GEOMETRIA POMOCNICZA
        // =====================================================================
        // Punkt wewnątrz poligonu: środek ciężkości, a gdy leży poza obrysem (figura wklęsła),
        // środek najdłuższego odcinka przecięcia poligonu z prostą X = środek zakresu.
        public static void InteriorPoint(Part part, out double cx, out double cy)
        {
            double[] r = part.Rings[0];
            int n = r.Length / 2;
            double a = 0, sx = 0, sy = 0;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = r[2 * i], yi = r[2 * i + 1], xj = r[2 * j], yj = r[2 * j + 1];
                double cr = xj * yi - xi * yj;
                a += cr; sx += (xj + xi) * cr; sy += (yj + yi) * cr;
            }
            if (Math.Abs(a) > 1e-9)
            {
                cx = sx / (3 * a); cy = sy / (3 * a);
                if (GeometryTools.PointInPolygon(part, cx, cy)) return;
            }

            double minX = double.MaxValue, maxX = double.MinValue;
            for (int i = 0; i < n; i++) { minX = Math.Min(minX, r[2 * i]); maxX = Math.Max(maxX, r[2 * i]); }
            double mx = (minX + maxX) / 2;
            var ys = new List<double>();
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = r[2 * i], yi = r[2 * i + 1], xj = r[2 * j], yj = r[2 * j + 1];
                if ((xi > mx) != (xj > mx)) ys.Add(yi + (mx - xi) * (yj - yi) / (xj - xi));
            }
            ys.Sort();
            double best = -1, by = r[1];
            for (int i = 0; i + 1 < ys.Count; i += 2)
                if (ys[i + 1] - ys[i] > best) { best = ys[i + 1] - ys[i]; by = (ys[i] + ys[i + 1]) / 2; }
            cx = mx; cy = by;
        }

        // double[] x0,y0,x1,y1... (teren) -> PointF[] (ekran)
        private PointF[] ToScreen(double[] c)
        {
            var pts = new PointF[c.Length / 2];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new PointF(view.ToScreenX(c[2 * i + 1]), view.ToScreenY(c[2 * i]));
            return pts;
        }

        // Przesunięcie łamanej równolegle o d pikseli (dodatnie = na lewo od kierunku biegu).
        public static PointF[] OffsetLine(PointF[] p, float d)
        {
            int n = p.Length;
            if (n < 2) return p;

            var nx = new float[n - 1];
            var ny = new float[n - 1];
            for (int i = 0; i < n - 1; i++)
            {
                float dx = p[i + 1].X - p[i].X, dy = p[i + 1].Y - p[i].Y;
                float len = (float)Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-6f)
                {
                    nx[i] = i > 0 ? nx[i - 1] : 0; ny[i] = i > 0 ? ny[i - 1] : 0;
                }
                else { nx[i] = dy / len; ny[i] = -dx / len; }
            }

            var r = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                float ax, ay, m = 1f;
                if (i == 0) { ax = nx[0]; ay = ny[0]; }
                else if (i == n - 1) { ax = nx[n - 2]; ay = ny[n - 2]; }
                else
                {
                    ax = nx[i - 1] + nx[i]; ay = ny[i - 1] + ny[i];
                    float len = (float)Math.Sqrt(ax * ax + ay * ay);
                    if (len < 1e-6f) { ax = nx[i]; ay = ny[i]; }
                    else
                    {
                        ax /= len; ay /= len;
                        float cos = ax * nx[i] + ay * ny[i];
                        m = cos > 0.4f ? 1f / cos : 2.5f;
                    }
                }
                r[i] = new PointF(p[i].X + ax * d * m, p[i].Y + ay * d * m);
            }
            return r;
        }
    }
}