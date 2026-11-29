using DrGero.IO;
using Game = DrGero.Config.Game;

namespace DrGero
{
    /// <summary>What a node does, for grouping in the editor.</summary>
    public enum AINodeRole { Flow, Movement, Attack, Animation, StateChange, WhenHit, Other }

    /// <summary>How a node's children follow its parameters in the template.</summary>
    public enum AIChildLayout { None, One, Two, List }

    /// <summary>
    /// A node type that the game builds from a template in ROM: {create, onEvent, onAbort, params..., children...}.
    /// <paramref name="Create"/>/<paramref name="OnEvent"/>/<paramref name="OnAbort"/> are the Thumb function addresses (|1) written
    /// into the template's first three words. <paramref name="ChildNames"/> labels the One/Two layouts.
    /// </summary>
    public sealed record AINodeType(string Name, uint Create, uint OnEvent, uint OnAbort, string[] Params, AIChildLayout Children,
        AINodeRole Role, bool Behaviour, bool WhenHit, string Description, string[]? ChildNames = null);

    /// <summary>A node the game keeps as one fixed template in ROM (no parameters): every use points at the same address.</summary>
    public sealed record AIStaticLeaf(string Name, int Template, AINodeRole Role, bool Behaviour, bool WhenHit, string Description);

    /// <summary>
    /// One node of an enemy AI tree, as read from ROM or built in the editor. Exactly one of <see cref="Type"/>,
    /// <see cref="Leaf"/> or <see cref="Opaque"/> is set: Opaque is a template this code doesn't understand, kept by address.
    /// </summary>
    public sealed class AINode
    {
        public AINodeType? Type { get; set; }
        public AIStaticLeaf? Leaf { get; set; }
        public int Opaque { get; set; } = -1;
        public int[] Params { get; set; } = [];
        public List<AINode> Children { get; } = [];
        public int SourceAddress { get; set; } = -1;

        public string Name => Type?.Name ?? Leaf?.Name ?? $"Unknown node @0x{Opaque | 0x08000000:X8}";
        public AINodeRole Role => Type?.Role ?? Leaf?.Role ?? AINodeRole.Other;

        public AINode Clone()
        {
            var n = new AINode { Type = Type, Leaf = Leaf, Opaque = Opaque, Params = (int[])Params.Clone(), SourceAddress = SourceAddress };
            foreach (var c in Children) n.Children.Add(c.Clone());
            return n;
        }

        public IEnumerable<AINode> SelfAndDescendants()
        {
            yield return this;
            foreach (var c in Children)
                foreach (var d in c.SelfAndDescendants()) yield return d;
        }
    }

    /// <summary>One entry of g_AIStateTable: what the enemy does each frame, and how it reacts when hit.</summary>
    public sealed record AIState(int Index, AINode Behaviour, AINode WhenHit);

    /// <summary>
    /// Enemy AI (LoG2 US). Every enemy (CombatEntity) carries an AIBrain at +0x19C: a stack of up to 5 AI states. Its stat entry's
    /// +0x08 is the AI state it starts in. g_AIStateTable (0x086D5194, 152 x 8 bytes) gives each state a behaviour tree (ticked every
    /// frame) and a when-hit tree (handed the DamageInfo when the enemy is hit). Nodes change state with ChangeAIState / PushAIState,
    /// so one enemy's AI is the set of states reachable from its start state. Attacks are leaves (FireKiBlast, ThrowBomb, ...).
    /// IDA: AIBrain_*, AINode_*, AILeaf_*, AIAction_*; docs: src/DBZLOG2/docs/enemy_ai.md.
    ///
    /// Writing never edits a template in place (they are shared): <see cref="WriteState"/> writes fresh templates to free space and
    /// repoints the state's table entry. <see cref="AddState"/> moves the table (once) behind an 8-byte {"DRAI", capacity} header
    /// and repoints the code literals, the same way EnemyStats grows its table.
    /// </summary>
    public static class EnemyAI
    {
        public const int OriginalTable = 0x6D5194;
        public const int OriginalCount = 152; // 0x086D5194..0x086D5654 (the default defeat node follows)
        private const int Spare = 128;
        private static readonly byte[] Magic = "DRAI"u8.ToArray();
        private const int StatAiOffset = 8;

        private const string P = "p:", C = "c:";

        // ---- node catalogue -------------------------------------------------------------------------------------------------
        public static readonly AINodeType[] Types =
        [
            new("Sequence", 0x0801B63F, 0x0801B689, 0x0801B6BD, [], AIChildLayout.List, AINodeRole.Flow, true, true,
                "Runs its children one after another; finished when the last one is. When hit: offers the hit to every child."),
            new("RaceAny", 0x0801B887, 0x0801B689, 0x0801B6BD, [], AIChildLayout.List, AINodeRole.Flow, true, true,
                "Runs all children each frame (in order, stopping at the first that finishes); finished as soon as one finishes."),
            new("ParallelAny", 0x0801B861, 0x0801B689, 0x0801B6BD, [], AIChildLayout.List, AINodeRole.Flow, true, true,
                "Runs every child each frame; finished when any child finishes."),
            new("IfPlayerWithin", 0x0801AEF3, 0x0801AF2B, 0, ["distSq"], AIChildLayout.Two, AINodeRole.Flow, true, true,
                "Runs the first child while the player is within sqrt(distSq) pixels (centre to centre), else the second.", ["near", "far"]),
            new("IfSpottedPlayer", 0x0801D749, 0, 0, ["distSq"], AIChildLayout.Two, AINodeRole.Flow, true, false,
                "First child once the player is within sqrt(distSq) pixels and not behind the enemy, else the second (usually RunPatrol).", ["spotted", "not spotted"]),
            new("Chance", 0x0801BA47, 0x0801BA69, 0, ["chance"], AIChildLayout.One, AINodeRole.Flow, true, true,
                "Each frame (or hit), runs the child with probability chance/65536 (6553 = 10%)."),
            new("WhileMeleeRange", 0x0801C05B, 0, 0, [], AIChildLayout.One, AINodeRole.Flow, true, false,
                "Runs the child while the player touches the box in front of the enemy (turns to face them)."),
            new("WhileMeleeRangeB", 0x0801EA59, 0, 0, [], AIChildLayout.One, AINodeRole.Flow, true, false,
                "Like WhileMeleeRange with a slightly smaller box."),
            new("ChangeAIState", 0x0801AB65, 0x0801AB7B, 0x0801AB8F, ["state"], AIChildLayout.None, AINodeRole.StateChange, true, true,
                "Switches the enemy to another AI state (replaces the current one)."),
            new("PushAIState", 0x0801A71D, 0x0801A733, 0, ["state"], AIChildLayout.None, AINodeRole.StateChange, true, true,
                "Enters another AI state on top of this one; PopAIState there comes back."),
            new("UseAIState", 0x0801B511, 0x0801B525, 0, ["state"], AIChildLayout.None, AINodeRole.StateChange, true, true,
                "Behaviour: runs that state's behaviour tree here. When hit: hands the hit to that state's when-hit tree."),
            new("Wait", 0x0801BBAD, 0, 0, ["frames"], AIChildLayout.None, AINodeRole.Flow, true, false, "Does nothing for N frames (60 = 1 s)."),
            new("ChasePlayer", 0x0801B333, 0, 0, ["speed"], AIChildLayout.None, AINodeRole.Movement, true, false,
                "Walks straight at the player (speed: 256 = 1 px/frame). Never finishes on its own."),
            new("LineUpWithPlayer", 0x0801B15F, 0, 0, ["speed"], AIChildLayout.None, AINodeRole.Movement, true, false,
                "Moves along one axis until level with the player, then faces them and finishes (sets up a straight shot)."),
            new("BackAwayFromPlayer", 0x0801B4F3, 0, 0, ["speed"], AIChildLayout.None, AINodeRole.Movement, true, false,
                "Backs away while facing the player; finishes when blocked."),
            new("FleeFromPlayer", 0x0801C2AD, 0, 0, ["speed"], AIChildLayout.None, AINodeRole.Movement, true, false, "Runs away from the player."),
            new("RetreatAlongAxis", 0x0801C431, 0, 0, ["speed"], AIChildLayout.None, AINodeRole.Movement, true, false,
                "Moves straight away from the player on the main axis; finishes when blocked."),
            new("LungeAtPlayer", 0x0801C7F3, 0, 0, ["speed", "range"], AIChildLayout.None, AINodeRole.Attack, true, false,
                "Swoops at the player in a straight line, a melee hit when it passes them; finishes once range px past. (Hawk, Pterodactyl)"),
            new("DashTackle", 0x0801D255, 0, 0, ["speed", "range"], AIChildLayout.None, AINodeRole.Attack, true, false,
                "Charges at the player (body hit on contact); finishes when blocked or past them by range px. (T-Rex, Triceratops, Warthog)"),
            new("MeleeStrike", 0x0801BE8B, 0, 0, ["animCount"], AIChildLayout.None, AINodeRole.Attack, true, false,
                "Punch/bite the box in front (physical, AttackDef 2), playing one of animCount attack animations."),
            new("EnergyWaveAttack", 0x0801E145, 0, 0, ["config"], AIChildLayout.None, AINodeRole.Attack, true, false,
                "Ladybug energy attack (config is a ROM pointer, keep the original)."),
            new("PlayAnimTimed", 0x0801C95F, 0, 0, ["frames"], AIChildLayout.None, AINodeRole.Animation, true, false, "Holds a timed pose for N frames."),
            new("PlaySFX", 0x0801CA85, 0x0801CA9B, 0x0801CABD, ["sfx"], AIChildLayout.None, AINodeRole.Animation, true, true, "Plays a sound effect (g_SFXDefTable index)."),
            new("KnockbackSlide", 0x0801A947, 0, 0, ["param"], AIChildLayout.None, AINodeRole.Movement, true, false, "Slides back while in the hurt pose."),
            new("KnockbackSlideB", 0x0801ACB7, 0, 0, ["param"], AIChildLayout.None, AINodeRole.Movement, true, false, "Slides back while in the hurt pose (variant)."),
            new("Defeat", 0x0801A7DF, 0, 0x0801A74D, ["param"], AIChildLayout.None, AINodeRole.Other, true, false,
                "Enemy defeated: EXP, defeat script, smoke puff and item drop, then removes the enemy."),
            new("OnHitBy", 0, 0x0801A805, 0, ["kind"], AIChildLayout.One, AINodeRole.WhenHit, false, true,
                "Passes the hit to the child only for this attack kind (0 physical / 1 ki, or an AttackDef id)."),
            new("IfWallBehind", 0, 0x0801ACD5, 0, [], AIChildLayout.Two, AINodeRole.WhenHit, false, true,
                "First child if a wall is behind the enemy in the hit direction, else the second.", ["wall behind", "no wall"]),
            new("HealOnHit", 0, 0x0801C489, 0, ["fraction"], AIChildLayout.None, AINodeRole.WhenHit, false, true,
                "Heals by damage * fraction / 65536 when hit."),
        ];

        public static readonly AIStaticLeaf[] Leaves =
        [
            new("FireKiBlast", 0x6FF478, AINodeRole.Attack, true, false, "Faces the player and fires a ki blast (ki, AttackDef 3). Androids, Cell, Krillin, Tien, Yamcha, Cooler..."),
            new("FireWaveShot", 0x6FF460, AINodeRole.Attack, true, false, "Faces the player and fires a directional energy shot (ki, AttackDef 1). Warlord's Henchman."),
            new("FireSmallShot", 0x6FFC24, AINodeRole.Attack, true, false, "Faces the player and fires a small fast shot (ki, AttackDef 1). Ninja."),
            new("ThrowBomb", 0x6FF8C8, AINodeRole.Attack, true, false, "Lobs a bomb at the player; it explodes where it lands and hurts everyone nearby. Tiger Bandit."),
            new("SelfDestruct", 0x6FF894, AINodeRole.Attack, true, false, "Explodes in place, hurting everyone within 16 px."),
            new("GrabAndDrain", 0x701E1C, AINodeRole.Attack, true, false, "Grabs the player and drains HP, healing itself by the damage. Cell."),
            new("BreatheFire", 0x701E4C, AINodeRole.Attack, true, false, "Breathes a 2-second stream of fire at the player. Destroyer."),
            new("HitboxStrike", 0x704788, AINodeRole.Attack, true, false, "Melee strike with its own hitbox (Cell)."),
            new("HitboxStrikeB", 0x7047D4, AINodeRole.Attack, true, false, "Melee strike with its own hitbox (Cell), second variant."),
            new("SpecialAttack", 0x703914, AINodeRole.Attack, true, false, "General Tao's special attack (not fully traced)."),
            new("ContactDamage", 0x6FF430, AINodeRole.Attack, true, false, "Touching the player hurts them (physical), at most every 48 frames."),
            new("FacePlayer", 0x6FF4B8, AINodeRole.Animation, true, false, "Turns to face the player."),
            new("IdleAnim", 0x6FF4AC, AINodeRole.Animation, true, false, "Stands still in the idle pose."),
            new("SetWalkAnim", 0x6FF5A8, AINodeRole.Animation, true, false, "Switches to the walking pose."),
            new("HitFlashOn", 0x6FF484, AINodeRole.Animation, true, false, "Starts flashing (wind-up)."),
            new("HitFlashOffAnim", 0x6FF490, AINodeRole.Animation, true, false, "Stops flashing and plays a pose."),
            new("HitFlashOff", 0x6FF49C, AINodeRole.Animation, true, false, "Stops flashing."),
            new("HitFlash", 0x6FF58C, AINodeRole.Animation, true, true, "Flashes briefly."),
            new("DisableBlocking", 0x6FF59C, AINodeRole.Other, true, false, "Stops blocking other entities (flies over them)."),
            new("RunPatrol", 0x6FF3E0, AINodeRole.Movement, true, false, "Follows the enemy's map patrol list (its waypoints/idle steps)."),
            new("PopAIState", 0x6FF3EC, AINodeRole.StateChange, true, false, "Goes back to the AI state that pushed this one."),
            new("Done", 0x6FF46C, AINodeRole.Flow, true, true, "Finishes at once."),
            new("Null", 0x6FF3C4, AINodeRole.Flow, true, true, "Does nothing (ignores hits when used as the when-hit tree: the enemy can't be hurt)."),
            new("ApplyDamage", 0x6FF3B0, AINodeRole.WhenHit, false, true, "Takes the hit: subtracts HP, damage popup, defeat at 0."),
            new("InheritBaseEvents", 0x6FF4C4, AINodeRole.WhenHit, false, true, "Reacts to the hit the way the enemy's start state does."),
        ];

        private static readonly Dictionary<uint, AINodeType> ByCreate = Types.Where(t => t.Create != 0).ToDictionary(t => t.Create);
        private static readonly Dictionary<uint, AINodeType> ByEvent = Types.Where(t => t.Create == 0).ToDictionary(t => t.OnEvent);
        private static readonly Dictionary<int, AIStaticLeaf> ByTemplate = Leaves.ToDictionary(l => l.Template);

        public static AINodeType? TypeNamed(string name) => Types.FirstOrDefault(t => t.Name == name);
        public static AIStaticLeaf? LeafNamed(string name) => Leaves.FirstOrDefault(l => l.Name == name);

        public static string Describe(AINode n) =>
            n.Type?.Description ?? n.Leaf?.Description ?? "A template this editor doesn't understand; it is kept exactly as it is.";

        public static int ChildCount(AINodeType t, int listCount) => t.Children switch
        {
            AIChildLayout.One => 1, AIChildLayout.Two => 2, AIChildLayout.List => listCount, _ => 0,
        };

        /// <summary>A fresh node of a type, with defaults and the children its layout needs (Done leaves as placeholders).</summary>
        public static AINode NewNode(AINodeType t)
        {
            var n = new AINode { Type = t, Params = [.. t.Params.Select(DefaultParam)] };
            for (int i = 0; i < ChildCount(t, 0); i++) n.Children.Add(NewLeaf(LeafNamed("Done")!));
            return n;
        }

        public static AINode NewLeaf(AIStaticLeaf l) => new() { Leaf = l };

        private static int DefaultParam(string p) => p switch
        {
            "distSq" => 64 * 64, "chance" => 6553, "frames" => 30, "speed" => 128, "range" => 32, "animCount" => 1, _ => 0,
        };

        // ---- ROM access -----------------------------------------------------------------------------------------------------
        private static int U32(ROM rom, int a) => BitConverter.ToInt32(rom.ReadBytesAt(a, 4));
        private static bool InRom(ROM rom, int a) => a >= 0 && a + 4 <= rom.Length;
        private static int Off(int ptr) => ptr & 0x01FFFFFF;
        private static bool IsMoved(ROM rom, int at) => at >= 8 && rom.ReadBytesAt(at - 8, 4).AsSpan().SequenceEqual(Magic);

        /// <summary>
        /// File offsets of the 3 code words that hold the table address (IDA: AIBrain_Replace 0x0801AB4C, AINode_DelegateEvents_OnEvent
        /// 0x0801B538, AINode_InheritBaseEvents_OnEvent 0x0801C484). Code never moves, so these are read directly; moving the table
        /// only changes their values.
        /// </summary>
        public static readonly int[] TableLiterals = [0x1AB4C, 0x1B538, 0x1C484];

        // A literal is valid when it points at the original table, or at a table this code moved (behind its "DRAI" header).
        private static bool ValidLiteral(ROM rom, int lit)
        {
            if (!InRom(rom, lit)) return false;
            uint v = (uint)U32(rom, lit);
            if (v == (0x08000000u | OriginalTable)) return true;
            int at = (int)(v & 0x01FFFFFF);
            return v is >= 0x08000000 and < 0x0A000000 && at >= 8 && at + 4 <= rom.Length && IsMoved(rom, at);
        }

        private static List<int> Literals(ROM rom) => TableLiterals.All(l => ValidLiteral(rom, l)) ? [.. TableLiterals] : [];

        /// <summary>True for a ROM whose code points at an AI table this code knows (the US ROM, or one this editor grew).</summary>
        public static bool IsSupported(ROM rom) => Literals(rom).Count == TableLiterals.Length;

        public static int TableAddress(ROM rom) => ValidLiteral(rom, TableLiterals[0]) ? Off(U32(rom, TableLiterals[0])) : OriginalTable;

        public static int Count(ROM rom)
        {
            int t = TableAddress(rom);
            return IsMoved(rom, t) ? U32(rom, t - 4) : OriginalCount;
        }

        /// <summary>The AI state an enemy stat entry starts in (stat +0x08).</summary>
        public static int StartState(ROM rom, Game game, int statIndex) => U32(rom, EnemyStats.TableAddress(rom, game) + statIndex * EnemyStats.EntrySize + StatAiOffset);

        public static void SetStartState(ROM rom, Game game, int statIndex, int state) =>
            rom.PatchInt32(EnemyStats.TableAddress(rom, game) + statIndex * EnemyStats.EntrySize + StatAiOffset, state);

        public static AIState ReadState(ROM rom, int state)
        {
            int at = TableAddress(rom) + state * 8;
            return new AIState(state, ReadNode(rom, Off(U32(rom, at)), 0), ReadNode(rom, Off(U32(rom, at + 4)), 0));
        }

        public static AINode ReadNode(ROM rom, int template, int depth)
        {
            if (depth > 32 || !InRom(rom, template + 8)) return new AINode { Opaque = template };
            if (ByTemplate.TryGetValue(template, out var leaf)) return new AINode { Leaf = leaf, SourceAddress = template };
            uint f0 = (uint)U32(rom, template), f1 = (uint)U32(rom, template + 4);
            AINodeType? t = f0 != 0 ? ByCreate.GetValueOrDefault(f0) : ByEvent.GetValueOrDefault(f1);
            if (t == null) return new AINode { Opaque = template, SourceAddress = template };

            var n = new AINode { Type = t, SourceAddress = template };
            int off = template + 12;
            n.Params = new int[t.Params.Length];
            for (int i = 0; i < t.Params.Length; i++, off += 4) n.Params[i] = U32(rom, off);
            int kids = t.Children == AIChildLayout.List ? U32(rom, off) : ChildCount(t, 0);
            if (t.Children == AIChildLayout.List) off += 4;
            if (kids is < 0 or > 64) return new AINode { Opaque = template, SourceAddress = template };
            for (int i = 0; i < kids; i++, off += 4) n.Children.Add(ReadNode(rom, Off(U32(rom, off)), depth + 1));
            return n;
        }

        /// <summary>Writes the node (and its children) as new templates in free space; returns the template's GBA pointer.</summary>
        public static int WriteNode(ROM rom, AINode n)
        {
            if (n.Leaf != null) return 0x08000000 | n.Leaf.Template;
            if (n.Type == null) return 0x08000000 | n.Opaque;
            var t = n.Type;
            var kids = n.Children.Select(c => WriteNode(rom, c)).ToList();
            var words = new List<int> { (int)t.Create, (int)t.OnEvent, (int)t.OnAbort };
            for (int i = 0; i < t.Params.Length; i++) words.Add(i < n.Params.Length ? n.Params[i] : 0);
            if (t.Children == AIChildLayout.List) words.Add(kids.Count);
            else if (kids.Count != ChildCount(t, 0)) throw new InvalidOperationException($"{t.Name} needs exactly {ChildCount(t, 0)} children.");
            words.AddRange(kids);
            var bytes = words.SelectMany(BitConverter.GetBytes).ToArray();
            int at = rom.AllocateFreeSpace(bytes.Length);
            rom.WriteBytesAt(at, bytes);
            return 0x08000000 | at;
        }

        /// <summary>Problems that would make the game misbehave, or an empty list.</summary>
        public static List<string> Validate(ROM rom, AIState s)
        {
            var problems = new List<string>();
            int count = Count(rom);
            void Check(AINode root, bool whenHit)
            {
                foreach (var n in root.SelfAndDescendants())
                {
                    if (n.Type is { } t)
                    {
                        if (whenHit ? !t.WhenHit : !t.Behaviour)
                            problems.Add($"{t.Name} can't be used in the {(whenHit ? "when-hit" : "behaviour")} tree.");
                        if (t.Children == AIChildLayout.List && n.Children.Count == 0) problems.Add($"{t.Name} needs at least one child.");
                        for (int i = 0; i < t.Params.Length; i++)
                            if (t.Params[i] == "state" && (n.Params[i] < 0 || n.Params[i] >= count)) problems.Add($"{t.Name}: AI state {n.Params[i]} doesn't exist (0-{count - 1}).");
                    }
                    else if (n.Leaf is { } l && (whenHit ? !l.WhenHit : !l.Behaviour))
                        problems.Add($"{l.Name} can't be used in the {(whenHit ? "when-hit" : "behaviour")} tree.");
                }
            }
            Check(s.Behaviour, false);
            Check(s.WhenHit, true);
            return problems;
        }

        public static void WriteState(ROM rom, AIState s)
        {
            var problems = Validate(rom, s);
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("\n", problems));
            int b = WriteNode(rom, s.Behaviour), e = WriteNode(rom, s.WhenHit);
            int at = TableAddress(rom) + s.Index * 8;
            rom.PatchInt32(at, b);
            rom.PatchInt32(at + 4, e);
        }

        /// <summary>Adds a state (a copy of <paramref name="copyFrom"/>'s table entry); moves the table once when it is full.</summary>
        public static int AddState(ROM rom, int copyFrom)
        {
            var lits = Literals(rom);
            if (lits.Count < 3) throw new InvalidOperationException("Couldn't find the code that points at the AI table, so it can't grow.");
            int table = TableAddress(rom), capacity = Count(rom);
            int slot = IsMoved(rom, table) ? Enumerable.Range(OriginalCount, capacity - OriginalCount).FirstOrDefault(i => U32(rom, table + i * 8) == 0, -1) : -1;
            if (slot < 0)
            {
                int newCapacity = capacity + Spare;
                var block = new byte[8 + newCapacity * 8];
                Magic.CopyTo(block, 0);
                BitConverter.GetBytes(newCapacity).CopyTo(block, 4);
                rom.ReadBytesAt(table, capacity * 8).CopyTo(block, 8);
                int at = rom.AllocateFreeSpace(block.Length);
                rom.WriteBytesAt(at, block);
                table = at + 8;
                foreach (int lit in lits) rom.PatchInt32(lit, 0x08000000 | table);
                slot = capacity;
            }
            rom.WriteBytesAt(table + slot * 8, rom.ReadBytesAt(table + copyFrom * 8, 8));
            return slot;
        }

        /// <summary>The AI states a state's trees name (ChangeAIState / PushAIState / UseAIState targets).</summary>
        public static IEnumerable<int> Targets(AIState s) =>
            new[] { s.Behaviour, s.WhenHit }.SelectMany(r => r.SelfAndDescendants())
                .Where(n => n.Type != null)
                .SelectMany(n => n.Type!.Params.Select((p, i) => (p, i)).Where(x => x.p == "state").Select(x => n.Params[x.i]));

        /// <summary>Every state an enemy can get to from <paramref name="start"/>, start first.</summary>
        public static List<int> Reachable(ROM rom, int start)
        {
            int count = Count(rom);
            var order = new List<int>();
            var seen = new HashSet<int>();
            var todo = new Queue<int>();
            todo.Enqueue(start);
            while (todo.Count > 0)
            {
                int s = todo.Dequeue();
                if (s < 0 || s >= count || !seen.Add(s)) continue;
                order.Add(s);
                foreach (int t in Targets(ReadState(rom, s))) todo.Enqueue(t);
            }
            return order;
        }

        /// <summary>Attack names (attack-role nodes) used anywhere in the states reachable from <paramref name="start"/>.</summary>
        public static SortedSet<string> Attacks(ROM rom, int start)
        {
            var set = new SortedSet<string>();
            foreach (int s in Reachable(rom, start))
            {
                var st = ReadState(rom, s);
                foreach (var n in st.Behaviour.SelfAndDescendants().Concat(st.WhenHit.SelfAndDescendants()))
                    if (n.Role == AINodeRole.Attack) set.Add(n.Name);
            }
            return set;
        }

        /// <summary>
        /// Copies every state reachable from <paramref name="start"/> to new states and points the copies at each other, so an enemy
        /// type can get its own AI without changing the others that share it. Returns the new start state.
        /// </summary>
        public static int CloneGraph(ROM rom, int start)
        {
            var old = Reachable(rom, start);
            var map = old.ToDictionary(s => s, s => AddState(rom, s));
            foreach (int s in old)
            {
                var st = ReadState(rom, s);
                var copy = new AIState(map[s], st.Behaviour.Clone(), st.WhenHit.Clone());
                foreach (var n in copy.Behaviour.SelfAndDescendants().Concat(copy.WhenHit.SelfAndDescendants()))
                    if (n.Type != null)
                        for (int i = 0; i < n.Type.Params.Length; i++)
                            if (n.Type.Params[i] == "state" && map.TryGetValue(n.Params[i], out int to)) n.Params[i] = to;
                WriteState(rom, copy);
            }
            return map[start];
        }
    }
}
