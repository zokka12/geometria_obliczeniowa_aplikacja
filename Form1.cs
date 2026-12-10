using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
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

            // ---------- pasek narzędzi ----------
            var tools = new ToolStrip();
            var btnOpen = new ToolStripButton("Otwórz powiat...");
            var btnZip = new ToolStripButton("Otwórz ZIP...");
            var btnFit = new ToolStripButton("Widok całości");
            var chkIndex = new ToolStripButton("Użyj indeksu") { CheckOnClick = true, Checked = true };
            var chkStyle = new ToolStripButton("Style mapowe") { CheckOnClick = true, Checked = true };
            var btnReport = new ToolStripButton("Raport kodów");
            var btnFind = new ToolStripButton("Znajdź obiekt...");

            btnOpen.Click += OpenFolder;
            btnZip.Click += (s, e) =>
            {
                using (var dlg = new OpenFileDialog { Filter = "Paczka BDOT10k (*.zip)|*.zip" })
                    if (dlg.ShowDialog() == DialogResult.OK) LoadZip(dlg.FileName);
            };
            btnFit.Click += (s, e) => map.ZoomToExtent();
            chkIndex.Click += (s, e) => { map.UseIndex = chkIndex.Checked; map.Invalidate(); };
            chkStyle.Click += (s, e) => { map.UseStyles = chkStyle.Checked; map.Invalidate(); };
            btnReport.Click += (s, e) => ReportCodes();
            btnFind.Click += (s, e) => FindObject();

            tools.Items.Add(btnOpen);
            tools.Items.Add(btnZip);
            tools.Items.Add(btnFit);
            tools.Items.Add(chkIndex);
            tools.Items.Add(chkStyle);
            tools.Items.Add(btnReport);
            tools.Items.Add(btnFind);

            // ---------- pasek stanu ----------
            status = new StatusStrip();
            lblCoords = new ToolStripStatusLabel("X: -   Y: -") { AutoSize = false, Width = 300 };
            lblInfo = new ToolStripStatusLabel("Wybierz folder lub ZIP z plikami GML");
            lblDraw = new ToolStripStatusLabel("");
            status.Items.Add(lblDraw);
            status.Items.Add(lblCoords);
            status.Items.Add(lblInfo);

            // ---------- mapa ----------
            map = new MapControl { Dock = DockStyle.Fill };
            map.CursorMoved += (x, y) => lblCoords.Text = $"X: {x:F2}   Y: {y:F2}";
            map.DrawStats += (n, ms, idx) =>
            {
                lblDraw.Text = $"Skala 1:{map.ScaleDenominator:F0} | narysowano {n} obiektów w {ms} ms (indeks: {(idx ? "tak" : "nie")})";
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

            // style mapowe z pliku JSON
            try
            {
                map.Styles = StyleManager.Load(Path.Combine(AppContext.BaseDirectory, "Styles", "styles.json"));
            }
            catch (Exception ex)
            {
                map.Styles = null;
                chkStyle.Checked = false;
                MessageBox.Show("Nie wczytano stylów (program użyje kolorów warstw):\n" + ex.Message);
            }

            // ---------- panel warstw ----------
            layerPanel = new LayerPanel();
            layerPanel.LayersChanged += () => map.Invalidate();

            // kolejność dodawania ma znaczenie dla Dock: mapa najpierw, potem paski
            Controls.Add(map);
            Controls.Add(layerPanel);
            Controls.Add(tools);
            Controls.Add(status);
        }

        // ===================== WCZYTYWANIE DANYCH =====================

        private void OpenFolder(object sender, EventArgs e)
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Wskaż folder z plikami GML powiatu";
                if (dlg.ShowDialog() != DialogResult.OK) return;
                LoadFolder(dlg.SelectedPath);
            }
        }

        private static bool IsGml(string name)
        {
            return name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith(".gml", StringComparison.OrdinalIgnoreCase);
        }

        // folder z plikami .xml / .gml (także w podfolderach)
        private void LoadFolder(string folder)
        {
            var sources = new List<(string name, Func<Stream> open)>();
            foreach (string f in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
            {
                if (!IsGml(f) || !Path.GetFileName(f).Contains("OT_")) continue;
                string p = f;
                Func<Stream> open = () => File.OpenRead(p);
                sources.Add((p, open));
            }
            LoadSources(sources);
        }

        // bezpośrednio paczka ZIP z Geoportalu
        private void LoadZip(string zipPath)
        {
            using (ZipArchive zip = ZipFile.OpenRead(zipPath))
            {
                var sources = new List<(string name, Func<Stream> open)>();
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    if (!IsGml(entry.Name) || !entry.Name.Contains("OT_")) continue;
                    ZipArchiveEntry e = entry;
                    Func<Stream> open = () => e.Open();
                    sources.Add((e.Name, open));
                }
                LoadSources(sources);      // archiwum musi być otwarte do końca wczytywania
            }
        }

        private void LoadSources(List<(string name, Func<Stream> open)> sources)
        {
            var sw = Stopwatch.StartNew();
            var layers = new List<Layer>();
            int errors = 0;

            Cursor = Cursors.WaitCursor;
            foreach (var src in sources)
            {
                try
                {
                    using (Stream s = src.open())
                    {
                        Layer l = GmlParser.LoadLayer(s, Path.GetFileNameWithoutExtension(src.name));
                        l.Color = ColorFor(l);
                        l.BuildIndex();
                        layers.Add(l);
                    }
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

        // ===================== POMOCNICZE =====================

        // stały kolor wg kategorii (tryb bez stylów mapowych)
        private static Color ColorFor(Layer l)
        {
            switch (l.Category)
            {
                case "BU": return Color.Firebrick;
                case "PT": return Color.FromArgb(140, 200, 120);
                case "SW": return Color.RoyalBlue;
                case "SK": return Color.FromArgb(120, 120, 120);
                case "KU": return Color.FromArgb(230, 190, 90);
                case "AD": return Color.Purple;
                case "TC": return Color.FromArgb(90, 160, 90);
                case "SU": return Color.OrangeRed;
                default: return Color.Gray;
            }
        }

        // ===================== WYSZUKIWANIE OBIEKTÓW PO OPISIE =====================

        private class Hit { public string Class, Code, Label; public override string ToString() { return $"{Label}   [{Class}, {Code}]"; } }

        private string findClass, findCode;     // ostatnio wyszukiwany rodzaj obiektu
        private int findIndex = -1;             // numer ostatnio pokazanego obiektu

        // "Kościół" -> "kosciol": małe litery, bez polskich znaków
        private static string Fold(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.ToLowerInvariant().Replace('ł', 'l');
            var sb = new System.Text.StringBuilder();
            foreach (char c in s.Normalize(System.Text.NormalizationForm.FormD))
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            return sb.ToString();
        }

        private string AskText(string title, string prompt)
        {
            using (var f = new Form())
            {
                f.Text = title; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent;
                f.MaximizeBox = false; f.MinimizeBox = false; f.ClientSize = new Size(360, 100);
                var lbl = new Label { Text = prompt, Left = 10, Top = 10, Width = 340 };
                var tb = new TextBox { Left = 10, Top = 35, Width = 340 };
                var ok = new Button { Text = "Szukaj", Left = 190, Top = 65, Width = 80, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Anuluj", Left = 275, Top = 65, Width = 75, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
            }
        }

        private Hit ChooseHit(List<Hit> hits)
        {
            using (var f = new Form())
            {
                f.Text = "Wybierz rodzaj obiektu"; f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = false; f.MinimizeBox = false;
                f.ClientSize = new Size(520, 300);
                var lb = new ListBox { Left = 10, Top = 10, Width = 500, Height = 245 };
                foreach (Hit h in hits) lb.Items.Add(h);
                lb.SelectedIndex = 0;
                var ok = new Button { Text = "Pokaż", Left = 340, Top = 262, Width = 80, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Anuluj", Left = 430, Top = 262, Width = 80, DialogResult = DialogResult.Cancel };
                lb.DoubleClick += (s, e) => { if (lb.SelectedItem != null) f.DialogResult = DialogResult.OK; };
                f.Controls.AddRange(new Control[] { lb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? lb.SelectedItem as Hit : null;
            }
        }

        // Wpisujesz słowo (np. "kościół"), program szuka go w opisach kodów kartograficznych,
        // a potem przybliża mapę na kolejny obiekt tego rodzaju (każde kliknięcie = następny obiekt).
        private void FindObject()
        {
            if (map.Layers == null || map.Layers.Count == 0 || map.Styles == null)
            {
                MessageBox.Show("Najpierw wczytaj dane i style.");
                return;
            }
            string text = AskText("Znajdź obiekt", "Wpisz słowo (np. kościół, kaplica, stacja):");
            if (string.IsNullOrWhiteSpace(text)) return;
            string q = Fold(text.Trim());

            // 1. szukamy słowa w opisach kodów
            var hits = new List<Hit>();
            var seen = new HashSet<string>();
            foreach (StyleLayer sl in map.Styles.Layers)
                foreach (var kv in sl.Labels)
                    if (Fold(kv.Value).Contains(q) && seen.Add(sl.Class + "|" + kv.Key))
                        hits.Add(new Hit { Class = sl.Class, Code = kv.Key, Label = kv.Value });
            if (hits.Count == 0) { MessageBox.Show("Nie znaleziono opisu zawierającego: " + text); return; }

            Hit hit = hits.Count == 1 ? hits[0] : ChooseHit(hits);
            if (hit == null) return;

            // 2. zbieramy obiekty tej klasy z danym kodem
            var found = new List<Feature>();
            foreach (Layer l in map.Layers)
            {
                if (l.Name != hit.Class) continue;
                foreach (Feature f in l.Features)
                    if (f.Attrs.TryGetValue("kodKarto10k", out string k) && k == hit.Code) found.Add(f);
            }
            if (found.Count == 0) { MessageBox.Show($"W wczytanych danych nie ma obiektów: {hit.Label}"); return; }

            // 3. kolejny obiekt przy ponownym wyszukaniu tego samego rodzaju
            if (hit.Class == findClass && hit.Code == findCode) findIndex = (findIndex + 1) % found.Count;
            else { findClass = hit.Class; findCode = hit.Code; findIndex = 0; }

            Feature target = found[findIndex];
            // uwaga: warstwa musi być włączona w panelu warstw, a skala 1:2000 mieści się w zakresie symboli
            map.ZoomToFeature(target, 2000);
            lblInfo.Text = $"{hit.Label}: obiekt {findIndex + 1} z {found.Count}  (szukaj ponownie, aby zobaczyć następny)";
        }

        // raport: jakie kody kodKarto10k występują w każdej klasie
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