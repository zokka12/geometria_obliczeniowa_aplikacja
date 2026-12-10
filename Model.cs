using System.Collections.Generic;
using System.Drawing;

namespace projekt_bdot10k
{
    // Typ geometrii warstwy – wynika z końcówki nazwy klasy (_P, _L, _A)
    public enum GeomType { Point, Line, Polygon }

    // Prostokąt ograniczający (bounding box) – najmniejszy prostokąt
    // równoległy do osi, który zawiera cały obiekt.
    public readonly struct BBox
    {
        public readonly double MinX, MinY, MaxX, MaxY;

        public BBox(double minX, double minY, double maxX, double maxY)
        {
            MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;
        }

        // "Pusty" prostokąt: min jest ogromne, max malutkie, więc pierwsze
        // dołożone do niego pole od razu go poprawnie ustawi.
        public static readonly BBox Empty =
            new BBox(double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);

        // Rozszerz prostokąt o punkt
        public BBox Extend(double x, double y) => new BBox(
            System.Math.Min(MinX, x), System.Math.Min(MinY, y),
            System.Math.Max(MaxX, x), System.Math.Max(MaxY, y));

        // Suma dwóch prostokątów
        public BBox Union(BBox o) => new BBox(
            System.Math.Min(MinX, o.MinX), System.Math.Min(MinY, o.MinY),
            System.Math.Max(MaxX, o.MaxX), System.Math.Max(MaxY, o.MaxY));

        // Test z treści ćwiczenia: NIE przecinają się, gdy jeden leży
        // w całości na lewo/prawo/powyżej/poniżej drugiego (4 porównania).
        public bool Intersects(BBox o) =>
            !(o.MinX > MaxX || o.MaxX < MinX || o.MinY > MaxY || o.MaxY < MinY);

        public double SpanX => MaxX - MinX;   // zasięg północ-południe (pionowo na ekranie)
        public double SpanY => MaxY - MinY;   // zasięg wschód-zachód (poziomo na ekranie)
    }

    // Jeden "kawałek" geometrii. Poligon może mieć otwory, więc ma kilka pierścieni:
    // Rings[0] = zewnętrzny obrys, Rings[1..] = otwory.
    // Dla linii: jeden "pierścień" = ciąg wierzchołków linii.
    // Dla punktu: jeden "pierścień" z jednym punktem.
    // Współrzędne są w płaskiej tablicy: x0,y0,x1,y1,... (szybsze niż lista obiektów Point)
    public class Part
    {
        public List<double[]> Rings = new List<double[]>();
    }

    // Jeden obiekt topograficzny (np. jeden budynek)
    public class Feature
    {
        public Layer Layer;                       // do jakiej warstwy należy
        public string Id;                         // gml:id
        public Dictionary<string, string> Attrs = new Dictionary<string, string>();
        public List<Part> Parts = new List<Part>(); // >1 dla geometrii wieloczęściowych
        public BBox Box = BBox.Empty;
    }


    // Warstwa = jedna klasa obiektów (jeden plik GML), np. OT_BUBD_A
    public class Layer
    {
        public string Name;                       // np. "OT_BUBD_A"
        public string Category;                   // np. "BU" (drugi człon nazwy)
        public GeomType Type;                     // z końcówki nazwy
        public List<Feature> Features = new List<Feature>();
        public BBox Box = BBox.Empty;

        public RTree Index;           // R-drzewo tej warstwy

        public void BuildIndex()
        {
            Index = new RTree(Features);
        }

        // Ustawienia wyświetlania (na razie proste)
        public Color Color = Color.Black;
        public float LineWidth = 1f;
        public bool Visible = true;

        // Wyciąga kategorię i typ geometrii z nazwy, np. "OT_BUBD_A"
        public static Layer FromName(string name)
        {
            var parts = name.Split('_');            // ["OT","BUBD","A"]
            var layer = new Layer { Name = name };
            layer.Category = parts[1].Substring(0, 2);   // "BUBD" -> "BU"
            layer.Type = parts[2] switch
            {
                "P" => GeomType.Point,
                "L" => GeomType.Line,
                _   => GeomType.Polygon
            };
            return layer;
        }
    }
}