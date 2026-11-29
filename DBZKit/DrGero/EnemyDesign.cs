using DrGero.IO;
using Game = DrGero.Config.Game;

namespace DrGero
{
    /// <summary>How an enemy moves while it is fighting.</summary>
    public enum EnemyMovement { Chase, KeepDistance, StandStill }

    /// <summary>One attack in a simple enemy design: which attack, how often (percent per frame while it applies), rest after it.</summary>
    public sealed class EnemyAttackPlan
    {
        public string Attack { get; set; } = "MeleeStrike";
        public double ChancePercent { get; set; } = 3;
        public int RecoveryFrames { get; set; } = 30;
    }

    /// <summary>
    /// A plain description of an enemy's behaviour, for editing without the AI trees: how far it sees, how it moves when it fights,
    /// and its attacks. <see cref="Detect"/> reads one from the enemy's current AI (best effort), <see cref="Write"/> builds the AI
    /// states from it the way the game's own enemies are built (wolves, Henchmen, Tiger Bandits):
    ///   idle:    IfSpottedPlayer(sight)  ? ChangeAIState(fight) : RunPatrol;   when hit: Sequence(ChangeAIState(fight), UseAIState(hurt))
    ///   fight:   RaceAny(triggers..., movement)  -- every frame each attack's trigger rolls its chance; movement never finishes
    ///            (if the player gets past the leash distance it goes back to idle)
    ///   attack:  Sequence(line up / face, attack, Wait(recovery), ChangeAIState(fight))
    /// The written states are new, so other enemy types that shared the old AI are untouched. "hurt" is the state the old AI used for
    /// taking damage (UseAIState in its when-hit tree; 3 = the common one), so knockback and defeat work as before.
    /// </summary>
    public sealed class EnemyDesign
    {
        public int SightPixels { get; set; } = 80;
        public int LeashPixels { get; set; } = 160;
        public EnemyMovement Movement { get; set; } = EnemyMovement.Chase;
        public int Speed { get; set; } = 192;               // 256 = 1 px per frame
        public int KeepDistancePixels { get; set; } = 48;
        public List<EnemyAttackPlan> Attacks { get; } = [];
        public int HurtState { get; set; } = 3;

        /// <summary>Attacks the enemy's current AI uses that this simple model can't express (writing a design drops them).</summary>
        public List<string> Unsupported { get; } = [];

        /// <summary>Attacks a design can use, with what kind they are (for the trigger shape) and a plain description.</summary>
        public static readonly (string Name, AttackRange Range, string Text)[] Catalogue =
        [
            ("MeleeStrike", AttackRange.Melee, "Punch / bite when touching the player"),
            ("FireKiBlast", AttackRange.Ranged, "Line up and fire a ki blast"),
            ("FireWaveShot", AttackRange.Ranged, "Line up and fire an energy wave"),
            ("FireSmallShot", AttackRange.Ranged, "Line up and fire a small fast shot"),
            ("ThrowBomb", AttackRange.Ranged, "Line up and lob a bomb (hurts everyone where it lands)"),
            ("BreatheFire", AttackRange.Ranged, "Line up and breathe fire"),
            ("DashTackle", AttackRange.Charge, "Charge straight at the player"),
            ("LungeAtPlayer", AttackRange.Charge, "Swoop at the player"),
            ("GrabAndDrain", AttackRange.Melee, "Grab the player and drain HP to heal itself"),
            ("SelfDestruct", AttackRange.Melee, "Explode when touching the player (the enemy is defeated)"),
            ("ContactDamage", AttackRange.Always, "Touching the player always hurts them (no chance needed)"),
        ];

        public enum AttackRange { Melee, Ranged, Charge, Always }

        public static AttackRange RangeOf(string attack) => Catalogue.FirstOrDefault(c => c.Name == attack).Range;

        // Whether the enemy's sprite can show an attack: Engine.AnimationCheck.ForEnemyAttack / CheckAll.

        /// <summary>
        /// Every placed enemy, the way the game finds them: each map entry's mapScripts[] (g_MapEntries, entry +0x04 scriptCount,
        /// +0x14 mapScripts), keeping the records whose handler is MapScript_CreateEnemy. Returns (stat entry, sprite) per distinct
        /// record. A few thousand reads instead of searching the whole ROM.
        /// </summary>
        public static List<(int Stat, int Sprite)> PlacedEnemies(ROM rom)
        {
            var found = new List<(int, int)>();
            var seen = new HashSet<int>();
            int table = Engine.MapTable.Address(rom), maps = Engine.MapTable.Count(rom);
            for (int m = 0; m < maps; m++)
            {
                int entry = table + m * Engine.MapTable.EntrySize;
                if (entry + Engine.MapTable.EntrySize > rom.Length) break;
                var e = rom.ReadBytesAt(entry, Engine.MapTable.EntrySize);
                int count = e[4], list = BitConverter.ToInt32(e, 0x14) & 0x01FFFFFF;
                if (count == 0 || list <= 0 || list + count * 4 > rom.Length) continue;
                var ptrs = rom.ReadBytesAt(list, count * 4);
                for (int i = 0; i < count; i++)
                {
                    int rec = BitConverter.ToInt32(ptrs, i * 4) & 0x01FFFFFF;
                    if (rec <= 0 || rec + 0x20 > rom.Length || !seen.Add(rec)) continue;
                    var r = rom.ReadBytesAt(rec, 0x14);
                    if (BitConverter.ToUInt32(r, 0) != EnemyRecordHandler) continue;
                    found.Add((BitConverter.ToInt32(r, 8), BitConverter.ToInt32(r, 0x10)));
                }
            }
            return found;
        }

        /// <summary>The maps each stat entry is placed on ("Zone 14 Area 3"), in map-table order, without repeats.</summary>
        public static Dictionary<int, List<string>> MapsByStat(ROM rom)
        {
            var map = new Dictionary<int, List<string>>();
            int table = Engine.MapTable.Address(rom), maps = Engine.MapTable.Count(rom);
            for (int m = 0; m < maps; m++)
            {
                int entry = table + m * Engine.MapTable.EntrySize;
                if (entry + Engine.MapTable.EntrySize > rom.Length) break;
                var e = rom.ReadBytesAt(entry, Engine.MapTable.EntrySize);
                int count = e[4], list = BitConverter.ToInt32(e, 0x14) & 0x01FFFFFF;
                if (count == 0 || list <= 0 || list + count * 4 > rom.Length) continue;
                for (int i = 0; i < count; i++)
                {
                    int rec = BitConverter.ToInt32(rom.ReadBytesAt(list + i * 4, 4)) & 0x01FFFFFF;
                    if (rec <= 0 || rec + 0x14 > rom.Length || BitConverter.ToUInt32(rom.ReadBytesAt(rec, 4)) != EnemyRecordHandler) continue;
                    int stat = BitConverter.ToInt32(rom.ReadBytesAt(rec + 8, 4));
                    string where = $"Zone {e[0]} Area {e[1]}";
                    if (!map.TryGetValue(stat, out var l)) map[stat] = l = [];
                    if (!l.Contains(where)) l.Add(where);
                }
            }
            return map;
        }

        /// <summary>Which sprites each enemy stat entry is placed with.</summary>
        public static Dictionary<int, SortedSet<int>> SpritesByStat(IEnumerable<(int Stat, int Sprite)> placed)
        {
            var map = new Dictionary<int, SortedSet<int>>();
            foreach (var (stat, sprite) in placed)
            {
                if (sprite is <= 0 or > 255) continue;
                if (!map.TryGetValue(stat, out var set)) map[stat] = set = [];
                set.Add(sprite);
            }
            return map;
        }

        /// <summary>How many enemies each stat entry has placed on the maps.</summary>
        public static Dictionary<int, int> PlacedByStat(IEnumerable<(int Stat, int Sprite)> placed) =>
            placed.GroupBy(p => p.Stat).ToDictionary(g => g.Key, g => g.Count());

        private const uint EnemyRecordHandler = 0x0800E77F; // MapScript_CreateEnemy

        // ---- plain words ----------------------------------------------------------------------------------------------------
        // For editors that shouldn't show pixels, sub-pixel speeds or per-frame chances: each setting is a short list of words that
        // map to numbers. Reading picks the nearest word, so a stock enemy shows sensibly; writing uses the word's numbers.

        public static readonly (string Word, int Pixels)[] SightWords =
            [("Only right up close", 32), ("When you're nearby", 64), ("From across the screen", 112), ("From far away", 176)];
        public static readonly (string Word, int Speed)[] SpeedWords =
            [("Slow", 128), ("Normal", 192), ("Fast", 320), ("Very fast", 448)];
        public static readonly string[] MovementWords = ["Chases you", "Keeps its distance", "Stays put"];
        public static readonly string[] OftenWords = ["Rarely", "Sometimes", "Often", "Non-stop"];

        // Per frame while it can attack. Close attacks only roll while touching the player, so they need a much higher chance.
        private static readonly double[] RangedChance = [0.5, 1.5, 4, 10], MeleeChance = [3, 8, 20, 50];
        private static readonly int[] RangedRest = [90, 60, 30, 15], MeleeRest = [45, 30, 20, 10];

        public static int Nearest(IEnumerable<int> values, int v) =>
            values.Select((x, i) => (d: Math.Abs(x - v), i)).OrderBy(t => t.d).First().i;

        /// <summary>"Rarely" .. "Non-stop" (0-3) for an attack plan.</summary>
        public static int OftenLevel(EnemyAttackPlan a)
        {
            var table = RangeOf(a.Attack) == AttackRange.Melee ? MeleeChance : RangedChance;
            return table.Select((x, i) => (d: Math.Abs(Math.Log(Math.Max(a.ChancePercent, 0.01) / x)), i)).OrderBy(t => t.d).First().i;
        }

        /// <summary>An attack plan for "how often" level 0-3.</summary>
        public static EnemyAttackPlan PlanFor(string attack, int often)
        {
            often = Math.Clamp(often, 0, 3);
            bool melee = RangeOf(attack) == AttackRange.Melee;
            return new EnemyAttackPlan
            {
                Attack = attack,
                ChancePercent = RangeOf(attack) == AttackRange.Always ? 100 : (melee ? MeleeChance : RangedChance)[often],
                RecoveryFrames = (melee ? MeleeRest : RangedRest)[often],
            };
        }

        /// <summary>A design from plain choices (indexes into the word lists). Gives up chasing at twice its notice distance.</summary>
        public static EnemyDesign FromWords(int movement, int speed, int sight, IEnumerable<(string Attack, int Often)> attacks, int hurtState = 3)
        {
            var d = new EnemyDesign
            {
                Movement = (EnemyMovement)Math.Clamp(movement, 0, 2),
                Speed = SpeedWords[Math.Clamp(speed, 0, SpeedWords.Length - 1)].Speed,
                SightPixels = SightWords[Math.Clamp(sight, 0, SightWords.Length - 1)].Pixels,
                KeepDistancePixels = 56,
                HurtState = hurtState,
            };
            d.LeashPixels = Math.Max(d.SightPixels * 2, 128);
            foreach (var (attack, often) in attacks) d.Attacks.Add(PlanFor(attack, often));
            return d;
        }

        /// <summary>Ready-made enemies to start from: a name, what it does, and the choices it sets.</summary>
        public static readonly (string Name, string Text, int Movement, int Speed, int Sight, (string Attack, int Often)[] Attacks)[] Styles =
        [
            ("Brawler", "Runs at you and punches", 0, 1, 1, [("MeleeStrike", 2)]),
            ("Shooter", "Keeps back and fires ki blasts", 1, 1, 2, [("FireKiBlast", 1)]),
            ("Sniper", "Stays put and fires fast shots", 2, 1, 3, [("FireSmallShot", 2)]),
            ("Bomber", "Keeps back and lobs bombs", 1, 0, 2, [("ThrowBomb", 1)]),
            ("Charger", "Charges at you, punches up close", 0, 2, 2, [("DashTackle", 1), ("MeleeStrike", 1)]),
            ("Fire breather", "Walks up and breathes fire", 0, 0, 1, [("BreatheFire", 1), ("MeleeStrike", 1)]),
            ("Leech", "Grabs you and drains your HP", 0, 1, 1, [("GrabAndDrain", 1)]),
            ("Kamikaze", "Rushes you and explodes", 0, 3, 2, [("SelfDestruct", 3)]),
            ("Pest", "Chases you; touching it hurts", 0, 2, 1, [("ContactDamage", 0)]),
        ];

        // ---- reading --------------------------------------------------------------------------------------------------------
        /// <summary>A design that matches the enemy's current AI as closely as the simple model allows.</summary>
        public static EnemyDesign Detect(ROM rom, int start)
        {
            var d = new EnemyDesign();
            var states = EnemyAI.Reachable(rom, start).Select(s => EnemyAI.ReadState(rom, s)).ToList();
            var all = states.SelectMany(s => s.Behaviour.SelfAndDescendants()).ToList();
            int P(AINode n, int i) => n.Params.Length > i ? n.Params[i] : 0;

            if (all.FirstOrDefault(n => n.Name == "IfSpottedPlayer") is { } spot) d.SightPixels = (int)Math.Round(Math.Sqrt(Math.Max(0, P(spot, 0))));
            d.LeashPixels = Math.Max(d.SightPixels * 2, 96);
            // The game's leash: IfPlayerWithin(leash) ? movement : ChangeAIState(back to the start state). Its first child is the
            // fight movement, so read that first (attack states line up with LineUpWithPlayer, which isn't how it moves).
            var leashNode = all.FirstOrDefault(n => n.Name == "IfPlayerWithin" && n.Children.Count == 2 && n.Children[1].Name == "ChangeAIState" && P(n.Children[1], 0) == start);
            var leashMove = leashNode?.Children[0];
            // Keep distance as this class writes it: IfPlayerWithin(keep) ? FleeFromPlayer : ChasePlayer.
            if (leashMove is { Name: "Chance" } still && P(still, 0) == 0 && still.Children is [{ Name: "Done" }])
                d.Movement = EnemyMovement.StandStill;
            else if (leashMove is { Name: "ChasePlayer" } chaseMove) d.Speed = P(chaseMove, 0);
            else if (all.FirstOrDefault(n => n.Name == "IfPlayerWithin" && n.Children.Count == 2 && n.Children[0].Name == "FleeFromPlayer" && n.Children[1].Name == "ChasePlayer") is { } keep)
            {
                d.Movement = EnemyMovement.KeepDistance;
                d.KeepDistancePixels = (int)Math.Round(Math.Sqrt(Math.Max(0, P(keep, 0))));
                d.Speed = P(keep.Children[0], 0);
            }
            else if (all.FirstOrDefault(n => n.Name == "ChasePlayer") is { } chase) d.Speed = P(chase, 0);
            else if (all.Any(n => n.Name is "BackAwayFromPlayer" or "FleeFromPlayer" or "LineUpWithPlayer")) d.Movement = EnemyMovement.KeepDistance;
            else d.Movement = EnemyMovement.StandStill;
            if (d.Movement == EnemyMovement.KeepDistance && d.Speed == 0 && all.FirstOrDefault(n => n.Name is "LineUpWithPlayer" or "BackAwayFromPlayer") is { } mv) d.Speed = P(mv, 0);
            if (leashNode is { } leash)
                d.LeashPixels = (int)Math.Round(Math.Sqrt(Math.Max(0, P(leash, 0))));

            // Chance -> ChangeAIState(s): the roll that sends the enemy to state s. An attack's chance and rest come from the state it is in.
            var rollTo = new Dictionary<int, int>();
            foreach (var n in all.Where(n => n.Name == "Chance" && n.Children.Count == 1 && n.Children[0].Name == "ChangeAIState"))
                rollTo.TryAdd(P(n.Children[0], 0), P(n, 0));
            var seen = new HashSet<string>();
            foreach (var st in states)
                foreach (var n in st.Behaviour.SelfAndDescendants())
                {
                    if (n.Role != AINodeRole.Attack || !seen.Add(n.Name)) continue;
                    if (!Catalogue.Any(c => c.Name == n.Name)) { d.Unsupported.Add(n.Name); continue; }
                    var range = RangeOf(n.Name);
                    double chance = rollTo.TryGetValue(st.Index, out int c) && c > 0 ? Math.Round(c * 100.0 / 65536, 2)
                                  : range == AttackRange.Melee ? 10 : range == AttackRange.Always ? 100 : 2;
                    int rest = st.Behaviour.SelfAndDescendants().FirstOrDefault(x => x.Name == "Wait") is { } w ? P(w, 0) : 30;
                    d.Attacks.Add(new EnemyAttackPlan { Attack = n.Name, ChancePercent = chance, RecoveryFrames = rest });
                }
            // The hurt handler: the first UseAIState in the start state's when-hit tree.
            if (states.Count > 0 && states[0].WhenHit.SelfAndDescendants().FirstOrDefault(n => n.Name == "UseAIState") is { } hurt) d.HurtState = P(hurt, 0);
            return d;
        }

        // ---- writing --------------------------------------------------------------------------------------------------------
        private static AINode T(string type, params int[] p) => new() { Type = EnemyAI.TypeNamed(type) ?? throw new InvalidOperationException(type), Params = p };
        private static AINode L(string leaf) => EnemyAI.NewLeaf(EnemyAI.LeafNamed(leaf) ?? throw new InvalidOperationException(leaf));
        private static AINode With(AINode n, params AINode[] kids) { n.Children.AddRange(kids); return n; }
        private static int Sq(int px) => px * px;
        private static int Chance(double percent) => (int)Math.Clamp(Math.Round(percent * 65536 / 100), 0, 65535);

        /// <summary>The attack node (a leaf, or a typed node with its parameters).</summary>
        private AINode AttackNode(string name) => name switch
        {
            "MeleeStrike" => T("MeleeStrike", 1),
            "DashTackle" => T("DashTackle", Math.Max(Speed * 2, 384), 32),
            "LungeAtPlayer" => T("LungeAtPlayer", Math.Max(Speed * 2, 384), 32),
            _ => L(name),
        };

        /// <summary>
        /// Writes the design as new AI states and makes the stat entry start in them. Returns the new start state. Every enemy of this
        /// type (this stat entry) uses it; other types are unchanged.
        /// </summary>
        /// <param name="reuse">States this enemy alone already owns (written by an earlier design): overwritten first, so editing a
        /// design again and again doesn't keep growing the AI table. See <see cref="OwnedStates"/>.</param>
        public int Write(ROM rom, Game game, int statIndex, IReadOnlyList<int>? reuse = null)
        {
            if (Attacks.Any(a => !Catalogue.Any(c => c.Name == a.Attack))) throw new InvalidOperationException("Unknown attack in the design.");
            int start = EnemyAI.StartState(rom, game, statIndex);
            var spare = new Queue<int>(reuse ?? []);
            int Next() => spare.Count > 0 ? spare.Dequeue() : EnemyAI.AddState(rom, start);
            int idle = Next(), fight = Next();
            var attackStates = Attacks.Where(a => RangeOf(a.Attack) != AttackRange.Always).Select(_ => Next()).ToList();
            var whenHitDefault = L("InheritBaseEvents");

            // idle
            var idleBehaviour = With(T("IfSpottedPlayer", Sq(SightPixels)), T("ChangeAIState", fight), L("RunPatrol"));
            var idleHit = With(T("Sequence"), T("ChangeAIState", fight), T("UseAIState", HurtState));
            EnemyAI.WriteState(rom, new AIState(idle, idleBehaviour, idleHit));

            // fight: one trigger per attack, then movement (which never finishes), with a leash back to idle
            var race = T("RaceAny");
            int k = 0;
            foreach (var a in Attacks)
            {
                var range = RangeOf(a.Attack);
                if (range == AttackRange.Always) { race.Children.Add(AttackNode(a.Attack)); continue; }
                var go = With(T("Chance", Chance(a.ChancePercent)), T("ChangeAIState", attackStates[k++]));
                race.Children.Add(range switch
                {
                    AttackRange.Melee => With(T("WhileMeleeRange"), go),
                    AttackRange.Charge => With(T("IfPlayerWithin", Sq(Math.Max(SightPixels, 64))), go, With(T("Chance", 0), L("Done"))),
                    _ => go,
                });
            }
            AINode move = Movement switch
            {
                EnemyMovement.Chase => T("ChasePlayer", Speed),
                EnemyMovement.KeepDistance => With(T("IfPlayerWithin", Sq(KeepDistancePixels)), T("FleeFromPlayer", Speed), T("ChasePlayer", Speed)),
                _ => With(T("Chance", 0), L("Done")), // never fires and never finishes: stands still
            };
            race.Children.Add(With(T("IfPlayerWithin", Sq(Math.Max(LeashPixels, SightPixels))), move, T("ChangeAIState", idle)));
            EnemyAI.WriteState(rom, new AIState(fight, race, whenHitDefault.Clone()));

            // one state per attack
            k = 0;
            foreach (var a in Attacks.Where(a => RangeOf(a.Attack) != AttackRange.Always))
            {
                var range = RangeOf(a.Attack);
                var seq = T("Sequence");
                if (a.Attack == "SelfDestruct")
                {
                    // As the game's own state 44: flash, wind up, explode, boom, then the normal defeat (EXP, drop, removed).
                    seq.Children.AddRange([L("HitFlashOn"), T("PlayAnimTimed", 40), L("SelfDestruct"), T("PlaySFX", 20), T("Defeat", 8)]);
                }
                else
                {
                    seq.Children.Add(range == AttackRange.Ranged ? T("LineUpWithPlayer", Math.Max(Speed, 128)) : L("FacePlayer"));
                    seq.Children.Add(AttackNode(a.Attack));
                    seq.Children.Add(T("Wait", Math.Max(1, a.RecoveryFrames)));
                    seq.Children.Add(T("ChangeAIState", fight));
                }
                EnemyAI.WriteState(rom, new AIState(attackStates[k++], seq, whenHitDefault.Clone()));
            }

            // States left over from a bigger earlier design: make them harmless copies of the new idle state (nothing points at them).
            while (spare.Count > 0) EnemyAI.WriteState(rom, new AIState(spare.Dequeue(), L("RunPatrol"), whenHitDefault.Clone()));
            EnemyAI.SetStartState(rom, game, statIndex, idle);
            return idle;
        }

        /// <summary>
        /// States only this stat entry can reach and that were added after the stock table (index &gt;= <see cref="EnemyAI.OriginalCount"/>),
        /// i.e. states an earlier design (or "own AI" copy) made for it. Safe to overwrite with a new design.
        /// </summary>
        /// <summary>The AI states each stat entry can reach (for <see cref="OwnedStates"/>).</summary>
        public static Dictionary<int, List<int>> ReachByStat(ROM rom, Game game)
        {
            var map = new Dictionary<int, List<int>>();
            for (int s = 0, n = EnemyStats.Count(rom, game); s < n; s++) map[s] = EnemyAI.Reachable(rom, EnemyAI.StartState(rom, game, s));
            return map;
        }

        /// <summary>
        /// Writes the design for one stat entry, reusing the states an earlier design made for it alone. The one call an editor needs.
        /// </summary>
        public int WriteFor(ROM rom, Game game, int statIndex) => Write(rom, game, statIndex, OwnedStates(rom, game, statIndex, ReachByStat(rom, game)));

        public static List<int> OwnedStates(ROM rom, Game game, int statIndex, IReadOnlyDictionary<int, List<int>> reachByStat)
        {
            var mine = EnemyAI.Reachable(rom, EnemyAI.StartState(rom, game, statIndex));
            var others = reachByStat.Where(kv => kv.Key != statIndex).SelectMany(kv => kv.Value).ToHashSet();
            return [.. mine.Where(s => s >= EnemyAI.OriginalCount && !others.Contains(s)).Order()];
        }
    }
}
