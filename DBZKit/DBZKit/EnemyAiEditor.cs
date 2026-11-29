using DrGero;
using DrGero.Engine;
using DrGero.IO;
using DrGero.Quests;

namespace DBZKit
{
    /// <summary>
    /// Gameplay > Enemies. Pick an enemy type on the left; the right shows it in plain terms (stats, how it moves, its attacks) and
    /// every change is written into the working ROM a moment later (File > Save As writes the file). The "AI tree" tab shows the
    /// game's own behaviour trees for anything the plain view can't express. Stats and AI belong to the stat entry, so a change
    /// applies to every enemy of that type. See src/DBZLOG2/docs/enemy_ai.md, DrGero/EnemyAI.cs and DrGero/EnemyDesign.cs.
    /// </summary>
    internal sealed class EnemyAiEditor : SessionPage
    {
        // ---- left: the enemy list ------------------------------------------------------------------------------------------
        private readonly ListView _enemies = NewList();
        private readonly TextBox _filter = new() { Dock = DockStyle.Top, PlaceholderText = "Find an enemy or an attack..." };

        // ---- right: header + two views -------------------------------------------------------------------------------------
        private readonly Label _title = new() { Dock = DockStyle.Top, Height = 30, Padding = new Padding(6, 6, 6, 0), Font = new Font("Segoe UI", 13f, FontStyle.Bold), UseMnemonic = false };
        private readonly Label _subtitle = new() { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(900, 0), Padding = new Padding(8, 2, 6, 0), ForeColor = SystemColors.GrayText, UseMnemonic = false };
        private readonly TabControl _views = new() { Dock = DockStyle.Fill };

        // Stats (stat entry; damage taken shown as a percentage, 128 = 100%).
        private readonly NumericUpDown _hp = Num(999999), _exp = Num(9999999), _str = Num(255), _pow = Num(255), _end = Num(255), _physTaken = Num(200), _kiTaken = Num(200);

        // Behaviour in plain words (DrGero.EnemyDesign word tables and ready-made styles); written a moment after each change.
        private readonly ComboBox _style = Words(["Custom (as set below)", .. EnemyDesign.Styles.Select(s => $"{s.Name}: {s.Text}")], 360);
        private readonly ComboBox _movement = Words(EnemyDesign.MovementWords), _speed = Words(EnemyDesign.SpeedWords.Select(w => w.Word)),
                                  _sight = Words(EnemyDesign.SightWords.Select(w => w.Word));
        private sealed record AttackRow(string Attack, CheckBox Use, ComboBox Often, Label Sprite, LinkLabel Fix);
        private readonly List<AttackRow> _attackRows = [];
        private readonly ToolTip _tips = new();
        private readonly Label _behaviourWarning = new() { AutoSize = true, MaximumSize = new Size(820, 0), ForeColor = Color.DarkGoldenrod, Visible = false, Margin = new Padding(3, 6, 3, 2), UseMnemonic = false };
        private readonly Panel _special = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Visible = false, BackColor = Color.FromArgb(255, 246, 220), Padding = new Padding(8), Margin = new Padding(3, 8, 3, 8) };
        private readonly Label _specialText = new() { AutoSize = true, MaximumSize = new Size(800, 0), UseMnemonic = false };
        private readonly FlowLayoutPanel _behaviourBox = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        private EnemyDesign? _design;
        private bool _simpleUnlocked; // the user chose to replace an AI with special moves by a plain design

        private static ComboBox Words(IEnumerable<string> words, int width = 200)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, MaxDropDownItems = 12 };
            c.Items.AddRange([.. words]);
            return c;
        }

        private int _stat = -1;
        private bool _filling;

        // One read of every AI state per load; reachability and attack summaries are worked out from it.
        private readonly Dictionary<int, AIState> _stateCache = [];
        private Dictionary<int, List<int>> _reachByStat = [];
        private Dictionary<int, SortedSet<int>> _sprites = [];
        private Dictionary<int, List<string>> _maps = [];
        // Attacks cutscene scripts make characters do (ScriptScan.ScriptedAttacks), read once per Fill.
        private List<(int Character, int Opcode, string Where)> _scripted = [];
        private readonly FlowLayoutPanel _cutscene = ProblemPanel();
        private Dictionary<int, int> _placed = [];

        public EnemyAiEditor(EditSession session) : base(session)
        {
            Text = "Enemies";
            _enemies.Columns.Add("Enemy", 150); _enemies.Columns.Add("HP", 60); _enemies.Columns.Add("Attacks", 210); _enemies.Columns.Add("#", 36); _enemies.Columns.Add("Where", 150);
            _enemies.SelectedIndexChanged += (_, _) => { if (!_filling && _enemies.SelectedItems.Count == 1) { Flush(); SelectEnemy((int)_enemies.SelectedItems[0].Tag!); } };
            _filter.TextChanged += (_, _) => FillList();
            var left = new Panel { Dock = DockStyle.Left, Width = 470, Padding = new Padding(6) };
            var copy = new Button { Text = "New enemy (copy of selected)", AutoSize = true };
            copy.Click += (_, _) => CopyEnemy();
            _deleteEnemy.Click += (_, _) => DeleteEnemy();
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) };
            bar.Controls.AddRange([copy, _deleteEnemy]);
            left.Controls.Add(_enemies); left.Controls.Add(_filter); left.Controls.Add(bar);

            var simple = new TabPage("Stats & behaviour");
            simple.Controls.Add(BuildSimple());
            var tree = new TabPage("AI tree (advanced)");
            tree.Controls.Add(BuildTreeView());
            _views.TabPages.Add(simple); _views.TabPages.Add(tree);

            var right = new Panel { Dock = DockStyle.Fill };
            right.Controls.Add(_views); right.Controls.Add(_subtitle); right.Controls.Add(_title);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        protected override string? Unsupported(ROM rom) =>
            EnemyAI.IsSupported(rom) && Profile is { ScouterStatsOffset: not 0 } ? null : "Enemy editing needs the US ROM (ALFE): its AI table wasn't found in this one.";

        // ---- loading -------------------------------------------------------------------------------------------------------
        private AIState State(int s)
        {
            if (!_stateCache.TryGetValue(s, out var st)) _stateCache[s] = st = EnemyAI.ReadState(Rom!, s);
            return st;
        }

        private List<int> Reachable(int start)
        {
            int count = EnemyAI.Count(Rom!);
            var order = new List<int>();
            var seen = new HashSet<int>();
            var todo = new Queue<int>([start]);
            while (todo.Count > 0)
            {
                int s = todo.Dequeue();
                if (s < 0 || s >= count || !seen.Add(s)) continue;
                order.Add(s);
                foreach (int t in EnemyAI.Targets(State(s))) todo.Enqueue(t);
            }
            return order;
        }

        private string Attacks(int stat) => string.Join(", ", _reachByStat[stat]
            .SelectMany(s => State(s).Behaviour.SelfAndDescendants().Concat(State(s).WhenHit.SelfAndDescendants()))
            .Where(n => n.Role == AINodeRole.Attack).Select(n => Pretty(n.Name)).Distinct().Order());

        private string Name(int stat) =>
            EnemyStats.Read(Rom!, Profile!, stat) is { } e ? EnemyStats.Name(Rom!, Profile!, e) ?? $"Enemy {stat}" : $"Enemy {stat}";

        protected override void Fill()
        {
            _stateCache.Clear();
            _reachByStat = [];
            for (int s = 0, n = EnemyStats.Count(Rom!, Profile!); s < n; s++)
                if (!EnemyStats.IsEmpty(Rom!, Profile!, s)) _reachByStat[s] = Reachable(EnemyAI.StartState(Rom!, Profile!, s));
            var placed = EnemyDesign.PlacedEnemies(Rom!);
            _sprites = EnemyDesign.SpritesByStat(placed);
            _scripted = ScriptScan.ScriptedAttacks(Rom!);
            _maps = EnemyDesign.MapsByStat(Rom!);
            _placed = EnemyDesign.PlacedByStat(placed);
            FillList();
            if (_stat >= 0 && _reachByStat.ContainsKey(_stat)) SelectEnemy(_stat);
            else { _title.Text = "Pick an enemy"; _subtitle.Text = ""; _views.Enabled = false; }
        }

        private void FillList()
        {
            if (Rom == null || _reachByStat.Count == 0) return;
            string f = _filter.Text.Trim();
            _filling = true;
            _enemies.BeginUpdate();
            _enemies.Items.Clear();
            foreach (var s in _reachByStat.Keys)
            {
                string name = Name(s), attacks = Attacks(s);
                if (f.Length > 0 && !name.Contains(f, StringComparison.OrdinalIgnoreCase) && !attacks.Contains(f, StringComparison.OrdinalIgnoreCase)) continue;
                var e = EnemyStats.Read(Rom, Profile!, s)!.Value;
                _enemies.Items.Add(new ListViewItem([name, e.Hp.ToString("N0"), attacks.Length > 0 ? attacks : "-", s.ToString(), Where(s)]) { Tag = s, Selected = s == _stat });
            }
            _enemies.EndUpdate();
            _filling = false;
        }

        private void UpdateListRow(int stat)
        {
            foreach (ListViewItem it in _enemies.Items)
                if ((int)it.Tag! == stat)
                {
                    it.SubItems[1].Text = EnemyStats.Read(Rom!, Profile!, stat)!.Value.Hp.ToString("N0");
                    it.SubItems[2].Text = Attacks(stat) is { Length: > 0 } a ? a : "-";
                }
        }

        private string Where(int stat) => _maps.TryGetValue(stat, out var l) ? string.Join(", ", l) : "";

        // Several entries can share a name (Cell has 10): the Scouter finds an enemy's page by comparing its stat-entry pointer
        // (GetScouterIndexEntry), so every fight that has its own Scouter page has its own entry, even when the numbers are the same.
        private string Namesakes(int stat)
        {
            string name = Name(stat);
            var others = _reachByStat.Keys.Where(s => s != stat && Name(s) == name).ToList();
            if (others.Count == 0) return "";
            return $" One of {others.Count + 1} entries named {name}, one per fight with its own Scouter page (the game tells pages apart by entry), so " +
                   $"changing this one only changes this fight. Others: {string.Join("; ", others.Select(s => $"#{s} {Where(s)}".TrimEnd()))}.";
        }

        // ---- add / copy / delete enemy types --------------------------------------------------------------------------------
        private readonly Button _deleteEnemy = new() { Text = "Delete", AutoSize = true, Enabled = false };

        // A new stat entry, a copy of the selected one (stats, damage taken, AI, defeat behaviour). Placed enemies are given a type in
        // Dragon Radar (enemy Properties > Enemy type).
        private void CopyEnemy()
        {
            if (Rom == null || _stat < 0) return;
            Flush();
            try
            {
                int from = _stat;
                int index = EnemyStats.AddEntry(Rom, Profile!, MapTable.ReadEntries(Rom), from);
                Fill();
                SelectInList(index);
                Commit($"New enemy type {index}, a copy of {Name(from)} (#{from}). Place it with Dragon Radar: click an enemy > Enemy type.");
            }
            catch (InvalidOperationException ex) { Status.ForeColor = Color.DarkRed; Status.Text = ex.Message; }
        }

        private void DeleteEnemy()
        {
            if (Rom == null || _stat < 0) return;
            string name = Name(_stat);
            if (EnemyStats.WhyNotDelete(Rom, Profile!, MapTable.ReadEntries(Rom), _stat) is { } why) { Status.ForeColor = Color.DarkRed; Status.Text = $"Can't delete {name}: {why}"; return; }
            if (MessageBox.Show($"Delete enemy type #{_stat} ({name})?", "Delete enemy type", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                EnemyStats.Delete(Rom, Profile!, MapTable.ReadEntries(Rom), _stat);
                int was = _stat;
                _stat = -1;
                Fill();
                Commit($"Deleted enemy type #{was} ({name}).");
            }
            catch (InvalidOperationException ex) { Status.ForeColor = Color.DarkRed; Status.Text = ex.Message; }
        }

        private void SelectInList(int stat)
        {
            foreach (ListViewItem it in _enemies.Items)
                if ((int)it.Tag! == stat) { it.Selected = true; it.EnsureVisible(); return; }
            SelectEnemy(stat);
        }

        private void SelectEnemy(int stat)
        {
            _deleteEnemy.Enabled = stat >= EnemyStats.StockCount; // the game's own types can't be deleted; DeleteEnemy says why if it's in use
            _stat = stat;
            _views.Enabled = true;
            int placed = _placed.GetValueOrDefault(stat);
            _title.Text = Name(stat);
            _subtitle.Text = (placed == 0 ? "Not placed on any map (scripts may still spawn it)." :
                $"{placed} placed ({Where(stat)}). A change here applies to all of them.") + Namesakes(stat)
                + (ScouterPages.IsSupported(Rom!, Profile!) ? ScouterPages.ForEnemy(Rom!, Profile!, stat) is int page and >= 0
                    ? $" Scouter page #{page} ({ScouterPages.Read(Rom!, Profile!, page).Name})."
                    : " No Scouter page describes it, so it can't be scanned (point one at it on the Scouter page)." : "");
            _filling = true;
            if (EnemyStats.Read(Rom!, Profile!, stat) is { } e)
            {
                _hp.Value = Math.Clamp(e.Hp, 0, (int)_hp.Maximum); _exp.Value = Math.Clamp(e.Exp, 0, (int)_exp.Maximum);
                _str.Value = e.Str; _pow.Value = e.Pow; _end.Value = e.End;
                var (phys, ki) = EnemyStats.DamageTaken(Rom!, Profile!, stat);
                _physTaken.Value = Math.Clamp((int)Math.Round(phys * 100.0 / 128), 0, 200);
                _kiTaken.Value = Math.Clamp((int)Math.Round(ki * 100.0 / 128), 0, 200);
            }
            _filling = false;
            LoadDesign();
            LoadDrops();
            LoadTree();
        }

        // ---- drops (DrGero.Engine.Drops): one roll per defeat, rows tried in order -------------------------------------------
        private readonly DataGridView _drops = new()
        {
            Width = 760, Height = 170, AllowUserToAddRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = SystemColors.Window, MultiSelect = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
        };
        private readonly Label _dropsInfo = new() { AutoSize = true, MaximumSize = new Size(760, 0), ForeColor = SystemColors.GrayText, UseMnemonic = false };
        private static readonly string[] WhenWords = ["Always", "Only if your HP isn't full", "Only if your EP isn't full", "Only if you have fewer than"];
        private List<string> _itemNames = [];

        private Control BuildDrops()
        {
            var item = new DataGridViewComboBoxColumn { HeaderText = "Drops", Width = 210, FlatStyle = FlatStyle.Flat };
            var when = new DataGridViewComboBoxColumn { HeaderText = "When", Width = 220, FlatStyle = FlatStyle.Flat };
            when.Items.AddRange([.. WhenWords]);
            _drops.Columns.Add(item);
            _drops.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Chance (%)", Width = 90 });
            _drops.Columns.Add(when);
            _drops.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "How many", Width = 80, ToolTipText = "For \"fewer than\": drop it only while you have fewer than this many." });
            _drops.DataError += (_, e) => e.ThrowException = false;
            _drops.CurrentCellDirtyStateChanged += (_, _) => { if (_drops.IsCurrentCellDirty) _drops.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _drops.CellValueChanged += (_, e) => { if (!_filling && e.RowIndex >= 0) DropsChanged(); };
            var add = new Button { Text = "Add a drop", AutoSize = true };
            add.Click += (_, _) =>
            {
                if (_itemNames.Count == 0) return;
                _filling = true; _drops.Rows.Add(_itemNames[0], "10", WhenWords[0], ""); _filling = false;
                DropsChanged();
            };
            var remove = new Button { Text = "Remove the selected drop", AutoSize = true };
            remove.Click += (_, _) => { if (_drops.CurrentRow is { } r) { _drops.Rows.Remove(r); DropsChanged(); } };
            var buttons = new FlowLayoutPanel { AutoSize = true };
            buttons.Controls.AddRange([add, remove]);
            var box = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            box.Controls.AddRange([Heading("Drops"), _drops, buttons, _dropsInfo,
                Note("When it's defeated the game rolls once (0-99) and tries the rows in order: the first row whose chance is reached and whose " +
                     "condition holds drops its item. Chances add up, so 10% + 20% is a 30% chance of something. Grey rows are special rules the game " +
                     "uses (e.g. story events); they are kept as they are.", 760)]);
            return box;
        }

        private void LoadDrops()
        {
            _itemNames = Items.IsSupported(Rom!) ? [.. Items.ReadAll(Rom!).Select(i => $"{i.Id} {i.Name}")] : [];
            var col = (DataGridViewComboBoxColumn)_drops.Columns[0];
            col.Items.Clear(); col.Items.AddRange([.. _itemNames]);
            _filling = true;
            _drops.Rows.Clear();
            var (rows, same, custom, total) = Drops.ForType(Rom!, MapTable.ReadEntries(Rom!), _stat);
            foreach (var r in rows ?? [])
            {
                int i = _drops.Rows.Add();
                var row = _drops.Rows[i];
                if (r.IsSpecial)
                {
                    row.Tag = r;
                    row.ReadOnly = true;
                    row.DefaultCellStyle.ForeColor = SystemColors.GrayText;
                    row.Cells[0].Value = r.Item >= 0 && r.Item < _itemNames.Count ? _itemNames[r.Item] : null;
                    row.Cells[0].ToolTipText = "A special rule (a story event or another action), kept as it is.";
                    row.Cells[1].Value = r.Chance.ToString();
                    continue;
                }
                row.Cells[0].Value = r.Item < _itemNames.Count ? _itemNames[r.Item] : null;
                row.Cells[1].Value = r.Chance.ToString();
                row.Cells[2].Value = WhenWords[(int)r.Condition];
                row.Cells[3].Value = r.Condition == Drops.When.FewerThan ? r.Count.ToString() : "";
            }
            _filling = false;
            _dropsInfo.Text = total == 0 ? "None placed on a map, so there's nothing to set drops on."
                : (same < total ? $"{same} of the {total} placed share these drops. " : $"All {total} placed share these drops. ")
                + (custom > 0 ? $"{custom} play a conversation when defeated instead, so they drop nothing." : "")
                + (rows?.Sum(r => r.Chance) is int sum and > 0 ? $" {100 - sum}% of the time it drops nothing." : "");
            _drops.Enabled = total > 0;
        }

        private void DropsChanged()
        {
            if (_filling || _stat < 0) return;
            int stat = _stat;
            Later("drops", () => WriteDrops(stat));
        }

        private void WriteDrops(int stat)
        {
            if (Rom == null || stat != _stat) return;
            _drops.EndEdit();
            var rows = new List<Drops.Row>();
            foreach (DataGridViewRow r in _drops.Rows)
            {
                if (r.Tag is Drops.Row special) { rows.Add(special); continue; }
                int item = _itemNames.IndexOf(r.Cells[0].Value as string ?? "");
                if (item < 0) continue;
                if (!int.TryParse(r.Cells[1].Value?.ToString()?.TrimEnd('%'), out int chance) || chance is < 0 or > 100)
                { Status.ForeColor = Color.DarkRed; Status.Text = "Not saved: a chance must be 0-100."; return; }
                var when = (Drops.When)Math.Max(0, Array.IndexOf(WhenWords, r.Cells[2].Value as string ?? WhenWords[0]));
                int count = 0;
                if (when == Drops.When.FewerThan && (!int.TryParse(r.Cells[3].Value?.ToString(), out count) || count is < 1 or > 255))
                { Status.ForeColor = Color.DarkRed; Status.Text = "Not saved: \"fewer than\" needs a number (1-255) in How many."; return; }
                rows.Add(new Drops.Row(item, chance, when, item, count));
            }
            if (rows.Sum(r => r.Chance) > 100) { Status.ForeColor = Color.DarkRed; Status.Text = "Not saved: the chances add up to more than 100%."; return; }
            var (changed, skipped) = Drops.SetForType(Rom, MapTable.ReadEntries(Rom), stat, rows);
            Commit($"{Name(stat)}'s drops ({changed} placed enemies{(skipped > 0 ? $", {skipped} skipped" : "")}).");
            LoadDrops();
        }

        // ---- Stats & behaviour ----------------------------------------------------------------------------------------------
        private Control BuildSimple()
        {
            // Each caption sits right next to its box (a flow of pairs), so long captions don't stretch the others.
            var stats = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            FlowLayoutPanel Line2() { var l = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) }; stats.Controls.Add(l); return l; }
            void Stat(FlowLayoutPanel line, string caption, NumericUpDown box, int width = 90, string? tip = null)
            {
                var label = Caption(caption);
                label.Margin = new Padding(line.Controls.Count == 0 ? 3 : 18, 7, 4, 3);
                line.Controls.Add(label); line.Controls.Add(box);
                if (tip != null) { var t = new ToolTip(); t.SetToolTip(label, tip); t.SetToolTip(box, tip); }
                box.Width = width;
                box.ValueChanged += (_, _) => { if (!_filling) Later("stats", WriteStats); };
            }
            var l1 = Line2(); Stat(l1, "HP", _hp); Stat(l1, "EXP", _exp, 100, "The EXP base: the game scales it to the player's level (exact EXP per enemy is in Dragon Radar).");
            var l2 = Line2(); Stat(l2, "STR", _str, 60); Stat(l2, "POW", _pow, 60); Stat(l2, "END", _end, 60);
            var l3 = Line2();
            Stat(l3, "Takes physical damage", _physTaken, 60, "100% = normal, 50% = half, 0% = immune to punches and kicks.");
            l3.Controls.Add(Caption("%"));
            Stat(l3, "Takes ki damage", _kiTaken, 60, "100% = normal, 50% = half, 0% = immune to ki attacks.");
            l3.Controls.Add(Caption("%"));

            // How it moves: three word lists, plus a list of ready-made enemies that fill everything in.
            var move = new TableLayoutPanel { ColumnCount = 2, AutoSize = true };
            void Line(string caption, Control c) { move.Controls.Add(Caption(caption)); move.Controls.Add(c); }
            Line("Start from", _style);
            Line("Moves", _movement);
            Line("Speed", _speed);
            Line("Notices you", _sight);
            _style.SelectedIndexChanged += (_, _) => ApplyStyle();
            _movement.SelectedIndexChanged += (_, _) => { _speed.Enabled = _movement.SelectedIndex != (int)EnemyMovement.StandStill; DesignChanged(); };
            _speed.SelectedIndexChanged += (_, _) => DesignChanged();
            _sight.SelectedIndexChanged += (_, _) => DesignChanged();

            // Attacks: one line each -- tick it, say how often, and whether the enemy's sprite has the pose for it.
            var attacks = new TableLayoutPanel { ColumnCount = 4, AutoSize = true };
            foreach (var (name, range, text) in EnemyDesign.Catalogue)
            {
                var use = new CheckBox { Text = Pretty(name), AutoSize = true, MinimumSize = new Size(170, 0), Margin = new Padding(3, 5, 6, 0) };
                var often = Words(range == EnemyDesign.AttackRange.Always ? ["Always"] : EnemyDesign.OftenWords, 110);
                often.SelectedIndex = range == EnemyDesign.AttackRange.Always ? 0 : 1;
                var sprite = new Label { AutoSize = true, Margin = new Padding(8, 7, 3, 0), UseMnemonic = false };
                var fix = new LinkLabel { Text = "Fix...", AutoSize = true, Visible = false, Margin = new Padding(4, 7, 3, 0) };
                var row = new AttackRow(name, use, often, sprite, fix);
                // "Fix..." opens the Sprite editor on the sprite and the frames the attack's animation reads.
                fix.Click += (_, _) => { if (fix.Tag is AnimationCheck.Problem p) OpenSprite?.Invoke(p.Sprite, p.Need); };
                _tips.SetToolTip(use, text);
                use.CheckedChanged += (_, _) => { often.Enabled = use.Checked; DesignChanged(); };
                often.SelectedIndexChanged += (_, _) => DesignChanged();
                var spriteLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                spriteLine.Controls.AddRange([sprite, fix]);
                attacks.Controls.Add(use); attacks.Controls.Add(often);
                attacks.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 7, 3, 0) });
                attacks.Controls.Add(spriteLine);
                _attackRows.Add(row);
            }

            var unlock = new Button { Text = "Use the simple view anyway", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            unlock.Click += (_, _) => { _simpleUnlocked = true; ShowSpecial(); };
            var specialStack = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            specialStack.Controls.AddRange([_specialText, unlock]);
            _special.Controls.Add(specialStack);

            _behaviourBox.Controls.AddRange([
                Heading("Movement"), move,
                Heading("Attacks"), attacks, _behaviourWarning,
                Note("Tick the attacks it should use. Close attacks (punch, grab, explode) happen when it touches you; shots, bombs and fire make it " +
                     "line up with you first. An attack is greyed out when its sprite has no pose for it (the game would show garbage or crash): " +
                     "\"Fix...\" opens the sprite so you can add one. It stops chasing at twice its notice distance and goes back to its patrol.", 820),
            ]);

            var stack = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(10, 4, 6, 6) };
            stack.Controls.AddRange([Heading("Stats"), stats, _special, _behaviourBox, _cutscene, BuildDrops(),
                Note("Changes are saved into the working ROM as you make them; File > Save As writes the file. Taking damage, knockback and defeat " +
                     "keep working as before. Other enemy types that used the same AI are not changed.", 820)]);
            return stack;
        }

        // Plain names for the attack nodes.
        private static readonly Dictionary<string, string> PrettyNames = new()
        {
            ["MeleeStrike"] = "Punch / bite", ["FireKiBlast"] = "Ki blast", ["FireWaveShot"] = "Energy wave", ["FireSmallShot"] = "Small shot",
            ["ThrowBomb"] = "Throw a bomb", ["BreatheFire"] = "Breathe fire", ["DashTackle"] = "Charge", ["LungeAtPlayer"] = "Swoop",
            ["GrabAndDrain"] = "Grab and drain", ["SelfDestruct"] = "Self-destruct", ["ContactDamage"] = "Hurts on touch",
            ["HitboxStrike"] = "Cell's strike", ["HitboxStrikeB"] = "Cell's strike (b)", ["SpecialAttack"] = "Tao's special", ["EnergyWaveAttack"] = "Ladybug's energy attack",
        };
        private static string Pretty(string name) => PrettyNames.GetValueOrDefault(name, name);

        // Whether every sprite this enemy is placed with has the attack's poses. Greys the attack out when not (unless the enemy
        // already uses it: then it stays ticked, in red, so the user sees the problem instead of it vanishing).
        private void CheckSprite(AttackRow row)
        {
            row.Fix.Visible = false; row.Fix.Tag = null;
            row.Use.Enabled = true;
            _tips.SetToolTip(row.Sprite, null);
            var needs = AnimationCheck.ForEnemyAttack(row.Attack);
            var sprites = _sprites.GetValueOrDefault(_stat) ?? [];
            if (needs.Length == 0) { row.Sprite.Text = ""; return; }
            if (sprites.Count == 0) { row.Sprite.Text = "not on a map: can't check its sprite"; row.Sprite.ForeColor = SystemColors.GrayText; return; }
            var problems = AnimationCheck.CheckAll(Rom!, sprites, needs);
            if (problems.Count == 0) { row.Sprite.Text = "sprite OK"; row.Sprite.ForeColor = Color.ForestGreen; return; }
            row.Sprite.Text = $"sprite has no {problems[0].Need.What.ToLowerInvariant()}";
            row.Sprite.ForeColor = Color.Firebrick;
            _tips.SetToolTip(row.Sprite, string.Join(Environment.NewLine, problems.Select(p => $"Sprite {p.Sprite}: {p.Detail}")));
            row.Fix.Tag = problems[0]; row.Fix.Visible = true;
            row.Use.Enabled = row.Use.Checked;
        }

        private List<(string Attack, int Often)> ChosenAttacks() =>
            [.. _attackRows.Where(r => r.Use.Checked).Select(r => (r.Attack, Math.Max(0, r.Often.SelectedIndex)))];

        private static bool Always(string attack) => EnemyDesign.RangeOf(attack) == EnemyDesign.AttackRange.Always;

        // Index into EnemyDesign.Styles of the ready-made enemy the controls show exactly, or -1.
        private int MatchingStyle()
        {
            var chosen = ChosenAttacks().Select(a => (a.Attack, Always(a.Attack) ? 0 : a.Often)).OrderBy(a => a.Attack).ToList();
            for (int i = 0; i < EnemyDesign.Styles.Length; i++)
            {
                var s = EnemyDesign.Styles[i];
                if (s.Movement == _movement.SelectedIndex && (s.Speed == _speed.SelectedIndex || s.Movement == (int)EnemyMovement.StandStill)
                    && s.Sight == _sight.SelectedIndex
                    && s.Attacks.Select(a => (a.Attack, Always(a.Attack) ? 0 : a.Often)).OrderBy(a => a.Attack).SequenceEqual(chosen))
                    return i;
            }
            return -1;
        }

        private void ApplyStyle()
        {
            if (_filling || _style.SelectedIndex <= 0) return;
            var s = EnemyDesign.Styles[_style.SelectedIndex - 1];
            _filling = true;
            _movement.SelectedIndex = s.Movement;
            _speed.SelectedIndex = s.Speed;
            _speed.Enabled = s.Movement != (int)EnemyMovement.StandStill;
            _sight.SelectedIndex = s.Sight;
            var skipped = new List<string>();
            foreach (var r in _attackRows)
            {
                var want = s.Attacks.FirstOrDefault(a => a.Attack == r.Attack);
                bool can = r.Use.Enabled || r.Use.Checked;
                if (want.Attack != null && !can) skipped.Add(Pretty(r.Attack));
                r.Use.Checked = want.Attack != null && can;
                if (want.Attack != null && r.Often.Items.Count > 1) r.Often.SelectedIndex = want.Often;
                r.Often.Enabled = r.Use.Checked;
                CheckSprite(r);
            }
            _filling = false;
            DesignChanged(skipped.Count > 0 ? $"Its sprite can't do {string.Join(" or ", skipped)}, so that was left out (\"Fix...\" to add the pose)." : null);
        }

        private void LoadDesign()
        {
            _filling = true;
            _design = EnemyDesign.Detect(Rom!, EnemyAI.StartState(Rom!, Profile!, _stat));
            _simpleUnlocked = false;
            _movement.SelectedIndex = (int)_design.Movement;
            _speed.SelectedIndex = EnemyDesign.Nearest(EnemyDesign.SpeedWords.Select(w => w.Speed), _design.Speed);
            _speed.Enabled = _design.Movement != EnemyMovement.StandStill;
            _sight.SelectedIndex = EnemyDesign.Nearest(EnemyDesign.SightWords.Select(w => w.Pixels), _design.SightPixels);
            foreach (var r in _attackRows)
            {
                var plan = _design.Attacks.FirstOrDefault(a => a.Attack == r.Attack);
                r.Use.Checked = plan != null;
                if (plan != null && r.Often.Items.Count > 1) r.Often.SelectedIndex = EnemyDesign.OftenLevel(plan);
                r.Often.Enabled = r.Use.Checked;
                CheckSprite(r);
            }
            _style.SelectedIndex = MatchingStyle() + 1;
            _filling = false;
            ShowWarning(null);
            ShowSpecial();
            ShowCutsceneAttacks();
        }

        private void ShowWarning(string? extra)
        {
            var lines = new List<string>();
            if (extra != null) lines.Add(extra);
            if (ChosenAttacks().Count == 0) lines.Add("No attacks ticked: it only moves around (touching it won't hurt either).");
            if (_attackRows.Any(r => r.Use.Checked && r.Fix.Visible)) lines.Add("A ticked attack has no pose in its sprite: fix the sprite or untick it, or the game will glitch.");
            _behaviourWarning.Text = string.Join("\n", lines);
            _behaviourWarning.Visible = lines.Count > 0;
        }

        // Cutscene scripts can make this enemy's sprite attack too (NPCFireKiBlast etc.); those poses come from the same sprite.
        private void ShowCutsceneAttacks()
        {
            var sprites = _sprites.GetValueOrDefault(_stat) ?? [];
            var mine = _scripted.Where(a => sprites.Contains(a.Character)).ToList();
            var problems = mine.Select(a => (a, need: AnimationCheck.ForScriptedAttack(a.Opcode)))
                .Where(x => x.need != null).Select(x => AnimationCheck.Check(Rom!, x.a.Character, x.need!)).OfType<AnimationCheck.Problem>()
                .DistinctBy(p => (p.Sprite, p.Need.What)).ToList();
            ShowProblems(_cutscene, problems, sp => $"Sprite {sp}",
                $"Cutscenes also make it attack ({string.Join(", ", mine.Select(a => a.Where).Distinct().Take(3))}{(mine.Select(a => a.Where).Distinct().Count() > 3 ? ", ..." : "")}):");
            if (mine.Count > 0 && problems.Count == 0)
                _cutscene.Controls.Add(new Label { Text = $"Cutscene attacks ({mine.Count}): its sprite has the frames.", AutoSize = true, ForeColor = Color.ForestGreen, Margin = new Padding(3, 6, 3, 2) });
        }

        // An enemy with moves the plain view can't express (bosses) keeps them until the user chooses to replace its AI.
        private void ShowSpecial()
        {
            bool special = _design is { Unsupported.Count: > 0 } && !_simpleUnlocked;
            _special.Visible = special;
            _behaviourBox.Enabled = !special;
            if (special)
                _specialText.Text = $"{Name(_stat)} also uses {string.Join(", ", _design!.Unsupported.Select(Pretty))}, which this view can't show, so its behaviour " +
                                    "is locked here to keep them. Edit it in the AI tree tab, or use the simple view anyway (that replaces those moves).";
        }

        private void DesignChanged(string? note = null)
        {
            if (_filling || _stat < 0 || _design == null) return;
            _filling = true;
            _style.SelectedIndex = MatchingStyle() + 1; // back to "Custom" unless it still matches a ready-made enemy
            foreach (var r in _attackRows) CheckSprite(r);
            _filling = false;
            ShowWarning(note);
            if (_design.Unsupported.Count > 0 && !_simpleUnlocked) return;
            int stat = _stat;
            Later("design", () => WriteDesign(stat));
        }

        private void WriteStats()
        {
            if (Rom == null || _stat < 0 || EnemyStats.Read(Rom, Profile!, _stat) is not { } e) return;
            EnemyStats.Write(Rom, Profile!, e with { Hp = (int)_hp.Value, Exp = (int)_exp.Value, Str = (int)_str.Value, Pow = (int)_pow.Value, End = (int)_end.Value });
            EnemyStats.SetDamageTaken(Rom, Profile!, _stat, (int)Math.Round((double)_physTaken.Value * 128 / 100), (int)Math.Round((double)_kiTaken.Value * 128 / 100));
            UpdateListRow(_stat);
            Commit($"{Name(_stat)}'s stats.");
        }

        private void WriteDesign(int stat)
        {
            if (Rom == null || _design == null || stat != _stat) return;
            var d = EnemyDesign.FromWords(_movement.SelectedIndex, _speed.SelectedIndex, _sight.SelectedIndex, ChosenAttacks(), _design.HurtState);
            // Overwrite the states an earlier design made for this enemy instead of adding new ones every time.
            var reuse = EnemyDesign.OwnedStates(Rom, Profile!, stat, _reachByStat);
            d.Write(Rom, Profile!, stat, reuse);
            _design = d; // its "unsupported" moves are gone now
            _stateCache.Clear();
            _reachByStat[stat] = Reachable(EnemyAI.StartState(Rom, Profile!, stat));
            UpdateListRow(stat);
            LoadTree();
            Commit($"{Name(stat)}'s behaviour.");
        }

        // ---- AI tree (advanced) ---------------------------------------------------------------------------------------------
        private readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false, FullRowSelect = true };
        private readonly Label _shared = new() { Dock = DockStyle.Top, AutoSize = false, Height = 44, Padding = new Padding(4), ForeColor = Color.DarkRed, UseMnemonic = false };
        private readonly NumericUpDown _startState = new() { Minimum = 0, Maximum = 9999, Width = 70 };
        private readonly ComboBox _type = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330, MaxDropDownItems = 30 };
        private readonly TableLayoutPanel _params = new() { ColumnCount = 2, AutoSize = true };
        private readonly Label _desc = new() { AutoSize = true, MaximumSize = new Size(340, 0), Margin = new Padding(3, 6, 3, 6), UseMnemonic = false };
        private readonly Button _addChild = new() { Text = "Add child...", AutoSize = true };
        private readonly Button _remove = new() { Text = "Remove", AutoSize = true };
        private readonly Button _up = new() { Text = "Move up", AutoSize = true };
        private readonly Button _down = new() { Text = "Move down", AutoSize = true };
        private readonly Label _problems = new() { AutoSize = true, MaximumSize = new Size(340, 0), ForeColor = Color.DarkRed, UseMnemonic = false };
        private readonly Dictionary<int, AIState> _states = [];     // this enemy's states, as edited
        private readonly HashSet<int> _dirtyStates = [];

        private sealed record Ref(int State, bool WhenHit, AINode? Node, AINode? Parent);
        private sealed record TypeItem(string Text, AINodeType? Type, AIStaticLeaf? Leaf) { public override string ToString() => Text; }

        private Control BuildTreeView()
        {
            var ownCopy = new Button { Text = "Give this enemy its own AI", AutoSize = true };
            ownCopy.Click += (_, _) => OwnCopy();
            _startState.ValueChanged += (_, _) =>
            {
                if (_filling || _stat < 0) return;
                int stat = _stat, to = (int)_startState.Value;
                Later("start", () => { EnemyAI.SetStartState(Rom!, Profile!, stat, to); _stateCache.Clear(); _reachByStat[stat] = Reachable(to); LoadTree(); UpdateListRow(stat); Commit($"{Name(stat)} starts in AI state {to}."); });
            };
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
            top.Controls.AddRange([Caption("Starts in AI state"), _startState, ownCopy]);
            var middle = new Panel { Dock = DockStyle.Fill };
            middle.Controls.Add(_tree); middle.Controls.Add(_shared); middle.Controls.Add(top);

            var nodeButtons = new FlowLayoutPanel { AutoSize = true };
            nodeButtons.Controls.AddRange([_addChild, _remove, _up, _down]);
            var side = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 370, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(6) };
            side.Controls.AddRange([Heading("Node"), _type, _params, _desc, nodeButtons, _problems,
                Note("The game's own behaviour trees, for what the Stats & behaviour tab can't express. Changes save a moment after you make them. " +
                     "Ranges are squared pixels (64 px = 4096), chances are out of 65536, speeds 256 = 1 px per frame.", 340)]);

            _tree.AfterSelect += (_, _) => ShowNode();
            _type.SelectedIndexChanged += (_, _) => ChangeType();
            _addChild.Click += (_, _) => AddChildMenu();
            _remove.Click += (_, _) => RemoveNode();
            _up.Click += (_, _) => MoveNode(-1);
            _down.Click += (_, _) => MoveNode(1);

            var panel = new Panel { Dock = DockStyle.Fill };
            panel.Controls.Add(middle); panel.Controls.Add(side);
            return panel;
        }

        private void LoadTree()
        {
            if (_stat < 0) return;
            _states.Clear(); _dirtyStates.Clear();
            int start = EnemyAI.StartState(Rom!, Profile!, _stat);
            foreach (int s in _reachByStat[_stat]) _states[s] = EnemyAI.ReadState(Rom!, s); // fresh copies: the cache must stay unedited
            _filling = true;
            _startState.Maximum = Math.Max(0, EnemyAI.Count(Rom!) - 1);
            _startState.Value = Math.Clamp(start, 0, (int)_startState.Maximum);
            _filling = false;
            var mine = _states.Keys.ToHashSet();
            var others = _reachByStat.Where(kv => kv.Key != _stat && kv.Value.Any(mine.Contains)).Select(kv => Name(kv.Key)).Distinct().ToList();
            _shared.Text = others.Count == 0 ? "" :
                $"Some of these AI states are shared with {others.Count} other enemy type(s) ({string.Join(", ", others.Take(6))}{(others.Count > 6 ? ", ..." : "")}); " +
                "editing them here changes those too. \"Give this enemy its own AI\" copies them first.";
            RebuildTree(null);
        }

        private static string Label(AINode n)
        {
            string args = n.Type == null ? "" : string.Join(", ", n.Type.Params.Select((p, i) => $"{p}={(i < n.Params.Length ? n.Params[i] : 0)}"));
            return $"{n.Name}{(args.Length > 0 ? $"({args})" : "")}";
        }

        private void RebuildTree(Ref? keep)
        {
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            TreeNode? reselect = null;
            foreach (var (index, st) in _states)
            {
                int others = _reachByStat.Count(kv => kv.Key != _stat && kv.Value.Contains(index));
                var sn = new TreeNode($"AI state {index}{(others > 0 ? $"  [also used by {others} other enemy type(s)]" : "")}") { Tag = new Ref(index, false, null, null) };
                foreach (bool whenHit in new[] { false, true })
                {
                    var hn = new TreeNode(whenHit ? "When hit" : "Every frame") { Tag = new Ref(index, whenHit, null, null) };
                    hn.Nodes.Add(Build(index, whenHit, whenHit ? st.WhenHit : st.Behaviour, null, keep, ref reselect));
                    sn.Nodes.Add(hn);
                }
                _tree.Nodes.Add(sn);
            }
            _tree.ExpandAll();
            _tree.EndUpdate();
            _tree.SelectedNode = reselect ?? (_tree.Nodes.Count > 0 ? _tree.Nodes[0] : null);
            reselect?.EnsureVisible();
            ShowNode();
        }

        private TreeNode Build(int state, bool whenHit, AINode n, AINode? parent, Ref? keep, ref TreeNode? reselect)
        {
            var tn = new TreeNode(Label(n)) { Tag = new Ref(state, whenHit, n, parent) };
            if (n.Role == AINodeRole.Attack) tn.ForeColor = Color.Firebrick;
            else if (n.Role == AINodeRole.StateChange) tn.ForeColor = Color.RoyalBlue;
            if (keep?.Node != null && ReferenceEquals(keep.Node, n)) reselect = tn;
            var names = n.Type?.ChildNames;
            for (int i = 0; i < n.Children.Count; i++)
            {
                var c = Build(state, whenHit, n.Children[i], n, keep, ref reselect);
                if (names != null && i < names.Length) c.Text = $"[{names[i]}] {c.Text}";
                tn.Nodes.Add(c);
            }
            return tn;
        }

        private Ref? Selected => _tree.SelectedNode?.Tag as Ref;

        private void ShowNode()
        {
            _filling = true;
            _type.Items.Clear();
            _params.Controls.Clear();
            var r = Selected;
            if (r?.Node is { } n)
            {
                foreach (var t in EnemyAI.Types.Where(t => r.WhenHit ? t.WhenHit : t.Behaviour).OrderBy(t => t.Role).ThenBy(t => t.Name))
                    _type.Items.Add(new TypeItem($"{t.Role}: {t.Name}", t, null));
                foreach (var l in EnemyAI.Leaves.Where(l => r.WhenHit ? l.WhenHit : l.Behaviour).OrderBy(l => l.Role).ThenBy(l => l.Name))
                    _type.Items.Add(new TypeItem($"{l.Role}: {l.Name}", null, l));
                if (n.Type == null && n.Leaf == null) _type.Items.Add(new TypeItem("(unknown node, kept as is)", null, null));
                _type.SelectedItem = _type.Items.Cast<TypeItem>().FirstOrDefault(i => (n.Type != null && i.Type == n.Type) || (n.Leaf != null && i.Leaf == n.Leaf) || (n.Type == null && n.Leaf == null && i.Type == null && i.Leaf == null));
                if (n.Type != null)
                    for (int i = 0; i < n.Type.Params.Length; i++)
                    {
                        int idx = i;
                        var box = new NumericUpDown { Minimum = int.MinValue, Maximum = int.MaxValue, Width = 120, Value = n.Params[i] };
                        box.ValueChanged += (_, _) => { if (_filling) return; n.Params[idx] = (int)box.Value; _tree.SelectedNode!.Text = Label(n); Touch(r.State, rebuild: false); };
                        _params.Controls.Add(Caption(n.Type.Params[i]));
                        _params.Controls.Add(box);
                    }
                _desc.Text = EnemyAI.Describe(n);
            }
            else _desc.Text = r == null ? "" : "An AI state: what it does every frame, and how it reacts when hit. Select a node to edit it.";
            _filling = false;
            bool node = r?.Node != null;
            _type.Enabled = node;
            _addChild.Enabled = node && r!.Node!.Type?.Children == AIChildLayout.List;
            _remove.Enabled = node && r!.Parent?.Type?.Children == AIChildLayout.List && r.Parent.Children.Count > 1;
            _up.Enabled = _down.Enabled = _remove.Enabled;
        }

        // A tree edit: check it, then write the changed states a moment later.
        private void Touch(int state, bool rebuild = true)
        {
            _dirtyStates.Add(state);
            var problems = _dirtyStates.SelectMany(s => EnemyAI.Validate(Rom!, _states[s]).Select(p => $"AI state {s}: {p}")).ToList();
            _problems.Text = problems.Count == 0 ? "" : "Not saved until fixed:\n" + string.Join("\n", problems);
            if (rebuild) RebuildTree(Selected);
            if (problems.Count > 0) return;
            int stat = _stat;
            Later("tree", () =>
            {
                if (stat != _stat) return;
                foreach (int s in _dirtyStates) EnemyAI.WriteState(Rom!, _states[s]);
                int n = _dirtyStates.Count;
                _dirtyStates.Clear();
                _stateCache.Clear();
                foreach (var key in _reachByStat.Keys.ToList()) _reachByStat[key] = Reachable(EnemyAI.StartState(Rom!, Profile!, key));
                FillList();
                Commit($"{n} AI state(s) of {Name(stat)}.");
            });
        }

        private void Replace(Ref r, AINode with)
        {
            if (r.Parent is { } p) p.Children[p.Children.IndexOf(r.Node!)] = with;
            else
            {
                var st = _states[r.State];
                _states[r.State] = r.WhenHit ? st with { WhenHit = with } : st with { Behaviour = with };
            }
        }

        private void ChangeType()
        {
            if (_filling || Selected is not { Node: { } old } r || _type.SelectedItem is not TypeItem item) return;
            if (item.Type == old.Type && item.Leaf == old.Leaf) return;
            AINode n;
            if (item.Leaf != null) n = EnemyAI.NewLeaf(item.Leaf);
            else if (item.Type != null)
            {
                n = EnemyAI.NewNode(item.Type);
                if (old.Type != null)
                    for (int i = 0; i < item.Type.Params.Length; i++)
                        if (Array.IndexOf(old.Type.Params, item.Type.Params[i]) is >= 0 and var j) n.Params[i] = old.Params[j];
                if (item.Type.Children == AIChildLayout.List) { n.Children.Clear(); n.Children.AddRange(old.Children.Count > 0 ? old.Children : [EnemyAI.NewLeaf(EnemyAI.LeafNamed("Done")!)]); }
                else for (int i = 0; i < n.Children.Count && i < old.Children.Count; i++) n.Children[i] = old.Children[i];
            }
            else return;
            Replace(r, n);
            Touch(r.State);
            SelectNode(n);
        }

        private void SelectNode(AINode n)
        {
            foreach (var tn in All(_tree.Nodes))
                if (tn.Tag is Ref { Node: { } x } && ReferenceEquals(x, n)) { _tree.SelectedNode = tn; tn.EnsureVisible(); return; }
        }

        private static IEnumerable<TreeNode> All(TreeNodeCollection c)
        {
            foreach (TreeNode n in c) { yield return n; foreach (var d in All(n.Nodes)) yield return d; }
        }

        private void AddChildMenu()
        {
            if (Selected is not { Node: { } parent } r) return;
            var menu = new ContextMenuStrip();
            foreach (var group in EnemyAI.Types.Where(t => r.WhenHit ? t.WhenHit : t.Behaviour).Select(t => (t.Role, Text: t.Name, (object)t))
                         .Concat(EnemyAI.Leaves.Where(l => r.WhenHit ? l.WhenHit : l.Behaviour).Select(l => (l.Role, Text: l.Name, (object)l)))
                         .GroupBy(x => x.Role).OrderBy(g => g.Key))
            {
                var sub = new ToolStripMenuItem(group.Key.ToString());
                foreach (var x in group.OrderBy(x => x.Text))
                {
                    var payload = x.Item3;
                    sub.DropDownItems.Add(x.Text, null, (_, _) =>
                    {
                        var n = payload is AINodeType t ? EnemyAI.NewNode(t) : EnemyAI.NewLeaf((AIStaticLeaf)payload);
                        parent.Children.Add(n);
                        Touch(r.State);
                        SelectNode(n);
                    });
                }
                menu.Items.Add(sub);
            }
            menu.Show(_addChild, new Point(0, _addChild.Height));
        }

        private void RemoveNode()
        {
            if (Selected is not { Node: { } n, Parent: { } p } r || p.Children.Count <= 1) return;
            p.Children.Remove(n);
            Touch(r.State);
            SelectNode(p);
        }

        private void MoveNode(int by)
        {
            if (Selected is not { Node: { } n, Parent: { } p } r) return;
            int i = p.Children.IndexOf(n), j = i + by;
            if (j < 0 || j >= p.Children.Count) return;
            (p.Children[i], p.Children[j]) = (p.Children[j], p.Children[i]);
            Touch(r.State);
            SelectNode(n);
        }

        private void OwnCopy()
        {
            if (Rom == null || _stat < 0) return;
            Flush();
            int stat = _stat;
            int start = EnemyAI.CloneGraph(Rom, EnemyAI.StartState(Rom, Profile!, stat));
            EnemyAI.SetStartState(Rom, Profile!, stat, start);
            _stateCache.Clear();
            _reachByStat[stat] = Reachable(start);
            LoadTree();
            Commit($"{Name(stat)} has its own AI now (starts in AI state {start}).");
        }
    }
}
