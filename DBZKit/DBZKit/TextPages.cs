using DrGero;
using DrGero.Engine;
using DrGero.IO;

namespace DBZKit
{
    /// <summary>
    /// Editors > Text: every string in the game's main string table (menus, party names, item and technique names and descriptions,
    /// location names), editable in place, plus "Add a string" for new items/maps to use. Dialogue lives in the map scripts (Dragon
    /// Radar / Legacy) and Scouter text on the Scouter page. See DrGero.Engine.GameText.
    /// </summary>
    internal sealed class TextPage : SessionPage
    {
        private readonly ListView _list = NewList();
        private readonly TextBox _filter = new() { Dock = DockStyle.Top, PlaceholderText = "Find text..." };
        private readonly TextBox _text = new() { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Width = 560, Height = 140, Font = new Font("Segoe UI", 10f) };
        private readonly Label _title = new() { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), UseMnemonic = false, Margin = new Padding(3, 6, 3, 2) };
        private readonly Label _info = new() { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, UseMnemonic = false };
        private Dictionary<int, List<string>> _maps = [];
        private Dictionary<int, List<string>> _items = [];
        private bool _filling;
        private int _index = -1;

        public TextPage(EditSession session) : base(session)
        {
            Text = "Text";
            _list.Columns.Add("#", 45); _list.Columns.Add("What", 140); _list.Columns.Add("Text", 330);
            _list.SelectedIndexChanged += (_, _) => { if (!_filling && _list.SelectedItems.Count == 1) { Flush(); Show((int)_list.SelectedItems[0].Tag!); } };
            _filter.TextChanged += (_, _) => FillList();
            var add = new Button { Text = "Add a string", AutoSize = true };
            add.Click += (_, _) => AddString();
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) };
            bar.Controls.Add(add);
            var left = new Panel { Dock = DockStyle.Left, Width = 540, Padding = new Padding(6) };
            left.Controls.Add(_list); left.Controls.Add(_filter); left.Controls.Add(bar);

            _text.TextChanged += (_, _) => { if (!_filling && _index >= 0) { int i = _index; Later("text", () => Write(i)); } };
            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 4, 6, 6) };
            right.Controls.AddRange([_title, _text, _info,
                Note("Saved into the working ROM as you type. Press Enter for a new line. %d and %s are filled in by the game (a number, a name): keep them. " +
                     "Menus have little room, so long text may run off the screen. Strings shared by several entries are split automatically, so only this one changes.", 560)]);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        protected override string? Unsupported(ROM rom) => GameText.IsSupported(rom) ? null : "The text editor needs the US ROM (ALFE): its string table wasn't found.";

        protected override void Fill()
        {
            _maps = [];
            foreach (var m in MapTable.ReadEntries(Rom!))
            {
                int i = (int)m.MapNameIndex;
                if (!_maps.TryGetValue(i, out var l)) _maps[i] = l = [];
                string where = $"Zone {m.Zone} Area {m.Area}";
                if (!l.Contains(where)) l.Add(where);
            }
            _items = Items.UsersOfText(Rom!);
            FillList();
            if (_index >= 0 && _index < GameText.Count(Rom!)) Show(_index);
            Status.Text = $"{GameText.Count(Rom!)} strings.";
        }

        private static string OneLine(string s) => s.Replace("\n", " / ");

        private void FillList()
        {
            if (Rom == null) return;
            string f = _filter.Text.Trim();
            _filling = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            for (int i = 0, n = GameText.Count(Rom); i < n; i++)
            {
                string t = GameText.Read(Rom, i), kind = GameText.Kind(i);
                if (f.Length > 0 && !t.Contains(f, StringComparison.OrdinalIgnoreCase) && !kind.Contains(f, StringComparison.OrdinalIgnoreCase) && i.ToString() != f) continue;
                _list.Items.Add(new ListViewItem([i.ToString(), kind, OneLine(t)]) { Tag = i, Selected = i == _index });
            }
            _list.EndUpdate();
            _filling = false;
        }

        private void Show(int index)
        {
            _index = index;
            _filling = true;
            _text.Text = GameText.Read(Rom!, index).Replace("\n", Environment.NewLine);
            _filling = false;
            _title.Text = $"#{index}: {GameText.Kind(index)}";
            var used = new List<string>();
            if (_maps.TryGetValue(index, out var m)) used.Add("name of " + string.Join(", ", m.Take(6)) + (m.Count > 6 ? $" (+{m.Count - 6})" : ""));
            if (_items.TryGetValue(index, out var it)) used.Add(string.Join(", ", it));
            var shared = GameText.SharedWith(Rom!, index);
            _info.Text = (used.Count > 0 ? "Used as: " + string.Join("; ", used) + ". " : index >= GameText.OriginalCount ? "Not used by anything yet: pick it as an item's or a map's text. " : "")
                + (shared.Count > 0 ? $"Shares its text with #{string.Join(", #", shared)} (editing gives this one its own copy)." : "");
        }

        private void Write(int index)
        {
            if (Rom == null || index != _index) return;
            GameText.Write(Rom, index, _text.Text);
            foreach (ListViewItem it in _list.Items) if ((int)it.Tag! == index) it.SubItems[2].Text = OneLine(GameText.Read(Rom, index));
            Commit($"text #{index}.");
        }

        private void AddString()
        {
            if (Rom == null) return;
            Flush();
            int i = GameText.Add(Rom, "New text");
            _filter.Text = "";
            FillList();
            foreach (ListViewItem it in _list.Items) if ((int)it.Tag! == i) { it.Selected = true; it.EnsureVisible(); }
            Show(i);
            _text.Focus(); _text.SelectAll();
            Commit($"added text #{i}.");
        }
    }

    /// <summary>
    /// Gameplay > Scouter: the 128 Scouter pages (name, description, which enemy type / character each describes, portrait).
    /// See DrGero.Engine.ScouterPages.
    /// </summary>
    internal sealed class ScouterPage : SessionPage
    {
        private readonly ListView _list = NewList();
        private readonly TextBox _filter = new() { Dock = DockStyle.Top, PlaceholderText = "Find a page..." };
        private readonly TextBox _name = new() { Width = 300 };
        private readonly TextBox _desc = new() { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Width = 560, Height = 220, Font = new Font("Segoe UI", 10f) };
        private readonly ComboBox _enemy = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300, MaxDropDownItems = 20 };
        private readonly NumericUpDown _sprite = Num(255), _portrait = Num(255);
        private readonly PictureBox _pic = new() { Width = 48, Height = 48, SizeMode = PictureBoxSizeMode.Zoom };
        private readonly Label _info = new() { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, UseMnemonic = false };
        private readonly Label _count = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 7, 3, 3) };
        private readonly Button _separate = new() { Text = "Give this page its own text", AutoSize = true };
        private bool _filling;
        private int _index = -1;

        private sealed record EnemyChoice(int Stat, string Text) { public override string ToString() => Text; }

        public ScouterPage(EditSession session) : base(session)
        {
            Text = "Scouter";
            _list.Columns.Add("#", 40); _list.Columns.Add("Name", 170); _list.Columns.Add("Enemy type", 150); _list.Columns.Add("Sprite", 50);
            _list.SelectedIndexChanged += (_, _) => { if (!_filling && _list.SelectedItems.Count == 1) { Flush(); Show((int)_list.SelectedItems[0].Tag!); } };
            _filter.TextChanged += (_, _) => FillList();
            var left = new Panel { Dock = DockStyle.Left, Width = 450, Padding = new Padding(6) };
            left.Controls.Add(_list); left.Controls.Add(_filter);

            var form = Form2();
            Row(form, "Name", _name);
            var descLine = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            descLine.Controls.AddRange([_desc, _count]);
            Row(form, "Description", descLine);
            Row(form, "Describes enemy type", _enemy);
            var spriteLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            spriteLine.Controls.AddRange([_sprite, _pic]);
            Row(form, "Picture (sprite)", spriteLine);
            Row(form, "Portrait (0 = none)", _portrait);

            _name.TextChanged += (_, _) => Edited("name");
            _desc.TextChanged += (_, _) => { _count.Text = $"{_desc.Text.Length} characters (the game's longest is about 600)"; Edited("desc"); };
            _enemy.SelectedIndexChanged += (_, _) => Edited("numbers");
            _sprite.ValueChanged += (_, _) => { _pic.Image = SpriteIcon((int)_sprite.Value); Edited("numbers"); };
            _portrait.ValueChanged += (_, _) => Edited("numbers");
            _separate.Click += (_, _) =>
            {
                if (Rom == null || _index < 0) return;
                Flush();
                ScouterPages.Separate(Rom, Profile!, _index);
                Show(_index);
                Commit($"Scouter page #{_index} has its own text now.");
            };

            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 4, 6, 6) };
            right.Controls.AddRange([Heading("Scouter page"), form, _info, _separate,
                Note("Saved into the working ROM as you type. An enemy shows the FIRST page that describes its enemy type; an enemy type no page describes " +
                     "can't be scanned (new enemy types made on the Enemies page need a page pointed at them). Characters in cutscenes are matched by sprite. " +
                     "Pages next to each other that share the same name show as one page with variants, so their text is shared.", 560)]);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        protected override string? Unsupported(ROM rom) =>
            Profile is { } p && ScouterPages.IsSupported(rom, p) && RosterTables.IsSupportedRom(rom) ? null : "The Scouter editor needs the US ROM (ALFE).";

        private string EnemyName(int stat) => EnemyStats.Read(Rom!, Profile!, stat) is { } e ? $"#{stat} {EnemyStats.Name(Rom!, Profile!, e) ?? "Enemy"} (HP {e.Hp:N0})" : $"#{stat}";

        protected override void Fill()
        {
            _filling = true;
            _enemy.Items.Clear();
            for (int i = 0, n = EnemyStats.Count(Rom!, Profile!); i < n; i++)
                if (!EnemyStats.IsEmpty(Rom!, Profile!, i)) _enemy.Items.Add(new EnemyChoice(i, EnemyName(i)));
            _filling = false;
            FillList();
            if (_index >= 0) Show(_index);
        }

        private void FillList()
        {
            if (Rom == null) return;
            string f = _filter.Text.Trim();
            _filling = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var p in ScouterPages.ReadAll(Rom, Profile!))
            {
                if (f.Length > 0 && !p.Name.Contains(f, StringComparison.OrdinalIgnoreCase) && !p.Description.Contains(f, StringComparison.OrdinalIgnoreCase)) continue;
                _list.Items.Add(new ListViewItem([p.Index.ToString(), p.Name, $"#{p.Stat}", p.Sprite.ToString()]) { Tag = p.Index, Selected = p.Index == _index });
            }
            _list.EndUpdate();
            _filling = false;
        }

        private void Show(int index)
        {
            _index = index;
            var p = ScouterPages.Read(Rom!, Profile!, index);
            _filling = true;
            _name.Text = p.Name;
            _desc.Text = p.Description.Replace("\n", Environment.NewLine);
            _count.Text = $"{p.Description.Length} characters (the game's longest is about 600)";
            _enemy.SelectedItem = _enemy.Items.Cast<EnemyChoice>().FirstOrDefault(c => c.Stat == p.Stat);
            _sprite.Value = Math.Clamp(p.Sprite, 0, 255); _pic.Image = SpriteIcon(p.Sprite);
            _portrait.Value = Math.Clamp(p.Portrait, 0, 255);
            _filling = false;
            var all = ScouterPages.ReadAll(Rom!, Profile!);
            int sharing = all.Count(o => o.Index != index && o.NamePtr == p.NamePtr);
            int first = ScouterPages.ForEnemy(Rom!, Profile!, p.Stat);
            _info.Text = (sharing > 0 ? $"Shares its name and text with {sharing} other entr{(sharing == 1 ? "y" : "ies")} (variants of one page): editing the text changes them too. " : "")
                + (first != index ? $"Enemies of type #{p.Stat} show page #{first} ({all[first].Name}) instead, because it comes first." : $"Enemies of type #{p.Stat} show this page.");
            _separate.Visible = sharing > 0;
        }

        private void Edited(string what)
        {
            if (_filling || _index < 0) return;
            int i = _index;
            Later("scouter-" + what, () => Write(i, what));
        }

        private void Write(int index, string what)
        {
            if (Rom == null || index != _index) return;
            if (what == "name") ScouterPages.SetText(Rom, Profile!, index, 0, _name.Text.Trim());
            else if (what == "desc") ScouterPages.SetText(Rom, Profile!, index, 4, _desc.Text);
            else ScouterPages.SetNumbers(Rom, Profile!, index, (int)_sprite.Value, (int)_portrait.Value,
                _enemy.SelectedItem is EnemyChoice c ? c.Stat : ScouterPages.Read(Rom, Profile!, index).Stat);
            foreach (ListViewItem it in _list.Items)
                if ((int)it.Tag! == index) { var p = ScouterPages.Read(Rom, Profile!, index); it.SubItems[1].Text = p.Name; it.SubItems[2].Text = $"#{p.Stat}"; it.SubItems[3].Text = p.Sprite.ToString(); }
            Commit($"Scouter page #{index}.");
        }
    }
}
