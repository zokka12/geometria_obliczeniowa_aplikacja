using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace projekt_bdot10k
{
    public class LayerPanel : Panel
    {
        private TreeView tree;
        private Button btnColor, btnWidth;
        private NumericUpDown numWidth;

        // informuje okno, że trzeba przerysować mapę
        public event Action LayersChanged;

        // nazwy kategorii (drugi człon nazwy klasy)
        private static readonly Dictionary<string, string> CategoryNames = new Dictionary<string, string>
        {
            {"AD","Podział administracyjny"}, {"BU","Budynki i budowle"}, {"KU","Kompleksy użytkowania"},
            {"OI","Inne obiekty"}, {"PT","Pokrycie terenu"}, {"RT","Rzeźba terenu"},
            {"SK","Komunikacja"}, {"SU","Sieć uzbrojenia"}, {"SW","Sieć wodna"}, {"TC","Tereny chronione"}
        };

        public LayerPanel()
        {
            Width = 260;
            Dock = DockStyle.Left;

            tree = new TreeView
            {
                Dock = DockStyle.Fill,
                CheckBoxes = true,
                DrawMode = TreeViewDrawMode.OwnerDrawText,   // żeby narysować próbkę koloru
                ShowLines = false
            };
            tree.DrawNode += DrawNode;
            tree.AfterCheck += AfterCheck;
            tree.NodeMouseDoubleClick += (s, e) => PickColor(e.Node);

            // dolny pasek: kolor i grubość zaznaczonej warstwy
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36 };
            btnColor = new Button { Text = "Kolor...", Width = 70 };
            btnColor.Click += (s, e) => PickColor(tree.SelectedNode);
            numWidth = new NumericUpDown { Minimum = 1, Maximum = 10, DecimalPlaces = 1, Increment = 0.5M, Value = 1, Width = 55 };
            btnWidth = new Button { Text = "Grubość", Width = 70 };
            btnWidth.Click += (s, e) => SetWidth(tree.SelectedNode, (float)numWidth.Value);
            bottom.Controls.Add(btnColor);
            bottom.Controls.Add(numWidth);
            bottom.Controls.Add(btnWidth);

            Controls.Add(tree);
            Controls.Add(bottom);
        }

        // budujemy drzewo: kategoria -> warstwy
        public void SetLayers(List<Layer> layers)
        {
            tree.BeginUpdate();
            tree.Nodes.Clear();

            var groups = new SortedDictionary<string, TreeNode>();
            foreach (Layer l in layers)
            {
                if (!groups.TryGetValue(l.Category, out TreeNode group))
                {
                    string name = CategoryNames.ContainsKey(l.Category) ? CategoryNames[l.Category] : l.Category;
                    group = new TreeNode($"{l.Category} - {name}") { Checked = true };
                    groups[l.Category] = group;
                }
                var node = new TreeNode(l.Name) { Tag = l, Checked = l.Visible };
                group.Nodes.Add(node);
            }
            foreach (var g in groups.Values) tree.Nodes.Add(g);
            tree.EndUpdate();
        }

        // checkbox: warstwa albo cała kategoria
        private bool updating;
        private void AfterCheck(object sender, TreeViewEventArgs e)
        {
            if (updating) return;
            updating = true;
            if (e.Node.Tag is Layer l) l.Visible = e.Node.Checked;
            else foreach (TreeNode child in e.Node.Nodes)      // kliknięto kategorię
            {
                child.Checked = e.Node.Checked;
                ((Layer)child.Tag).Visible = e.Node.Checked;
            }
            updating = false;
            LayersChanged?.Invoke();
        }

        private void PickColor(TreeNode node)
        {
            if (node == null) return;
            using (var dlg = new ColorDialog { FullOpen = true })
            {
                var first = FirstLayer(node);
                if (first != null) dlg.Color = first.Color;
                if (dlg.ShowDialog() != DialogResult.OK) return;
                foreach (Layer l in LayersOf(node)) l.Color = dlg.Color;
            }
            tree.Invalidate();
            LayersChanged?.Invoke();
        }

        private void SetWidth(TreeNode node, float w)
        {
            if (node == null) return;
            foreach (Layer l in LayersOf(node)) l.LineWidth = w;
            LayersChanged?.Invoke();
        }

        // dla węzła-warstwy: ta jedna warstwa; dla kategorii: wszystkie jej warstwy
        private IEnumerable<Layer> LayersOf(TreeNode node)
        {
            if (node.Tag is Layer l) { yield return l; yield break; }
            foreach (TreeNode c in node.Nodes) yield return (Layer)c.Tag;
        }
        private Layer FirstLayer(TreeNode node)
        {
            foreach (Layer l in LayersOf(node)) return l;
            return null;
        }

        // rysowanie nazwy z kolorową próbką
        private void DrawNode(object sender, DrawTreeNodeEventArgs e)
        {
            Rectangle b = e.Bounds;
            if (e.Node.Tag is Layer l)
            {
                using (var br = new SolidBrush(l.Color))
                    e.Graphics.FillRectangle(br, b.X, b.Y + 2, 12, b.Height - 4);
                e.Graphics.DrawRectangle(Pens.Gray, b.X, b.Y + 2, 12, b.Height - 4);
                TextRenderer.DrawText(e.Graphics, e.Node.Text, tree.Font, new Point(b.X + 16, b.Y + 1), tree.ForeColor);
            }
            else
                TextRenderer.DrawText(e.Graphics, e.Node.Text, tree.Font, new Point(b.X, b.Y + 1), tree.ForeColor);
        }
    }
}