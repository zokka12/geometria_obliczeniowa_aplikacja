using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace projekt_bdot10k
{
    public class MapControl : Control
    {
        public bool UseIndex = true;                      // przełącznik indeksu
        public event Action<int, long, bool> DrawStats;   // (narysowane obiekty, czas ms, czy indeks)
        private int drawnCount;                           // licznik narysowanych obiektów
        public List<Layer> Layers = new List<Layer>();
        public ViewTransform View = new ViewTransform();
        public BBox Extent = BBox.Empty;               // zasięg całego powiatu

        // Zdarzenie dla paska stanu: współrzędne kursora
        public event Action<double, double> CursorMoved;
        public event Action<Feature> FeatureIdentified;   // trafiony obiekt (lub null)
        private Point downPoint;                           // gdzie wciśnięto mysz

        private Point lastMouse;
        private bool dragging;

        public MapControl()
        {
            DoubleBuffered = true;                     // koniec z migotaniem
            BackColor = Color.White;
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

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            View.Width = Width; View.Height = Height;
            Invalidate();
        }

    
        protected override void OnPaint(PaintEventArgs e)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            drawnCount = 0;

            Graphics g = e.Graphics;
            g.Clear(BackColor);

            foreach (var l in Layers)
                if (l.Visible && l.Type == GeomType.Polygon &&
                    (l.Category == "PT" || l.Category == "KU" || l.Category == "TC")) DrawLayer(g, l);
            foreach (var l in Layers)
                if (l.Visible && l.Type == GeomType.Polygon &&
                    !(l.Category == "PT" || l.Category == "KU" || l.Category == "TC")) DrawLayer(g, l);
            foreach (var l in Layers) if (l.Visible && l.Type == GeomType.Line) DrawLayer(g, l);
            foreach (var l in Layers) if (l.Visible && l.Type == GeomType.Point) DrawLayer(g, l);

            sw.Stop();
            DrawStats?.Invoke(drawnCount, sw.ElapsedMilliseconds, UseIndex);
        }
                private void DrawLayer(Graphics g, Layer layer)
        {
            BBox visible = View.VisibleWorld();

            // źródło obiektów: z indeksu (tylko widoczne) albo cała warstwa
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
                    if (!f.Box.Intersects(visible)) continue;   // bez indeksu jest potrzebne

                    // rozmiar obiektu w pikselach
                    float w = (float)(f.Box.Height * View.Scale);   // zakres Y = poziomo
                    float h = (float)(f.Box.Width * View.Scale);    // zakres X = pionowo

                    // obiekty mniejsze niż 1 piksel pomijamy (punkty zostają)
                    if (layer.Type != GeomType.Point && w < 1 && h < 1) continue;

                    drawnCount++;   // licznik narysowanych obiektów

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
                            using (var path = new System.Drawing.Drawing2D.GraphicsPath(
                                System.Drawing.Drawing2D.FillMode.Alternate))
                            {
                                foreach (double[] ring in part.Rings)
                                {
                                    PointF[] pts = ToScreen(ring);
                                    if (pts.Length >= 3) path.AddPolygon(pts);
                                }
                                try
                                {
                                    g.FillPath(brush, path);
                                    if (w > 8 || h > 8) g.DrawPath(pen, path);   // małe obiekty: tylko wypełnienie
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
        private void Identify(int sx, int sy)
        {
            double x = View.ToWorldX(sy), y = View.ToWorldY(sx);
            double tol = 5 / View.Scale;                         // tolerancja 5 px w metrach
            BBox area = new BBox(x - tol, y - tol, x + tol, y + tol);

            Feature best = null;
            double bestDist = double.MaxValue;
            int bestRank = -1;

            // punkty i linie mają pierwszeństwo przed poligonami (są "na wierzchu")
            foreach (Layer l in Layers)
            {
                if (!l.Visible) continue;
                int rank = l.Type == GeomType.Point ? 2 : l.Type == GeomType.Line ? 1 : 0;

                var candidates = new List<Feature>();
                if (l.Index != null) l.Index.Query(area, candidates);   // kandydaci z R-drzewa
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

        // --- nawigacja ---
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