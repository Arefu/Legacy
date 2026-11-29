using DrGero.Engine;
using DrGero.Types;

namespace Dragon_Radar
{
    // ---- adding and deleting maps: right-click a map in the tree. A new map is either an EMPTY one that looks like the clicked map
    // (same tiles, collision and music; no doors, people, enemies, items or scripts) or a full copy. Deleting refuses while doors or warp
    // scripts still lead there. The game finds maps by (zone, area), so every map needs its own pair. See DrGero.Engine.MapTable. ----
    public partial class DragonRadarUI
    {
        private void BuildMapManagement()
        {
            mapTreeView.NodeMouseClick += (_, e) =>
            {
                if (e.Button != MouseButtons.Right || e.Node?.Tag is not MapEntry entry || _rom == null || _game == null) return;
                mapTreeView.SelectedNode = e.Node;
                var menu = new ContextMenuStrip();
                menu.Items.Add("New empty map that looks like this one...", null, (_, _) => NewMap(entry, blank: true));
                menu.Items.Add("Copy this map (everything on it)...", null, (_, _) => NewMap(entry, blank: false));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Delete this map...", null, (_, _) => DeleteMap(entry));
                menu.Show(mapTreeView, e.Location);
            };
        }

        private int IndexOfMap(MapEntry entry) => _game!.MapEntries.ToList().IndexOf(entry);

        private void NewMap(MapEntry from, bool blank)
        {
            if (_rom == null || _game == null) return;
            // Suggest the next free area in the same zone.
            int area = from.Area;
            while (area < 255 && MapTable.Find(_rom, from.Zone, area) >= 0) area++;
            using var form = new Form
            {
                Text = blank ? "New empty map" : "Copy map", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10),
            };
            var zoneBox = new NumericUpDown { Minimum = 0, Maximum = 254, Value = from.Zone, Width = 80 };
            var areaBox = new NumericUpDown { Minimum = 0, Maximum = 255, Value = Math.Min(255, area), Width = 80 };
            var note = new Label
            {
                AutoSize = true, MaximumSize = new Size(380, 0), ForeColor = SystemColors.GrayText,
                Text = (blank ? $"Looks like Zone {from.Zone} Area {from.Area} (same tiles, walls and music) but has nothing on it: no doors, people, enemies, " +
                               "items or scripts. Add a door to it from another map, or a warp script, so the player can get there."
                              : $"Everything on Zone {from.Zone} Area {from.Area} is copied, but its doors, scripts and layout are SHARED with the original until " +
                                "you change them here.") + " Every map needs its own zone and area numbers.",
            };
            var ok = new Button { Text = "Create", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
            grid.Controls.Add(new Label { Text = "Zone", AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); grid.Controls.Add(zoneBox);
            grid.Controls.Add(new Label { Text = "Area", AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); grid.Controls.Add(areaBox);
            grid.Controls.Add(note); grid.SetColumnSpan(note, 2);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            buttons.Controls.AddRange([cancel, ok]);
            grid.Controls.Add(buttons); grid.SetColumnSpan(buttons, 2);
            form.Controls.Add(grid);
            form.AcceptButton = ok; form.CancelButton = cancel;
            if (form.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                byte z = (byte)zoneBox.Value, a = (byte)areaBox.Value;
                int index = blank ? MapTable.AddBlank(_rom, IndexOfMap(from), z, a) : MapTable.AddEntryFromCopy(_rom, IndexOfMap(from), z, a, 1);
                _dirty = true;
                ReloadMapsAndSelect(z, a);
                statusLabel.Text = $"Added Zone {z} Area {a} ({(blank ? "empty" : "a copy")}). Save the ROM to keep it.";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
            {
                MessageBox.Show(ex.Message, "New map", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void DeleteMap(MapEntry entry)
        {
            if (_rom == null || _game == null) return;
            int index = IndexOfMap(entry);
            if (MapTable.WhyNotDelete(_rom, index) is { } why)
            {
                MessageBox.Show($"Zone {entry.Zone} Area {entry.Area} can't be deleted yet. {why}", "Delete map", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show($"Delete Zone {entry.Zone} Area {entry.Area}? Nothing leads there any more. A saved game made on this map would no longer load.",
                    "Delete map", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                MapTable.Delete(_rom, index);
                _dirty = true;
                ReloadMapsAndSelect(-1, -1);
                statusLabel.Text = $"Deleted Zone {entry.Zone} Area {entry.Area}. Save the ROM to keep it.";
            }
            catch (InvalidOperationException ex) { MessageBox.Show(ex.Message, "Delete map", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void ReloadMapsAndSelect(int zone, int area)
        {
            _game!.Load(_rom!);
            PopulateMapTree();
            var maps = new List<TreeNode>();
            CollectMapNodes(mapTreeView.Nodes, maps);
            var node = maps.FirstOrDefault(n => n.Tag is MapEntry m && m.Zone == zone && m.Area == area);
            if (node != null) { mapTreeView.SelectedNode = node; node.EnsureVisible(); }
        }
    }
}
