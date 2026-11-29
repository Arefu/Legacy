using DrGero;
using DrGero.Engine;
using DrGero.IO;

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
        private readonly Label _subtitle = new() { Dock = DockStyle.Top, Height = 24, Padding = new Padding(8, 2, 6, 0), ForeColor = SystemColors.GrayText, UseMnemonic = false };
        private readonly TabControl _views = new() { Dock = DockStyle.Fill };

        // Stats (stat entry; damage taken shown as a percentage, 128 = 100%).
        private readonly NumericUpDown _hp = Num(999999), _exp = Num(9999999), _str = Num(255), _pow = Num(255), _end = Num(255), _physTaken = Num(200), _kiTaken = Num(200);

        // Behaviour (DrGero.EnemyDesign).
        private readonly NumericUpDown _sight = Num(240), _leash = Num(480), _speed = Num(1024), _keep = Num(240);
        private readonly ComboBox _movement = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        private readonly Label _speedText = new() { AutoSize = true, Margin = new Padding(6, 7, 3, 0), ForeColor = SystemColors.GrayText };
        private readonly DataGridView _attacks = new()
        {
            Width = 870, Height = 200, AllowUserToAddRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None, BackgroundColor = SystemColors.Window, MultiSelect = false,
        };
        private readonly Panel _special = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Visible = false, BackColor = Color.FromArgb(255, 246, 220), Padding = new Padding(8), Margin = new Padding(3, 8, 3, 8) };
        private readonly Label _specialText = new() { AutoSize = true, MaximumSize = new Size(800, 0), UseMnemonic = false };
        private readonly FlowLayoutPanel _behaviourBox = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        private EnemyDesign? _design;
        private bool _simpleUnlocked; // the user chose to replace an AI with special moves by a plain design

        private static readonly string[] MovementNames = ["Chases the player", "Keeps its distance", "Stands still"];

        private int _stat = -1;
        private bool _filling;

        // One read of every AI state per load; reachability and attack summaries are worked out from it.
        private readonly Dictionary<int, AIState> _stateCache = [];
        private Dictionary<int, List<int>> _reachByStat = [];
        private Dictionary<int, SortedSet<int>> _sprites = [];
        private Dictionary<int, int> _placed = [];

        public EnemyAiEditor(EditSession session) : base(session)
        {
            Text = "Enemies";
            _enemies.Columns.Add("Enemy", 150); _enemies.Columns.Add("HP", 60); _enemies.Columns.Add("Attacks", 210); _enemies.Columns.Add("#", 36);
            _enemies.SelectedIndexChanged += (_, _) => { if (!_filling && _enemies.SelectedItems.Count == 1) { Flush(); SelectEnemy((int)_enemies.SelectedItems[0].Tag!); } };
            _filter.TextChanged += (_, _) => FillList();
            var left = new Panel { Dock = DockStyle.Left, Width = 470, Padding = new Padding(6) };
            left.Controls.Add(_enemies); left.Controls.Add(_filter);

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

        private static int StatCount(ROM rom, DrGero.Config.Game game)
        {
            int n = 0;
            while (EnemyStats.Read(rom, game, n) is { } e && (n < 109 || e.Hp != 0 || e.Exp != 0)) n++;
            return n;
        }

        private string Name(int stat) =>
            EnemyStats.Read(Rom!, Profile!, stat) is { } e ? EnemyStats.Name(Rom!, Profile!, e) ?? $"Enemy {stat}" : $"Enemy {stat}";

        protected override void Fill()
        {
            _stateCache.Clear();
            _reachByStat = [];
            for (int s = 0; s < StatCount(Rom!, Profile!); s++) _reachByStat[s] = Reachable(EnemyAI.StartState(Rom!, Profile!, s));
            var placed = EnemyDesign.PlacedEnemies(Rom!);
            _sprites = EnemyDesign.SpritesByStat(placed);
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
                _enemies.Items.Add(new ListViewItem([name, e.Hp.ToString("N0"), attacks.Length > 0 ? attacks : "-", s.ToString()]) { Tag = s, Selected = s == _stat });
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

        private void SelectEnemy(int stat)
        {
            _stat = stat;
            _views.Enabled = true;
            int placed = _placed.GetValueOrDefault(stat);
            _title.Text = Name(stat);
            _subtitle.Text = placed == 0 ? "Not placed on any map (scripts may still spawn it)." :
                $"{placed} placed on the maps. A change here applies to all of them (and to every map they are on).";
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
            LoadTree();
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

            _movement.Items.AddRange(MovementNames);
            _movement.SelectedIndexChanged += (_, _) => { _keep.Enabled = _movement.SelectedIndex == (int)EnemyMovement.KeepDistance; DesignChanged(); };
            _speed.ValueChanged += (_, _) => { _speedText.Text = $"{_speed.Value / 256m:0.##} pixels per frame"; DesignChanged(); };
            foreach (var b in new[] { _sight, _leash, _keep }) b.ValueChanged += (_, _) => DesignChanged();
            var move = new TableLayoutPanel { ColumnCount = 3, AutoSize = true };
            void Line(string caption, Control c, string after = "")
            {
                move.Controls.Add(Caption(caption)); move.Controls.Add(c); move.Controls.Add(Caption(after));
            }
            Line("Notices the player within", _sight, "pixels (not from behind)");
            Line("Gives up beyond", _leash, "pixels, then goes back to its patrol");
            Line("While fighting it", _movement);
            Line("Moves at", _speed, "");
            move.Controls.RemoveAt(move.Controls.Count - 1); move.Controls.Add(_speedText);
            Line("Keeps this far away", _keep, "pixels");

            var attackCol = new DataGridViewComboBoxColumn { Name = "Attack", HeaderText = "Attack", Width = 150, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox };
            attackCol.Items.AddRange([.. EnemyDesign.Catalogue.Select(c => Pretty(c.Name))]);
            _attacks.Columns.Add(attackCol);
            _attacks.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "What it does", ReadOnly = true, Width = 250 });
            _attacks.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "How often (%)", Width = 100 });
            _attacks.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Rest (frames)", Width = 95 });
            _attacks.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Its sprite", ReadOnly = true, Width = 205 });
            _attacks.Columns.Add(new DataGridViewLinkColumn { HeaderText = "", ReadOnly = true, Width = 50, TrackVisitedState = false });
            // "Fix..." opens the Sprite editor on the enemy's sprite and the group the attack's animation reads.
            _attacks.CellContentClick += (_, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex == 5 && _attacks.Rows[e.RowIndex].Tag is AnimationCheck.Problem p) OpenSprite?.Invoke(p.Sprite, p.Need);
            };
            _attacks.DataError += (_, e) => e.ThrowException = false;
            _attacks.CurrentCellDirtyStateChanged += (_, _) => { if (_attacks.IsCurrentCellDirty) _attacks.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _attacks.RowsAdded += (_, e) => { for (int i = 0; i < e.RowCount; i++) Describe(_attacks.Rows[e.RowIndex + i]); };
            _attacks.CellValueChanged += (_, e) =>
            {
                if (_filling || e.RowIndex < 0) return;
                if (e.ColumnIndex == 0) Describe(_attacks.Rows[e.RowIndex]);
                DesignChanged();
            };
            var add = new Button { Text = "Add an attack", AutoSize = true };
            add.Click += (_, _) => { int r = _attacks.Rows.Add(Pretty("FireKiBlast"), "", "2", "30"); Describe(_attacks.Rows[r]); DesignChanged(); };
            var remove = new Button { Text = "Remove the selected attack", AutoSize = true };
            remove.Click += (_, _) => { if (_attacks.CurrentRow is { } r) { _attacks.Rows.Remove(r); DesignChanged(); } };
            var attackButtons = new FlowLayoutPanel { AutoSize = true };
            attackButtons.Controls.AddRange([add, remove]);

            var unlock = new Button { Text = "Use the simple view anyway", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            unlock.Click += (_, _) => { _simpleUnlocked = true; ShowSpecial(); };
            var specialStack = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            specialStack.Controls.AddRange([_specialText, unlock]);
            _special.Controls.Add(specialStack);

            _behaviourBox.Controls.AddRange([
                Heading("Movement"), move,
                Heading("Attacks"), _attacks, attackButtons,
                Note("Close attacks (punch, grab, self-destruct) roll while the player is touching it; shots, bombs and fire make it line up with " +
                     "the player first; charges start from up to its notice distance. How often is per frame while it can: 2% is about one attack a second, " +
                     "10% up close is a quick punch. Rest is how long it waits afterwards (60 frames = 1 second). \"Its sprite\" says whether the enemy's " +
                     "sprite has the frames that attack's animation shows; one without them would show garbage or crash.", 820),
            ]);

            var stack = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(10, 4, 6, 6) };
            stack.Controls.AddRange([Heading("Stats"), stats, _special, _behaviourBox,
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
        private static string Raw(string pretty) => PrettyNames.FirstOrDefault(kv => kv.Value == pretty).Key ?? pretty;

        private void Describe(DataGridViewRow row)
        {
            string attack = Raw(row.Cells[0].Value as string ?? "");
            row.Cells[1].Value = EnemyDesign.Catalogue.FirstOrDefault(c => c.Name == attack).Text ?? "";
            row.Tag = null;
            row.Cells[5].Value = "";
            // How many punch animations its current AI uses (MeleeStrike's animCount); the plain view writes 1.
            int anims = attack == "MeleeStrike" && _stat >= 0 && _reachByStat.TryGetValue(_stat, out var reach)
                ? reach.SelectMany(st => State(st).Behaviour.SelfAndDescendants()).Where(n => n.Name == "MeleeStrike").Select(n => n.Params[0]).DefaultIfEmpty(1).Max() : 1;
            var needs = AnimationCheck.ForEnemyAttack(attack, anims);
            var sprites = _sprites.GetValueOrDefault(_stat) ?? [];
            if (needs.Length == 0) { row.Cells[4].Value = "no special frames needed"; row.Cells[4].Style.ForeColor = SystemColors.GrayText; return; }
            if (sprites.Count == 0) { row.Cells[4].Value = "not placed on a map: can't check"; row.Cells[4].Style.ForeColor = SystemColors.GrayText; return; }
            var problems = AnimationCheck.CheckAll(Rom!, sprites, needs);
            if (problems.Count == 0) { row.Cells[4].Value = "has the frames"; row.Cells[4].Style.ForeColor = Color.ForestGreen; return; }
            var first = problems[0];
            row.Tag = first;
            row.Cells[4].Value = $"NO {first.Need.What.ToUpperInvariant()}: will glitch";
            row.Cells[4].ToolTipText = string.Join(Environment.NewLine, problems.Select(p => $"Sprite {p.Sprite}: {p.Detail}"));
            row.Cells[4].Style.ForeColor = Color.Firebrick;
            row.Cells[5].Value = "Fix...";
        }

        private void LoadDesign()
        {
            _filling = true;
            _design = EnemyDesign.Detect(Rom!, EnemyAI.StartState(Rom!, Profile!, _stat));
            _simpleUnlocked = false;
            _sight.Value = Math.Clamp(_design.SightPixels, 0, (int)_sight.Maximum);
            _leash.Value = Math.Clamp(_design.LeashPixels, 0, (int)_leash.Maximum);
            _movement.SelectedIndex = (int)_design.Movement;
            _keep.Enabled = _design.Movement == EnemyMovement.KeepDistance;
            _speed.Value = Math.Clamp(_design.Speed, 0, (int)_speed.Maximum);
            _speedText.Text = $"{_speed.Value / 256m:0.##} pixels per frame";
            _keep.Value = Math.Clamp(_design.KeepDistancePixels, 0, (int)_keep.Maximum);
            _attacks.Rows.Clear();
            foreach (var a in _design.Attacks)
                Describe(_attacks.Rows[_attacks.Rows.Add(Pretty(a.Attack), "", a.ChancePercent.ToString("0.##"), a.RecoveryFrames.ToString())]);
            _filling = false;
            ShowSpecial();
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

        private void DesignChanged()
        {
            if (_filling || _stat < 0 || _design == null || (_design.Unsupported.Count > 0 && !_simpleUnlocked)) return;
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
            _attacks.EndEdit();
            var d = new EnemyDesign
            {
                SightPixels = (int)_sight.Value, LeashPixels = (int)_leash.Value, Movement = (EnemyMovement)Math.Max(0, _movement.SelectedIndex),
                Speed = (int)_speed.Value, KeepDistancePixels = (int)_keep.Value, HurtState = _design.HurtState,
            };
            foreach (DataGridViewRow r in _attacks.Rows)
            {
                string attack = Raw(r.Cells[0].Value as string ?? "");
                if (!EnemyDesign.Catalogue.Any(c => c.Name == attack)) continue;
                if (!double.TryParse(r.Cells[2].Value?.ToString(), out double chance) || chance is < 0 or > 100)
                { Status.ForeColor = Color.DarkRed; Status.Text = $"Not saved: how often for {Pretty(attack)} must be 0-100."; return; }
                if (!int.TryParse(r.Cells[3].Value?.ToString(), out int rest) || rest is < 0 or > 6000)
                { Status.ForeColor = Color.DarkRed; Status.Text = $"Not saved: rest for {Pretty(attack)} must be 0-6000 frames."; return; }
                d.Attacks.Add(new EnemyAttackPlan { Attack = attack, ChancePercent = chance, RecoveryFrames = rest });
            }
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
