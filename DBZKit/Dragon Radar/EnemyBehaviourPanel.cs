using DrGero;
using DrGero.Engine;
using static DrGero.Types.MapEntry;

namespace Dragon_Radar
{
    // ---- enemy behaviour: click an enemy on the map, and the Properties tab shows what it does in plain words (how it moves, how
    // fast, when it notices you, which attacks and how often), with a list of ready-made enemies to start from. Nothing is written
    // until you pick who it's for: "Only this enemy" (gives it its own copy if others share its type, like the stats) or every enemy
    // of its type. The words map to numbers in DrGero.EnemyDesign; the AI states are built by EnemyDesign.Write. ----
    public partial class DragonRadarUI
    {
        private Panel _enemyBehaviourPanel = null!;
        private ComboBox _behaviourStyle = null!, _behaviourMove = null!, _behaviourSpeed = null!, _behaviourSight = null!;
        private readonly List<(string Attack, CheckBox Use, ComboBox Often)> _behaviourAttacks = [];
        private Label _behaviourWarning = null!, _behaviourNote = null!;
        private Button _behaviourThisOne = null!, _behaviourAllOfType = null!;
        private readonly ToolTip _behaviourTips = new();
        private EnemyDesign? _behaviourLoaded;   // what the enemy does now (for its hurt state and boss moves)
        private bool _behaviourFilling;

        private static ComboBox WordBox(IEnumerable<string> words, int width = 170)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
            c.Items.AddRange([.. words]);
            return c;
        }

        // Plain names for the attacks (same words as DBZKit's Enemies page).
        private static readonly Dictionary<string, string> AttackWords = new()
        {
            ["MeleeStrike"] = "Punch / bite", ["FireKiBlast"] = "Ki blast", ["FireWaveShot"] = "Energy wave", ["FireSmallShot"] = "Fast shot",
            ["ThrowBomb"] = "Throw bombs", ["BreatheFire"] = "Breathe fire", ["DashTackle"] = "Charge at you", ["LungeAtPlayer"] = "Swoop at you",
            ["GrabAndDrain"] = "Grab and drain HP", ["SelfDestruct"] = "Explode", ["ContactDamage"] = "Hurts to touch",
            ["HitboxStrike"] = "Cell's strike", ["HitboxStrikeB"] = "Cell's strike", ["SpecialAttack"] = "Tao's special", ["EnergyWaveAttack"] = "Ladybug's energy attack",
        };
        private static string AttackWord(string attack) => AttackWords.GetValueOrDefault(attack, attack);

        // Which enemy type (stat entry) this placed enemy is: any type in the ROM, including ones added in DBZKit.
        private ComboBox _enemyType = null!;
        private sealed record TypeChoice(int Index, string Text) { public override string ToString() => Text; }

        private void FillEnemyTypes(int current)
        {
            _behaviourFilling = true;
            _enemyType.BeginUpdate();
            _enemyType.Items.Clear();
            var cfg = _game!.Config;
            for (int i = 0, n = EnemyStats.Count(_rom!, cfg); i < n; i++)
            {
                if (EnemyStats.IsEmpty(_rom!, cfg, i) || EnemyStats.Read(_rom!, cfg, i) is not { } e) continue;
                var item = new TypeChoice(i, $"#{i} {EnemyStats.Name(_rom!, cfg, e) ?? "Enemy"} (HP {e.Hp:N0})");
                _enemyType.Items.Add(item);
                if (i == current) _enemyType.SelectedItem = item;
            }
            _enemyType.EndUpdate();
            _behaviourFilling = false;
        }

        private void ChangeEnemyType()
        {
            if (_behaviourFilling || _enemyType.SelectedItem is not TypeChoice t || _selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
            var entity = _currentEntities[_selectedIndex];
            if (entity.Kind != EntityKind.Enemy || entity.StatIndex == t.Index) return;
            if (entity.SourceAddress != 0) _rom!.PatchInt32(entity.SourceAddress + EnemyRecords.StatIndexOffset, t.Index);
            _currentEntities[_selectedIndex] = entity with { StatIndex = t.Index }; // an unsaved one is written with it
            _enemyTemplates = null;
            _dirty = true;
            statusLabel.Text = $"This enemy is now {t.Text}. Save the ROM to keep it.";
            UpdatePropertiesPanel();
        }

        private void BuildEnemyBehaviourPanel()
        {
            _enemyType = WordBox([], 290);
            _enemyType.MaxDropDownItems = 20;
            _enemyType.SelectedIndexChanged += (_, _) => ChangeEnemyType();
            _behaviourStyle = WordBox(["Custom (as set below)", .. EnemyDesign.Styles.Select(s => $"{s.Name}: {s.Text}")], 290);
            _behaviourStyle.MaxDropDownItems = 12;
            _behaviourMove = WordBox(EnemyDesign.MovementWords);
            _behaviourSpeed = WordBox(EnemyDesign.SpeedWords.Select(w => w.Word));
            _behaviourSight = WordBox(EnemyDesign.SightWords.Select(w => w.Word));

            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0) };
            void Row(string label, Control c)
            {
                grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 6, 0) });
                grid.Controls.Add(c);
            }
            Row("Moves", _behaviourMove);
            Row("Speed", _behaviourSpeed);
            Row("Notices you", _behaviourSight);

            var attacks = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0) };
            foreach (var (name, range, text) in EnemyDesign.Catalogue)
            {
                var use = new CheckBox { Text = AttackWord(name), AutoSize = true, Margin = new Padding(0, 4, 6, 0), MinimumSize = new Size(140, 0) };
                var often = WordBox(EnemyDesign.OftenWords, 100);
                often.SelectedIndex = 1;
                if (range == EnemyDesign.AttackRange.Always) { often.Items.Clear(); often.Items.Add("Always"); often.SelectedIndex = 0; }
                _behaviourTips.SetToolTip(use, text);
                use.CheckedChanged += (_, _) => { often.Enabled = use.Checked && use.Enabled; BehaviourEdited(); };
                often.SelectedIndexChanged += (_, _) => BehaviourEdited();
                attacks.Controls.Add(use); attacks.Controls.Add(often);
                _behaviourAttacks.Add((name, use, often));
            }

            _behaviourStyle.SelectedIndexChanged += (_, _) => ApplyStyle();
            _behaviourMove.SelectedIndexChanged += (_, _) => { _behaviourSpeed.Enabled = _behaviourMove.SelectedIndex != (int)EnemyMovement.StandStill; BehaviourEdited(); };
            _behaviourSpeed.SelectedIndexChanged += (_, _) => BehaviourEdited();
            _behaviourSight.SelectedIndexChanged += (_, _) => BehaviourEdited();

            _behaviourWarning = new Label { AutoSize = true, MaximumSize = new Size(290, 0), ForeColor = Color.DarkGoldenrod, Visible = false, Margin = new Padding(0, 4, 0, 4) };
            _behaviourThisOne = new Button { Text = "Only this enemy", AutoSize = true };
            _behaviourThisOne.Click += (_, _) => ApplyBehaviour(allOfType: false);
            _behaviourAllOfType = new Button { Text = "Every enemy of this type", AutoSize = true };
            _behaviourAllOfType.Click += (_, _) => ApplyBehaviour(allOfType: true);
            var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            buttons.Controls.AddRange([_behaviourThisOne, _behaviourAllOfType]);
            _behaviourNote = new Label
            {
                AutoSize = true, MaximumSize = new Size(290, 0), ForeColor = SystemColors.GrayText,
                Text = "Pick a ready-made enemy or set it up yourself, then choose who gets it. Greyed-out attacks need poses this enemy's sprite " +
                       "doesn't have (hover them to see which). Taking hits and being defeated work as before.",
            };

            Label Heading(string text) => new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 8, 0, 2) };
            var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Location = new Point(8, 0) };
            stack.Controls.AddRange([Heading("Enemy type"), _enemyType,
                new Label { Text = "Any type in the ROM, including ones made in DBZKit (Gameplay > Enemies > New enemy).", AutoSize = true, MaximumSize = new Size(290, 0), ForeColor = SystemColors.GrayText },
                Heading("Behaviour"), new Label { Text = "Start from", AutoSize = true, Margin = new Padding(0, 2, 0, 0) }, _behaviourStyle,
                grid, Heading("Attacks"), attacks, _behaviourWarning, new Label { Text = "Give this behaviour to:", AutoSize = true, Margin = new Padding(0, 6, 0, 0) },
                buttons, _behaviourNote]);
            _enemyBehaviourPanel = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Visible = false, Padding = new Padding(0, 0, 0, 8) };
            _enemyBehaviourPanel.Controls.Add(stack);
            propertiesTabPage.Controls.Add(_enemyBehaviourPanel);
        }

        private bool BehaviourSupported => _rom != null && _game != null && _game.Config.ScouterStatsOffset != 0 && EnemyAI.IsSupported(_rom);

        // Fills the panel for the selected enemy (from ShowEnemyStatsPanel).
        private void ShowEnemyBehaviour(Entity entity, EnemyStats.Entry stats)
        {
            if (!BehaviourSupported) { _enemyBehaviourPanel.Visible = false; return; }
            FillEnemyTypes(entity.StatIndex);
            var d = EnemyDesign.Detect(_rom!, EnemyAI.StartState(_rom!, _game!.Config, entity.StatIndex));
            _behaviourLoaded = d;
            _behaviourFilling = true;
            _behaviourMove.SelectedIndex = (int)d.Movement;
            _behaviourSpeed.SelectedIndex = EnemyDesign.Nearest(EnemyDesign.SpeedWords.Select(w => w.Speed), d.Speed);
            _behaviourSpeed.Enabled = d.Movement != EnemyMovement.StandStill;
            _behaviourSight.SelectedIndex = EnemyDesign.Nearest(EnemyDesign.SightWords.Select(w => w.Pixels), d.SightPixels);
            foreach (var (attack, use, often) in _behaviourAttacks)
            {
                var plan = d.Attacks.FirstOrDefault(a => a.Attack == attack);
                // The enemy's sprite must have the attack's poses, or the game shows garbage (or crashes).
                var missing = AnimationCheck.CheckAll(_rom!, [entity.TypeId], AnimationCheck.ForEnemyAttack(attack));
                use.Enabled = missing.Count == 0;
                use.Checked = plan != null && use.Enabled;
                _behaviourTips.SetToolTip(use, EnemyDesign.Catalogue.First(c => c.Name == attack).Text +
                    (missing.Count > 0 ? $"\nNot possible: this sprite has no {missing[0].Need.What.ToLowerInvariant()} ({missing[0].Detail})." : ""));
                if (plan != null && often.Items.Count > 1) often.SelectedIndex = EnemyDesign.OftenLevel(plan);
                often.Enabled = use.Checked;
            }
            _behaviourStyle.SelectedIndex = MatchingStyle() + 1;
            _behaviourFilling = false;

            string name = EnemyStats.Name(_rom!, _game.Config, stats, entity.TypeId) ?? "enemy of this type";
            int ofType = EnemyStats.CountUsers(_rom!, _game.MapEntries, entity.StatIndex) + (entity.SourceAddress == 0 ? 1 : 0);
            _behaviourAllOfType.Text = $"Every {name} ({ofType})";
            _behaviourAllOfType.Enabled = ofType > 1;
            ShowBehaviourWarning();
            _enemyBehaviourPanel.Visible = true;
        }

        private List<(string Attack, int Often)> ChosenAttacks() =>
            [.. _behaviourAttacks.Where(a => a.Use.Checked && a.Use.Enabled).Select(a => (a.Attack, Math.Max(0, a.Often.SelectedIndex)))];

        // Index into EnemyDesign.Styles of the style the panel shows exactly, or -1.
        private int MatchingStyle()
        {
            var chosen = ChosenAttacks().OrderBy(a => a.Attack).ToList();
            for (int i = 0; i < EnemyDesign.Styles.Length; i++)
            {
                var s = EnemyDesign.Styles[i];
                if (s.Movement == _behaviourMove.SelectedIndex && (s.Speed == _behaviourSpeed.SelectedIndex || s.Movement == (int)EnemyMovement.StandStill)
                    && s.Sight == _behaviourSight.SelectedIndex
                    && s.Attacks.OrderBy(a => a.Attack).Select(a => (a.Attack, RangeAlways(a.Attack) ? 0 : a.Often))
                        .SequenceEqual(chosen.Select(a => (a.Attack, RangeAlways(a.Attack) ? 0 : a.Often))))
                    return i;
            }
            return -1;
        }

        private static bool RangeAlways(string attack) => EnemyDesign.RangeOf(attack) == EnemyDesign.AttackRange.Always;

        private void ApplyStyle()
        {
            if (_behaviourFilling || _behaviourStyle.SelectedIndex <= 0) return;
            var s = EnemyDesign.Styles[_behaviourStyle.SelectedIndex - 1];
            _behaviourFilling = true;
            _behaviourMove.SelectedIndex = s.Movement;
            _behaviourSpeed.SelectedIndex = s.Speed;
            _behaviourSpeed.Enabled = s.Movement != (int)EnemyMovement.StandStill;
            _behaviourSight.SelectedIndex = s.Sight;
            foreach (var (attack, use, often) in _behaviourAttacks)
            {
                var want = s.Attacks.FirstOrDefault(a => a.Attack == attack);
                use.Checked = want.Attack != null && use.Enabled;
                if (want.Attack != null && often.Items.Count > 1) often.SelectedIndex = want.Often;
                often.Enabled = use.Checked;
            }
            _behaviourFilling = false;
            ShowBehaviourWarning();
        }

        private void BehaviourEdited()
        {
            if (_behaviourFilling) return;
            _behaviourFilling = true;
            _behaviourStyle.SelectedIndex = MatchingStyle() + 1; // "Custom" unless it still matches a ready-made one
            _behaviourFilling = false;
            ShowBehaviourWarning();
        }

        private void ShowBehaviourWarning()
        {
            var lines = new List<string>();
            if (_behaviourLoaded is { Unsupported.Count: > 0 } d)
                lines.Add($"This enemy has special moves ({string.Join(", ", d.Unsupported.Select(AttackWord))}) that can't be shown here. " +
                          "Giving it a behaviour replaces them with the attacks ticked here.");
            var skipped = _behaviourStyle.SelectedIndex > 0
                ? EnemyDesign.Styles[_behaviourStyle.SelectedIndex - 1].Attacks.Where(a => _behaviourAttacks.First(x => x.Attack == a.Attack).Use.Enabled == false).Select(a => AttackWord(a.Attack)).ToList()
                : [];
            if (skipped.Count > 0) lines.Add($"Its sprite can't do {string.Join(" or ", skipped)}, so that was left out.");
            if (ChosenAttacks().Count == 0) lines.Add("No attacks ticked: it will only move around (touching it won't hurt either).");
            _behaviourWarning.Text = string.Join("\n", lines);
            _behaviourWarning.Visible = lines.Count > 0;
        }

        private void ApplyBehaviour(bool allOfType)
        {
            if (!BehaviourSupported || _selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
            var entity = _currentEntities[_selectedIndex];
            if (entity.Kind != EntityKind.Enemy || EnemyStats.Read(_rom!, _game!.Config, entity.StatIndex) is not { } stats) return;
            string name = EnemyStats.Name(_rom!, _game.Config, stats, entity.TypeId) ?? "this enemy";
            var design = EnemyDesign.FromWords(_behaviourMove.SelectedIndex, _behaviourSpeed.SelectedIndex, _behaviourSight.SelectedIndex,
                ChosenAttacks(), _behaviourLoaded?.HurtState ?? 3);

            if (_behaviourLoaded is { Unsupported.Count: > 0 } old &&
                MessageBox.Show($"{name} has special moves ({string.Join(", ", old.Unsupported.Select(AttackWord))}). The new behaviour replaces them. Go ahead?",
                    "Enemy behaviour", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            try
            {
                int index = entity.StatIndex;
                if (allOfType)
                {
                    // Other enemies of this type may use other sprites: they need the poses too.
                    var sprites = EnemyDesign.PlacedEnemies(_rom!).Where(p => p.Stat == index).Select(p => p.Sprite).Append(entity.TypeId).Distinct();
                    var problems = AnimationCheck.CheckAll(_rom!, sprites, design.Attacks.SelectMany(a => AnimationCheck.ForEnemyAttack(a.Attack)));
                    if (problems.Count > 0 && MessageBox.Show(
                            $"Some {name}s use a sprite without the poses for these attacks:\n" +
                            string.Join("\n", problems.DistinctBy(p => (p.Sprite, p.Need.What)).Take(6).Select(p => $"  sprite {p.Sprite}: no {p.Need.What.ToLowerInvariant()}")) +
                            "\n\nThose would show garbage (or crash) when they attack. Give it to every one anyway?",
                            "Enemy behaviour", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                }
                else
                {
                    if (entity.SourceAddress == 0)
                    {
                        if (!MaterializeSelected()) return;
                        entity = _currentEntities[_selectedIndex];
                    }
                    if (EnemyStats.CountUsers(_rom!, _game.MapEntries, index) > 1)
                    {
                        index = EnemyStats.MakeUnique(_rom!, _game.Config, _game.MapEntries, entity.SourceAddress);
                        _currentEntities[_selectedIndex] = entity with { StatIndex = index };
                        _enemyTemplates = null; // the palette's counts changed
                    }
                }
                design.WriteFor(_rom!, _game.Config, index);
                _dirty = true;
                int count = EnemyStats.CountUsers(_rom!, _game.MapEntries, index);
                statusLabel.Text = (allOfType ? $"All {count} {name}s have the new behaviour."
                    : index != stats.Index ? $"This {name} has its own behaviour now (and its own stats entry, {index}); the others are unchanged."
                    : $"This {name} has the new behaviour.") + " Save the ROM to keep it.";
                UpdatePropertiesPanel();
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "Enemy behaviour", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
