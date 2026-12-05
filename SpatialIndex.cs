using System;
using System.Collections.Generic;

namespace projekt_bdot10k
{
    // Węzeł R-drzewa. Liść trzyma obiekty (Items), węzeł wewnętrzny trzyma dzieci (Children).
    public class RNode
    {
        public BBox Box = BBox.Empty;
        public List<RNode> Children;      // null w liściu
        public List<Feature> Items;       // null w węźle wewnętrznym
    }

    // R-drzewo budowane jednorazowo metodą STR (Sort-Tile-Recursive).
    public class RTree
    {
        private const int NodeSize = 16;  // maks. liczba elementów w węźle
        private RNode root;

        public RTree(List<Feature> features)
        {
            if (features.Count == 0) return;

            // Poziom 0: obiekty -> liście
            var nodes = new List<RNode>();
            foreach (var group in Tile(features, f => f.Box))
            {
                var leaf = new RNode { Items = group };
                foreach (var f in group) leaf.Box = leaf.Box.Union(f.Box);
                nodes.Add(leaf);
            }

            // Kolejne poziomy: węzły -> węzły nadrzędne, aż zostanie korzeń
            while (nodes.Count > 1)
            {
                var parents = new List<RNode>();
                foreach (var group in Tile(nodes, n => n.Box))
                {
                    var p = new RNode { Children = group };
                    foreach (var n in group) p.Box = p.Box.Union(n.Box);
                    parents.Add(p);
                }
                nodes = parents;
            }
            root = nodes[0];
        }

        // Jeden krok STR: dzieli listę na paczki po NodeSize elementów
        private static List<List<T>> Tile<T>(List<T> items, Func<T, BBox> box)
        {
            int n = items.Count;
            int groupCount = (int)Math.Ceiling(n / (double)NodeSize);   // ile paczek
            int stripCount = (int)Math.Ceiling(Math.Sqrt(groupCount));  // ile pionowych pasów
            int perStrip = stripCount * NodeSize;                       // ile elementów w pasie

            // 1) sortowanie po środku w X
            var sorted = new List<T>(items);
            sorted.Sort((a, b) => Center(box(a), true).CompareTo(Center(box(b), true)));

            var result = new List<List<T>>();
            for (int s = 0; s < n; s += perStrip)
            {
                int len = Math.Min(perStrip, n - s);
                var strip = sorted.GetRange(s, len);

                // 2) w pasie sortowanie po środku w Y
                strip.Sort((a, b) => Center(box(a), false).CompareTo(Center(box(b), false)));

                // 3) cięcie pasa na paczki
                for (int i = 0; i < strip.Count; i += NodeSize)
                    result.Add(strip.GetRange(i, Math.Min(NodeSize, strip.Count - i)));
            }
            return result;
        }

        private static double Center(BBox b, bool useX) =>
            useX ? (b.MinX + b.MaxX) / 2 : (b.MinY + b.MaxY) / 2;

        // Zapytanie: wszystkie obiekty, których BBox przecina prostokąt 'area'
        public void Query(BBox area, List<Feature> result)
        {
            if (root != null) Search(root, area, result);
        }

        private void Search(RNode node, BBox area, List<Feature> result)
        {
            if (!node.Box.Intersects(area)) return;        // cała gałąź poza widokiem

            if (node.Items != null)                        // liść
            {
                foreach (var f in node.Items)
                    if (f.Box.Intersects(area)) result.Add(f);
            }
            else                                           // węzeł wewnętrzny
            {
                foreach (var c in node.Children) Search(c, area, result);
            }
        }
    }
}