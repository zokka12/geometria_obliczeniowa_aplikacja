using System;
using System.Globalization;
using System.IO;
using System.Xml;

namespace projekt_bdot10k
{
    public static class GmlParser
    {
        private const string GmlNs = "http://www.opengis.net/gml/3.2";

        // Wczytuje jeden plik GML do warstwy, strumieniowo.
        public static Layer LoadLayer(string path)
        {
            using (var fs = File.OpenRead(path))
                return LoadLayer(fs, Path.GetFileNameWithoutExtension(path));
        }

        // wersja strumieniowa: działa dla pliku z dysku i dla wpisu w archiwum ZIP
        public static Layer LoadLayer(Stream stream, string fileName)
        {
            int pos = fileName.IndexOf("OT_");
            string layerName = pos >= 0 ? fileName.Substring(pos) : fileName;
            Layer layer = Layer.FromName(layerName);

            var settings = new XmlReaderSettings
            {
                IgnoreWhitespace = true,
                IgnoreComments = true,
                DtdProcessing = DtdProcessing.Ignore
            };

            using (XmlReader r = XmlReader.Create(stream, settings))
            {
                while (r.ReadToFollowing("featureMember", GmlNs))
                {
                    r.Read();
                    if (r.NodeType != XmlNodeType.Element) continue;

                    Feature f = ReadFeature(r, layer);
                    layer.Features.Add(f);
                    layer.Box = layer.Box.Union(f.Box);
                }
            }
            return layer;
        }                              // wejście do <ot:OT_...>
                
        private static Feature ReadFeature(XmlReader r, Layer layer)
        {
            var f = new Feature { Layer = layer, Id = r.GetAttribute("id", GmlNs) };
            int depth = r.Depth;

            r.Read();
            while (r.Depth > depth)
            {
                if (r.NodeType != XmlNodeType.Element) { r.Read(); continue; }

                if (r.LocalName == "geometria")
                {
                    ReadGeometry(r, f);
                }
                else
                {
                    string name = r.LocalName;
                    string value = r.ReadElementContentAsString();
                    f.Attrs[name] = value;
                }
            }
            return f;
        }

        private static void ReadGeometry(XmlReader r, Feature f)
        {
            int depth = r.Depth;
            Part current = null;
            r.Read();

            while (r.Depth > depth)
            {
                if (r.NodeType != XmlNodeType.Element) { r.Read(); continue; }

                switch (r.LocalName)
                {
                    case "Point":
                    case "LineString":
                    case "Curve":
                    case "Polygon":
                    case "PolygonPatch":
                        current = new Part();
                        f.Parts.Add(current);
                        r.Read();
                        break;

                    case "pos":
                    case "posList":
                        if (current == null)
                        {
                            current = new Part();
                            f.Parts.Add(current);
                        }
                        double[] xy = ParseNumbers(r.ReadElementContentAsString());
                        current.Rings.Add(xy);
                        for (int i = 0; i + 1 < xy.Length; i += 2)
                            f.Box = f.Box.Extend(xy[i], xy[i + 1]);
                        break;

                    default:
                        r.Read();
                        break;
                }
            }
        }

        private static double[] ParseNumbers(string text)
        {
            string[] tokens = text.Split(new[] { ' ', '\t', '\r', '\n' },
                                         StringSplitOptions.RemoveEmptyEntries);
            var result = new double[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
                result[i] = double.Parse(tokens[i], CultureInfo.InvariantCulture);
            return result;
        }
    }
}