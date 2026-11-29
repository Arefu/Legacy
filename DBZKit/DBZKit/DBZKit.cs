using DrGero.Engine;
using DrGero.Boot;
using DrGero.IO;
using DrGero.Rendering;

namespace DBZKit
{
    public partial class DBZKit : Form
    {
        private byte[]? _GBARom;

        // Every editor works on this one copy of the ROM. Each edit is copied into _GBARom straight away (the boot-screen pages read it);
        // File > Save / Save As writes it to disk, and the title bar marks unsaved changes.
        private readonly EditSession _session;

        // Every asset kind as a top-level tab (Characters, Portraits, Items, Maps, ...), from the game profile. See RomBrowser.
        private readonly RomBrowser _browser;
        private readonly ToolStripStatusLabel _statusText = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ToolStripProgressBar _statusProgress = new() { Width = 220, Visible = false };

        // The Intro / Attract Mode / Title Screen / Credits tabs still read US (ALFE) addresses inside DrGero.Boot; they only load when the
        // ROM's game profile says it has that layout ("ALFE-boot"), so another game or region never crashes them.
        private bool HasBootLayout => _browser.Game?.HasLayout("ALFE-boot") == true;
        private string NoBootLayout => $"{RomBrowser.GameCode(_GBARom ?? [])}: this screen isn't mapped for this version of the game yet, so it can't be shown. " +
            "That doesn't mean the game lacks it (the EU and Japanese Legacy of Goku II have it); only the US ROM's addresses are known so far.";

        public DBZKit()
        {
            InitializeComponent();

            _session = new EditSession(edited => _GBARom = edited);
            var status = new StatusStrip();
            status.Items.AddRange([_statusText, _statusProgress]);
            Controls.Add(status);
            _browser = new RomBrowser(_session, DBZKit_TabControl, _statusText, _statusProgress, OpenEditor);

            AddEditorTab("Sound", new AudioPanel(_session));
            AddEditorTab("Sprite editor", _spriteEditor = new SpriteEditorPanel(_session));
            // Gameplay pages (party, abilities, forms, enemies) and Engine pages (patches, map table); see GameplayPages.cs.
            var party = new PartyPage(_session);
            var abilities = new AbilitiesPage(_session);
            AddEditorTab("Party", party);
            AddEditorTab("Abilities", abilities);
            AddEditorTab("Characters & forms", new FormsPage(_session));
            var enemies = new EnemyAiEditor(_session);
            AddEditorTab("Enemies", enemies);
            AddEditorTab("Scouter", new ScouterPage(_session));
            AddEditorTab("Level-ups", new LevelUpPage(_session));
            AddEditorTab("Items", new ItemsPage(_session));
            AddEditorTab("Story flags", new FlagsPage(_session));
            AddEditorTab("Text", new TextPage(_session));
            // "Fix..." on a missing animation: open the Sprite editor on that sprite and the group the animation reads.
            void OpenSprite(int sprite, DrGero.Engine.AnimationCheck.Need need)
            {
                DBZKit_TabControl.SelectedTab = DBZKit_TabControl.TabPages.Cast<TabPage>().First(t => t.Text == "Sprite editor");
                _spriteEditor.Open(sprite, need);
            }
            party.OpenSprite = abilities.OpenSprite = enemies.OpenSprite = OpenSprite;
            AddEditorTab("Engine patches", new PatchesPage(_session));
            AddEditorTab("Map table", new MapTablePage(_session));
            party.OpenAbility = i =>
            {
                DBZKit_TabControl.SelectedTab = DBZKit_TabControl.TabPages.Cast<TabPage>().First(t => t.Text == "Abilities");
                abilities.Select(i);
            };
            BuildAttractEditing();
            BuildShell();
            FormClosed += (_, _) => _browser.Dispose();
            Shown += (_, _) =>
            {
                // DBZKit.exe "<rom.gba>" opens that ROM straight away.
                string[] args = Environment.GetCommandLineArgs();
                if (args.Length > 1 && File.Exists(args[1])) LoadRom(args[1]);
            };
        }

        // A short note in the title bar instead of a dialog.
        private readonly System.Windows.Forms.Timer _flashTimer = new() { Interval = 6000 };
        private string? _baseTitle;

        private void Flash(string message)
        {
            _baseTitle ??= Text;
            Text = $"{_baseTitle} -- {message}";
            _flashTimer.Stop();
            _flashTimer.Tick -= FlashDone;
            _flashTimer.Tick += FlashDone;
            _flashTimer.Start();
        }

        private void FlashDone(object? sender, EventArgs e)
        {
            _flashTimer.Stop();
            if (_baseTitle != null) Text = _baseTitle;
        }

        private void OpenRomToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using var open = new OpenFileDialog { Filter = "GBA ROM (*.gba)|*.gba|All files|*.*" };
            if (open.ShowDialog(this) != DialogResult.OK) return;
            LoadRom(open.FileName);
        }

        /// <summary>Opens a ROM: the asset tabs come from its game profile; the boot-screen tabs only load for a profile with the ALFE layout.</summary>
        private void LoadRom(string path)
        {
            if (!ConfirmDiscard()) return;
            _GBARom = File.ReadAllBytes(path);
            _session.Load(_GBARom, path); // the asset tabs (RomBrowser) and editor tabs reload from this
            UpdateTitle();
            AppSettings.Current.LastRom = path;
            AppSettings.Current.Save();
            UpdateRecent();
            LoadIntroTab();
            LoadAttractModeTab();
            LoadTitleScreenTab();
        }

        // Boot-sequence "Intro" tab -- backed by DrGero.Boot (DeveloperIntro /
        // DeveloperCredits / DeveloperIntroWriter), the shared SDK module any other
        // tool built on DrGero can reuse. See that file's class docs for what's
        // actually there: the real pre-title "video" (a timed cross-fade slideshow of
        // 4 full-screen bitmaps -- CONFIRMED via IDA, Game_Main's boot order), plus the
        // separate text-only credits roll (its own "Credits" tab). Deliberately does
        // NOT include the title screen's idle ball animation -- out of scope here.
        private readonly List<Bitmap> _slideFrames = [];
        private DeveloperIntroSlide[] _slides = [];
        private int _slideIndex;
        private int _slideTick; // vblank counter within the current slide (fade-in + hold)
        private bool _introPlaying;

        // Guards against TrackBar_IntroSeek's ValueChanged/Scroll firing while WE set
        // its Value during normal playback (vs. the user actually dragging it).
        private bool _updatingIntroSeekFromCode;

        // Timing editor NumericUpDowns, built once per ROM load -- indexed the same as
        // _slides/_slideFrames. Editing these only changes THIS tool's own playback (see
        // DeveloperIntroSlide.WithTiming's doc) -- it does not patch the ROM.
        private readonly List<(NumericUpDown FadeIn, NumericUpDown Hold)> _timingEditors = [];

        private ROM Rom => ROM.FromBytes(_GBARom!);

        private void LoadIntroTab()
        {
            IntroAnimationTimer.Stop();
            _introPlaying = false;
            Button_IntroPlayPause.Text = "Play";
            foreach (var frame in _slideFrames)
                frame.Dispose();
            _slideFrames.Clear();
            _slides = [];
            _slideIndex = 0;
            _slideTick = 0;
            PictureBox_IntroBall.Image = null;
            Label_IntroFrameInfo.Text = "No ROM loaded.";
            ListBox_CreditsViewer.Clear();
            Panel_IntroTiming.Controls.Clear();
            _timingEditors.Clear();

            if (_GBARom == null) return;
            if (!HasBootLayout) { Label_IntroFrameInfo.Text = NoBootLayout; return; }

            var rom = Rom;

            var creditsLines = new List<string>();
            foreach (var entry in DeveloperCredits.GetEntries(rom))
            {
                if (entry.Title.Length > 0) creditsLines.Add(entry.Title.Replace('\n', ' '));
                if (entry.Subtitle.Length > 0) creditsLines.Add("    " + entry.Subtitle.Replace('\n', ' '));
            }
            ListBox_CreditsViewer.Lines = creditsLines.ToArray();

            _slides = (DeveloperIntroSlide[])DeveloperIntro.Slides.Clone();
            _slideFrames.AddRange(DeveloperIntro.GetAllFrames(rom, DeveloperIntro.GetPalette(rom)));
            BuildTimingEditor();

            if (_slideFrames.Count > 0)
            {
                _updatingIntroSeekFromCode = true;
                TrackBar_IntroSeek.Minimum = 0;
                TrackBar_IntroSeek.Maximum = Math.Max(1, DeveloperIntro.GetTotalVblanks(_slides) - 1);
                TrackBar_IntroSeek.Value = 0;
                _updatingIntroSeekFromCode = false;

                UpdateIntroFrame();
                _introPlaying = true;
                Button_IntroPlayPause.Text = "Pause";
                IntroAnimationTimer.Start();
            }
        }

        private void Button_IntroPlayPause_Click(object? sender, EventArgs e)
        {
            if (_slideFrames.Count == 0) return;

            _introPlaying = !_introPlaying;
            Button_IntroPlayPause.Text = _introPlaying ? "Pause" : "Play";
            if (_introPlaying) IntroAnimationTimer.Start();
            else IntroAnimationTimer.Stop();
        }

        // Builds one row per slide: name, a fade-in NumericUpDown, a hold NumericUpDown.
        // Built in code rather than the designer -- the row count is data-driven (one
        // per Intro.Slideshow entry), not a fixed layout.
        private void BuildTimingEditor()
        {
            const int rowHeight = 26;
            for (int i = 0; i < _slides.Length; i++)
            {
                int index = i; // captured per-row
                var slide = _slides[i];
                int y = i * rowHeight;

                var nameLabel = new Label { Text = slide.Name, Location = new Point(0, y + 3), Size = new Size(140, 20) };

                var fadeIn = new NumericUpDown { Minimum = 0, Maximum = 3000, Value = slide.FadeInVblanks, Location = new Point(145, y), Size = new Size(60, 20) };
                fadeIn.ValueChanged += (_, _) => { _slides[index] = _slides[index].WithTiming(_slides[index].HoldVblanks, (int)fadeIn.Value); RefreshSeekRange(); };

                var hold = new NumericUpDown { Minimum = 0, Maximum = 3000, Value = slide.HoldVblanks, Location = new Point(215, y), Size = new Size(60, 20) };
                hold.ValueChanged += (_, _) => { _slides[index] = _slides[index].WithTiming((int)hold.Value, _slides[index].FadeInVblanks); RefreshSeekRange(); };

                Panel_IntroTiming.Controls.Add(nameLabel);
                Panel_IntroTiming.Controls.Add(fadeIn);
                Panel_IntroTiming.Controls.Add(hold);
                _timingEditors.Add((fadeIn, hold));
            }
        }

        // Re-ranges the seek bar after a timing edit changes the loop's total length --
        // clamps the current position instead of resetting playback.
        private void RefreshSeekRange()
        {
            _updatingIntroSeekFromCode = true;
            TrackBar_IntroSeek.Maximum = Math.Max(1, DeveloperIntro.GetTotalVblanks(_slides) - 1);
            TrackBar_IntroSeek.Value = Math.Clamp(TrackBar_IntroSeek.Value, TrackBar_IntroSeek.Minimum, TrackBar_IntroSeek.Maximum);
            _updatingIntroSeekFromCode = false;
        }

        // Draws the current slide (cross-fading in from the previous one, then holding)
        // onto the real 240x160 GBA screen canvas, nearest-neighbor integer-scaled and
        // centered in the picture box so it's never stretched off the real aspect ratio.
        private void UpdateIntroFrame()
        {
            if (_slideFrames.Count == 0) return;

            var slide = _slides[_slideIndex];
            var current = _slideFrames[_slideIndex];

            var canvas = new Bitmap(DeveloperIntro.FrameWidth, DeveloperIntro.FrameHeight);
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.Black);

                if (slide.FadeInVblanks > 0 && _slideTick < slide.FadeInVblanks)
                {
                    var previous = _slideFrames[(_slideIndex - 1 + _slideFrames.Count) % _slideFrames.Count];
                    float alpha = (float)_slideTick / slide.FadeInVblanks;
                    DrawWithAlpha(g, previous, 1f - alpha);
                    DrawWithAlpha(g, current, alpha);
                }
                else
                {
                    g.DrawImageUnscaled(current, 0, 0);
                }
            }

            int displayScale = Math.Max(1, Math.Min(PictureBox_IntroBall.Width / DeveloperIntro.FrameWidth, PictureBox_IntroBall.Height / DeveloperIntro.FrameHeight));
            var scaled = new Bitmap(DeveloperIntro.FrameWidth * displayScale, DeveloperIntro.FrameHeight * displayScale);
            using (var g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g.DrawImage(canvas, 0, 0, scaled.Width, scaled.Height);
            }
            canvas.Dispose();

            PictureBox_IntroBall.Image?.Dispose();
            PictureBox_IntroBall.Image = scaled;

            int slideLength = slide.FadeInVblanks + slide.HoldVblanks;
            string phase = _slideTick < slide.FadeInVblanks ? "fading in" : "holding";
            Label_IntroFrameInfo.Text =
                $"Slide {_slideIndex + 1} / {_slideFrames.Count}\r\n" +
                $"{slide.Name}\r\n\r\n" +
                $"ROM address: 0x{slide.DataAddress:X8}\r\n\r\n" +
                $"Tick: {_slideTick} / {slideLength} ({phase})\r\n" +
                $"Fade-in length: {slide.FadeInVblanks}\r\n" +
                $"Hold length: {slide.HoldVblanks}\r\n\r\n" +
                $"Global tick: {DeveloperIntro.ToGlobalTick(_slides, _slideIndex, _slideTick)} / {DeveloperIntro.GetTotalVblanks(_slides)}";

            _updatingIntroSeekFromCode = true;
            TrackBar_IntroSeek.Value = Math.Clamp(DeveloperIntro.ToGlobalTick(_slides, _slideIndex, _slideTick), TrackBar_IntroSeek.Minimum, TrackBar_IntroSeek.Maximum);
            _updatingIntroSeekFromCode = false;

            _slideTick++;
            if (_slideTick >= slideLength)
            {
                _slideTick = 0;
                _slideIndex = (_slideIndex + 1) % _slideFrames.Count;
            }
        }

        // User dragged the seek bar -- jump playback to that exact vblank position
        // without advancing (UpdateIntroFrame's own advance-and-loop logic still runs
        // on the next timer tick from here, so playback resumes naturally).
        private void TrackBar_IntroSeek_Scroll(object? sender, EventArgs e)
        {
            if (_updatingIntroSeekFromCode || _slideFrames.Count == 0) return;

            (_slideIndex, _slideTick) = DeveloperIntro.ResolveGlobalTick(_slides, TrackBar_IntroSeek.Value);
            UpdateIntroFrame();
        }

        // Filenames are stamped with the slide's real GBA ROM address (0x08XXXXXX, as
        // Resource_LoadOrDecompress's own literal-pool pointer holds it -- see IDA,
        // e.g. 0x0801D558 for Frame1) so a dumped file can be traced straight back to
        // where it lives in the ROM, not just a made-up index/name.
        private static string IntroFrameBaseName(int index, DeveloperIntroSlide slide) =>
            $"{index:D2}_byte_{slide.DataAddress:X8}_{slide.Name.Replace(' ', '_')}";

        // Exports the currently-displayed slide as both a PNG (for viewing/editing) and
        // a BIN of the raw, uncompressed 240x160 8bpp indexed bytes exactly as
        // Resource_LoadOrDecompress_impl hands them to the game post-JCALG1 -- i.e. the
        // format any replacement data needs to match for the format=0 "stored" passthrough
        // that path already supports (see Resource_LoadOrDecompress_impl in IDA).
        private void Button_IntroExportFrame_Click(object? sender, EventArgs e)
        {
            if (_slideFrames.Count == 0 || _GBARom == null) return;

            using var dialog = new SaveFileDialog
            {
                Title = "Export current intro frame",
                Filter = "PNG Image|*.png",
                FileName = IntroFrameBaseName(_slideIndex, _slides[_slideIndex])
            };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            _slideFrames[_slideIndex].Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);

            byte[] raw = DeveloperIntro.GetRawIndexedBytes(Rom, _slides[_slideIndex]);
            File.WriteAllBytes(Path.ChangeExtension(dialog.FileName, ".bin"), raw);
        }

        // Exports every slide as PNG + raw indexed BIN into a chosen folder -- for
        // editing outside the tool. Re-importing an edited replacement isn't wired up
        // yet, but CONFIRMED feasible without a JCALG1 compressor: Resource_LoadOrDecompress_impl
        // (0x0801F396) has a format==0 "stored, uncompressed" passthrough (a plain
        // memcpy_unaligned), so a [format=0][size][raw bytes] block dropped at a new ROM
        // location, with the literal-pool pointer patched to it (e.g. 0x0801D558 for
        // Frame1), works with no compressor needed.
        private void Button_IntroExportAll_Click(object? sender, EventArgs e)
        {
            if (_slideFrames.Count == 0 || _GBARom == null) return;

            using var dialog = new FolderBrowserDialog { Description = "Export all intro frames as PNG + BIN" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            for (int i = 0; i < _slideFrames.Count; i++)
            {
                string baseName = IntroFrameBaseName(i, _slides[i]);
                _slideFrames[i].Save(Path.Combine(dialog.SelectedPath, baseName + ".png"), System.Drawing.Imaging.ImageFormat.Png);

                byte[] raw = DeveloperIntro.GetRawIndexedBytes(Rom, _slides[i]);
                File.WriteAllBytes(Path.Combine(dialog.SelectedPath, baseName + ".bin"), raw);
            }

            MessageBox.Show($"Exported {_slideFrames.Count} frame(s) (PNG + raw indexed BIN) to {dialog.SelectedPath}.\n\n" +
                "Note: importing an edited replacement back into the ROM isn't wired up yet, but is " +
                "confirmed feasible without a JCALG1 compressor (format=0 stored passthrough) -- ask " +
                "to have that built next.", "Export complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void NumericUpDown_IntroSpeed_ValueChanged(object? sender, EventArgs e)
        {
            double speed = (double)NumericUpDown_IntroSpeed.Value;
            // 17ms = 1 vblank @ 59.7Hz (real-time, speed=1.0); clamp so extreme speeds
            // can't produce a zero/negative or absurdly long WinForms Timer interval.
            IntroAnimationTimer.Interval = Math.Clamp((int)Math.Round(17.0 / speed), 1, 2000);
        }

        private static void DrawWithAlpha(Graphics g, Bitmap bmp, float alpha)
        {
            alpha = Math.Clamp(alpha, 0f, 1f);
            var matrix = new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha };
            using var attr = new System.Drawing.Imaging.ImageAttributes();
            attr.SetColorMatrix(matrix, System.Drawing.Imaging.ColorMatrixFlag.Default, System.Drawing.Imaging.ColorAdjustType.Bitmap);
            g.DrawImage(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, attr);
        }

        // ~1 vblank (59.7Hz) per tick -- matches IntroSlideshow_Update_FadeAndAdvance's
        // real timing (one advance per vblank), see Intro.cs's class doc.
        private void IntroAnimationTimer_Tick(object? sender, EventArgs e) => UpdateIntroFrame();

        // "Attract Mode" tab -- the REAL pre-title video (181 delta/keyframe-mixed
        // frames, CONFIRMED via IDA -- see DrGero.Boot.GameIntroVideo's class doc for
        // the full story, including a prior WRONG claim in this codebase that this was
        // the credits roll). Simple linear playback, no cross-fade/editable timing --
        // unlike the Intro tab's slideshow, this one really is a frame sequence.
        private readonly List<Bitmap> _attractFrames = [];
        private List<GameIntroVideo.DecodedFrame> _attractFrameMeta = [];
        private int _attractFrameIndex;
        private bool _attractPlaying;
        private bool _updatingAttractSeekFromCode;

        private void LoadAttractModeTab()
        {
            AttractAnimationTimer.Stop();
            _attractPlaying = false;
            Button_AttractPlayPause.Text = "Play";
            foreach (var frame in _attractFrames)
                frame.Dispose();
            _attractFrames.Clear();
            _attractFrameMeta = [];
            _attractFrameIndex = 0;
            PictureBox_AttractFrame.Image = null;
            Label_AttractFrameInfo.Text = "No ROM loaded.";
            UpdateAttractEditing();

            if (_GBARom == null) return;
            if (!HasBootLayout) { Label_AttractFrameInfo.Text = NoBootLayout; return; }

            var rom = Rom;
            _attractFrameMeta = GameIntroVideo.DecodeAllFramesRaw(rom); // expensive (181x JCALG1) -- done once; palette changes only re-render bitmaps, not re-decode
            RebuildAttractBitmaps();

            if (_attractFrames.Count > 0)
            {
                _updatingAttractSeekFromCode = true;
                TrackBar_AttractSeek.Minimum = 0;
                TrackBar_AttractSeek.Maximum = _attractFrames.Count - 1;
                TrackBar_AttractSeek.Value = 0;
                _updatingAttractSeekFromCode = false;

                UpdateAttractFrame();
                _attractPlaying = true;
                Button_AttractPlayPause.Text = "Pause";
                AttractAnimationTimer.Start();
            }
        }

        // Re-renders bitmaps from the already-decoded raw frame data with the currently
        // selected palette -- cheap (no re-decompression) so the combo box can swap
        // palettes live. See DrGero.Boot.GameIntroVideo class doc -- palette is
        // genuinely unconfirmed for this asset, this lets you try all 3 candidates.
        private void RebuildAttractBitmaps()
        {
            foreach (var frame in _attractFrames)
                frame.Dispose();
            _attractFrames.Clear();

            if (_GBARom == null || _attractFrameMeta.Count == 0) return;

            var source = (GameIntroVideo.PaletteSource)ComboBox_AttractPalette.SelectedIndex;
            var palette = GameIntroVideo.GetPalette(Rom, source);
            foreach (var frame in _attractFrameMeta)
                _attractFrames.Add(DrGero.Boot.DeveloperIntro.RenderIndexedTiled(frame.Data, GameIntroVideo.FrameWidth / 8, GameIntroVideo.FrameHeight / 8, palette));
        }

        private void ComboBox_AttractPalette_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (_attractFrameMeta.Count == 0) return;

            RebuildAttractBitmaps();
            // UpdateAttractFrame renders _attractFrameIndex then advances it -- step back
            // first so this redisplays the SAME frame (just re-palettized) instead of skipping ahead.
            _attractFrameIndex = _attractFrameIndex == 0 ? _attractFrames.Count - 1 : _attractFrameIndex - 1;
            UpdateAttractFrame();
        }

        private void UpdateAttractFrame()
        {
            if (_attractFrames.Count == 0) return;

            var frame = _attractFrames[_attractFrameIndex];
            var meta = _attractFrameMeta[_attractFrameIndex];

            int displayScale = Math.Max(1, Math.Min(PictureBox_AttractFrame.Width / GameIntroVideo.FrameWidth, PictureBox_AttractFrame.Height / GameIntroVideo.FrameHeight));
            var scaled = new Bitmap(GameIntroVideo.FrameWidth * displayScale, GameIntroVideo.FrameHeight * displayScale);
            using (var g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g.DrawImage(frame, 0, 0, scaled.Width, scaled.Height);
            }

            PictureBox_AttractFrame.Image?.Dispose();
            PictureBox_AttractFrame.Image = scaled;

            Label_AttractFrameInfo.Text =
                $"Frame {_attractFrameIndex + 1} / {_attractFrames.Count}\r\n\r\n" +
                $"Resource address: 0x{meta.ResourceAddress:X8}\r\n" +
                $"Format: {meta.Format} ({(meta.IsDelta ? "DELTA -- blended onto previous frame" : "keyframe -- replaces buffer outright")})\r\n\r\n" +
                $"Palette: {ComboBox_AttractPalette.Text} (unconfirmed -- see DrGero.Boot.GameIntroVideo class doc)";

            _updatingAttractSeekFromCode = true;
            TrackBar_AttractSeek.Value = _attractFrameIndex;
            _updatingAttractSeekFromCode = false;

            _attractFrameIndex = (_attractFrameIndex + 1) % _attractFrames.Count;
        }

        private void Button_AttractPlayPause_Click(object? sender, EventArgs e)
        {
            if (_attractFrames.Count == 0) return;

            _attractPlaying = !_attractPlaying;
            Button_AttractPlayPause.Text = _attractPlaying ? "Pause" : "Play";
            if (_attractPlaying) AttractAnimationTimer.Start();
            else AttractAnimationTimer.Stop();
        }

        private void TrackBar_AttractSeek_Scroll(object? sender, EventArgs e)
        {
            if (_updatingAttractSeekFromCode || _attractFrames.Count == 0) return;

            _attractFrameIndex = TrackBar_AttractSeek.Value;
            UpdateAttractFrame();
        }

        private void NumericUpDown_AttractSpeed_ValueChanged(object? sender, EventArgs e)
        {
            double speed = (double)NumericUpDown_AttractSpeed.Value;
            // 100ms = 6 vblanks @ 59.7Hz (real-time, speed=1.0), matching GameIntroVideo_Update_DecodeFrame's real cadence.
            AttractAnimationTimer.Interval = Math.Clamp((int)Math.Round(100.0 / speed), 1, 5000);
        }

        private static string AttractFrameBaseName(int index, GameIntroVideo.DecodedFrame frame) =>
            $"{index:D3}_byte_{frame.ResourceAddress:X8}_{(frame.IsDelta ? "delta" : "keyframe")}";

        private void Button_AttractExportFrame_Click(object? sender, EventArgs e)
        {
            if (_attractFrames.Count == 0) return;

            int index = _attractFrameIndex == 0 ? _attractFrames.Count - 1 : _attractFrameIndex - 1; // UpdateAttractFrame already advanced past the displayed frame
            using var dialog = new SaveFileDialog
            {
                Title = "Export current attract-mode frame",
                Filter = "PNG Image|*.png",
                FileName = AttractFrameBaseName(index, _attractFrameMeta[index])
            };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            _attractFrames[index].Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
            File.WriteAllBytes(Path.ChangeExtension(dialog.FileName, ".bin"), _attractFrameMeta[index].Data);
        }

        private void Button_AttractExportAll_Click(object? sender, EventArgs e)
        {
            if (_attractFrames.Count == 0) return;

            using var dialog = new FolderBrowserDialog { Description = "Export all attract-mode frames as PNG + BIN" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            for (int i = 0; i < _attractFrames.Count; i++)
            {
                string baseName = AttractFrameBaseName(i, _attractFrameMeta[i]);
                _attractFrames[i].Save(Path.Combine(dialog.SelectedPath, baseName + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                File.WriteAllBytes(Path.Combine(dialog.SelectedPath, baseName + ".bin"), _attractFrameMeta[i].Data);
            }

            MessageBox.Show($"Exported {_attractFrames.Count} frame(s) (PNG + raw indexed BIN) to {dialog.SelectedPath}.",
                "Export complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ~6 vblanks (~10fps @ 59.7Hz) per tick -- matches GameIntroVideo_Update_DecodeFrame's real cadence.
        private void AttractAnimationTimer_Tick(object? sender, EventArgs e) => UpdateAttractFrame();

        // "Title Screen" tab -- CONFIRMED via IDA (GameIntroVideo_OnFinished_StartFadeOut
        // -> unk_8024610 -> GameIntroVideo_FadeOut_ThenSwitchToTitleScreen ->
        // TitleScreen_Create): this plays directly after Attract Mode's video finishes
        // or is skipped. Credits is NOT part of this chain -- its real caller still
        // isn't confirmed (see DrGero.Boot.DeveloperCredits doc), do not conflate them.
        // while waiting for input. See DrGero.Boot.TitleScreenBall's class doc.
        private readonly List<Bitmap> _titleFrames = [];
        private int _titleFrameIndex;
        private bool _titlePlaying;

        private void LoadTitleScreenTab()
        {
            TitleAnimationTimer.Stop();
            _titlePlaying = false;
            Button_TitlePlayPause.Text = "Play";
            foreach (var frame in _titleFrames)
                frame.Dispose();
            _titleFrames.Clear();
            _titleFrameIndex = 0;
            PictureBox_TitleBall.Image = null;
            Label_TitleFrameInfo.Text = "No ROM loaded.";

            if (_GBARom == null) return;
            if (!HasBootLayout) { Label_TitleFrameInfo.Text = NoBootLayout; return; }

            var rom = Rom;
            _titleFrames.AddRange(TitleScreenBall.GetFrames(rom, TitleScreenBall.GetPalette(rom)));

            if (_titleFrames.Count > 0)
            {
                UpdateTitleFrame();
                _titlePlaying = true;
                Button_TitlePlayPause.Text = "Pause";
                TitleAnimationTimer.Start();
            }
        }

        private void UpdateTitleFrame()
        {
            if (_titleFrames.Count == 0) return;

            var frame = _titleFrames[_titleFrameIndex];
            int displayScale = Math.Max(1, Math.Min(PictureBox_TitleBall.Width / frame.Width, PictureBox_TitleBall.Height / frame.Height));
            var scaled = new Bitmap(frame.Width * displayScale, frame.Height * displayScale);
            using (var g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g.DrawImage(frame, 0, 0, scaled.Width, scaled.Height);
            }

            PictureBox_TitleBall.Image?.Dispose();
            PictureBox_TitleBall.Image = scaled;

            Label_TitleFrameInfo.Text =
                $"Frame {_titleFrameIndex + 1} / {_titleFrames.Count}\r\n\r\n" +
                $"Size: {frame.Width} x {frame.Height}\r\n\r\n" +
                "Palette: menu";

            _titleFrameIndex = (_titleFrameIndex + 1) % _titleFrames.Count;
        }

        private void Button_TitlePlayPause_Click(object? sender, EventArgs e)
        {
            if (_titleFrames.Count == 0) return;

            _titlePlaying = !_titlePlaying;
            Button_TitlePlayPause.Text = _titlePlaying ? "Pause" : "Play";
            if (_titlePlaying) TitleAnimationTimer.Start();
            else TitleAnimationTimer.Stop();
        }

        private void NumericUpDown_TitleSpeed_ValueChanged(object? sender, EventArgs e)
        {
            double speed = (double)NumericUpDown_TitleSpeed.Value;
            TitleAnimationTimer.Interval = Math.Clamp((int)Math.Round(67.0 / speed), 1, 2000);
        }

        private void Button_TitleExportFrame_Click(object? sender, EventArgs e)
        {
            if (_titleFrames.Count == 0) return;

            int index = _titleFrameIndex == 0 ? _titleFrames.Count - 1 : _titleFrameIndex - 1; // UpdateTitleFrame already advanced past the displayed frame
            using var dialog = new SaveFileDialog
            {
                Title = "Export current title-screen ball frame",
                Filter = "PNG Image|*.png",
                FileName = $"{index:D2}_TitleBall"
            };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            _titleFrames[index].Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
        }

        private void Button_TitleExportAll_Click(object? sender, EventArgs e)
        {
            if (_titleFrames.Count == 0) return;

            using var dialog = new FolderBrowserDialog { Description = "Export all title-screen ball frames as PNG" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            for (int i = 0; i < _titleFrames.Count; i++)
                _titleFrames[i].Save(Path.Combine(dialog.SelectedPath, $"{i:D2}_TitleBall.png"), System.Drawing.Imaging.ImageFormat.Png);

            MessageBox.Show($"Exported {_titleFrames.Count} frame(s) to {dialog.SelectedPath}.", "Export complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void TitleAnimationTimer_Tick(object? sender, EventArgs e) => UpdateTitleFrame();

        // Dumps every asset this tool currently knows how to read into a chosen folder:
        //   <folder>\ROM\RAW\byte_<address>.bin    -- raw decompressed bytes, pre-palette/pre-blend
        //   <folder>\ROM\Assets\byte_<address>.png  -- rendered preview
        // Filenames are the ROM address ONLY (no index, no descriptive suffix) -- for
        // GameIntroVideo this means every one of its 181 frames (including deltas) is
        // dumped as its own independent resource, exactly as it exists in the ROM, not
        // the blended/composited playback result. Import back into the ROM isn't wired
        // up yet -- this is extraction only.
        private void DumpAllAssetsToolStripMenuItem_Click(object? sender, EventArgs e)
        {
            if (_GBARom == null)
            {
                MessageBox.Show("No ROM loaded.");
                return;
            }

            using var dialog = new FolderBrowserDialog { Description = "Choose a folder to dump ROM\\RAW and ROM\\Assets into" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            string rawDir = Path.Combine(dialog.SelectedPath, "ROM", "RAW");
            string assetsDir = Path.Combine(dialog.SelectedPath, "ROM", "Assets");
            Directory.CreateDirectory(rawDir);
            Directory.CreateDirectory(assetsDir);

            var rom = Rom;
            var game = _browser.Game;
            int dumped = 0;
            bool boot = HasBootLayout;

            void DumpOne(int address, byte[] raw, Bitmap? png)
            {
                string name = $"byte_{address:X8}";
                File.WriteAllBytes(Path.Combine(rawDir, name + ".bin"), raw);
                if (png != null)
                {
                    png.Save(Path.Combine(assetsDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    png.Dispose();
                }
                dumped++;
            }

            // DeveloperIntro: pre-boot splash + 3 slideshow frames, flat 240x160.
            var devPalette = boot ? DeveloperIntro.GetPalette(rom) : null;
            foreach (var slide in boot ? DeveloperIntro.Slides : [])
            {
                byte[] raw = DeveloperIntro.GetRawIndexedBytes(rom, slide);
                Bitmap? png = raw.Length >= DeveloperIntro.FrameWidth * DeveloperIntro.FrameHeight
                    ? DeveloperIntro.RenderIndexed(raw, DeveloperIntro.FrameWidth, DeveloperIntro.FrameHeight, devPalette)
                    : null;
                DumpOne(slide.DataAddress, raw, png);
            }

            // GameIntroVideo: all 181 frame resources, each dumped independently by its
            // own address -- deltas included as raw (unblended) data, tiled 240x160.
            var videoPalette = boot ? GameIntroVideo.GetPalette(rom, (GameIntroVideo.PaletteSource)ComboBox_AttractPalette.SelectedIndex) : null;
            foreach (int addr in boot ? GameIntroVideo.GetFrameResourceAddresses(rom) : [])
            {
                if (addr == 0) continue;
                try
                {
                    byte[] raw = GameIntroVideo.GetRawFrameBytes(rom, addr);
                    var png = DeveloperIntro.RenderIndexedTiled(raw, GameIntroVideo.FrameWidth / 8, GameIntroVideo.FrameHeight / 8, videoPalette);
                    DumpOne(addr, raw, png);
                }
                catch { /* corrupt/unexpected -- skip rather than fail the whole dump */ }
            }

            // TitleScreenBall: 8 frames, tiled 32x32.
            var ballPalette = boot ? TitleScreenBall.GetPalette(rom) : null;
            foreach (int addr in boot ? TitleScreenBall.GetFrameResourceAddresses(rom) : [])
            {
                if (addr == 0) continue;
                try
                {
                    byte[] raw = TitleScreenBall.GetRawFrameBytes(rom, addr);
                    var png = TitleScreenBall.RenderFrame(raw, ballPalette!);
                    DumpOne(addr, raw, png);
                }
                catch { }
            }

            // Every map's tiles, layers and collision (PNG + raw BIN), plus the shared tile atlas --
            // see MapDumper for the layout. This is the slow part (hundreds of maps).
            string mapsDir = Path.Combine(dialog.SelectedPath, "ROM", "Maps");
            string originalTitle = Text;
            Cursor = Cursors.WaitCursor;
            (int Maps, int Banks, int Errors) mapResult = (0, 0, 0);
            try
            {
                if (game != null && game.MapEntriesOffset != 0)
                    mapResult = MapDumper.DumpAll(rom, game, mapsDir, status =>
                    {
                        Text = $"{originalTitle} -- {status}";
                        Application.DoEvents(); // keep the window alive during the long dump
                    });
            }
            finally
            {
                Text = originalTitle;
                Cursor = Cursors.Default;
            }

            // Portraits, item sprites and ability icons, as PNG + raw BIN, straight from the asset catalog (so from the game profile).
            int listed = 0;
            if (_browser.Catalog != null && game != null)
                foreach (string category in new[] { "Portraits", "Items", "Ability icons" })
                {
                    string folder = Path.Combine(dialog.SelectedPath, "ROM", category.Replace(" ", ""));
                    var nodes = _browser.Catalog.Categories.First(c => c.Name == category).Nodes;
                    if (nodes.Count == 0) continue;
                    Directory.CreateDirectory(Path.Combine(folder, "PNG"));
                    Directory.CreateDirectory(Path.Combine(folder, "BIN"));
                    var view = game.Clone();
                    foreach (var node in nodes.Where(n => n.Preview != null))
                    {
                        string key = string.Concat(node.Name.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
                        try
                        {
                            using var p = node.Preview!(rom, view);
                            for (int i = 0; i < p.Images.Count; i++)
                                p.Images[i].Image.Save(Path.Combine(folder, "PNG", key + (p.Images.Count > 1 ? $"_{i}" : "") + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                            if (p.Raw != null) File.WriteAllBytes(Path.Combine(folder, "BIN", key + ".bin"), p.Raw);
                            listed++;
                        }
                        catch { /* one bad asset doesn't stop the dump */ }
                    }
                }

            string spritesDir = Path.Combine(dialog.SelectedPath, "ROM", "Sprites");
            int spriteFrames = 0, spriteCount = 0;
            if (game?.HasLayout("ALFE-sprites") == true)
                foreach (int id in SpriteDump.SpriteIds(rom)) { int n = SpriteDump.DumpSprite(rom, id, spritesDir); if (n > 0) { spriteCount++; spriteFrames += n; } }

            MessageBox.Show(
                $"Dumped {listed} portrait / item / ability-icon image(s) (PNG + BIN) to ROM\\Portraits, ROM\\Items and ROM\\AbilityIcons.\n\n" +
                $"Dumped {spriteFrames} sprite frame(s) of {spriteCount} sprite(s) (PNG + BIN, re-importable in the Sprite editor tab) to:\n{spritesDir}\n\n" +
                $"Dumped {dumped} asset(s) to:\n{rawDir}\n{assetsDir}\n\n" +
                $"Dumped {mapResult.Maps} map(s) and {mapResult.Banks} tile atlas bank(s) (PNG + BIN) to:\n{mapsDir}" +
                (mapResult.Errors > 0 ? $"\n\n{mapResult.Errors} problem(s) were logged to errors.txt in that folder." : ""),
                "Dump complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Credits: dump (export current ROM text to BIN+TXT), import (load a BIN or TXT
        // file into the editable textbox), save (export the CURRENTLY EDITED textbox
        // content -- same file formats, so an edit can round-trip through this tool).
        // BIN is the strings in the ROM's own encoding (null-terminated ASCII,
        // title then subtitle per entry, back-to-back) -- the format future ROM
        // re-import would need to match. TXT is plain human-readable text (one line per
        // title/subtitle, blank line between entries) -- exactly what the textbox shows.
        private void Button_CreditsDump_Click(object? sender, EventArgs e)
        {
            if (_GBARom == null) { MessageBox.Show("No ROM loaded."); return; }
            ExportCreditsAs(DeveloperCredits.GetEntries(Rom));
        }

        private void Button_CreditsSave_Click(object? sender, EventArgs e)
        {
            // Saves whatever is CURRENTLY in the textbox (possibly hand-edited), not a
            // fresh re-read from the ROM -- reconstructed as title/subtitle pairs by
            // the same "    " (4-space) subtitle-indent convention LoadIntroTab writes.
            var entries = new List<CreditsEntry>();
            string? pendingTitle = null;
            foreach (string line in ListBox_CreditsViewer.Lines)
            {
                if (line.StartsWith("    "))
                {
                    entries.Add(new CreditsEntry(pendingTitle ?? "", line[4..]));
                    pendingTitle = null;
                }
                else
                {
                    if (pendingTitle != null) entries.Add(new CreditsEntry(pendingTitle, ""));
                    pendingTitle = line;
                }
            }
            if (pendingTitle != null) entries.Add(new CreditsEntry(pendingTitle, ""));

            ExportCreditsAs(entries);
        }

        private void ExportCreditsAs(List<CreditsEntry> entries)
        {
            using var dialog = new SaveFileDialog { Title = "Save credits", Filter = "Text|*.txt", FileName = "Credits" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            string txtPath = dialog.FileName;
            string binPath = Path.ChangeExtension(dialog.FileName, ".bin");

            var txtLines = new List<string>();
            using var bin = new MemoryStream();
            foreach (var entry in entries)
            {
                if (entry.Title.Length > 0) { txtLines.Add(entry.Title); WriteCString(bin, entry.Title); }
                if (entry.Subtitle.Length > 0) { txtLines.Add("    " + entry.Subtitle); WriteCString(bin, entry.Subtitle); }
                txtLines.Add("");
            }

            File.WriteAllLines(txtPath, txtLines);
            File.WriteAllBytes(binPath, bin.ToArray());
            MessageBox.Show($"Saved:\n{txtPath}\n{binPath}", "Credits saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static void WriteCString(Stream s, string text)
        {
            foreach (byte b in System.Text.Encoding.ASCII.GetBytes(text)) s.WriteByte(b);
            s.WriteByte(0);
        }

        private void Button_CreditsImport_Click(object? sender, EventArgs e)
        {
            using var dialog = new OpenFileDialog { Title = "Import credits", Filter = "Credits files|*.txt;*.bin|Text|*.txt|Binary|*.bin" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            if (Path.GetExtension(dialog.FileName).Equals(".bin", StringComparison.OrdinalIgnoreCase))
            {
                byte[] data = File.ReadAllBytes(dialog.FileName);
                var lines = new List<string>();
                int start = 0;
                for (int i = 0; i < data.Length; i++)
                {
                    if (data[i] != 0) continue;
                    lines.Add(System.Text.Encoding.ASCII.GetString(data, start, i - start));
                    start = i + 1;
                }
                ListBox_CreditsViewer.Lines = lines.ToArray();
            }
            else
            {
                ListBox_CreditsViewer.Lines = File.ReadAllLines(dialog.FileName);
            }
        }
        private void AddEditorTab(string title, Control panel)
        {
            var tab = new TabPage(title) { Padding = new Padding(0) };
            tab.Controls.Add(panel);
            DBZKit_TabControl.TabPages.Add(tab);
        }

        // ---- Attract Mode editing (DrGero.Boot.AttractVideoWriter) -----------------------------------------------------------------
        // Export all -> edit the PNGs -> Import video puts them back. A single frame can be swapped too. Frames are 240x160; colours are
        // matched to the video's palette, or a new palette is built from the PNGs. Edits go into the loaded ROM (File > Save ROM As...).

        private readonly Button _attractReplaceFrame = new() { Text = "Replace this frame...", Location = new Point(737, 500), Size = new Size(145, 28) };
        private readonly Button _attractImportVideo = new() { Text = "Import video...", Location = new Point(892, 500), Size = new Size(145, 28) };
        private readonly CheckBox _attractNewPalette = new() { Text = "Import builds a new palette from the PNGs", Location = new Point(737, 536), AutoSize = true };
        private readonly Label _attractEditStatus = new() { Location = new Point(737, 562), Size = new Size(320, 60), ForeColor = Color.DimGray };

        private readonly Button _attractImportMp4 = new() { Text = "Import MP4...", Location = new Point(1047, 500), Size = new Size(145, 28) };
        private readonly ComboBox _attractFit = new() { Location = new Point(1047, 534), Size = new Size(145, 23), DropDownStyle = ComboBoxStyle.DropDownList };

        private void BuildAttractEditing()
        {
            _attractFit.Items.AddRange(["Fit (black bars)", "Crop to fill", "Stretch"]);
            _attractFit.SelectedIndex = 0;
            TabPage_AttractMode.Controls.AddRange([_attractReplaceFrame, _attractImportVideo, _attractImportMp4, _attractFit, _attractNewPalette, _attractEditStatus]);
            _attractReplaceFrame.Click += async (_, _) => await ReplaceAttractFrame();
            _attractImportVideo.Click += async (_, _) => await ImportAttractVideo();
            _attractImportMp4.Click += async (_, _) => await ImportAttractMp4();
            UpdateAttractEditing();
        }

        private void UpdateAttractEditing()
        {
            bool ok = _GBARom != null && HasBootLayout;
            _attractReplaceFrame.Enabled = _attractImportVideo.Enabled = _attractImportMp4.Enabled = _attractFit.Enabled = _attractNewPalette.Enabled = ok;
            if (!ok) _attractEditStatus.Text = "";
        }

        /// <summary>
        /// Replaces the attract-mode video with a video file. It is resampled to the game's rate (a new frame every 6 vblanks, ~9.95 fps)
        /// and scaled to 240x160, a 255-colour palette is built for it, and every frame is stored JCALG1-compressed as a keyframe or as a
        /// delta against the frame before, whichever is smaller (AttractVideoWriter). The game's music is separate and stays as it is.
        /// </summary>
        private async Task ImportAttractMp4()
        {
            var rom = _session.Rom;
            if (rom == null) return;
            using var open = new OpenFileDialog { Title = "Replace the attract-mode video", Filter = "Video|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv|All files|*.*" };
            if (open.ShowDialog(this) != DialogResult.OK) return;

            string path = open.FileName;
            var fit = (VideoImport.Fit)Math.Max(0, _attractFit.SelectedIndex);
            const int MaxFrames = 6000; // ~10 minutes; the 32 MB cartridge limit usually stops it first
            int w = GameIntroVideo.FrameWidth, h = GameIntroVideo.FrameHeight;
            double fps = AttractVideoWriter.FramesPerSecond;
            _attractImportMp4.Enabled = _attractImportVideo.Enabled = false;
            try
            {
                var status = new Progress<string>(s => _attractEditStatus.Text = s);
                IProgress<string> say = status;
                string result = await Task.Run(() =>
                {
                    // Pass 1: a spread of frames (at most ~240, evenly spaced) to build the palette from.
                    var samples = new List<Bitmap>();
                    int stride = 1, index = 0;
                    try
                    {
                        VideoImport.ReadFrames(path, w, h, fps, fit, MaxFrames, frame =>
                        {
                            if (index++ % stride == 0) samples.Add((Bitmap)frame.Clone());
                            if (samples.Count > 240)
                            {
                                for (int i = samples.Count - 1; i >= 0; i--) if (i % 2 == 1) { samples[i].Dispose(); samples.RemoveAt(i); }
                                stride *= 2;
                            }
                        }, new Progress<string>(s => say.Report("Reading video (1/3): " + s)));
                        if (index == 0) throw new InvalidOperationException("No frames could be read from that file.");
                        say.Report("Building a palette...");
                        Color[] palette = [Color.Black, .. ImageImport.BuildPalette(samples, 255)];

                        // Pass 2: every frame, straight to tile-order palette indices (38 KB each instead of a full bitmap).
                        var frames = new List<byte[]>(index);
                        VideoImport.ReadFrames(path, w, h, fps, fit, MaxFrames,
                            frame => frames.Add(AttractFrameFromPng(frame, palette, $"frame {frames.Count + 1}")),
                            new Progress<string>(s => say.Report("Converting colours (2/3): " + s)));

                        var compressing = new Progress<int>(n => say.Report($"Compressing (3/3): frame {n} / {frames.Count}"));
                        return AttractVideoWriter.WriteVideo(rom, frames, palette, compressing) + $" {frames.Count / fps:0.0}s at {fps:0.00} fps.";
                    }
                    finally { foreach (var b in samples) b.Dispose(); }
                });
                await AfterAttractEdit(result, 0);
            }
            catch (Exception ex) { _attractEditStatus.Text = ex.Message; }
            finally { UpdateAttractEditing(); }
        }

        /// <summary>Loads a 240x160 PNG as tile-order indices into <paramref name="palette"/> (transparent pixels = index 0).</summary>
        private static byte[] AttractFrameFromPng(Bitmap bmp, Color[] palette, string name)
        {
            if (bmp.Width != GameIntroVideo.FrameWidth || bmp.Height != GameIntroVideo.FrameHeight)
                throw new InvalidOperationException($"{name} is {bmp.Width}x{bmp.Height}; attract-mode frames are {GameIntroVideo.FrameWidth}x{GameIntroVideo.FrameHeight}.");
            return ImageImport.ToTiles(ImageImport.ToIndices(bmp, palette, transparentZero: true), GameIntroVideo.FrameWidth, GameIntroVideo.FrameHeight);
        }

        private async Task AfterAttractEdit(string message, int showFrame)
        {
            _session.Apply();                 // DBZKit's own copy (the boot tabs read it) now has the edit too
            _session.NotifyChanged(null);     // the asset tabs re-index
            LoadAttractModeTab();
            if (_attractFrames.Count > 0)
            {
                AttractAnimationTimer.Stop();
                _attractPlaying = false;
                Button_AttractPlayPause.Text = "Play";
                _attractFrameIndex = Math.Clamp(showFrame, 0, _attractFrames.Count - 1);
                UpdateAttractFrame();
            }
            _attractEditStatus.Text = message + " File > Save As (Ctrl+S) to keep it.";
            await Task.CompletedTask;
        }

        private async Task ReplaceAttractFrame()
        {
            var rom = _session.Rom;
            if (rom == null || _attractFrames.Count == 0) return;
            int index = TrackBar_AttractSeek.Value;
            using var open = new OpenFileDialog { Title = $"Replace attract-mode frame {index + 1}", Filter = "240x160 PNG|*.png" };
            if (open.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                using var bmp = new Bitmap(open.FileName);
                var frame = AttractFrameFromPng(bmp, AttractVideoWriter.ReadPalette(rom), Path.GetFileName(open.FileName));
                _attractEditStatus.Text = "Writing...";
                string result = await Task.Run(() => AttractVideoWriter.ReplaceFrame(rom, index, frame));
                await AfterAttractEdit(result, index);
            }
            catch (Exception ex) { _attractEditStatus.Text = ex.Message; }
        }

        private async Task ImportAttractVideo()
        {
            var rom = _session.Rom;
            if (rom == null) return;
            using var dialog = new FolderBrowserDialog { Description = "Folder of 240x160 PNG frames, played in file-name order (e.g. what Export all writes)" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var files = Directory.GetFiles(dialog.SelectedPath, "*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count == 0) { _attractEditStatus.Text = "That folder has no PNG files."; return; }

            var images = new List<Bitmap>();
            try
            {
                foreach (var f in files) images.Add(new Bitmap(f));
                bool newPalette = _attractNewPalette.Checked;
                var progress = new Progress<int>(n => _attractEditStatus.Text = $"Compressing frame {n} / {files.Count}...");
                _attractEditStatus.Text = newPalette ? "Building a palette..." : "Matching colours...";
                string result = await Task.Run(() =>
                {
                    // Index 0 stays the transparent/backdrop entry; a new palette gets the other 255.
                    Color[] palette = newPalette ? [Color.Black, .. ImageImport.BuildPalette(images, 255)] : AttractVideoWriter.ReadPalette(rom);
                    var frames = images.Select((b, i) => AttractFrameFromPng(b, palette, Path.GetFileName(files[i]))).ToList();
                    return AttractVideoWriter.WriteVideo(rom, frames, newPalette ? palette : null, progress);
                });
                await AfterAttractEdit(result, 0);
            }
            catch (Exception ex) { _attractEditStatus.Text = ex.Message; }
            finally { foreach (var b in images) b.Dispose(); }
        }

        /// <summary>Switches to the main tab with this title (the ROM Browser's "Open ... tab" buttons).</summary>
        private void SelectTab(string title)
        {
            foreach (TabPage page in DBZKit_TabControl.TabPages)
                if (page.Text == title) { DBZKit_TabControl.SelectedTab = page; return; }
        }

        // ---- window shell: navigation, toolbar, menus, saving ----------------------------------------------------------------------

        private SpriteEditorPanel _spriteEditor = null!;
        private readonly ToolStripMenuItem _recent = new("Open &Recent");

        /// <summary>An asset page's Edit button: the editor's page, opened on that asset where it can be.</summary>
        private void OpenEditor(string tab, DrGero.Catalog.AssetNode? node)
        {
            SelectTab(tab);
            if (tab == "Sprite editor" && node is { Id: >= 0 }) _spriteEditor.SelectSprite(node.Id);
        }

        private void BuildShell()
        {
            // File menu: Open, Open Recent, Save, Save As, then exports.
            var file = fileToolStripMenuItem.DropDownItems;
            openRomToolStripMenuItem.Text = "&Open ROM...";
            openRomToolStripMenuItem.ShortcutKeys = Keys.Control | Keys.O;
            // Only Save As: the ROM that was opened is never written over.
            var saveAs = new ToolStripMenuItem("Save &As...", null, (_, _) => _session.SaveAs(this)) { ShortcutKeys = Keys.Control | Keys.S };
            file.Clear();
            // Export all assets uses the asset catalog (every kind, with a manifest); the old boot-screen-only dump it replaces is gone.
            file.AddRange([openRomToolStripMenuItem, _recent, new ToolStripSeparator(), saveAs, new ToolStripSeparator(),
                new ToolStripMenuItem("Export all &assets...", null, (_, _) => _browser.ExportAllAssets(this)),
                new ToolStripMenuItem("Export ROM &map (CSV)...", null, (_, _) => _browser.ExportRomMap(this)),
                new ToolStripSeparator(), new ToolStripMenuItem("E&xit", null, (_, _) => Close())]);

            // View menu: settings that change what the lists show.
            var addresses = new ToolStripMenuItem("Show ROM &addresses") { CheckOnClick = true, Checked = AppSettings.Current.ShowAddresses };
            addresses.CheckedChanged += (_, _) => { AppSettings.Current.ShowAddresses = addresses.Checked; AppSettings.Current.Save(); };
            menuStrip1.Items.Add(new ToolStripMenuItem("&View", null, [addresses]));

            // Navigation down the left in place of the tab bar; the pages fill the rest. Docking runs from the back of the z-order, so
            // the menu (already there) takes the top, the navigation the left, and the pages fill what is left.
            var nav = new NavigationBar(DBZKit_TabControl);
            var pages = NavigationBar.HostWithoutStrip(DBZKit_TabControl);
            Controls.Add(pages);
            Controls.Add(nav);
            pages.BringToFront();
            menuStrip1.SendToBack();

            _session.DirtyChanged += UpdateTitle;
            FormClosing += (_, e) => { if (!ConfirmDiscard()) e.Cancel = true; };
            UpdateRecent();
            UpdateTitle();
        }

        private void UpdateTitle()
        {
            string rom = _session.Path != null ? $" - {Path.GetFileName(_session.SavePath ?? _session.Path)} ({RomBrowser.GameCode(_GBARom ?? [])})" : "";
            Text = (_session.Dirty ? "• " : "") + "DBZ Kit" + rom;
            _baseTitle = Text;
        }

        private void UpdateRecent()
        {
            string? last = AppSettings.Current.LastRom;
            _recent.DropDownItems.Clear();
            _recent.Enabled = last != null && File.Exists(last);
            if (_recent.Enabled) _recent.DropDownItems.Add(Path.GetFileName(last), null, (_, _) => LoadRom(last!));
        }

        /// <summary>Asks before unsaved edits are thrown away. True = go ahead.</summary>
        private bool ConfirmDiscard()
        {
            if (!_session.Dirty) return true;
            var answer = MessageBox.Show(this, "The ROM has changes that aren't saved. Save them first?", "Unsaved changes",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.Yes) { _session.SaveAs(this); return !_session.Dirty; }
            return true;
        }

    }
}
