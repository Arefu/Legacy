using DrGero.IO;

namespace DrGero.Engine
{
    /// <summary>
    /// Items: g_ItemsInGame (US 0x086ADE24), 56-byte records, 50 stock (HIGH, read from the ROM and Item.s):
    ///   +0x00 u8 stored (1 = goes into the inventory, 0 = used the moment it's picked up)   +0x01 u8 ? (Dragon Balls etc.)
    ///   +0x02 u8 hold up (the "raise it overhead" pickup scene)   +0x03 u8 most you can carry   +0x04 u16 name / +0x06 u16 description
    ///   (g_StringTable indices)   +0x08/+0x18 sprites (map / bouncing)   +0x28 menu overlay   +0x2C 32x32 menu picture
    ///   +0x30 on use(id) (0 = can't be used from the menu; returns 1 = used up, 2 = close the menu)   +0x34 on pickup(id) (Item_Collect).
    /// Inventory = one count byte per item at PartyState +0x12B, inside the saved block, so at most 57 items fit (ids 50-56 use 7 bytes no
    /// code was found touching: LOW). Effects are code that switches on the item's own id (stat boosts, HP/EP %), so a new item can only
    /// reuse the id-agnostic ones: the Senzu's full heal, or none (a key item). The table is read through 5 literals; three hard-coded 50s
    /// (menu loop, menu list size, new-game inventory clear) are patched when items are added.
    /// </summary>
    public static class Items
    {
        public const int OriginalAddress = 0x6ADE24, EntrySize = 0x38, OriginalCount = 50, MaxCount = 57;
        public static readonly int[] Literals = [0x45F8, 0x9838, 0xF6C8, 0xFB68, 0x119C4];
        private const int MenuLoopCmp = 0x43E0, MenuAllocMovs = 0x4350, ClearMovs = 0x3C52;
        private static readonly byte[] Magic = "DITM"u8.ToArray();

        public const uint SenzuUse = 0x0800F6E9, CollectPickup = 0x0800F3F1;

        public sealed record Item(int Id, bool Stored, bool HoldUp, int Max, int NameText, int DescText, uint OnUse, uint OnPickup)
        {
            public string Name { get; init; } = "";
            public string Description { get; init; } = "";
        }

        private static int U32(ROM rom, int a) => BitConverter.ToInt32(rom.ReadBytesAt(a, 4));

        public static bool IsSupported(ROM rom) =>
            Literals.All(l => l + 4 <= rom.Length && U32(rom, l) == U32(rom, Literals[0]))
            && rom.ReadBytesAt(MenuLoopCmp + 1, 1)[0] == 0x28 && rom.ReadBytesAt(MenuAllocMovs + 1, 1)[0] == 0x20 && rom.ReadBytesAt(ClearMovs + 1, 1)[0] == 0x24;

        public static int TableAddress(ROM rom) => U32(rom, Literals[0]) & 0x01FFFFFF;
        private static bool IsMoved(ROM rom, int t) => t >= 8 && rom.ReadBytesAt(t - 8, 4).SequenceEqual(Magic);
        public static int Count(ROM rom) { int t = TableAddress(rom); return IsMoved(rom, t) ? U32(rom, t - 4) : OriginalCount; }
        public static int Address(ROM rom, int id) => TableAddress(rom) + id * EntrySize;

        public static Item Read(ROM rom, int id)
        {
            var b = rom.ReadBytesAt(Address(rom, id), EntrySize);
            int name = BitConverter.ToUInt16(b, 4), desc = BitConverter.ToUInt16(b, 6);
            int texts = GameText.IsSupported(rom) ? GameText.Count(rom) : 0;
            return new Item(id, b[0] != 0, b[2] != 0, b[3], name, desc, BitConverter.ToUInt32(b, 0x30), BitConverter.ToUInt32(b, 0x34))
            {
                Name = name < texts ? GameText.Read(rom, name) : $"Item {id}",
                Description = desc < texts ? GameText.Read(rom, desc) : "",
            };
        }

        public static List<Item> ReadAll(ROM rom) => [.. Enumerable.Range(0, Count(rom)).Select(i => Read(rom, i))];

        public static void Write(ROM rom, Item it)
        {
            int a = Address(rom, it.Id);
            rom.WriteBytesAt(a, [(byte)(it.Stored ? 1 : 0)]);
            rom.WriteBytesAt(a + 2, [(byte)(it.HoldUp ? 1 : 0), (byte)Math.Clamp(it.Max, 1, 255)]);
            rom.WriteBytesAt(a + 4, BitConverter.GetBytes((ushort)it.NameText));
            rom.WriteBytesAt(a + 6, BitConverter.GetBytes((ushort)it.DescText));
            rom.PatchInt32(a + 0x30, (int)it.OnUse);
        }

        /// <summary>Which item uses each string as its name or description ("name of Senzu Bean").</summary>
        public static Dictionary<int, List<string>> UsersOfText(ROM rom)
        {
            var map = new Dictionary<int, List<string>>();
            if (!IsSupported(rom)) return map;
            foreach (var it in ReadAll(rom))
            {
                void Add(int t, string what) { if (!map.TryGetValue(t, out var l)) map[t] = l = []; l.Add(what); }
                Add(it.NameText, $"name of item {it.Id} ({it.Name})");
                Add(it.DescText, $"description of item {it.Id} ({it.Name})");
            }
            return map;
        }

        /// <summary>
        /// Adds an item: a copy of <paramref name="copyFrom"/> with its own name and description strings, so editing it leaves the original
        /// alone. Moves the table (once, with room for all <see cref="MaxCount"/>) and raises the game's three item limits. Returns its id.
        /// </summary>
        public static int Add(ROM rom, int copyFrom)
        {
            int count = Count(rom);
            if (count >= MaxCount) throw new InvalidOperationException($"The game has room for {MaxCount} items (the inventory is part of the save file).");
            int table = TableAddress(rom);
            if (!IsMoved(rom, table))
            {
                var block = new byte[8 + MaxCount * EntrySize];
                Magic.CopyTo(block, 0);
                BitConverter.GetBytes(count).CopyTo(block, 4);
                rom.ReadBytesAt(table, count * EntrySize).CopyTo(block, 8);
                int at = rom.AllocateFreeSpace(block.Length);
                rom.WriteBytesAt(at, block);
                table = at + 8;
                foreach (int lit in Literals) rom.PatchInt32(lit, 0x08000000 | table);
            }
            rom.WriteBytesAt(table + count * EntrySize, rom.ReadBytesAt(table + copyFrom * EntrySize, EntrySize));
            var src = Read(rom, copyFrom);
            int name = GameText.Add(rom, src.Name + " 2"), desc = GameText.Add(rom, src.Description);
            rom.WriteBytesAt(table + count * EntrySize + 4, [.. BitConverter.GetBytes((ushort)name), .. BitConverter.GetBytes((ushort)desc)]);
            SetCount(rom, count + 1);
            return count;
        }

        /// <summary>Deletes the last item, if it's one that was added (the game's own can't be removed: scripts and maps use their ids).</summary>
        public static void DeleteLast(ROM rom)
        {
            int count = Count(rom);
            if (count <= OriginalCount) throw new InvalidOperationException("Only items added with DBZKit can be deleted.");
            rom.WriteBytesAt(Address(rom, count - 1), new byte[EntrySize]);
            SetCount(rom, count - 1);
        }

        private static void SetCount(ROM rom, int n)
        {
            int t = TableAddress(rom);
            rom.PatchInt32(t - 4, n);
            rom.WriteBytesAt(MenuLoopCmp, [(byte)n]);                              // cmp r0,#n: the pause menu lists ids 0..n-1
            rom.WriteBytesAt(MenuAllocMovs, [(byte)((0x158 + n * 12 + 15) / 16)]); // movs r0,#k; size = k << 4: 12-byte rows at +0x158
            rom.WriteBytesAt(ClearMovs, [(byte)((n + 2) / 2)]);                    // halfwords cleared from +0x12A on a new game
        }

        /// <summary>Plain words for an item's menu effect.</summary>
        public static string UseText(uint onUse) => onUse switch
        {
            0 => "Can't be used (key item)",
            SenzuUse => "Full HP and EP (like a Senzu Bean)",
            0x0800F73D => "Opens the world map (Golden Capsule)",
            0x0800F45B => "Raises STR",
            0x0800F4C3 => "Raises POW",
            0x0800F52B => "Raises END",
            0x0800F593 => "Restores some HP",
            0x0800F639 => "Restores some EP",
            0x0800F72D => "Plays music (the Album)",
            _ => "Its own code",
        };
    }

    /// <summary>
    /// What an enemy drops (HIGH, from the defeat path: Defeat node -> sub_800E39C -> sub_80109AC writes the enemy's position to the item
    /// spawn point and runs the record's +0x14 action object, EnemyAction_RunScript). Stock drop scripts roll once and walk a chain:
    ///   PushByte 100; Step StackRand; TypeOp 0                                    (accumulator = 0..99)
    ///   PushAccumulator; Push N; CmpLt; [HP != MaxHP | EP != MaxEP | ItemCount(x) &lt; c; And]; JumpIfFalse; Push item; Step SpawnItem ...
    /// So row k drops when roll &lt; N_k (and its condition holds); rows are tried in order. Scripts are shared by hundreds of enemies, so
    /// writing makes new copies for the enemy type being edited. Anything before the roll (exact EXP, story flags) is kept.
    /// </summary>
    public static class Drops
    {
        public enum When { Always, HpNotFull, EpNotFull, FewerThan, Special }
        /// <summary>One rule. Special rules (a condition or an action this model doesn't know, e.g. "flag 128 set" or SpawnMapEntity) keep
        /// their original bytes in RawCondition / RawAction and are written back unchanged.</summary>
        public sealed record Row(int Item, int Chance, When Condition = When.Always, int CountItem = 0, int Count = 0, string RawCondition = "", string RawAction = "")
        {
            public bool IsSpecial => RawAction.Length > 0 || Condition == When.Special;
        }
        public sealed record Parsed(byte[] Prefix, List<Row> Rows);

        private static readonly byte[] Hp = [0x02, 0x0D, 0x02, 0x0E, 0x0C], Ep = [0x02, 0x0F, 0x02, 0x10, 0x0C];

        /// <summary>Reads a drop script, or null when it isn't the stock shape (a custom script; leave it alone).</summary>
        public static Parsed? Parse(byte[] s)
        {
            int roll = -1;
            for (int i = 0; i + 6 <= s.Length; i++)
                if (s[i] == 0x00 && s[i + 2] == 0x02 && s[i + 3] == 0x11 && s[i + 4] == 0x03 && s[i + 5] == 0x00) { roll = i; break; }
            if (roll < 0) return s.Length > 0 && s[0] == 0x11 ? new Parsed([], []) : PrefixOnly(s);
            if (s[roll + 1] != 100) return null;
            var prefix = s[..roll];
            var rows = new List<Row>();
            int p = roll + 6, prev = 0;
            while (p < s.Length && s[p] != 0x11)
            {
                // PushAccumulator; Push N; CmpLt
                if (p + 5 > s.Length || s[p] != 0x02 || s[p + 1] != 0x00 || s[p + 2] != 0x00 || s[p + 4] != 0x0F) return null;
                int n = s[p + 3];
                p += 5;
                // the condition: whole instructions up to JumpIfFalse
                var code = Quests.InstructionDecoder.Decode(s[p..]);
                int jif = code.FindIndex(c => c.Opcode == 0x13);
                if (jif < 0) return null;
                var cond = s[p..(p + code[jif].Offset)];
                int len = (sbyte)s[p + code[jif].Offset + 1];
                int bodyAt = p + code[jif].Offset + 2;
                if (len <= 0 || bodyAt + len > s.Length) return null;
                var body = s[bodyAt..(bodyAt + len)];
                p = bodyAt + len;
                if (body.Length >= 2 && body[^2] == 0x12) body = body[..^2];   // stock: jump to the end
                else if (body.Length >= 1 && body[^1] == 0x11) body = body[..^1]; // ours / stock last row: end
                else if (p < s.Length && s[p] == 0x11) { }                     // falls into the end
                else return null;

                var when = When.Special; int ci = 0, cc = 0;
                if (cond.Length == 0) when = When.Always;
                else if (cond.SequenceEqual(Hp.Append((byte)0x04))) when = When.HpNotFull;
                else if (cond.SequenceEqual(Ep.Append((byte)0x04))) when = When.EpNotFull;
                else if (cond.Length == 8 && cond[0] == 0x00 && cond[2] == 0x02 && cond[3] == 0x15 && cond[4] == 0x00 && cond[6] == 0x0F && cond[7] == 0x04)
                { when = When.FewerThan; ci = cond[1]; cc = cond[5]; }
                bool drop = body.Length == 4 && body[0] == 0x00 && body[2] == 0x02 && body[3] == 0x57;
                rows.Add(new Row(drop ? body[1] : -1, Math.Max(0, n - prev), when, ci, cc,
                    when == When.Special ? Convert.ToHexString(cond) : "", drop ? "" : Convert.ToHexString(body)));
                prev = Math.Max(prev, n);
            }
            return new Parsed(prefix, rows);
        }

        // A script with no roll: fine if it's only things we keep (e.g. "AddEXP(n); END").
        private static Parsed? PrefixOnly(byte[] s)
        {
            var decoded = Quests.InstructionDecoder.Decode(s);
            if (decoded.Count == 0 || decoded[^1].Opcode != 0x11) return null;
            if (decoded.Any(d => d.Opcode is 0x12 or 0x13)) return null; // has logic we don't model
            return new Parsed(s[..decoded[^1].Offset], []);
        }

        /// <summary>Builds the script: prefix, one roll, then per row "if roll &lt; total (and condition) { drop item; end }".</summary>
        public static byte[] Build(byte[] prefix, IReadOnlyList<Row> rows)
        {
            var o = new List<byte>(prefix);
            if (rows.Count > 0)
            {
                o.AddRange([0x00, 100, 0x02, 0x11, 0x03, 0x00]);
                int total = 0;
                foreach (var r in rows)
                {
                    total = Math.Min(100, total + Math.Max(0, r.Chance));
                    o.AddRange([0x02, 0x00, 0x00, (byte)total, 0x0F]);
                    switch (r.Condition)
                    {
                        case When.HpNotFull: o.AddRange(Hp); o.Add(0x04); break;
                        case When.EpNotFull: o.AddRange(Ep); o.Add(0x04); break;
                        case When.FewerThan: o.AddRange([0x00, (byte)r.CountItem, 0x02, 0x15, 0x00, (byte)r.Count, 0x0F, 0x04]); break;
                        case When.Special: o.AddRange(Convert.FromHexString(r.RawCondition)); break;
                    }
                    byte[] action = r.RawAction.Length > 0 ? Convert.FromHexString(r.RawAction) : [0x00, (byte)r.Item, 0x02, 0x57];
                    if (action.Length + 1 > 127) throw new InvalidOperationException("A special drop rule is too long to keep.");
                    o.AddRange([0x13, (byte)(action.Length + 1), .. action, 0x11]);
                }
            }
            o.Add(0x11);
            return [.. o];
        }

        private static int U32(ROM rom, int a) => BitConverter.ToInt32(rom.ReadBytesAt(a, 4));

        public static byte[]? ScriptOf(ROM rom, int record)
        {
            int obj = EnemyRecords.ActionObject(rom, record);
            if (obj <= 0 || obj + 8 > rom.Length) return [0x11];
            int func = U32(rom, obj);
            if (func == EnemyRecords.DoNothingFunc) return [0x11];
            if (func != EnemyRecords.RunScriptFunc) return null; // a conversation
            int s = U32(rom, obj + 4) & 0x01FFFFFF;
            if (s <= 0 || s >= rom.Length) return [0x11];
            var bytes = rom.ReadBytesAt(s, Math.Min(1024, rom.Length - s));
            var d = Quests.InstructionDecoder.Decode(bytes);
            return d.Count > 0 && d[^1].Opcode == 0x11 ? bytes[..(d[^1].Offset + 1)] : null;
        }

        /// <summary>The drops of the placed enemies of an enemy type (the most common table among them), and how many enemies it covers.</summary>
        public static (List<Row>? Rows, int Same, int Custom, int Total) ForType(ROM rom, IEnumerable<Types.MapEntry> maps, int stat)
        {
            var parsed = EnemyRecords.EnumerateRecords(rom, maps).Where(r => U32(rom, r.Record + EnemyRecords.StatIndexOffset) == stat)
                .Select(r => ScriptOf(rom, r.Record) is { } s ? Parse(s) : null).ToList();
            var ok = parsed.OfType<Parsed>().ToList();
            var common = ok.GroupBy(p => string.Join(";", p.Rows)).OrderByDescending(g => g.Count()).FirstOrDefault();
            return (common?.First().Rows, common?.Count() ?? 0, parsed.Count - ok.Count, parsed.Count);
        }

        /// <summary>Gives every placed enemy of this type these drops (keeping each one's own prefix). Returns how many were changed / skipped.</summary>
        public static (int Changed, int Skipped) SetForType(ROM rom, IEnumerable<Types.MapEntry> maps, int stat, IReadOnlyList<Row> rows)
        {
            if (rows.Sum(r => r.Chance) > 100) throw new InvalidOperationException("The chances add up to more than 100%.");
            if (rows.Any(r => r.Item is < 0 or > 255)) throw new InvalidOperationException("Item ids must be 0-255.");
            var made = new Dictionary<string, int>(); // script bytes -> action object
            int changed = 0, skipped = 0;
            foreach (var (_, record) in EnemyRecords.EnumerateRecords(rom, maps).ToList())
            {
                if (U32(rom, record + EnemyRecords.StatIndexOffset) != stat) continue;
                if (ScriptOf(rom, record) is not { } s || Parse(s) is not { } p) { skipped++; continue; }
                var bytes = Build(p.Prefix, rows);
                string key = Convert.ToHexString(bytes);
                if (!made.TryGetValue(key, out int obj))
                {
                    int at = rom.AllocateFreeSpace(bytes.Length);
                    rom.WriteBytesAt(at, bytes);
                    obj = rom.AllocateFreeSpace(8);
                    rom.WriteBytesAt(obj, [.. BitConverter.GetBytes(EnemyRecords.RunScriptFunc), .. BitConverter.GetBytes(0x08000000 | at)]);
                    made[key] = obj;
                }
                rom.PatchInt32(record + EnemyRecords.ActionObjOffset, 0x08000000 | obj);
                changed++;
            }
            return (changed, skipped);
        }
    }
}
