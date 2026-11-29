using DrGero;
using DrGero.Engine;
using DrGero.IO;

namespace DBZKit
{
    /// <summary>
    /// Gameplay > Story flags: every story flag (0-407), a name you give it, where the game sets, clears and checks it, and which are free
    /// for new quests. See DrGero.Engine.StoryFlags.
    /// </summary>
    internal sealed class FlagsPage : SessionPage
    {
        private readonly ListView _list = NewList();
        private readonly TextBox _filter = new() { Dock = DockStyle.Top, PlaceholderText = "Find a flag (number, name or place)..." };
        private readonly CheckBox _onlyFree = new() { Text = "Only free flags", AutoSize = true };
        private readonly TextBox _name = new() { Width = 320 };
        private readonly Label _title = new() { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Margin = new Padding(3, 6, 3, 2) };
        private readonly TextBox _sites = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 620, Height = 360, BackColor = SystemColors.Window };
        private List<StoryFlags.Site> _all = [];
        private string[] _names = [];
        private int _flag = -1;
        private bool _filling;

        public FlagsPage(EditSession session) : base(session)
        {
            Text = "Story flags";
            _list.Columns.Add("Flag", 50); _list.Columns.Add("Name", 170); _list.Columns.Add("Set", 40); _list.Columns.Add("Checked", 60); _list.Columns.Add("First used", 200);
            _list.SelectedIndexChanged += (_, _) => { if (!_filling && _list.SelectedItems.Count == 1) { Flush(); Show((int)_list.SelectedItems[0].Tag!); } };
            _filter.TextChanged += (_, _) => FillList();
            _onlyFree.CheckedChanged += (_, _) => FillList();
            var nextFree = new Button { Text = "Next free flag", AutoSize = true };
            nextFree.Click += (_, _) =>
            {
                if (StoryFlags.Free(_all).FirstOrDefault(f => f >= StoryFlags.FirstFree && _names[f].Length == 0, -1) is int f and >= 0)
                { _filter.Text = ""; _onlyFree.Checked = false; Select(f); }
            };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) };
            bar.Controls.AddRange([nextFree, _onlyFree]);
            var left = new Panel { Dock = DockStyle.Left, Width = 560, Padding = new Padding(6) };
            left.Controls.Add(_list); left.Controls.Add(_filter); left.Controls.Add(bar);

            _name.TextChanged += (_, _) => { if (!_filling && _flag >= 0) { int f = _flag; Later("name", () => WriteName(f)); } };
            var form = Form2();
            Row(form, "Name", _name);
            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 4, 6, 6) };
            right.Controls.AddRange([_title, form, Heading("Where the game uses it"), _sites,
                Note("Names are only for you (kept in the ROM by DBZKit; the game ignores them). Flags 307-407 are unused by the game: use them for new " +
                     "quests, gates and events (Zenkai: SetStoryFlag / ClearStoryFlag / StackTestStoryFlag). Flags 408 and up are not story flags: they " +
                     "are the \"visited this area\" bits the game sets on every map, so don't use them. Places only show when the flag is a fixed number.", 620)]);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        protected override void Fill()
        {
            _all = StoryFlags.Scan(Rom!);
            _names = StoryFlags.ReadNames(Rom!);
            FillList();
            var bad = _all.Where(s => s.Flag >= StoryFlags.VisitedAlias).Select(s => s.Flag).Distinct().ToList();
            Status.ForeColor = bad.Count > 0 ? Color.DarkRed : SystemColors.GrayText;
            Status.Text = $"{_all.Select(s => s.Flag).Where(f => f < StoryFlags.Count).Distinct().Count()} of {StoryFlags.Count} story flags used, {StoryFlags.Free(_all).Count} free."
                + (bad.Count > 0 ? $" WARNING: scripts use flag(s) {string.Join(", ", bad.Take(8))}, which are visited-area bits (the game sets them when you enter a map). An older DBZKit put level gates there; re-place those gates." : "");
            if (_flag >= 0) Show(_flag);
        }

        private void FillList()
        {
            if (Rom == null) return;
            string f = _filter.Text.Trim();
            var bySite = _all.ToLookup(s => s.Flag);
            _filling = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            for (int i = 0; i < StoryFlags.Count; i++)
            {
                var s = bySite[i].ToList();
                if (_onlyFree.Checked && s.Count > 0) continue;
                string first = s.FirstOrDefault()?.Where ?? (i >= StoryFlags.FirstFree ? "free" : "unused");
                if (f.Length > 0 && i.ToString() != f && !_names[i].Contains(f, StringComparison.OrdinalIgnoreCase) && !s.Any(x => x.Where.Contains(f, StringComparison.OrdinalIgnoreCase))) continue;
                var item = new ListViewItem([i.ToString(), _names[i], s.Count(x => x.Kind != StoryFlags.Use.Checks).ToString(), s.Count(x => x.Kind == StoryFlags.Use.Checks).ToString(), first]) { Tag = i, Selected = i == _flag };
                if (s.Count == 0) item.ForeColor = SystemColors.GrayText;
                _list.Items.Add(item);
            }
            _list.EndUpdate();
            _filling = false;
        }

        private void Select(int flag)
        {
            foreach (ListViewItem it in _list.Items) if ((int)it.Tag! == flag) { it.Selected = true; it.EnsureVisible(); return; }
        }

        private void Show(int flag)
        {
            _flag = flag;
            _filling = true;
            _name.Text = _names[flag];
            _filling = false;
            var s = _all.Where(x => x.Flag == flag).ToList();
            _title.Text = $"Flag {flag}" + (s.Count == 0 ? (flag >= StoryFlags.FirstFree ? "  (free)" : "  (unused)") : "");
            string Lines(StoryFlags.Use k, string head) => s.Any(x => x.Kind == k) ? head + Environment.NewLine + string.Join(Environment.NewLine, s.Where(x => x.Kind == k).Select(x => "   " + x.Where).Distinct()) + Environment.NewLine + Environment.NewLine : "";
            _sites.Text = s.Count == 0 ? "Nothing in the game uses this flag." :
                Lines(StoryFlags.Use.Sets, "Set by:") + Lines(StoryFlags.Use.Clears, "Cleared by:") + Lines(StoryFlags.Use.Checks, "Checked by:");
        }

        private void WriteName(int flag)
        {
            if (Rom == null) return;
            StoryFlags.WriteName(Rom, flag, _name.Text);
            _names[flag] = _name.Text.Trim();
            foreach (ListViewItem it in _list.Items) if ((int)it.Tag! == flag) it.SubItems[1].Text = _names[flag];
            Commit($"flag {flag}'s name.");
        }
    }

    /// <summary>
    /// Gameplay > Level-ups: EXP needed per level, how much each party slot's STR/POW/END grows, and the HP / EP growth all slots share.
    /// See DrGero.Engine.LevelUps.
    /// </summary>
    internal sealed class LevelUpPage : SessionPage
    {
        private readonly ListView _slots = NewList();
        private readonly NumericUpDown[] _min = new NumericUpDown[3], _max = new NumericUpDown[3];
        private readonly NumericUpDown _hpMin = Dec(), _hpMax = Dec(), _epMin = Num(255), _epMax = Num(255), _cap = Num(1020, 4), _scale = Num(400, 10);
        private readonly DataGridView _grid = new()
        {
            Width = 700, Height = 360, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = SystemColors.Window, SelectionMode = DataGridViewSelectionMode.CellSelect,
        };
        private bool _filling;

        private static NumericUpDown Dec() => new() { DecimalPlaces = 2, Minimum = 0, Maximum = 100, Increment = 0.5m, Width = 80 };
        private static NumericUpDown Pts() => new() { DecimalPlaces = 2, Minimum = 0, Maximum = 255, Increment = 0.25m, Width = 80 };

        public LevelUpPage(EditSession session) : base(session)
        {
            Text = "Level-ups";
            _slots.Columns.Add("Party slot", 200);
            _slots.SelectedIndexChanged += (_, _) => { if (!_filling && _slots.SelectedIndices.Count == 1) { Flush(); ShowSlot(); } };
            var left = new Panel { Dock = DockStyle.Left, Width = 230, Padding = new Padding(6) };
            left.Controls.Add(_slots);

            var growth = Form2();
            for (int s = 0; s < 3; s++)
            {
                _min[s] = Pts(); _max[s] = Pts();
                var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                line.Controls.AddRange([_min[s], Caption("to"), _max[s], Caption("points per level")]);
                Row(growth, LevelUps.StatNames[s] + " grows by", line);
                _min[s].ValueChanged += (_, _) => Changed("growth");
                _max[s].ValueChanged += (_, _) => Changed("growth");
            }
            var shared = Form2();
            var hp = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            hp.Controls.AddRange([_hpMin, Caption("% to"), _hpMax, Caption("% per level")]);
            Row(shared, "Max HP grows by", hp);
            var ep = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            ep.Controls.AddRange([_epMin, Caption("to"), _epMax, Caption("per level")]);
            Row(shared, "Max EP grows by", ep);
            Row(shared, "STR / POW / END can't go above", _cap);
            foreach (var b in new[] { _hpMin, _hpMax, _epMin, _epMax, _cap }) b.ValueChanged += (_, _) => Changed("shared");

            var scaleLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            var apply = new Button { Text = "Scale all levels", AutoSize = true };
            _scale.Value = 100;
            apply.Click += (_, _) => ScaleExp();
            scaleLine.Controls.AddRange([Caption("EXP needed x"), _scale, Caption("%"), apply]);

            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Level", ReadOnly = true, FillWeight = 40 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Total EXP needed", FillWeight = 90 });
            foreach (var h in new[] { "Max HP", "Max EP", "STR", "POW", "END" }) _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h + " (about)", ReadOnly = true, FillWeight = 60 });
            _grid.CellValueChanged += (_, e) => { if (!_filling && e.ColumnIndex == 1) Changed("exp"); };
            _grid.DataError += (_, e) => e.ThrowException = false;

            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 4, 6, 6) };
            right.Controls.AddRange([Heading("This slot's growth"), growth,
                Heading("Every slot"), shared,
                Heading("Levels"), scaleLine, _grid,
                Note("Each level-up adds a random amount between the two numbers. The stats columns show the average for this slot from its new-game stats " +
                     "(Party page). Total EXP must go up every level; level 1 needs 0. Max level is 50. Changes save into the working ROM as you make them.", 700)]);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        protected override string? Unsupported(ROM rom) => RosterTables.IsSupportedRom(rom) && LevelUps.IsSupported(rom) ? null : "Level-ups need the US ROM (ALFE).";

        private int Slot => _slots.SelectedIndices.Count > 0 ? _slots.SelectedIndices[0] : 0;

        protected override void Fill()
        {
            var party = RosterTables.ReadDefaultParty(Rom!);
            var rows = RosterTables.ReadDisplayRows(Rom!);
            int keep = Slot;
            _filling = true;
            _slots.Items.Clear();
            for (int s = 0; s < party.Count; s++)
                _slots.Items.Add($"Slot {s + 1}: {(party[s].DisplayIndex < rows.Count ? CharacterName(rows[party[s].DisplayIndex].SpriteId) : "?")}");
            var (hpMin, hpMax) = LevelUps.ReadHp(Rom!);
            var (epMin, epMax) = LevelUps.ReadEp(Rom!);
            _hpMin.Value = (decimal)Math.Round(hpMin, 2); _hpMax.Value = (decimal)Math.Round(hpMax, 2);
            _epMin.Value = epMin; _epMax.Value = epMax;
            _cap.Value = Math.Clamp(LevelUps.ReadStatCap(Rom!), 4, 1020);
            _filling = false;
            _slots.Items[Math.Min(keep, _slots.Items.Count - 1)].Selected = true;
            ShowSlot();
        }

        private void ShowSlot()
        {
            _filling = true;
            var g = LevelUps.ReadGrowth(Rom!, Slot);
            for (int s = 0; s < 3; s++) { _min[s].Value = Math.Min(255, g[s].Min / 256m); _max[s].Value = Math.Min(255, g[s].Max / 256m); }
            _filling = false;
            FillGrid();
        }

        private void FillGrid()
        {
            _filling = true;
            var rows = LevelUps.Preview(Rom!, Slot);
            if (_grid.Rows.Count != rows.Count) { _grid.Rows.Clear(); foreach (var _ in rows) _grid.Rows.Add(); }
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                _grid.Rows[i].SetValues(r.Level, r.Exp, Math.Round(r.Hp), Math.Round(r.Ep), r.Stats[0].ToString("0.#"), r.Stats[1].ToString("0.#"), r.Stats[2].ToString("0.#"));
            }
            _filling = false;
        }

        private void Changed(string what)
        {
            if (_filling) return;
            int slot = Slot;
            Later("levels-" + what, () => Write(what, slot));
        }

        private void Write(string what, int slot)
        {
            if (Rom == null) return;
            if (what == "growth")
                LevelUps.WriteGrowth(Rom, slot, [.. Enumerable.Range(0, 3).Select(s => ((int)Math.Round(_min[s].Value * 256), (int)Math.Round(Math.Max(_min[s].Value, _max[s].Value) * 256)))]);
            else if (what == "shared")
            {
                LevelUps.WriteHp(Rom, (double)_hpMin.Value, (double)Math.Max(_hpMin.Value, _hpMax.Value));
                LevelUps.WriteEp(Rom, (int)_epMin.Value, (int)Math.Max(_epMin.Value, _epMax.Value));
                LevelUps.WriteStatCap(Rom, (int)_cap.Value);
            }
            else
            {
                var exp = new List<int>();
                foreach (DataGridViewRow r in _grid.Rows)
                    if (!int.TryParse(r.Cells[1].Value?.ToString()?.Replace(",", ""), out int v)) { Status.ForeColor = Color.DarkRed; Status.Text = $"Not saved: level {r.Index + 1}'s EXP isn't a number."; return; }
                    else exp.Add(v);
                if (LevelUps.CheckExp(exp) is { } why) { Status.ForeColor = Color.DarkRed; Status.Text = "Not saved: " + why; return; }
                LevelUps.WriteExp(Rom, exp);
            }
            if (slot == Slot) FillGrid();
            Commit(what == "growth" ? $"slot {slot + 1}'s growth." : what == "shared" ? "HP / EP growth and the stat cap." : "the EXP table.");
        }

        private void ScaleExp()
        {
            if (Rom == null) return;
            Flush();
            double k = (double)_scale.Value / 100;
            var exp = LevelUps.ReadExp(Rom).Select(v => (int)Math.Min(int.MaxValue, Math.Round(v * k))).ToList();
            for (int i = 1; i < exp.Count; i++) exp[i] = Math.Max(exp[i], exp[i - 1] + 1);
            LevelUps.WriteExp(Rom, exp);
            _scale.Value = 100;
            FillGrid();
            Commit($"EXP needed scaled to {k:P0}.");
        }
    }
}
