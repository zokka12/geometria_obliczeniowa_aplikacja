using System;

namespace projekt_bdot10k
{
    public static class GeometryTools
    {
        // Punkt w pierścieniu: algorytm "ray casting" (promień w prawo, liczymy przecięcia).
        // ring = x0,y0,x1,y1,... ; (px,py) = punkt. Nieparzysta liczba przecięć = wewnątrz.
        public static bool PointInRing(double[] ring, double px, double py)
        {
            bool inside = false;
            int n = ring.Length / 2;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = ring[2 * i], yi = ring[2 * i + 1];
                double xj = ring[2 * j], yj = ring[2 * j + 1];
                if ((xi > px) != (xj > px) &&
                    py < (yj - yi) * (px - xi) / (xj - xi) + yi)
                    inside = !inside;
            }
            return inside;
        }

        // Punkt w poligonie z otworami: wewnątrz obrysu (Rings[0]) i poza każdym otworem.
        public static bool PointInPolygon(Part part, double px, double py)
        {
            if (part.Rings.Count == 0 || !PointInRing(part.Rings[0], px, py)) return false;
            for (int r = 1; r < part.Rings.Count; r++)
                if (PointInRing(part.Rings[r], px, py)) return false;   // trafiony otwór
            return true;
        }

        // Odległość punktu od odcinka (rzut punktu na odcinek, obcięty do jego końców)
        public static double DistToSegment(double px, double py,
                                           double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            double len2 = dx * dx + dy * dy;
            double t = len2 == 0 ? 0 : ((px - ax) * dx + (py - ay) * dy) / len2;
            t = Math.Max(0, Math.Min(1, t));
            double cx = ax + t * dx, cy = ay + t * dy;
            return Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
        }

        // Najmniejsza odległość punktu od łamanej
        public static double DistToPolyline(double[] line, double px, double py)
        {
            double best = double.MaxValue;
            for (int i = 0; i + 3 < line.Length; i += 2)
                best = Math.Min(best, DistToSegment(px, py,
                    line[i], line[i + 1], line[i + 2], line[i + 3]));
            return best;
        }

        // Czy feature jest trafiony w punkcie (x,y) z tolerancją tol (w metrach)?
        // Zwraca odległość (0 dla wnętrza poligonu) albo -1, gdy nietrafiony.
        public static double Hit(Feature f, double x, double y, double tol)
        {
            double best = -1;
            foreach (Part part in f.Parts)
            {
                double d = -1;
                switch (f.Layer.Type)
                {
                    case GeomType.Polygon:
                        if (PointInPolygon(part, x, y)) d = 0;
                        break;
                    case GeomType.Line:
                        foreach (double[] ring in part.Rings)
                        {
                            double dd = DistToPolyline(ring, x, y);
                            if (dd <= tol && (d < 0 || dd < d)) d = dd;
                        }
                        break;
                    default: // punkt
                        double[] p = part.Rings[0];
                        double dp = Math.Sqrt((p[0] - x) * (p[0] - x) + (p[1] - y) * (p[1] - y));
                        if (dp <= tol) d = dp;
                        break;
                }
                if (d >= 0 && (best < 0 || d < best)) best = d;
            }
            return best;
        }
    }
}