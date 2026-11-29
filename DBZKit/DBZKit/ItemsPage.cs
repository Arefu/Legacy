using DrGero;
using DrGero.Engine;
using DrGero.IO;
using DrGero.Rendering;

namespace DBZKit
{
    /// <summary>
    /// Gameplay > Items: every item's name, description, how many you can carry, whether it goes into the bag, what using it does,
    /// and which enemies drop it; new items as copies (up to the game's limit) and deleting added ones. See DrGero.Engine.Items.
    /// </summary>
    internal sealed class ItemsPage : SessionPage
    {
        private readonly ListView _list = NewList();
        private readonly ImageList _icons = new() { ImageSize = new Size(32, 32), ColorDepth = ColorDepth.Depth32Bit };
        private readonly TextBox _name = new() { Width = 300 };
        private readonly TextBox _desc = new() { Multiline = true, AcceptsReturn = true, Width = 420, Height = 70 };
        private readonly NumericUpDown _max = Num(255, 1);
        private readonly CheckBox _stored = new() { Text = "Goes into the bag (untick: used the moment it's picked up)", AutoSize = true };
        private readonly CheckBox _holdUp = new() { Text = "Hold it up when picked up", AutoSize = true };
        private readonly ComboBox _use = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        private readonly Label _droppedBy = new() { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, UseMnemonic = false };
        private readonly PictureBox _pic = new() { Width = 64, Height = 64, SizeMode = PictureBoxSizeMode.Zoom };
        private readonly Button _delete = new() { Text = "Delete", AutoSize = true };
        private readonly Label _title = new() { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), UseMnemonic = false, Margin = new Padding(3, 6, 3, 2) };
        private List<Items.Item> _items = [];
        private Dictionary<int, List<string>> _drops = [];
        private int _id = -1;
        private bool _filling;

        private sealed record UseChoice(uint Fn, string Text) { public override string ToString() => Text; }

        public ItemsPage(EditSession session) : base(session)
        {
            Text = "Items";
            _list.Columns.Add("Item", 190); _list.Columns.Add("Carry", 50); _list.Columns.Add("When used", 210);
            _list.SmallImageList = _icons;
            _list.SelectedIndexChanged += (_, _) => { if (!_filling && _list.SelectedItems.Count == 1) { Flush(); Show((int)_list.SelectedItems[0].Tag!); } };
            var copy = new Button { Text = "New item (copy of selected)", AutoSize = true };
            copy.Click += (_, _) => AddItem();
            _delete.Click += (_, _) => DeleteItem();
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) };
            bar.Controls.AddRange([copy, _delete]);
            var left = new Panel { Dock = DockStyle.Left, Width = 490, Padding = new Padding(6) };
            left.Controls.Add(_list); left.Controls.Add(bar);

            var form = Form2();
            Row(form, "Name", _name);
            Row(form, "Description", _desc);
            Row(form, "Most you can carry", _max);
            Row(form, "", _stored);
            Row(form, "", _holdUp);
            Row(form, "When used from the menu", _use);
            _name.TextChanged += (_, _) => Edited("name");
            _desc.TextChanged += (_, _) => Edited("desc");
            foreach (var c in new Control[] { _max, _stored, _holdUp, _use })
                switch (c)
                {
                    case NumericUpDown n: n.ValueChanged += (_, _) => Edited("fields"); break;
                    case CheckBox b: b.CheckedChanged += (_, _) => Edited("fields"); break;
                    case ComboBox x: x.SelectedIndexChanged += (_, _) => Edited("fields"); break;
                }

            var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            head.Controls.AddRange([_pic, _title]);
            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 4, 6, 6) };
            right.Controls.AddRange([head, form, Heading("Dropped by"), _droppedBy,
                Note("Saved into the working ROM as you type. What an item does when used is the game's code for that item: a new item can heal fully " +
                     "like a Senzu Bean, or be a key item (can't be used); the stat and HP/EP effects only work for the items they were made for. " +
                     $"The game has room for {Items.MaxCount} items in the save file. Enemies' drops are set on the Enemies page; give items in scripts with " +
                     "Zenkai PickUpItem.", 560)]);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        protected override string? Unsupported(ROM rom) => Items.IsSupported(rom) && GameText.IsSupported(rom) ? null : "The item editor needs the US ROM (ALFE).";

        protected override void Fill()
        {
            _items = Items.ReadAll(Rom!);
            // Which enemy types drop each item (from their drop scripts).
            _drops = [];
            var maps = MapTable.ReadEntries(Rom!);
            for (int s = 0, n = EnemyStats.Count(Rom!, Profile!); s < n; s++)
            {
                if (EnemyStats.IsEmpty(Rom!, Profile!, s)) continue;
                var (rows, _, _, total) = Drops.ForType(Rom!, maps, s);
                if (rows == null || total == 0) continue;
                string who = EnemyStats.Read(Rom!, Profile!, s) is { } e ? EnemyStats.Name(Rom!, Profile!, e) ?? $"Enemy {s}" : $"Enemy {s}";
                foreach (var r in rows.Where(r => r.Item >= 0))
                {
                    if (!_drops.TryGetValue(r.Item, out var l)) _drops[r.Item] = l = [];
                    string text = $"{who} (#{s}) {r.Chance}%";
                    if (!l.Contains(text)) l.Add(text);
                }
            }
            _filling = true;
            _list.BeginUpdate();
            _list.Items.Clear(); _icons.Images.Clear();
            foreach (var it in _items)
            {
                _icons.Images.Add(Fit(ItemIconReader.GetIcon(Rom!, Profile!, it.Id), new Size(32, 32)));
                _list.Items.Add(new ListViewItem([$"{it.Id} {it.Name}", it.Max.ToString(), Items.UseText(it.OnUse)], it.Id) { Tag = it.Id, Selected = it.Id == _id });
            }
            _list.EndUpdate();
            _filling = false;
            Status.Text = $"{_items.Count} of {Items.MaxCount} items.";
            if (_id >= 0 && _id < _items.Count) Show(_id);
        }

        private void Show(int id)
        {
            _id = id;
            var it = _items[id];
            _filling = true;
            _title.Text = $"Item {id}: {it.Name}";
            _pic.Image = ItemIconReader.GetIcon(Rom!, Profile!, id);
            _name.Text = it.Name;
            _desc.Text = it.Description.Replace("\n", Environment.NewLine);
            _max.Value = Math.Clamp(it.Max, 1, 255);
            _stored.Checked = it.Stored; _holdUp.Checked = it.HoldUp;
            _use.Items.Clear();
            // Only effects that work for any item, plus its own.
            var choices = new List<UseChoice> { new(0, Items.UseText(0)), new(Items.SenzuUse, Items.UseText(Items.SenzuUse)) };
            if (it.OnUse is not 0 and not Items.SenzuUse) choices.Insert(0, new UseChoice(it.OnUse, Items.UseText(it.OnUse) + " (its own)"));
            _use.Items.AddRange([.. choices]);
            _use.SelectedItem = choices.First(c => c.Fn == it.OnUse);
            _delete.Enabled = id == _items.Count - 1 && id >= Items.OriginalCount;
            _droppedBy.Text = _drops.TryGetValue(id, out var d) ? string.Join(", ", d.Take(12)) + (d.Count > 12 ? $" and {d.Count - 12} more" : "") : "No enemy drops it.";
            _filling = false;
        }

        private void Edited(string what)
        {
            if (_filling || _id < 0) return;
            int id = _id;
            Later("item-" + what, () => Write(id, what));
        }

        private void Write(int id, string what)
        {
            if (Rom == null || id >= Items.Count(Rom)) return;
            var it = Items.Read(Rom, id);
            if (what == "name") GameText.Write(Rom, it.NameText, _name.Text.Trim());
            else if (what == "desc") GameText.Write(Rom, it.DescText, _desc.Text);
            else Items.Write(Rom, it with { Max = (int)_max.Value, Stored = _stored.Checked, HoldUp = _holdUp.Checked, OnUse = (_use.SelectedItem as UseChoice)?.Fn ?? it.OnUse });
            _items[id] = Items.Read(Rom, id);
            foreach (ListViewItem li in _list.Items)
                if ((int)li.Tag! == id) { li.SubItems[0].Text = $"{id} {_items[id].Name}"; li.SubItems[1].Text = _items[id].Max.ToString(); li.SubItems[2].Text = Items.UseText(_items[id].OnUse); }
            _title.Text = $"Item {id}: {_items[id].Name}";
            Commit($"item {id} ({_items[id].Name}).");
        }

        private void AddItem()
        {
            if (Rom == null || _id < 0) return;
            Flush();
            try
            {
                string from = _items[_id].Name;
                int id = Items.Add(Rom, _id);
                _id = id;
                Fill();
                foreach (ListViewItem li in _list.Items) if ((int)li.Tag! == id) { li.Selected = true; li.EnsureVisible(); }
                Commit($"New item {id}, a copy of {from}: give it out with Zenkai PickUpItem({id}), a map pickup in Dragon Radar, or an enemy drop.");
            }
            catch (InvalidOperationException ex) { Status.ForeColor = Color.DarkRed; Status.Text = ex.Message; }
        }

        private void DeleteItem()
        {
            if (Rom == null || _id < 0) return;
            if (MessageBox.Show($"Delete item {_id} ({_items[_id].Name})? Scripts, pickups or drops that give it would give nothing.", "Delete item", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { Items.DeleteLast(Rom); _id--; Fill(); Commit("Deleted the last item."); }
            catch (InvalidOperationException ex) { Status.ForeColor = Color.DarkRed; Status.Text = ex.Message; }
        }
    }
}
