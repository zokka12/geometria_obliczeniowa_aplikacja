using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace projekt_bdot10k
{
    public class MapControl : Control
    {
        public List<Layer> Layers = new List<Layer>();
        public ViewTransform View = new ViewTransform();
        public BBox Extent = BBox.Empty;               // zasięg całego powiatu

        public bool UseIndex = true;                   // przełącznik indeksu
        public StyleManager Styles;                    // style z styles.json
        public bool UseStyles = true;                  // rysowanie znakami mapy topograficznej

        // zdarzenia dla okna głównego
        public event Action<double, double> CursorMoved;
        public event Action<int, long, bool> DrawStats;   // (narysowane obiekty, czas ms, czy indeks)
        public event Action<Feature> FeatureIdentified;    // trafiony obiekt (lub null)

        private readonly SymbolRenderer renderer;
        private Point lastMouse;
        private Point downPoint;
        private bool dragging;
        private int drawnCount;
        private int paintStamp;

        // Mianownik skali mapy (1:N) przy założeniu 96 DPI ekranu.
        // View.Scale = piksele na metr terenu; 1 mm na papierze = DPI/25.4 pikseli.
        public double ScaleDenominator
        {
            get { return View.Scale > 0 ? (StyleManager.ScreenDpi / 25.4 * 1000.0) / View.Scale : 0; }
        }

        public MapControl()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            renderer = new SymbolRenderer(View);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Styles?.Dispose();
            base.Dispose(disposing);
        }

        public void SetLayers(List<Layer> layers)
        {
            Layers = layers;
            Extent = BBox.Empty;
            foreach (var l in layers) Extent = Extent.Union(l.Box);
            ZoomToExtent();
        }

        public void ZoomToExtent()
        {
            View.Width = Width; View.Height = Height;
            if (Extent.MinX != double.MaxValue) View.FitTo(Extent);
            Invalidate();
        }

        private static int EffectivePass(SymLayer s)
        {
            return s.Class == "CentroidFill" ? s.Pass + 1000 : s.Pass;
        }

        // Przybliża widok na obiekt: skala 1:denominator, ale tak, by cały obiekt mieścił się w oknie
        public void ZoomToFeature(Feature f, double denominator)
        {
            View.Width = Width; View.Height = Height;
            View.CenterX = (f.Box.MinX + f.Box.MaxX) / 2;
            View.CenterY = (f.Box.MinY + f.Box.MaxY) / 2;
            double wanted = StyleManager.ScreenDpi / 25.4 * 1000.0 / denominator;   // px na metr
            double size = Math.Max(Math.Max(f.Box.SpanX, f.Box.SpanY), 1.0);
            double fit = 0.7 * Math.Min(Width, Height) / size;                      // obiekt zajmuje 70% okna
            View.Scale = Math.Min(wanted, fit);
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            View.Width = Width; View.Height = Height;
            Invalidate();
        }

        // =====================================================================
        // RYSOWANIE
        // =====================================================================
        protected override void OnPaint(PaintEventArgs e)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            drawnCount = 0;
            Graphics g = e.Graphics;
            g.Clear(BackColor);

            if (UseStyles && Styles != null)
            {
                DrawStyled(g);
            }
            else
            {
                // stary tryb: jeden kolor na warstwę (z panelu warstw)
                foreach (var l in Layers)
                    if (l.Visible && l.Type == GeomType.Polygon &&
                        (l.Category == "PT" || l.Category == "KU" || l.Category == "TC")) DrawLayer(g, l);
                foreach (var l in Layers)
                    if (l.Visible && l.Type == GeomType.Polygon &&
                        !(l.Category == "PT" || l.Category == "KU" || l.Category == "TC")) DrawLayer(g, l);
                foreach (var l in Layers) if (l.Visible && l.Type == GeomType.Line) DrawLayer(g, l);
                foreach (var l in Layers) if (l.Visible && l.Type == GeomType.Point) DrawLayer(g, l);
            }

            sw.Stop();
            DrawStats?.Invoke(drawnCount, sw.ElapsedMilliseconds, UseIndex);
        }

        // ---------- tryb stylowy ----------
        private void DrawStyled(Graphics g)
        {
            paintStamp++;
            renderer.Svgs = Styles.Svgs;                 // symbole SVG dla znaków punktowych
            BBox visible = View.VisibleWorld();
            double denom = ScaleDenominator;

            var byName = new Dictionary<string, Layer>();
            foreach (var l in Layers) byName[l.Name] = l;

            // warstwy stylu są zapisane od spodu do góry (kolejność z layer_specs.py)
            foreach (StyleLayer sl in Styles.Layers)
            {
                if (!sl.VisibleAt(denom)) continue;                      // zbyt mała skala
                if (!byName.TryGetValue(sl.Class, out Layer layer)) continue;
                if (!layer.Visible) continue;                            // wyłączona w panelu
                DrawStyleLayer(g, sl, layer, visible);
            }
        }

        private void DrawStyleLayer(Graphics g, StyleLayer sl, Layer layer, BBox visible)
        {
            // 1) kandydaci: z R-drzewa albo cała warstwa
            IEnumerable<Feature> source;
            if (UseIndex && layer.Index != null)
            {
                var found = new List<Feature>();
                layer.Index.Query(visible, found);
                source = found;
            }
            else source = layer.Features;

            // 2) wybór obiektów i ich symboli
            var items = new List<KeyValuePair<Feature, List<SymLayer>>>();
            foreach (Feature f in source)
            {
                if (!f.Box.Intersects(visible)) continue;
                if (layer.Type != GeomType.Point)
                {
                    float w = (float)(f.Box.SpanY * View.Scale);
                    float h = (float)(f.Box.SpanX * View.Scale);
                    if (w < 1 && h < 1) continue;                // mniejsze niż 1 piksel
                }
                if (!sl.Matches(f)) continue;
                List<SymLayer> syms = sl.Resolve(f);
                if (syms == null) continue;
                items.Add(new KeyValuePair<Feature, List<SymLayer>>(f, syms));
            }
            drawnCount += items.Count;

            // 3) rysowanie
            if (sl.SymbolLevels)
            {
                // poziomy symboli: najpierw wszystkie obiekty warstwą 0 symbolu, potem warstwą 1 itd.
                // (dzięki temu obrysy dróg nie przecinają wypełnień sąsiednich dróg)
                // Znak środkowy (CentroidFill, np. krzyż na kościele) rysujemy zawsze NA wypełnieniu,
                // inaczej wypełnienie budynku (wyższy numer poziomu w stylu) zasłaniało krzyż.
                var passes = new SortedSet<int>();
                foreach (var it in items) foreach (SymLayer s in it.Value) passes.Add(EffectivePass(s));
                foreach (int p in passes)
                    foreach (var it in items)
                        foreach (SymLayer s in it.Value)
                            if (EffectivePass(s) == p) renderer.Draw(g, layer, it.Key, s, paintStamp);
            }
            else
            {
                foreach (var it in items)
                    foreach (SymLayer s in it.Value)
                        renderer.Draw(g, layer, it.Key, s, paintStamp);
            }
        }

        // ---------- stary tryb (kolor warstwy z panelu) ----------
        private void DrawLayer(Graphics g, Layer layer)
        {
            BBox visible = View.VisibleWorld();

            IEnumerable<Feature> source;
            if (UseIndex && layer.Index != null)
            {
                var found = new List<Feature>();
                layer.Index.Query(visible, found);
                source = found;
            }
            else source = layer.Features;

            using (var pen = new Pen(layer.Color, layer.LineWidth))
            using (var brush = new SolidBrush(Color.FromArgb(120, layer.Color)))
            {
                foreach (Feature f in source)
                {
                    if (!f.Box.Intersects(visible)) continue;

                    float w = (float)(f.Box.SpanY * View.Scale);
                    float h = (float)(f.Box.SpanX * View.Scale);
                    if (layer.Type != GeomType.Point && w < 1 && h < 1) continue;

                    drawnCount++;

                    foreach (Part part in f.Parts)
                    {
                        if (layer.Type == GeomType.Point)
                        {
                            double[] p = part.Rings[0];
                            g.FillEllipse(brush, View.ToScreenX(p[1]) - 2, View.ToScreenY(p[0]) - 2, 4, 4);
                        }
                        else if (layer.Type == GeomType.Line)
                        {
                            foreach (double[] ring in part.Rings)
                            {
                                PointF[] pts = ToScreen(ring);
                                if (pts.Length >= 2) SafeDrawLines(g, pen, pts);
                            }
                        }
                        else
                        {
                            using (var path = new GraphicsPath(FillMode.Alternate))
                            {
                                foreach (double[] ring in part.Rings)
                                {
                                    PointF[] pts = ToScreen(ring);
                                    if (pts.Length >= 3) path.AddPolygon(pts);
                                }
                                try
                                {
                                    g.FillPath(brush, path);
                                    if (w > 8 || h > 8) g.DrawPath(pen, path);
                                }
                                catch (OverflowException) { }
                            }
                        }
                    }
                }
            }
        }

        private static void SafeDrawLines(Graphics g, Pen pen, PointF[] pts)
        {
            try { g.DrawLines(pen, pts); }
            catch (OverflowException) { }
        }

        // double[] x0,y0,x1,y1... (teren) -> PointF[] (ekran)
        private PointF[] ToScreen(double[] c)
        {
            var pts = new PointF[c.Length / 2];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new PointF(View.ToScreenX(c[2 * i + 1]), View.ToScreenY(c[2 * i]));
            return pts;
        }

        // =====================================================================
        // IDENTYFIKACJA OBIEKTU
        // =====================================================================
        private void Identify(int sx, int sy)
        {
            double x = View.ToWorldX(sy), y = View.ToWorldY(sx);
            double tol = 5 / View.Scale;                         // tolerancja 5 px w metrach
            BBox area = new BBox(x - tol, y - tol, x + tol, y + tol);

            Feature best = null;
            double bestDist = double.MaxValue;
            int bestRank = -1;

            foreach (Layer l in Layers)
            {
                if (!l.Visible) continue;
                int rank = l.Type == GeomType.Point ? 2 : l.Type == GeomType.Line ? 1 : 0;

                var candidates = new List<Feature>();
                if (l.Index != null) l.Index.Query(area, candidates);
                else candidates = l.Features;

                foreach (Feature f in candidates)
                {
                    double d = GeometryTools.Hit(f, x, y, tol);
                    if (d < 0) continue;
                    if (rank > bestRank || (rank == bestRank && d < bestDist))
                    {
                        best = f; bestDist = d; bestRank = rank;
                    }
                }
            }
            FeatureIdentified?.Invoke(best);
        }

        // =====================================================================
        // NAWIGACJA
        // =====================================================================
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            View.ZoomAt(e.X, e.Y, e.Delta > 0 ? 1.25 : 1 / 1.25);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { dragging = true; lastMouse = e.Location; downPoint = e.Location; }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                View.Pan(e.X - lastMouse.X, e.Y - lastMouse.Y);
                lastMouse = e.Location;
                Invalidate();
            }
            CursorMoved?.Invoke(View.ToWorldX(e.Y), View.ToWorldY(e.X));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
            if (e.Button == MouseButtons.Left &&
                Math.Abs(e.X - downPoint.X) <= 3 && Math.Abs(e.Y - downPoint.Y) <= 3)
                Identify(e.X, e.Y);
        }
    }
}