using DrGero.IO;

namespace DrGero.Engine
{
    /// <summary>
    /// Will a sprite show an animation, or read garbage? How the game draws an animated entity (IDA, 2026-11-29):
    ///
    ///   1. An animation state's Enter sets entity+0x4C = spriteRecord + 0x4C + 16*group (the record is g_CharacterSpriteIndex[sprite]).
    ///   2. Its Update steps entity+0x14 (the frame number) and entity+0x10 is the facing (0 down, 1 up, 2 left, 3 right).
    ///   3. Every frame, sub_8007A84 picks descriptor = *(entity+0x4C + 4*facing) + 12*frame (a pointer to an ARRAY of 12-byte frame
    ///      descriptors {s8 x, s8 y, u8 w, u8 h, u32 attr, ResourceHeader* tiles}), and sub_8007772 decompresses its tiles to VRAM.
    ///
    /// So an animation needs, in the group it uses, all four facings to point at arrays with at least as many frames as the animation
    /// steps through. Anything else makes the game treat random bytes as a descriptor: garbage on screen, or a hang in the decompressor.
    /// The group must also be inside the sprite's own record (<see cref="FrameImport.GroupsIn"/>): past a short record the bytes belong to
    /// the next sprite, so they can look valid by accident.
    ///
    /// Frame counts come from each state's Update (see the tables below). Checked against the stock game: every enemy/attack pair it
    /// ships passes, and every party form a script puts a slot into passes for that slot's abilities (see Roster-and-Abilities.md).
    /// </summary>
    public static class AnimationCheck
    {
        /// <summary>What an animation needs: a group of the sprite record and how many frames of it the animation shows.</summary>
        public sealed record Need(string What, int Group, int Frames)
        {
            public int Offset => FrameImport.FirstGroup + Group * FrameImport.GroupSize;
        }

        /// <summary>What is wrong, or null when the sprite has everything.</summary>
        public sealed record Problem(int Sprite, Need Need, string Detail);

        /// <summary>
        /// Enemy attacks (EnemyDesign / EnemyAI attack names). Enter -> group, Update -> frames:
        /// FireKiBlast EnemyState_FireKiBlast_Enter +156 (group 5), Update frame = t>>4 for t &lt; 32 (2 frames);
        /// FireWaveShot +172 (6), t>>3 (4); FireSmallShot +204 (8), t>>3 (4); ThrowBomb +204 (8), t>>3 (4);
        /// BreatheFire +188 (7), frames 1..3 (4); GrabAndDrain +380 (19), 0..1 then 3 (4);
        /// MeleeStrike = enemy states 6/7/8, EnemyState_AttackPose_Enter +76+16n = groups 6/7/8, t>>2 for t &lt; 16 (4 each);
        /// LungeAtPlayer = the same Enter with n=6 (group 6), its tick sets 0..3 (4); EnergyWaveAttack +172 (6), (t&lt;&lt;27)>>30 = (t>>3)&amp;3
        /// for t &lt; 60 (4: it cycles; the decompiler drops the mask, the instructions at 0x0801E1E2 show it);
        /// DashTackle uses the walk group (1).
        /// </summary>
        public static Need[] ForEnemyAttack(string attack, int animCount = 1) => attack switch
        {
            "FireKiBlast" => [new("Ki blast pose", 5, 2)],
            "FireWaveShot" => [new("Energy wave pose", 6, 4)],
            "FireSmallShot" => [new("Small shot pose", 8, 4)],
            "ThrowBomb" => [new("Bomb throw pose", 8, 4)],
            "BreatheFire" => [new("Fire breath pose", 7, 4)],
            "GrabAndDrain" => [new("Grab pose", 19, 4)],
            "MeleeStrike" => [.. Enumerable.Range(0, Math.Clamp(animCount, 1, 3)).Select(i => new Need($"Punch pose {i + 1}", 6 + i, 4))],
            "LungeAtPlayer" => [new("Swoop pose", 6, 4)],
            "EnergyWaveAttack" => [new("Energy attack pose", 6, 4)],
            "DashTackle" => [new("Walk (charge)", 1, 2)],
            _ => [],
        };

        /// <summary>
        /// Player ability animations (the number an ability's OnUse plays; AbilityAnimations.Known). Enter -> group, Update -> frames:
        /// 34 Ki Blast +156 (5), frames 0 then 1/2 (3); 44 Scatter Shot +156, t>>4 (2); 45 Masenko, 46 Big Bang, 47 Burning Attack +156,
        /// frame 0 only (1); 48 Kamehameha, 49 Special Beam Cannon +364 (18), frame 0 (1); 50 Sword Blast +364, t>>2 (4);
        /// 51 Spirit Bomb +380 (19), frame 0 (1).
        /// </summary>
        public static Need? ForPlayerAnimation(int animation) => animation switch
        {
            34 => new("Ki Blast pose", 5, 3),
            44 => new("Scatter Shot pose", 5, 2),
            45 => new("Masenko pose", 5, 1),
            46 => new("Big Bang pose", 5, 1),
            47 => new("Burning Attack pose", 5, 1),
            48 => new("Kamehameha pose", 18, 1),
            49 => new("Special Beam Cannon pose", 18, 1),
            50 => new("Sword Blast pose", 18, 4),
            51 => new("Spirit Bomb pose", 19, 1),
            _ => null,
        };

        /// <summary>
        /// Script attacks (ScriptScan.AttackOpcodes). Their commands switch the character to an animation of its own state table:
        /// NPCFireKiBlast / NPCFireKiBlastAtEntity / NPCFireBigBangAtEntity -> animation 5 (+156, group 5), Update t>>4 for t &lt; 32 (2 frames);
        /// NPCFireKamehameha -> animation 30 (+364, group 18), frame 0 then 1/2 (3 frames).
        /// </summary>
        public static Need? ForScriptedAttack(int opcode) => opcode switch
        {
            96 or 99 => new("Ki blast pose (scripted)", 5, 2),
            142 => new("Big Bang pose (scripted)", 5, 2),
            137 => new("Kamehameha pose (scripted)", 18, 3),
            _ => null,
        };

        /// <summary>Checks one sprite against one need.</summary>
        public static Problem? Check(ROM rom, int sprite, Need need)
        {
            if (!FrameImport.HasRecord(rom, sprite)) return new(sprite, need, "this sprite has no frames at all");
            int groups = FrameImport.GroupsIn(rom, sprite);
            if (need.Group >= groups) return new(sprite, need, $"its record stops at group {groups - 1}, so group {need.Group} doesn't exist");
            var short_ = new List<string>();
            for (int facing = 0; facing < 4; facing++)
            {
                int have = FrameImport.SlotFrameCount(rom, sprite, need.Offset + facing * 4);
                if (have < need.Frames) short_.Add($"{FrameImport.SlotNames[facing]} has {have}");
            }
            return short_.Count == 0 ? null
                : new(sprite, need, $"group {need.Group} needs {need.Frames} frame(s) per direction; {string.Join(", ", short_)}");
        }

        /// <summary>Every problem across several sprites and needs.</summary>
        public static List<Problem> CheckAll(ROM rom, IEnumerable<int> sprites, IEnumerable<Need> needs) =>
            [.. sprites.Distinct().SelectMany(s => needs.Select(n => Check(rom, s, n))).OfType<Problem>()];

        /// <summary>
        /// The forms (display rows) a party slot can be in: its starting form, every form a script puts it into
        /// (SetCharacterTransformation, found by <see cref="Quests.ScriptScan.FormAssignments"/>), and the forms those transform into.
        /// The starting form alone is not enough: the default party's Gohan (sprite 57) and Trunks (135) are placeholders the story
        /// replaces on the first maps, and neither has the ability poses.
        /// </summary>
        public static SortedSet<int> SlotForms(IReadOnlyList<DisplayRow> rows, int startRow, int slot, IEnumerable<(int Slot, int Sprite, string Where)> assignments)
        {
            var forms = new SortedSet<int>();
            var todo = new Queue<int>();
            if (startRow >= 0 && startRow < rows.Count) todo.Enqueue(startRow);
            foreach (var a in assignments.Where(a => a.Slot == slot))
                for (int r = 0; r < rows.Count; r++)
                    if (rows[r].SpriteId == a.Sprite) { todo.Enqueue(r); break; } // the game picks the first row with that sprite
            while (todo.Count > 0)
            {
                int r = todo.Dequeue();
                if (r < 0 || r >= rows.Count || !forms.Add(r)) continue;
                todo.Enqueue(rows[r].TransformedIndex);
                todo.Enqueue(rows[r].DetransformedIndex);
            }
            return forms;
        }
    }
}
