using System.Globalization;
using DrGero;
using DrGero.Boot;
using DrGero.Engine;
using DrGero.IO;
using DrGero.Rendering;
using Game = DrGero.Config.Game;

namespace DBZKit
{
    /// <summary>
    /// Base for the Gameplay and Engine pages (Party, Abilities, Characters &amp; forms, Engine patches, Map table). Each page works on the
    /// shared EditSession ROM, reloads when a ROM is opened or another page changes it, and calls <see cref="Commit"/> after a write so
    /// DBZKit marks the ROM unsaved (File > Save As keeps it). See Roster-and-Abilities.md for the tables.
    /// </summary>
    internal abstract class SessionPage : UserControl
    {
        protected readonly EditSession Session;
        private readonly Label _blocked = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
        protected readonly Panel Body = new() { Dock = DockStyle.Fill };
        protected readonly Label Status = new() { Dock = DockStyle.Bottom, Height = 24, Padding = new Padding(6, 4, 6, 0), ForeColor = SystemColors.GrayText };
        private bool _stale = true;
        private ROM? _profileRom;
        private Game? _profile;

        protected SessionPage(EditSession session)
        {
            Session = session;
            Dock = DockStyle.Fill;
            Controls.Add(Body); Controls.Add(_blocked); Controls.Add(Status);
            session.Loaded += () => { _pending.Clear(); _stale = true; if (Visible) Reload(); };
            session.Changed += source => { if (ReferenceEquals(source, this)) return; _stale = true; if (Visible) Reload(); };
            session.Saving += Flush;
            VisibleChanged += (_, _) => { if (Visible) { if (_stale) Reload(); } else Flush(); };
            _later.Tick += (_, _) => Flush();
        }

        // ---- live edits ---------------------------------------------------------------------------------------------------------
        // Pages have no Apply button: a change is written into the working ROM a moment after you stop typing (or at once when you
        // leave the page or save). Each pending write is keyed so typing in one box only writes that thing once.
        private readonly System.Windows.Forms.Timer _later = new() { Interval = 450 };
        private readonly Dictionary<string, Action> _pending = [];

        /// <summary>Queue a write; it runs ~0.5 s after the last change (or on Flush).</summary>
        protected void Later(string key, Action write)
        {
            _pending[key] = write;
            _later.Stop(); _later.Start();
        }

        /// <summary>Runs every queued write now.</summary>
        protected void Flush()
        {
            _later.Stop();
            if (_pending.Count == 0 || Rom == null) { _pending.Clear(); return; }
            var writes = _pending.Values.ToList();
            _pending.Clear();
            foreach (var w in writes)
                try { w(); }
                catch (Exception ex) { Status.ForeColor = Color.DarkRed; Status.Text = ex.Message; }
        }

        protected ROM? Rom => Session.Rom;

        /// <summary>The games/&lt;code&gt;.json profile for the open ROM (names, palettes, enemy tables).</summary>
        protected Game? Profile
        {
            get
            {
                if (Rom == null) return null;
                if (!ReferenceEquals(Rom, _profileRom)) { _profileRom = Rom; _profile = RomBrowser.LoadProfile(Rom.ReadBytesAt(0, 0xB0)).Game; }
                return _profile;
            }
        }

        /// <summary>Why the page can't work on this ROM, or null.</summary>
        protected virtual string? Unsupported(ROM rom) => RosterTables.IsSupportedRom(rom) ? null : "This page needs the US ROM (ALFE) the tables were mapped from.";

        protected void Reload()
        {
            Flush();
            _stale = false;
            string? why = Rom == null ? "Open a ROM (File > Open ROM) to use this page." : Unsupported(Rom);
            _blocked.Text = why ?? "";
            _blocked.Visible = why != null;
            Body.Visible = why == null;
            if (why == null) Fill();
        }

        /// <summary>Re-reads everything the page shows from <see cref="Rom"/>.</summary>
        protected abstract void Fill();

        /// <summary>After writing to the ROM: tell the other pages, mark the ROM unsaved, show what happened.</summary>
        protected void Commit(string what)
        {
            Session.NotifyChanged(this);
            Status.ForeColor = SystemColors.ControlText;
            Status.Text = "Saved into the working ROM: " + what + "  (File > Save As writes the file.)";
        }

        protected void Fail(string msg) => MessageBox.Show(this, msg, Text.Length > 0 ? Text : "Can't apply", MessageBoxButtons.OK, MessageBoxIcon.Warning);

        // ---- missing animation frames (DrGero.Engine.AnimationCheck) ------------------------------------------------------------
        /// <summary>Set by the host: open the Sprite editor on a sprite and group to add an animation's frames.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Action<int, AnimationCheck.Need>? OpenSprite { get; set; }

        /// <summary>
        /// Fills a panel with one line per problem: what is missing and a "Fix..." link that opens the Sprite editor on that sprite and group.
        /// <paramref name="who"/> names the sprite in the line (a character form, an enemy). Empty when there are none.
        /// </summary>
        protected void ShowProblems(FlowLayoutPanel panel, IEnumerable<AnimationCheck.Problem> problems, Func<int, string> who, string? intro = null)
        {
            panel.SuspendLayout();
            panel.Controls.Clear();
            var list = problems.ToList();
            if (list.Count > 0 && intro != null) panel.Controls.Add(new Label { Text = intro, UseMnemonic = false, AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.Firebrick, Margin = new Padding(3, 6, 3, 2) });
            foreach (var p in list)
            {
                var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                line.Controls.Add(new Label
                {
                    Text = $"{who(p.Sprite)}: no {p.Need.What} ({p.Detail}).", UseMnemonic = false, AutoSize = true, MaximumSize = new Size(470, 0),
                    ForeColor = Color.Firebrick, Margin = new Padding(3, 3, 3, 3),
                });
                var fix = new LinkLabel { Text = "Fix...", AutoSize = true, Margin = new Padding(6, 3, 3, 3) };
                var problem = p;
                fix.Click += (_, _) => OpenSprite?.Invoke(problem.Sprite, problem.Need);
                line.Controls.Add(fix);
                panel.Controls.Add(line);
            }
            panel.ResumeLayout();
        }

        protected static FlowLayoutPanel ProblemPanel() => new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 4, 0, 4) };

        // ---- small shared builders ------------------------------------------------------------------------------------------
        protected static NumericUpDown Num(int max, int min = 0) => new() { Minimum = min, Maximum = max, Width = 110, ThousandsSeparator = true };
        protected static Label Caption(string text) => new() { Text = text, UseMnemonic = false, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) };
        protected static Label Heading(string text) => new() { Text = text, UseMnemonic = false, AutoSize = true, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Margin = new Padding(3, 10, 3, 6) };
        protected static Label Note(string text, int width = 520) => new() { Text = text, UseMnemonic = false, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 4, 3, 8) };

        protected static TableLayoutPanel Form2() => new() { ColumnCount = 2, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };

        protected static void Row(TableLayoutPanel t, string caption, Control c)
        {
            t.Controls.Add(Caption(caption));
            t.Controls.Add(c);
        }

        protected static string Hex(uint v) => "0x" + v.ToString("X8");

        protected static bool TryHex(string s, out uint v)
        {
            s = s.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
            return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
        }

        protected static ListView NewList() => new()
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false,
        };

        // ---- pictures ---------------------------------------------------------------------------------------------------------
        private readonly Dictionary<int, Image?> _spriteIcons = [];
        private readonly Dictionary<uint, Image?> _abilityIcons = [];

        /// <summary>A character sprite's icon (cached per ROM load).</summary>
        protected Image? SpriteIcon(int spriteId)
        {
            if (Rom == null || Profile == null) return null;
            if (!_spriteIcons.TryGetValue(spriteId, out var img))
            {
                try { img = CharacterIconReader.GetIcon(Rom, Profile, spriteId); } catch { img = null; }
                _spriteIcons[spriteId] = img;
            }
            return img;
        }

        /// <summary>A 32x16 HUD ability icon at a ROM pointer (512 bytes, 8bpp, OBJ palette).</summary>
        protected Image? AbilityIcon(uint pointer)
        {
            if (Rom == null || Profile == null) return null;
            if (!_abilityIcons.TryGetValue(pointer, out var img))
            {
                int at = (int)(pointer & 0x01FFFFFF);
                try { img = at > 0 && at + 512 <= Rom.Length ? DeveloperIntro.RenderIndexedTiled(Rom.ReadBytesAt(at, 512), 4, 2, ItemIconReader.ReadOBJPalette(Rom, Profile)) : null; }
                catch { img = null; }
                _abilityIcons[pointer] = img;
            }
            return img;
        }

        protected void ClearPictureCache() { _spriteIcons.Clear(); _abilityIcons.Clear(); }

        // Stock form names first (most forms have no Scouter entry), then the Scouter's name for the sprite, then its id.
        protected string CharacterName(int spriteId) =>
            RosterTables.OriginalFormNames.TryGetValue(spriteId, out var known) ? known
            : Rom != null && Profile != null && ScouterNames.ForSprite(Rom, Profile, spriteId) is { Length: > 0 } n ? n : $"sprite {spriteId}";

        protected string FormLabel(IReadOnlyList<DisplayRow> rows, int i) =>
            i < rows.Count ? $"{i} - {CharacterName(rows[i].SpriteId)}" : $"{i} - ?";

        /// <summary>A drop-down that draws a picture before each item's text (ability icons, character sprites).</summary>
        protected static ComboBox PictureCombo(Func<object, Image?> picture, int width = 300)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 24, Width = width, MaxDropDownItems = 16 };
            c.DrawItem += (_, e) =>
            {
                e.DrawBackground();
                if (e.Index >= 0)
                {
                    var item = c.Items[e.Index];
                    var img = picture(item);
                    int x = e.Bounds.X + 2;
                    if (img != null)
                    {
                        float scale = Math.Min(40f / img.Width, 20f / img.Height);
                        int w = (int)(img.Width * scale), h = (int)(img.Height * scale);
                        e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                        e.Graphics.DrawImage(img, x, e.Bounds.Y + (e.Bounds.Height - h) / 2, w, h);
                    }
                    TextRenderer.DrawText(e.Graphics, item.ToString(), e.Font, new Point(x + 46, e.Bounds.Y + 4), e.ForeColor);
                }
                e.DrawFocusRectangle();
            };
            return c;
        }

        /// <summary>A list whose rows start with a picture (scaled into an ImageList).</summary>
        protected static ImageList Pictures(Size size) => new() { ImageSize = size, ColorDepth = ColorDepth.Depth32Bit };

        protected static Image Fit(Image? img, Size size)
        {
            var bmp = new Bitmap(size.Width, size.Height);
            if (img == null) return bmp;
            using var g = Graphics.FromImage(bmp);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            float scale = Math.Min((float)size.Width / img.Width, (float)size.Height / img.Height);
            int w = (int)(img.Width * scale), h = (int)(img.Height * scale);
            g.DrawImage(img, (size.Width - w) / 2, (size.Height - h) / 2, w, h);
            return bmp;
        }
    }

    /// <summary>Item for drop-downs: an index, a label, and the value it stands for.</summary>
    internal sealed record Choice(int Index, string Text, object? Value = null)
    {
        public override string ToString() => Text;
    }

    // =================================================================================================================================
    /// <summary>
    /// Party: the six slots a NEW GAME starts with (CharacterDefaultStats_Table). Pick a slot on the left; the right edits its character
    /// form, stats and four ability buttons. Existing saves keep their own copy.
    /// </summary>
    internal sealed class PartyPage : SessionPage
    {
        private readonly ListView _slots = NewList();
        private readonly ImageList _slotPics = Pictures(new Size(32, 32));
        private readonly ComboBox _form;
        private readonly NumericUpDown _hp = Num(65535, 1), _ep = Num(65535), _str = Num(65535), _pow = Num(65535), _end = Num(65535), _exp = Num(int.MaxValue);
        private readonly TextBox _flags = new() { Width = 110 };
        private readonly ComboBox[] _abilities = new ComboBox[4];
        // Per button: usable from the start (flags bit 0x08 << button) and where the story unlocks it (ScriptScan.AbilityUnlocks).
        private readonly CheckBox[] _fromStart = new CheckBox[4];
        private readonly Label[] _unlockedBy = new Label[4];
        private List<(int Slot, int Button, string Where)> _unlocks = [];
        // Party membership: flags bit 0, set/cleared by script ops 79/91 (ScriptScan.PartyChanges).
        private readonly CheckBox _inParty = new() { Text = "In the party when a new game starts", AutoSize = true, Margin = new Padding(3, 5, 3, 3) };
        private readonly Label _partyWhen = new() { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 2, 3, 3), UseMnemonic = false };
        private List<(int Slot, bool Joins, string Where)> _partyChanges = [];
        private readonly FlowLayoutPanel _warnings = ProblemPanel();
        private List<(int Slot, int Sprite, string Where)> _assignments = [];
        // Poses cutscenes make the player (whoever is being played) show: NPCFireKiBlast(0, ...) etc. (ScriptScan.ScriptedAttacks).
        private List<AnimationCheck.Need> _playerCutsceneNeeds = [];
        private List<PartySlot> _party = [];
        private List<DisplayRow> _rows = [];
        private List<AbilityEntry> _abilityList = [];
        private bool _filling;

        /// <summary>Set by the host: open the Abilities page on this ability.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Action<int>? OpenAbility { get; set; }

        public PartyPage(EditSession session) : base(session)
        {
            Text = "Party";
            _slots.Columns.Add("Slot", 230);
            _slots.SmallImageList = _slotPics;
            _slots.SelectedIndexChanged += (_, _) => { if (!_filling) { Flush(); ShowSlot(); } };
            var left = new Panel { Dock = DockStyle.Left, Width = 260, Padding = new Padding(6) };
            left.Controls.Add(_slots);
            left.Controls.Add(Note("The 6 party slots a NEW GAME starts with. Existing saves keep their own copy. 6 is an engine limit.", 240));
            left.Controls[1].Dock = DockStyle.Top;

            _form = PictureCombo(o => o is Choice { Value: int sprite } ? SpriteIcon(sprite) : null, 320);
            var stats = Form2();
            Row(stats, "Character / form", _form);
            Row(stats, "Max HP", _hp); Row(stats, "Max EP", _ep);
            Row(stats, "STR", _str); Row(stats, "POW", _pow); Row(stats, "END", _end);
            Row(stats, "EXP", _exp); Row(stats, "Flags (hex)", _flags);
            var member = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            member.Controls.AddRange([_inParty, _partyWhen]);
            Row(stats, "Party", member);
            _inParty.CheckedChanged += (_, _) =>
            {
                if (_filling || !TryHex(_flags.Text, out uint f)) return;
                _flags.Text = Hex(_inParty.Checked ? f | 1u : f & ~1u); // writes through _flags' TextChanged
            };

            var abil = Form2();
            for (int i = 0; i < 4; i++)
            {
                int button = i;
                _abilities[i] = PictureCombo(o => o is Choice { Value: AbilityEntry a } ? AbilityIcon(a.ReadyIcon) : null, 320);
                var edit = new LinkLabel { Text = "edit ability", AutoSize = true, Margin = new Padding(8, 7, 3, 3) };
                edit.Click += (_, _) => { if (_abilities[button].SelectedItem is Choice c) OpenAbility?.Invoke(c.Index); };
                _fromStart[i] = new CheckBox { Text = "usable from the start", AutoSize = true, Margin = new Padding(8, 5, 3, 3) };
                _unlockedBy[i] = new Label { AutoSize = true, UseMnemonic = false, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 7, 3, 3), MaximumSize = new Size(380, 0) };
                var line = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
                line.Controls.AddRange([_abilities[i], edit, _fromStart[i], _unlockedBy[i]]);
                Row(abil, $"Button {i + 1}", line);
                _abilities[i].SelectedIndexChanged += (_, _) => Changed();
                _fromStart[i].CheckedChanged += (_, _) =>
                {
                    if (_filling || !TryHex(_flags.Text, out uint f)) return;
                    uint bit = DrGero.Quests.ScriptScan.AbilityUnlockBit(button);
                    _flags.Text = Hex(_fromStart[button].Checked ? f | bit : f & ~bit); // writes through _flags' TextChanged
                    ShowUnlocks();
                };
            }
            // Every change is written a moment later (no Apply button); switching slots writes the one you were on first.
            _form.SelectedIndexChanged += (_, _) => { if (!_filling && _form.SelectedItem is Choice { Index: < 0, Value: int newSprite }) NewFormFor(newSprite); else Changed(); };
            foreach (var box in new[] { _hp, _ep, _str, _pow, _end, _exp }) box.ValueChanged += (_, _) => Changed();
            _flags.TextChanged += (_, _) => { Changed(); if (!_filling) { ShowUnlocks(); if (TryHex(_flags.Text, out uint f)) ShowMembership(f); } };

            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 4, 6, 6) };
            right.Controls.AddRange([Heading("Character and stats"), stats,
                Note("STR / POW / END are scaled: 256 = 1.0. The form decides the sprite, portrait and transformations (Characters & forms page)."),
                Heading("Ability buttons"), abil,
                Note("Abilities belong to the slot, not the character: a character swapped into the slot by a script uses these four. Add or change abilities on the Abilities page. " +
                     "A button is only usable once it is unlocked: from the start, or when the story unlocks it (L skips locked ones, and the menu says \"not available yet\")."),
                _warnings]);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        protected override void Fill()
        {
            ClearPictureCache();
            _filling = true;
            _party = RosterTables.ReadDefaultParty(Rom!);
            _rows = RosterTables.ReadDisplayRows(Rom!);
            _abilityList = RosterTables.ReadAbilities(Rom!);
            _assignments = DrGero.Quests.ScriptScan.FormAssignments(Rom!);
            _unlocks = DrGero.Quests.ScriptScan.AbilityUnlocks(Rom!);
            _partyChanges = DrGero.Quests.ScriptScan.PartyChanges(Rom!);
            // Only the ki blast ones: every playable character can be the one played then. The one player Kamehameha (Zone 14 Area 3)
            // is a scene you play as Goku, and Gohan's Saiyan armour or Hercule have no Kamehameha pose, so checking it for all would be noise.
            _playerCutsceneNeeds = [.. DrGero.Quests.ScriptScan.ScriptedAttacks(Rom!).Where(a => a.Character == 0 && a.Opcode is 96 or 99)
                .Select(a => AnimationCheck.ForScriptedAttack(a.Opcode)!).DistinctBy(n => (n.Group, n.Frames))];
            var names = AbilityNames.ReadAll(Rom!, _abilityList.Count);
            int keep = _slots.SelectedIndices.Count > 0 ? _slots.SelectedIndices[0] : 0;

            FillForms();
            foreach (var c in _abilities)
            {
                c.Items.Clear();
                for (int i = 0; i < _abilityList.Count; i++) c.Items.Add(new Choice(i, $"{i} - {names[i]}", _abilityList[i]));
            }

            _slots.BeginUpdate();
            _slots.Items.Clear(); _slotPics.Images.Clear();
            for (int s = 0; s < _party.Count; s++)
            {
                int row = _party[s].DisplayIndex;
                int sprite = row < _rows.Count ? _rows[row].SpriteId : -1;
                _slotPics.Images.Add(Fit(sprite >= 0 ? SpriteIcon(sprite) : null, new Size(32, 32)));
                _slots.Items.Add(new ListViewItem($"Slot {s + 1}: {(sprite >= 0 ? CharacterName(sprite) : "?")}", s));
            }
            _slots.EndUpdate();
            _filling = false;
            if (_slots.Items.Count > 0) _slots.Items[Math.Min(keep, _slots.Items.Count - 1)].Selected = true;
            ShowSlot();
        }

        private int Slot => _slots.SelectedIndices.Count > 0 ? _slots.SelectedIndices[0] : -1;

        private void ShowSlot()
        {
            if (Slot < 0 || Slot >= _party.Count) return;
            _filling = true;
            var s = _party[Slot];
            _form.SelectedIndex = s.DisplayIndex < _form.Items.Count ? s.DisplayIndex : -1;
            _hp.Value = Math.Max(1, (int)s.MaxHp); _ep.Value = s.MaxEp;
            _str.Value = s.Str; _pow.Value = s.Pow; _end.Value = s.End;
            _exp.Value = Math.Min(s.Exp, (uint)int.MaxValue);
            _flags.Text = Hex(s.Flags);
            ShowMembership(s.Flags);
            for (int a = 0; a < 4; a++) _abilities[a].SelectedIndex = s.Abilities[a] < _abilities[a].Items.Count ? s.Abilities[a] : -1;
            _filling = false;
            ShowUnlocks();
            CheckWarnings();
        }

        // Every form in the table, then every other sprite in the ROM: picking one of those makes a new form for it (a copy of the slot's
        // current form with the new sprite and no transformation), so any character can be a party member.
        private void FillForms()
        {
            _form.Items.Clear();
            for (int i = 0; i < _rows.Count; i++) _form.Items.Add(new Choice(i, FormLabel(_rows, i), (int)_rows[i].SpriteId));
            var used = _rows.Select(r => (int)r.SpriteId).ToHashSet();
            for (int id = 7; id < 256; id++) // 1-6 mean "party slot n" to the engine
                if (!used.Contains(id) && FrameImport.HasRecord(Rom!, id))
                    _form.Items.Add(new Choice(-1, $"+ {CharacterName(id)} (sprite {id}): new form", id));
        }

        private void NewFormFor(int sprite)
        {
            if (Rom == null || Slot < 0) return;
            try
            {
                var from = _rows[Math.Min(_party[Slot].DisplayIndex, _rows.Count - 1)];
                var row = DisplayRow.FromBytes(from.ToBytes());
                row.SpriteId = (byte)sprite;
                row.Flags = 0; // a base form, not a transformation
                int index = RosterTables.DisplayRowCount(Rom);
                row.TransformedIndex = row.DetransformedIndex = (byte)index; // links to itself: it has no transformation
                RosterTables.AddDisplayRow(Rom, row);
                _rows = RosterTables.ReadDisplayRows(Rom);
                _filling = true;
                FillForms();
                _form.SelectedIndex = index;
                _filling = false;
                Commit($"New form {index} for {CharacterName(sprite)} (sprite {sprite}); it keeps the portrait of form {_party[Slot].DisplayIndex}, change it on Characters & forms.");
                Changed();
            }
            catch (Exception ex) { _filling = true; _form.SelectedIndex = _party[Slot].DisplayIndex; _filling = false; Status.ForeColor = Color.DarkRed; Status.Text = ex.Message; }
        }

        private void ShowMembership(uint flags)
        {
            bool was = _filling;
            _filling = true;
            _inParty.Checked = (flags & 1) != 0;
            _filling = was;
            var joins = _partyChanges.Where(p => p.Slot == Slot && p.Joins).Select(p => p.Where).Distinct().ToList();
            var leaves = _partyChanges.Where(p => p.Slot == Slot && !p.Joins).Select(p => p.Where).Distinct().ToList();
            string List(List<string> l) => string.Join("; ", l.Take(3)) + (l.Count > 3 ? $" (+{l.Count - 3})" : "");
            _partyWhen.Text = (joins.Count > 0 ? "Joins: " + List(joins) : (flags & 1) != 0 ? "" : "NO script adds this slot, so it never joins.")
                + (leaves.Count > 0 ? "\nLeaves: " + List(leaves) : "")
                + "\nOnly slots in the party can be switched to. Scripts add and remove them (Zenkai: SetCharacterInPartyFlag / ClearCharacterInPartyFlag).";
            _partyWhen.ForeColor = joins.Count == 0 && (flags & 1) == 0 ? Color.Firebrick : SystemColors.GrayText;
        }

        private void ShowUnlocks()
        {
            if (Slot < 0 || !TryHex(_flags.Text, out uint flags)) return;
            _filling = true;
            for (int b = 0; b < 4; b++)
            {
                bool start = (flags & DrGero.Quests.ScriptScan.AbilityUnlockBit(b)) != 0;
                _fromStart[b].Checked = start;
                var by = _unlocks.Where(u => u.Slot == Slot && u.Button == b).Select(u => u.Where).Distinct().ToList();
                _unlockedBy[b].Text = start ? "" : by.Count > 0 ? "unlocked by " + string.Join("; ", by.Take(2)) + (by.Count > 2 ? $" (+{by.Count - 2})" : "")
                    : "NEVER unlocked: this button can't be used";
                _unlockedBy[b].ForeColor = !start && by.Count == 0 ? Color.Firebrick : SystemColors.GrayText;
            }
            _filling = false;
        }

        private PartySlot? Edited(out string? problem)
        {
            problem = null;
            if (Slot < 0) { problem = "Pick a slot."; return null; }
            if (_form.SelectedIndex < 0) { problem = "Pick a character form."; return null; }
            if (!TryHex(_flags.Text, out uint flags)) { problem = "Flags must be hex."; return null; }
            var abil = new byte[4];
            for (int a = 0; a < 4; a++)
            {
                if (_abilities[a].SelectedIndex < 0) { problem = $"Pick an ability for button {a + 1} ((none) for an empty one)."; return null; }
                abil[a] = (byte)_abilities[a].SelectedIndex;
            }
            var old = _party[Slot];
            return new PartySlot
            {
                CurrentHp = (ushort)_hp.Value, MaxHp = (ushort)_hp.Value, CurrentEp = (ushort)_ep.Value, MaxEp = (ushort)_ep.Value,
                DisplayIndex = (byte)_form.SelectedIndex, AbilityIndex = old.AbilityIndex,
                Str = (ushort)_str.Value, Pow = (ushort)_pow.Value, End = (ushort)_end.Value, Exp = (uint)_exp.Value, Flags = flags, Abilities = abil,
            };
        }

        // Every form this slot can be in (its starting form, the forms scripts put it into, and their transformations) must have the
        // poses its four abilities play, or using one shows garbage (DrGero.Engine.AnimationCheck).
        private void CheckWarnings()
        {
            if (Rom == null || Edited(out _) is not { } s) { _warnings.Controls.Clear(); return; }
            var needs = s.Abilities.Distinct().Where(a => a < _abilityList.Count)
                .Select(a => AbilityAnimations.Get(Rom, _abilityList[a]) is int anim ? AnimationCheck.ForPlayerAnimation(anim) : null)
                .OfType<AnimationCheck.Need>().Concat(_playerCutsceneNeeds).Distinct().ToList();
            var forms = AnimationCheck.SlotForms(_rows, s.DisplayIndex, Slot, _assignments);
            var problems = AnimationCheck.CheckAll(Rom, forms.Select(r => (int)_rows[r].SpriteId), needs);
            string FormOf(int sprite)
            {
                int r = forms.FirstOrDefault(f => _rows[f].SpriteId == sprite);
                return $"Form {r} ({CharacterName(sprite)}){(r == s.DisplayIndex && _assignments.Any(a => a.Slot == Slot) ? ", the starting form (scripts change it later)" : "")}";
            }
            ShowProblems(_warnings, problems, FormOf, "Some forms this character can be in have no frames for an ability it uses:");
        }

        private void Changed()
        {
            if (_filling) return;
            CheckWarnings();
            int slot = Slot;
            if (slot < 0 || Edited(out _) is not { } s) return;
            Later("slot", () => Write(slot, s));
        }

        private void Write(int slot, PartySlot s)
        {
            if (Rom == null) return;
            RosterTables.WriteDefaultSlot(Rom, slot, s);
            _party[slot] = s;
            // Only this slot's row changes (name and picture follow the form).
            int sprite = s.DisplayIndex < _rows.Count ? _rows[s.DisplayIndex].SpriteId : -1;
            _slotPics.Images[slot] = Fit(sprite >= 0 ? SpriteIcon(sprite) : null, new Size(32, 32));
            _slots.Items[slot].Text = $"Slot {slot + 1}: {(sprite >= 0 ? CharacterName(sprite) : "?")}";
            Commit($"party slot {slot + 1} (a NEW GAME starts with it).");
        }
    }

    // =================================================================================================================================
    /// <summary>
    /// Abilities (g_AbilityTable): list, create, edit, delete. An ability is two HUD icons + an is-ready function + an on-use function;
    /// stock abilities 0-13 can be edited but not deleted. Names are DBZKit's own (AbilityNames), the game shows only icons.
    /// </summary>
    internal sealed class AbilitiesPage : SessionPage
    {
        private readonly ListView _list = NewList();
        private readonly ImageList _icons = Pictures(new Size(48, 24));
        private readonly TextBox _name = new() { Width = 300 };
        private readonly ComboBox _iconPick;
        private readonly PictureBox _ready = new() { Size = new Size(96, 48), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
        private readonly PictureBox _cooling = new() { Size = new Size(96, 48), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
        private readonly ComboBox _anim = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        // EP: what you need before it can be used, and what it takes (DrGero.Engine.AbilityCosts; they differ in the stock game).
        private readonly NumericUpDown _epNeeds = Num(255), _epUses = Num(255);
        private readonly Label _epNote = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 7, 3, 3), UseMnemonic = false };
        private readonly Label _usedBy = new() { AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(3, 7, 3, 3) };
        private readonly ComboBox _giveSlot = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        private readonly ComboBox _giveButton = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        private readonly TextBox _isReady = new() { Width = 110 }, _onUse = new() { Width = 110 }, _readyPtr = new() { Width = 110 }, _coolPtr = new() { Width = 110 };
        private readonly Button _delete = new() { Text = "Delete", AutoSize = true };
        private readonly FlowLayoutPanel _frames = ProblemPanel();
        private List<AbilityEntry> _abilities = [];
        private List<string> _names = [];
        private bool _filling;

        private const string CustomAnim = "(its own code: not swappable)";

        public AbilitiesPage(EditSession session) : base(session)
        {
            Text = "Abilities";
            _list.Columns.Add("#", 40); _list.Columns.Add("Name", 170); _list.Columns.Add("Animation", 120); _list.Columns.Add("EP", 60); _list.Columns.Add("Used by", 150);
            _list.SmallImageList = _icons;
            _list.SelectedIndexChanged += (_, _) => { if (!_filling) { Flush(); ShowAbility(); } };

            var newCopy = new Button { Text = "New (copy of selected)", AutoSize = true };
            newCopy.Click += (_, _) => AddCopy();
            var newTransform = new Button { Text = "New transformation...", AutoSize = true };
            newTransform.Click += (_, _) => AddTransformation();
            _delete.Click += (_, _) => Delete();
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
            bar.Controls.AddRange([newCopy, newTransform, _delete]);
            var left = new Panel { Dock = DockStyle.Left, Width = 560, Padding = new Padding(6) };
            left.Controls.Add(_list); left.Controls.Add(bar);

            _iconPick = PictureCombo(o => o is Choice { Value: (uint r, uint _) } ? AbilityIcon(r) : null, 300);
            _iconPick.SelectedIndexChanged += (_, _) =>
            {
                if (_filling || _iconPick.SelectedItem is not Choice { Value: (uint r, uint c) }) return;
                _readyPtr.Text = Hex(r); _coolPtr.Text = Hex(c); ShowIcons();
                Changed();
            };
            var main = Form2();
            Row(main, "Name", _name);
            Row(main, "HUD icons", _iconPick);
            var pics = new FlowLayoutPanel { AutoSize = true };
            pics.Controls.AddRange([_ready, new Label { Text = "ready  /  cooling", AutoSize = true, Margin = new Padding(6, 18, 6, 0) }, _cooling]);
            Row(main, "", pics);
            Row(main, "Animation", _anim);
            var epLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            epLine.Controls.AddRange([new Label { Text = "needs", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, _epNeeds,
                new Label { Text = "uses", AutoSize = true, Margin = new Padding(12, 7, 3, 3) }, _epUses, _epNote]);
            Row(main, "EP", epLine);
            _epNeeds.ValueChanged += (_, _) => Changed();
            _epUses.ValueChanged += (_, _) => Changed();
            Row(main, "Used by", _usedBy);

            _giveButton.Items.AddRange(["Button 1", "Button 2", "Button 3", "Button 4"]);
            _giveButton.SelectedIndex = 0;
            var give = new Button { Text = "Give to slot", AutoSize = true };
            give.Click += (_, _) => GiveToSlot();
            var giveRow = new FlowLayoutPanel { AutoSize = true };
            giveRow.Controls.AddRange([_giveSlot, _giveButton, give]);

            var adv = Form2();
            Row(adv, "Ready icon", _readyPtr); Row(adv, "Cooling icon", _coolPtr);
            Row(adv, "IsReady function", _isReady); Row(adv, "OnUse function", _onUse);
            var advBox = new GroupBox { Text = "Advanced (ROM pointers)", AutoSize = true, Padding = new Padding(8) };
            advBox.Controls.Add(adv);
            _readyPtr.TextChanged += (_, _) => { if (!_filling) { ShowIcons(); Changed(); } };
            _coolPtr.TextChanged += (_, _) => { if (!_filling) { ShowIcons(); Changed(); } };
            // Every change is written a moment later; there is no Apply button.
            _name.TextChanged += (_, _) => Changed();
            _isReady.TextChanged += (_, _) => Changed();
            _onUse.TextChanged += (_, _) => Changed();
            _anim.SelectedIndexChanged += (_, _) => Changed();

            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 4, 6, 6) };
            right.Controls.AddRange([Heading("Ability"), main, _frames,
                Note("Changing the animation writes a copy of the stock on-use routine that plays the new one (the EP cost stays). A new kind of attack needs new code; " +
                     "new combinations of existing icons and attacks are just data."),
                Heading("Give it to a party slot"), giveRow, Note("Sets that slot's button in the NEW GAME party (Party page)."),
                advBox]);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        public void Select(int index)
        {
            if (index >= 0 && index < _list.Items.Count) { _list.Items[index].Selected = true; _list.Items[index].EnsureVisible(); }
        }

        private int Picked => _list.SelectedIndices.Count > 0 ? _list.SelectedIndices[0] : -1;

        private static string AnimLabel(int a) => AbilityAnimations.Known.TryGetValue(a, out var k) ? $"{a} - {k.Name}" : $"{a} - (unlisted)";

        protected override void Fill()
        {
            ClearPictureCache();
            _filling = true;
            int keep = Math.Max(0, Picked);
            _abilities = RosterTables.ReadAbilities(Rom!);
            _names = AbilityNames.ReadAll(Rom!, _abilities.Count);
            var party = RosterTables.ReadDefaultParty(Rom!);
            var rows = RosterTables.ReadDisplayRows(Rom!);
            string SlotName(int s) => party[s].DisplayIndex < rows.Count ? CharacterName(rows[party[s].DisplayIndex].SpriteId) : $"slot {s + 1}";

            _list.BeginUpdate();
            _list.Items.Clear(); _icons.Images.Clear();
            for (int i = 0; i < _abilities.Count; i++)
            {
                var a = _abilities[i];
                _icons.Images.Add(Fit(AbilityIcon(a.ReadyIcon), new Size(48, 24)));
                int? anim = AbilityAnimations.Get(Rom!, a);
                string ep = EpText(a);
                var users = Enumerable.Range(0, party.Count).Where(s => party[s].Abilities.Contains((byte)i)).Select(SlotName).ToList();
                _list.Items.Add(new ListViewItem([i.ToString(), _names[i], anim is int x ? AnimLabel(x) : "own code", ep, users.Count > 0 ? string.Join(", ", users) : "-"], i));
            }
            _list.EndUpdate();

            // Icon choices: the profile's named icons, then any other pair an ability uses.
            _iconPick.Items.Clear();
            var seen = new HashSet<(uint, uint)>();
            foreach (var ic in Profile?.AbilityIcons ?? [])
                if (seen.Add(((uint)(0x08000000 | ic.Ready), (uint)(0x08000000 | ic.Cooling))))
                    _iconPick.Items.Add(new Choice(_iconPick.Items.Count, ic.Name, ((uint)(0x08000000 | ic.Ready), (uint)(0x08000000 | ic.Cooling))));
            for (int i = 0; i < _abilities.Count; i++)
                if (seen.Add((_abilities[i].ReadyIcon, _abilities[i].CoolingIcon)))
                    _iconPick.Items.Add(new Choice(_iconPick.Items.Count, $"as {_names[i]}", (_abilities[i].ReadyIcon, _abilities[i].CoolingIcon)));

            _anim.Items.Clear();
            _anim.Items.Add(CustomAnim);
            foreach (var k in AbilityAnimations.Known.Keys.Order()) _anim.Items.Add(AnimLabel(k));

            _giveSlot.Items.Clear();
            for (int s = 0; s < party.Count; s++) _giveSlot.Items.Add($"Slot {s + 1}: {SlotName(s)}");
            if (_giveSlot.Items.Count > 0) _giveSlot.SelectedIndex = 0;
            _filling = false;
            if (_list.Items.Count > 0) Select(Math.Min(keep, _list.Items.Count - 1));
            Status.Text = $"{_abilities.Count} of {AbilityNames.MarkerSlot} abilities.";
        }

        private void ShowAbility()
        {
            int i = Picked;
            if (i < 0 || i >= _abilities.Count) return;
            _filling = true;
            var a = _abilities[i];
            _name.Text = _names[i];
            _readyPtr.Text = Hex(a.ReadyIcon); _coolPtr.Text = Hex(a.CoolingIcon);
            _isReady.Text = Hex(a.IsReady); _onUse.Text = Hex(a.OnUse);
            _iconPick.SelectedItem = _iconPick.Items.Cast<Choice>().FirstOrDefault(c => c.Value is (uint r, uint cl) && r == a.ReadyIcon && cl == a.CoolingIcon);
            int? anim = AbilityAnimations.Get(Rom!, a);
            string label = anim is int x ? AnimLabel(x) : CustomAnim;
            if (!_anim.Items.Contains(label)) _anim.Items.Add(label);
            _anim.SelectedItem = label;
            _anim.Enabled = anim != null; // only the stock on-use routine can be re-pointed at another animation
            int? needs = AbilityCosts.Needs(Rom!, a), uses = AbilityCosts.Uses(Rom!, a);
            var (maxNeeds, maxUses) = AbilityCosts.Limits(Rom!, a);
            _epNeeds.Maximum = maxNeeds; _epUses.Maximum = maxUses;
            _epNeeds.Enabled = needs != null; _epNeeds.Value = Math.Clamp(needs ?? 0, 0, maxNeeds);
            _epUses.Enabled = uses != null; _epUses.Value = Math.Clamp(uses ?? 0, 0, maxUses);
            _epNote.Text = needs == null && uses == null ? "no EP cost (or set by its own code)"
                : needs == null || uses == null ? "the other is set by its own code" : "you need at least the first to use it; it takes the second";
            _usedBy.Text = _list.Items[i].SubItems[4].Text;
            _delete.Enabled = i >= RosterTables.OriginalAbilityCount;
            _filling = false;
            ShowIcons();
            ShowFrames(a);
        }

        // "20 / 10" = needs 20, uses 10.
        private string EpText(AbilityEntry a) => (AbilityCosts.Needs(Rom!, a), AbilityCosts.Uses(Rom!, a)) switch
        {
            (null, null) => "-", (int n, int u) when n == u => n.ToString(), (var n, var u) => $"{n?.ToString() ?? "?"} / {u?.ToString() ?? "?"}",
        };

        private void ShowIcons()
        {
            _ready.Image = TryHex(_readyPtr.Text, out uint r) ? AbilityIcon(r) : null;
            _cooling.Image = TryHex(_coolPtr.Text, out uint c) ? AbilityIcon(c) : null;
        }

        private void Changed()
        {
            if (_filling) return;
            int i = Picked;
            if (i < 0) return;
            Later("ability", () => Write(i));
        }

        private void Write(int i)
        {
            if (Rom == null || i < 0 || i >= _abilities.Count) return;
            if (!TryHex(_readyPtr.Text, out uint ready) || !TryHex(_coolPtr.Text, out uint cool) || !TryHex(_isReady.Text, out uint isReady) || !TryHex(_onUse.Text, out uint onUse))
            { Status.ForeColor = Color.DarkRed; Status.Text = "Not saved: the pointers must be hex (0x08xxxxxx)."; return; }
            var e = new AbilityEntry { ReadyIcon = ready, CoolingIcon = cool, IsReady = isReady, OnUse = onUse };
            if (_anim.Enabled && _anim.SelectedItem is string pick && pick != CustomAnim && int.TryParse(pick.Split(' ')[0], out int want)
                && AbilityAnimations.Get(Rom, _abilities[i]) is int have && have != want)
            {
                e.OnUse = AbilityAnimations.CloneWithAnimation(Rom, _abilities[i], want);
                _filling = true; _onUse.Text = Hex(e.OnUse); _filling = false;
            }
            try
            {
                var priced = AbilityCosts.Set(Rom, _abilities, i, e, _epNeeds.Enabled ? (int)_epNeeds.Value : null, _epUses.Enabled ? (int)_epUses.Value : null);
                if (priced.IsReady != e.IsReady || priced.OnUse != e.OnUse)
                {
                    e = priced; // got its own copy of shared code
                    _filling = true; _isReady.Text = Hex(e.IsReady); _onUse.Text = Hex(e.OnUse); _filling = false;
                }
            }
            catch (InvalidOperationException ex) { Status.ForeColor = Color.DarkRed; Status.Text = "EP not changed: " + ex.Message; }
            RosterTables.WriteAbility(Rom, i, e);
            _abilities[i] = e;
            string name = _name.Text.Trim();
            if (name.Length > 0 && name != _names[i])
            {
                _names[i] = name;
                AbilityNames.WriteAll(Rom, _names);
            }
            // Only this row changes.
            var item = _list.Items[i];
            _icons.Images[i] = Fit(AbilityIcon(e.ReadyIcon), new Size(48, 24));
            item.SubItems[1].Text = _names[i];
            int? anim = AbilityAnimations.Get(Rom, e);
            item.SubItems[2].Text = anim is int x ? AnimLabel(x) : "own code";
            item.SubItems[3].Text = EpText(e);
            _list.Invalidate();
            ShowFrames(e);
            Commit($"ability {i} ({_names[i]}).");
        }

        // Every form of every party slot that has this ability must have the pose its animation plays (DrGero.Engine.AnimationCheck).
        private void ShowFrames(AbilityEntry a)
        {
            if (Rom == null || AbilityAnimations.Get(Rom, a) is not int anim || AnimationCheck.ForPlayerAnimation(anim) is not { } need)
            { _frames.Controls.Clear(); return; }
            int index = _abilities.IndexOf(a);
            var party = RosterTables.ReadDefaultParty(Rom);
            var rows = RosterTables.ReadDisplayRows(Rom);
            var assignments = DrGero.Quests.ScriptScan.FormAssignments(Rom);
            var sprites = new Dictionary<int, string>();
            for (int s = 0; s < party.Count; s++)
            {
                if (index < 0 || !party[s].Abilities.Contains((byte)index)) continue;
                foreach (int r in AnimationCheck.SlotForms(rows, party[s].DisplayIndex, s, assignments))
                    sprites.TryAdd(rows[r].SpriteId, $"Slot {s + 1}, form {r} ({CharacterName(rows[r].SpriteId)})");
            }
            ShowProblems(_frames, AnimationCheck.CheckAll(Rom, sprites.Keys, [need]), sp => sprites[sp],
                $"This ability plays the {need.What} (group {need.Group}); these forms of the characters that have it can't show it:");
        }

        private void AddCopy()
        {
            int i = Picked;
            if (Rom == null || i < 0) { Fail("Select an ability to copy."); return; }
            try
            {
                int idx = RosterTables.AddAbility(Rom, _abilities[i]);
                var names = AbilityNames.ReadAll(Rom, idx + 1);
                names[idx] = $"{_names[i]} copy";
                AbilityNames.WriteAll(Rom, names);
                Fill(); Select(idx);
                Commit($"Added ability {idx}, a copy of {_names[i]}. Rename it and change its icons or animation; changes save as you go.");
            }
            catch (Exception ex) { Fail(ex.Message); }
        }

        private void Delete()
        {
            int i = Picked;
            if (Rom == null || i < RosterTables.OriginalAbilityCount) return;
            if (MessageBox.Show(this, $"Delete ability {i} ({_names[i]})? Abilities after it move down one; party slots that used it get (none).\n" +
                                      "Saves made before this keep the old numbers.", "Delete ability", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            try { RosterTables.DeleteAbility(Rom, i); Fill(); Commit($"Deleted ability {i}."); }
            catch (Exception ex) { Fail(ex.Message); }
        }

        private void GiveToSlot()
        {
            int i = Picked;
            if (Rom == null || i < 0 || _giveSlot.SelectedIndex < 0) return;
            var party = RosterTables.ReadDefaultParty(Rom);
            var slot = party[_giveSlot.SelectedIndex];
            slot.Abilities[_giveButton.SelectedIndex] = (byte)i;
            RosterTables.WriteDefaultSlot(Rom, _giveSlot.SelectedIndex, slot);
            Fill(); Select(i);
            Commit($"{_names[i]} is now {_giveButton.SelectedItem} of party slot {_giveSlot.SelectedIndex + 1} (NEW GAME).");
        }

        // A new ability that switches the active character to another form (DrGero/TransformationAbility.cs).
        private void AddTransformation()
        {
            if (Rom == null) return;
            var rows = RosterTables.ReadDisplayRows(Rom);
            using var dlg = new Form
            {
                Text = "New transformation ability", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(580, 300), AutoScaleMode = AutoScaleMode.Font,
            };
            var target = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 180, Top = 14, Width = 380 };
            var revert = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 180, Top = 50, Width = 380 };
            var icons = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 180, Top = 122, Width = 380 };
            var ep = new NumericUpDown { Left = 180, Top = 86, Width = 90, Minimum = 0, Maximum = 999, Value = 30 };
            var revertible = new CheckBox { Text = "Make the target form revertible with the stock Transformation ability", Left = 180, Top = 156, Width = 390, Checked = true };
            var newForm = new CheckBox { Text = "Create it as a NEW form: copy the \"Becomes\" form with a NEW sprite id (recolour it in the Sprite editor)", Left = 180, Top = 184, Width = 390, Height = 40, Checked = true };
            newForm.CheckedChanged += (_, _) => revertible.Enabled = !newForm.Checked;
            for (int i = 0; i < rows.Count; i++) { target.Items.Add(FormLabel(rows, i)); revert.Items.Add(FormLabel(rows, i)); }
            for (int i = 0; i < _abilities.Count; i++) icons.Items.Add($"{i} - {_names[i]}");
            target.SelectedIndex = Math.Min(20, rows.Count - 1);
            revert.SelectedIndex = Math.Min(19, rows.Count - 1);
            icons.SelectedIndex = Math.Min(11, _abilities.Count - 1);
            target.SelectedIndexChanged += (_, _) => { if (target.SelectedIndex >= 0) revert.SelectedIndex = Math.Min(rows[target.SelectedIndex].DetransformedIndex, rows.Count - 1); };
            var ok = new Button { Text = "Add", DialogResult = DialogResult.OK, Left = 390, Top = 255, Width = 80 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 480, Top = 255, Width = 80 };
            dlg.AcceptButton = ok; dlg.CancelButton = cancel;
            dlg.Controls.AddRange([
                new Label { Text = "Becomes (form) / copy of:", Left = 12, Top = 18, Width = 165 }, target,
                new Label { Text = "Reverts to (form):", Left = 12, Top = 54, Width = 165 }, revert,
                new Label { Text = "EP cost:", Left = 12, Top = 90, Width = 165 }, ep,
                new Label { Text = "Use the HUD icons of:", Left = 12, Top = 126, Width = 165 }, icons,
                revertible, newForm, ok, cancel]);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                string extra = "";
                TransformationAbility.Result result;
                if (newForm.Checked)
                {
                    var made = TransformationAbility.AddWithNewForm(Rom, target.SelectedIndex, (int)ep.Value, icons.SelectedIndex, revert.SelectedIndex);
                    result = made.Ability;
                    extra = $"New form {made.NewRow} with new sprite id {made.NewSprite}. ";
                }
                else result = TransformationAbility.Add(Rom, target.SelectedIndex, (int)ep.Value, icons.SelectedIndex, revertible.Checked, revert.SelectedIndex);
                int idx = RosterTables.AbilityCount(Rom) - 1;
                var names = AbilityNames.ReadAll(Rom, idx + 1);
                names[idx] = $"Transform to {CharacterName(RosterTables.ReadDisplayRows(Rom)[target.SelectedIndex].SpriteId)}";
                AbilityNames.WriteAll(Rom, names);
                Fill(); Select(idx);
                Commit(extra + result.Notes);
            }
            catch (Exception ex) { Fail(ex.Message); }
        }
    }

    // =================================================================================================================================
    /// <summary>Characters &amp; forms (the display table): each row is one character form, with its sprite, portrait and transformation links.</summary>
    internal sealed class FormsPage : SessionPage
    {
        private readonly ListView _list = NewList();
        private readonly ImageList _pics = Pictures(new Size(32, 32));
        private readonly PictureBox _preview = new() { Size = new Size(128, 128), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
        private readonly NumericUpDown _sprite = Num(255), _portrait = Num(255), _minFrames = Num(255), _maxFrames = Num(255), _t2 = Num(255), _unk3 = Num(255), _unk9 = Num(255), _unkA = Num(65535);
        private readonly ComboBox _transformed = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 }, _reverts = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        private readonly CheckBox _isTransformed = new() { Text = "transformed form", AutoSize = true };
        private readonly TextBox _flags = new() { Width = 110 }, _unkC = new() { Width = 110 }, _vtable = new() { Width = 110 };
        private List<DisplayRow> _rows = [];
        private bool _filling;
        private readonly FlowLayoutPanel _cutscene = ProblemPanel();
        private readonly CheckBox _ownAbilities = new() { Text = "This character has its own abilities", AutoSize = true, Margin = new Padding(3, 5, 3, 3) };
        private readonly ComboBox[] _ownPick = new ComboBox[4];
        private List<AbilityEntry> _abilityList = [];

        private void OwnChanged()
        {
            if (_filling) return;
            int i = Picked;
            if (i < 0) return;
            Later("own", () =>
            {
                if (Rom == null) return;
                if (_ownAbilities.Checked && _ownPick.Any(p => p.SelectedIndex < 0)) { Status.ForeColor = Color.DarkRed; Status.Text = "Pick all four abilities ((none) for an empty button)."; return; }
                try
                {
                    CharacterAbilities.Set(Rom, i, _ownAbilities.Checked ? [.. _ownPick.Select(p => (byte)p.SelectedIndex)] : null);
                    _rows[i] = RosterTables.ReadDisplayRows(Rom)[i];
                    Commit(_ownAbilities.Checked ? $"form {i} has its own abilities." : $"form {i} uses its slot's abilities.");
                }
                catch (InvalidOperationException ex) { Status.ForeColor = Color.DarkRed; Status.Text = ex.Message; }
            });
        }

        public FormsPage(EditSession session) : base(session)
        {
            Text = "Characters & forms";
            _list.Columns.Add("Form", 260);
            _list.SmallImageList = _pics;
            _list.SelectedIndexChanged += (_, _) => { if (!_filling) { Flush(); ShowRow(); } };
            var add = new Button { Text = "New (copy of selected)", AutoSize = true };
            add.Click += (_, _) => AddRow();
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
            bar.Controls.Add(add);
            var left = new Panel { Dock = DockStyle.Left, Width = 300, Padding = new Padding(6) };
            left.Controls.Add(_list); left.Controls.Add(bar);

            _sprite.ValueChanged += (_, _) => { if (!_filling) _preview.Image = SpriteIcon((int)_sprite.Value); };
            _isTransformed.CheckedChanged += (_, _) =>
            {
                if (_filling || !TryHex(_flags.Text, out uint f)) return;
                _flags.Text = "0x" + ((f & ~1u) | (_isTransformed.Checked ? 1u : 0u)).ToString("X2");
            };
            var main = Form2();
            Row(main, "Sprite id", _sprite);
            Row(main, "", _preview);
            Row(main, "Portrait", _portrait);
            Row(main, "Transforms into", _transformed);
            Row(main, "Reverts to", _reverts);
            Row(main, "", _isTransformed);
            var adv = Form2();
            Row(adv, "Flags (hex)", _flags); Row(adv, "MinFrames", _minFrames); Row(adv, "MaxFrames", _maxFrames); Row(adv, "Transformed2", _t2);
            Row(adv, "Stat card portrait", _unk3); Row(adv, "UnkA", _unkA); Row(adv, "UnkC (hex)", _unkC); Row(adv, "VTable (hex)", _vtable);
            // +0x09 is the "own abilities" set id (DrGero.Engine.CharacterAbilities), edited below rather than as a number.
            var own = Form2();
            own.Controls.Add(_ownAbilities); own.SetColumnSpan(_ownAbilities, 2);
            for (int b = 0; b < 4; b++)
            {
                _ownPick[b] = PictureCombo(o => o is Choice { Value: AbilityEntry a } ? AbilityIcon(a.ReadyIcon) : null, 300);
                _ownPick[b].SelectedIndexChanged += (_, _) => OwnChanged();
                Row(own, $"Button {b + 1}", _ownPick[b]);
            }
            _ownAbilities.CheckedChanged += (_, _) => { foreach (var p in _ownPick) p.Enabled = _ownAbilities.Checked; OwnChanged(); };
            var advBox = new GroupBox { Text = "Advanced", AutoSize = true, Padding = new Padding(8) };
            advBox.Controls.Add(adv);
            // Every change is written a moment later (no Apply button); switching forms writes the one you were on first.
            foreach (var box in new[] { _sprite, _portrait, _minFrames, _maxFrames, _t2, _unk3, _unk9, _unkA }) box.ValueChanged += (_, _) => Changed();
            foreach (var c in new[] { _transformed, _reverts }) c.SelectedIndexChanged += (_, _) => Changed();
            foreach (var t in new[] { _flags, _unkC, _vtable }) t.TextChanged += (_, _) => Changed();
            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 4, 6, 6) };
            right.Controls.AddRange([Heading("Form"), main,
                Note("Each row is one character FORM (Gohan, Super Saiyan Gohan, ...). A party slot points at a form; transformations move between forms. " +
                     "The sprite must exist in the sprite table and the portrait in Portrait_Table. Copy a form of the same kind so VTable/Unk3 fit."),
                Heading("Own abilities"), own,
                Note("Normally abilities belong to the party slot, so a character a script swaps into a slot uses that slot's four. Tick this and the slot " +
                     "gets these four whenever a script makes it this character (Zenkai SetCharacterTransformation). Transforming (SSJ and back) keeps " +
                     "the abilities as they are. The first time you use this, DBZKit adds a small patch to the game's code.", 520),
                advBox, _cutscene]);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        private int Picked => _list.SelectedIndices.Count > 0 ? _list.SelectedIndices[0] : -1;

        protected override void Fill()
        {
            ClearPictureCache();
            _filling = true;
            int keep = Math.Max(0, Picked);
            _rows = RosterTables.ReadDisplayRows(Rom!);
            _abilityList = RosterTables.ReadAbilities(Rom!);
            foreach (var p in _ownPick) p.Items.Clear(); // refilled for the new list by ShowRow
            _list.BeginUpdate();
            _list.Items.Clear(); _pics.Images.Clear();
            _transformed.Items.Clear(); _reverts.Items.Clear();
            for (int i = 0; i < _rows.Count; i++)
            {
                _pics.Images.Add(Fit(SpriteIcon(_rows[i].SpriteId), new Size(32, 32)));
                _list.Items.Add(new ListViewItem(FormLabel(_rows, i), i));
                _transformed.Items.Add(FormLabel(_rows, i)); _reverts.Items.Add(FormLabel(_rows, i));
            }
            _list.EndUpdate();
            _filling = false;
            if (_list.Items.Count > 0) { _list.Items[Math.Min(keep, _list.Items.Count - 1)].Selected = true; _list.Items[Math.Min(keep, _list.Items.Count - 1)].EnsureVisible(); }
            Status.Text = $"{_rows.Count} of {RosterTables.MaxDisplayRows} forms" + (RosterTables.DisplayRelocated(Rom!) ? " (table relocated)." : ".");
            // Every character a cutscene makes attack (0 = the player, whose forms the Party page checks): does its sprite have the pose?
            var scripted = DrGero.Quests.ScriptScan.ScriptedAttacks(Rom!).Where(a => a.Character != 0).ToList();
            var problems = scripted.Select(a => (a, need: AnimationCheck.ForScriptedAttack(a.Opcode))).Where(x => x.need != null)
                .Select(x => AnimationCheck.Check(Rom!, x.a.Character, x.need!)).OfType<AnimationCheck.Problem>().DistinctBy(p => (p.Sprite, p.Need.What)).ToList();
            ShowProblems(_cutscene, problems, sp => $"Sprite {sp} ({scripted.First(a => a.Character == sp).Where})",
                "Cutscenes make these characters attack, but their sprites lack the pose (the game would show garbage or crash):");
        }

        private void ShowRow()
        {
            int i = Picked;
            if (i < 0 || i >= _rows.Count) return;
            _filling = true;
            var r = _rows[i];
            _sprite.Value = r.SpriteId; _portrait.Value = r.PortraitIndex;
            _transformed.SelectedIndex = r.TransformedIndex < _rows.Count ? r.TransformedIndex : -1;
            _reverts.SelectedIndex = r.DetransformedIndex < _rows.Count ? r.DetransformedIndex : -1;
            _isTransformed.Checked = (r.Flags & 1) != 0;
            _flags.Text = "0x" + r.Flags.ToString("X2");
            _minFrames.Value = r.MinFrames; _maxFrames.Value = r.MaxFrames; _t2.Value = r.Transformed2;
            _unk3.Value = r.Unk3; _unk9.Value = r.Unk9; _unkA.Value = r.UnkA;
            _unkC.Text = Hex(r.UnkC); _vtable.Text = Hex(r.VTable);
            _preview.Image = SpriteIcon(r.SpriteId);
            if (_ownPick[0].Items.Count != _abilityList.Count)
            {
                var names = AbilityNames.ReadAll(Rom!, _abilityList.Count);
                foreach (var p in _ownPick) { p.Items.Clear(); for (int a = 0; a < _abilityList.Count; a++) p.Items.Add(new Choice(a, $"{a} - {names[a]}", _abilityList[a])); }
            }
            var own = CharacterAbilities.Get(Rom!, i);
            _ownAbilities.Checked = own != null;
            _ownAbilities.Enabled = CharacterAbilities.CanInstall(Rom!);
            for (int b = 0; b < 4; b++) { _ownPick[b].SelectedIndex = own != null && own[b] < _ownPick[b].Items.Count ? own[b] : -1; _ownPick[b].Enabled = own != null; }
            _filling = false;
        }

        private void Changed()
        {
            if (_filling) return;
            int i = Picked;
            if (i < 0) return;
            Later("form", () => Write(i));
        }

        private void Write(int i)
        {
            if (Rom == null || i < 0 || i >= _rows.Count) return;
            if (!TryHex(_flags.Text, out uint flags) || flags > 255 || !TryHex(_unkC.Text, out uint uc) || !TryHex(_vtable.Text, out uint vt))
            { Status.ForeColor = Color.DarkRed; Status.Text = "Not saved: Flags, UnkC and VTable must be hex (Flags 0-0xFF)."; return; }
            if (_transformed.SelectedIndex < 0 || _reverts.SelectedIndex < 0) return;
            var row = new DisplayRow
            {
                Flags = (byte)flags, SpriteId = (byte)_sprite.Value, PortraitIndex = (byte)_portrait.Value, Unk3 = (byte)_unk3.Value,
                TransformedIndex = (byte)_transformed.SelectedIndex, DetransformedIndex = (byte)_reverts.SelectedIndex,
                MinFrames = (byte)_minFrames.Value, MaxFrames = (byte)_maxFrames.Value, Transformed2 = (byte)_t2.Value,
                Unk9 = RosterTables.ReadDisplayRows(Rom)[i].Unk9, // the own-abilities set id, owned by OwnChanged
                UnkA = (ushort)_unkA.Value, UnkC = uc, VTable = vt,
            };
            RosterTables.WriteDisplayRow(Rom, i, row);
            _rows[i] = row;
            // Only this form's row and its name in the drop-downs change.
            _pics.Images[i] = Fit(SpriteIcon(row.SpriteId), new Size(32, 32));
            _list.Items[i].Text = FormLabel(_rows, i);
            _filling = true;
            _transformed.Items[i] = FormLabel(_rows, i); _reverts.Items[i] = FormLabel(_rows, i);
            _filling = false;
            _list.Invalidate();
            Commit($"form {i} ({CharacterName(row.SpriteId)}).");
        }

        private void AddRow()
        {
            int i = Picked;
            if (Rom == null || i < 0) { Fail("Select a form to copy."); return; }
            try
            {
                int idx = RosterTables.AddDisplayRow(Rom, _rows[i]);
                Fill();
                _list.Items[idx].Selected = true; _list.Items[idx].EnsureVisible();
                Commit($"Added form {idx}, a copy of form {i}.");
            }
            catch (Exception ex) { Fail(ex.Message); }
        }
    }

    // =================================================================================================================================
    /// <summary>Engine > Patches: verified, reversible byte patches (EnginePatches.All). New patches added there show up here.</summary>
    internal sealed class PatchesPage : SessionPage
    {
        private readonly FlowLayoutPanel _list = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(10) };

        public PatchesPage(EditSession session) : base(session)
        {
            Text = "Engine patches";
            Body.Controls.Add(_list);
        }

        protected override void Fill()
        {
            _list.SuspendLayout();
            _list.Controls.Clear();
            _list.Controls.Add(Heading("Verified patches"));
            _list.Controls.Add(Note("Each one checks the original bytes first, so it can't damage a different ROM, and can be reverted.", 800));
            foreach (var p in EnginePatches.All)
            {
                bool applied = p.IsApplied(Rom!), original = p.IsOriginal(Rom!);
                var box = new GroupBox { Text = p.Name, AutoSize = true, Width = 820, Padding = new Padding(8) };
                var line = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
                var state = new Label { AutoSize = true, Width = 90, Margin = new Padding(3, 7, 8, 0), ForeColor = applied ? Color.ForestGreen : Color.DimGray, Text = applied ? "APPLIED" : original ? "not applied" : "UNKNOWN" };
                var toggle = new Button { AutoSize = true, Text = applied ? "Revert" : "Apply", Enabled = applied || original };
                var patch = p;
                toggle.Click += (_, _) =>
                {
                    try
                    {
                        bool was = patch.IsApplied(Rom!);
                        if (was) patch.Revert(Rom!); else patch.Apply(Rom!);
                        Fill();
                        Commit($"{patch.Name} {(was ? "reverted" : "applied")}.");
                    }
                    catch (Exception ex) { Fail(ex.Message); }
                };
                line.Controls.AddRange([state, toggle, new Label { AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(8, 7, 0, 0), Text = p.Description }]);
                box.Controls.Add(line);
                _list.Controls.Add(box);
            }
            _list.ResumeLayout();
        }
    }

    // =================================================================================================================================
    /// <summary>Engine > Map table (g_MapEntries): how many maps there are, and adding a map as a copy of another.</summary>
    internal sealed class MapTablePage : SessionPage
    {
        private readonly Label _info = new() { AutoSize = true, Margin = new Padding(3, 4, 3, 8) };
        private readonly NumericUpDown _source = Num(509), _zone = Num(254), _area = Num(254), _variation = Num(254);

        public MapTablePage(EditSession session) : base(session)
        {
            Text = "Map table";
            _zone.Value = 90; _area.Value = 1; _variation.Value = 1;
            var form = Form2();
            Row(form, "Copy of map #", _source); Row(form, "New zone", _zone); Row(form, "New area", _area); Row(form, "New variation", _variation);
            var add = new Button { Text = "Add map", AutoSize = true };
            add.Click += (_, _) => AddMap();
            var root = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(10) };
            root.Controls.AddRange([Heading("Map table"), _info, Heading("Add a map"), form, add,
                Note("Adding a map relocates the table (room for 510), repoints its 4 code literals (including the new-game map) and raises Map_GetCount. " +
                     "The copy SHARES the source map's triggers, scripts and layers until you edit them in Dragon Radar (which reads the table from the ROM, " +
                     "so it sees added maps). Reach it with a warp script, or through the debug menu patch (Engine patches).", 800)]);
            Body.Controls.Add(root);
        }

        protected override void Fill()
        {
            try
            {
                int count = MapTable.Count(Rom!);
                _info.Text = $"{count} maps, table at file 0x{MapTable.Address(Rom!):X} {(MapTable.Relocated(Rom!) ? "(relocated)" : "(original)")}; limit {MapTable.MaxCount}.";
                _source.Maximum = Math.Max(0, count - 1);
            }
            catch (Exception ex) { _info.Text = ex.Message; }
        }

        private void AddMap()
        {
            if (Rom == null) return;
            try
            {
                int idx = MapTable.AddEntryFromCopy(Rom, (int)_source.Value, (byte)_zone.Value, (byte)_area.Value, (byte)_variation.Value);
                Fill();
                Commit($"Added map {idx} (zone {_zone.Value}, area {_area.Value}, variation {_variation.Value}), a copy of map {_source.Value}.");
            }
            catch (Exception ex) { Fail(ex.Message); }
        }
    }
}
