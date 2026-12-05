using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace projekt_bdot10k
{
    public partial class Form1 : Form
    {
        private LayerPanel layerPanel;
        private ToolStripStatusLabel lblDraw;
        private MapControl map;
        private StatusStrip status;
        private ToolStripStatusLabel lblCoords, lblInfo;

        public Form1()
        {
            InitializeComponent();
            Text = "Przeglądarka BDOT10k";
            Width = 1200; Height = 800;

            // pasek narzędzi
            var tools = new ToolStrip();
            var btnOpen = new ToolStripButton("Otwórz powiat...");
            var btnFit = new ToolStripButton("Widok całości");
            var chkIndex = new ToolStripButton("Użyj indeksu") { CheckOnClick = true, Checked = true };
            chkIndex.Click += (s, e) => { map.UseIndex = chkIndex.Checked; map.Invalidate(); };
            tools.Items.Add(chkIndex);
            btnOpen.Click += OpenFolder;
            btnFit.Click += (s, e) => map.ZoomToExtent();
            tools.Items.Add(btnOpen);
            tools.Items.Add(btnFit);


            var btnReport = new ToolStripButton("Raport kodów");
            btnReport.Click += (s, e) => ReportCodes();
            tools.Items.Add(btnReport);

            // pasek stanu
            status = new StatusStrip();
            lblCoords = new ToolStripStatusLabel("X: -   Y: -") { AutoSize = false, Width = 300 };
            lblInfo = new ToolStripStatusLabel("Wybierz folder z plikami GML");
            lblDraw = new ToolStripStatusLabel("");
            status.Items.Add(lblDraw);
            status.Items.Add(lblCoords);
            status.Items.Add(lblInfo);

            // mapa
            map = new MapControl { Dock = DockStyle.Fill };
            map.CursorMoved += (x, y) => lblCoords.Text = $"X: {x:F2}   Y: {y:F2}";
            map.DrawStats += (n, ms, idx) =>
            {
                lblDraw.Text = $"Narysowano {n} obiektów w {ms} ms (indeks: {(idx ? "tak" : "nie")})";
            };
            map.FeatureIdentified += f =>
            {
                if (f == null) { lblInfo.Text = "Brak obiektu w tym miejscu"; return; }

                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"Klasa: {f.Layer.Name}");
                sb.AppendLine($"Typ geometrii: {f.Layer.Type}");
                sb.AppendLine($"gml:id: {f.Id}");
                sb.AppendLine(new string('-', 40));
                foreach (var kv in f.Attrs) sb.AppendLine($"{kv.Key}: {kv.Value}");
                MessageBox.Show(sb.ToString(), "Atrybuty obiektu", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };

            layerPanel = new LayerPanel();
            layerPanel.LayersChanged += () => map.Invalidate();
            // kolejność dodawania ma znaczenie dla Dock: mapa najpierw, potem paski
            Controls.Add(map);
            Controls.Add(layerPanel);
            Controls.Add(tools);
            Controls.Add(status);
        }

        private void OpenFolder(object sender, EventArgs e)
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Wskaż folder z plikami GML powiatu";
                if (dlg.ShowDialog() != DialogResult.OK) return;
                LoadFolder(dlg.SelectedPath);
            }
        }

        private void LoadFolder(string folder)
        {
            // szukamy również w podfolderach
            string[] files = Directory.GetFiles(folder, "*.xml", SearchOption.AllDirectories);
            var sw = Stopwatch.StartNew();
            var layers = new List<Layer>();
            int errors = 0;

            Cursor = Cursors.WaitCursor;
            foreach (string file in files)
            {
                if (!Path.GetFileName(file).Contains("OT_")) continue;
                try
                {
                    Layer l = GmlParser.LoadLayer(file);
                    l.Color = ColorFor(l);
                    l.BuildIndex();
                    layers.Add(l);
                }
                catch { errors++; }
                lblInfo.Text = $"Wczytano {layers.Count} warstw...";
                status.Refresh();
            }
            Cursor = Cursors.Default;
            layerPanel.SetLayers(layers);
            map.SetLayers(layers);
            int total = 0; foreach (var l in layers) total += l.Features.Count;
            lblInfo.Text = $"Warstw: {layers.Count}, obiektów: {total}, wczytano w {sw.ElapsedMilliseconds} ms, błędów: {errors}";
        }

        // stały kolor wg kategorii (drugi człon nazwy)
        private static Color ColorFor(Layer l)
        {
            switch (l.Category)
            {
                case "BU": return Color.Firebrick;          // budynki
                case "PT": return Color.FromArgb(140, 200, 120); // pokrycie terenu
                case "SW": return Color.RoyalBlue;          // wody
                case "SK": return Color.FromArgb(120, 120, 120); // komunikacja
                case "KU": return Color.FromArgb(230, 190, 90);  // kompleksy użytkowania
                case "AD": return Color.Purple;             // podział administracyjny
                case "TC": return Color.FromArgb(90, 160, 90);   // tereny chronione
                case "SU": return Color.OrangeRed;          // sieć uzbrojenia
                default:   return Color.Gray;
            }
        }
        private void ReportCodes()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var l in map.Layers)
            {
                var counts = new SortedDictionary<string, int>();
                foreach (var f in l.Features)
                {
                    string k = f.Attrs.TryGetValue("kodKarto10k", out var v) ? v : "(brak)";
                    counts[k] = counts.TryGetValue(k, out int c) ? c + 1 : 1;
                }
                sb.AppendLine($"{l.Name} ({l.Features.Count})");
                foreach (var kv in counts) sb.AppendLine($"    {kv.Key}: {kv.Value}");
            }
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "kody_karto10k.txt");
            File.WriteAllText(path, sb.ToString());
            MessageBox.Show("Zapisano: " + path);
        }
    }
}
