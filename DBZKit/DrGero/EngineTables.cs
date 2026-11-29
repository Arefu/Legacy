using DrGero.IO;

namespace DrGero.Engine
{
    // Roster / ability / map-table access for the US ROM (ALFE), plus a few verified engine patches.
    // Every offset here is a FILE offset and comes from IDA (see Roster-and-Abilities.md and Engine-Notes.md).
    // Anything that patches code first checks the ORIGINAL bytes so it can never corrupt a different ROM.

    public sealed class PartySlot
    {
        public ushort CurrentHp, MaxHp, CurrentEp, MaxEp;
        public byte DisplayIndex, AbilityIndex;
        public ushort Str, Pow, End;
        public uint Exp, Flags;
        public byte[] Abilities = new byte[4];

        public const int Size = 28;

        public static PartySlot FromBytes(byte[] b, int o = 0) => new()
        {
            CurrentHp = BitConverter.ToUInt16(b, o), MaxHp = BitConverter.ToUInt16(b, o + 2),
            CurrentEp = BitConverter.ToUInt16(b, o + 4), MaxEp = BitConverter.ToUInt16(b, o + 6),
            DisplayIndex = b[o + 8], AbilityIndex = b[o + 9],
            Str = BitConverter.ToUInt16(b, o + 10), Pow = BitConverter.ToUInt16(b, o + 12), End = BitConverter.ToUInt16(b, o + 14),
            Exp = BitConverter.ToUInt32(b, o + 16), Flags = BitConverter.ToUInt32(b, o + 20),
            Abilities = b[(o + 24)..(o + 28)],
        };

        public byte[] ToBytes()
        {
            var b = new byte[Size];
            BitConverter.GetBytes(CurrentHp).CopyTo(b, 0); BitConverter.GetBytes(MaxHp).CopyTo(b, 2);
            BitConverter.GetBytes(CurrentEp).CopyTo(b, 4); BitConverter.GetBytes(MaxEp).CopyTo(b, 6);
            b[8] = DisplayIndex; b[9] = AbilityIndex;
            BitConverter.GetBytes(Str).CopyTo(b, 10); BitConverter.GetBytes(Pow).CopyTo(b, 12); BitConverter.GetBytes(End).CopyTo(b, 14);
            BitConverter.GetBytes(Exp).CopyTo(b, 16); BitConverter.GetBytes(Flags).CopyTo(b, 20);
            Abilities.CopyTo(b, 24);
            return b;
        }
    }

    public sealed class DisplayRow
    {
        public byte Flags, SpriteId, PortraitIndex, Unk3, TransformedIndex, DetransformedIndex, MinFrames, MaxFrames, Transformed2, Unk9;
        public ushort UnkA;
        public uint UnkC, VTable;

        public const int Size = 20;

        public static DisplayRow FromBytes(byte[] b, int o = 0) => new()
        {
            Flags = b[o], SpriteId = b[o + 1], PortraitIndex = b[o + 2], Unk3 = b[o + 3],
            TransformedIndex = b[o + 4], DetransformedIndex = b[o + 5], MinFrames = b[o + 6], MaxFrames = b[o + 7],
            Transformed2 = b[o + 8], Unk9 = b[o + 9], UnkA = BitConverter.ToUInt16(b, o + 10),
            UnkC = BitConverter.ToUInt32(b, o + 12), VTable = BitConverter.ToUInt32(b, o + 16),
        };

        public byte[] ToBytes()
        {
            var b = new byte[Size];
            b[0] = Flags; b[1] = SpriteId; b[2] = PortraitIndex; b[3] = Unk3; b[4] = TransformedIndex; b[5] = DetransformedIndex;
            b[6] = MinFrames; b[7] = MaxFrames; b[8] = Transformed2; b[9] = Unk9;
            BitConverter.GetBytes(UnkA).CopyTo(b, 10); BitConverter.GetBytes(UnkC).CopyTo(b, 12); BitConverter.GetBytes(VTable).CopyTo(b, 16);
            return b;
        }
    }

    public sealed class AbilityEntry
    {
        public uint ReadyIcon, CoolingIcon, IsReady, OnUse;
        public const int Size = 16;

        public static AbilityEntry FromBytes(byte[] b, int o = 0) => new()
        {
            ReadyIcon = BitConverter.ToUInt32(b, o), CoolingIcon = BitConverter.ToUInt32(b, o + 4),
            IsReady = BitConverter.ToUInt32(b, o + 8), OnUse = BitConverter.ToUInt32(b, o + 12),
        };

        public byte[] ToBytes()
        {
            var b = new byte[Size];
            BitConverter.GetBytes(ReadyIcon).CopyTo(b, 0); BitConverter.GetBytes(CoolingIcon).CopyTo(b, 4);
            BitConverter.GetBytes(IsReady).CopyTo(b, 8); BitConverter.GetBytes(OnUse).CopyTo(b, 12);
            return b;
        }
    }

    public static class RosterTables
    {
        public const int PartySize = 6; // hard limit: baked into PartyState and the save format (see Roster-and-Abilities.md)

        // Original table locations (file offsets).
        public const int OriginalDefaultStats = 0x1D9548, OriginalDisplay = 0x1D967C, OriginalAbilities = 0x1D9900;
        public const int OriginalDisplayRows = 22, OriginalAbilityCount = 14;

        // Code literals holding each table's ROM address (IDA + a ROM-wide search confirmed there are no interior pointers).
        public static readonly int[] DisplayLiterals =
            [0x1954, 0x1B3C, 0x3B30, 0x414C, 0x42F0, 0x854C, 0x886C, 0x8B04, 0xA77C, 0xAA04, 0xB050, 0xC804, 0x10F18, 0x112BC, 0x13574, 0x14FF4, 0x26458, 0x26474];
        public static readonly int[] AbilityLiterals = [0x8024, 0x8E8C];
        public const int DefaultStatsLiteral = 0x3EA0;
        public const int DisplayRowLimitImmediate = 0x42D6; // Thumb `CMP R2,#imm8` in CharacterData_FindBySprite: bytes [imm, 0x2A]

        public const int MaxDisplayRows = 255, AbilityCapacity = 64;

        public static readonly string[] OriginalAbilityNames =
            ["Big Bang Attack", "Burning Attack", "Ki Blast", "Kamehameha", "Masenkoball", "(none)", "Hercules",
             "Energy Punch", "Scatter Shot", "Special Beam Cannon", "Spirit Bomb", "Transformation", "Transformation (B)", "Sword Blast"];

        /// <summary>
        /// Names for the 22 stock forms (display rows), by sprite id, read off the sprites (2026-11-29). Only some party members have
        /// Scouter entries, so most forms have no name in the ROM. "(b)" variants look the same and differ in portrait or links.
        /// </summary>
        public static readonly IReadOnlyDictionary<int, string> OriginalFormNames = new Dictionary<int, string>
        {
            [53] = "Gohan (kid)", [55] = "Gohan (Saiyan armour)", [56] = "Gohan (Saiyan armour, b)", [57] = "Gohan",
            [58] = "Gohan (Super Saiyan 2)", [59] = "Gohan (Super Saiyan)", [103] = "Piccolo", [104] = "Piccolo (no cape)",
            [137] = "Vegeta", [138] = "Vegeta (b)", [139] = "Vegeta (Super Saiyan)", [140] = "Vegeta (Super Saiyan, b)",
            [128] = "Trunks (jacket)", [129] = "Trunks (armour)", [130] = "Trunks (armour, Super Saiyan)", [132] = "Trunks (armour, b)",
            [133] = "Trunks (armour, Super Saiyan, b)", [134] = "Trunks (jacket, Super Saiyan)", [135] = "Trunks",
            [60] = "Goku", [61] = "Goku (Super Saiyan)", [72] = "Hercule",
        };

        private static uint U32(ROM r, int o) => BitConverter.ToUInt32(r.ReadBytesAt(o, 4));
        private static void W32(ROM r, int o, uint v) => r.WriteBytesAt(o, BitConverter.GetBytes(v));
        private static int FileOffset(uint romAddress) => (int)(romAddress & 0x00FFFFFF);

        /// <summary>True when this looks like the US ROM these offsets were taken from.</summary>
        public static bool IsSupportedRom(ROM rom) =>
            rom.Length >= 0x800000 && FileOffset(U32(rom, DefaultStatsLiteral)) is >= 0x100000 && rom.ReadBytesAt(DisplayRowLimitImmediate + 1, 1)[0] == 0x2A;

        // ---- default party ------------------------------------------------------------------------------------
        public static int DefaultStatsAddress(ROM rom) => FileOffset(U32(rom, DefaultStatsLiteral));

        public static List<PartySlot> ReadDefaultParty(ROM rom)
        {
            int a = DefaultStatsAddress(rom);
            return Enumerable.Range(0, PartySize).Select(i => PartySlot.FromBytes(rom.ReadBytesAt(a + i * PartySlot.Size, PartySlot.Size))).ToList();
        }

        public static void WriteDefaultSlot(ROM rom, int slot, PartySlot s)
        {
            if (slot < 0 || slot >= PartySize) throw new ArgumentOutOfRangeException(nameof(slot));
            rom.WriteBytesAt(DefaultStatsAddress(rom) + slot * PartySlot.Size, s.ToBytes());
        }

        // ---- display rows -------------------------------------------------------------------------------------
        public static int DisplayTableAddress(ROM rom) => FileOffset(U32(rom, DisplayLiterals[0]));
        public static bool DisplayRelocated(ROM rom) => DisplayTableAddress(rom) != OriginalDisplay;
        public static int DisplayRowCount(ROM rom) => rom.ReadBytesAt(DisplayRowLimitImmediate, 1)[0];

        public static List<DisplayRow> ReadDisplayRows(ROM rom)
        {
            int a = DisplayTableAddress(rom), n = DisplayRowCount(rom);
            return Enumerable.Range(0, n).Select(i => DisplayRow.FromBytes(rom.ReadBytesAt(a + i * DisplayRow.Size, DisplayRow.Size))).ToList();
        }

        public static void WriteDisplayRow(ROM rom, int index, DisplayRow row)
        {
            if (index < 0 || index >= DisplayRowCount(rom)) throw new ArgumentOutOfRangeException(nameof(index));
            rom.WriteBytesAt(DisplayTableAddress(rom) + index * DisplayRow.Size, row.ToBytes());
        }

        /// <summary>
        /// Moves the display table to free space with room for <see cref="MaxDisplayRows"/> rows and repoints all 18 code
        /// literals. The original table is left in place, untouched. Idempotent. Returns the table's file offset.
        /// </summary>
        public static int RelocateDisplayTable(ROM rom)
        {
            if (DisplayRelocated(rom)) return DisplayTableAddress(rom);
            int count = DisplayRowCount(rom);
            var block = new byte[MaxDisplayRows * DisplayRow.Size];
            rom.ReadBytesAt(DisplayTableAddress(rom), count * DisplayRow.Size).CopyTo(block, 0);
            int addr = rom.AllocateFreeSpace(block.Length);
            rom.WriteBytesAt(addr, block);
            foreach (int lit in DisplayLiterals) W32(rom, lit, 0x08000000u | (uint)addr);
            return addr;
        }

        /// <summary>Appends a row (relocating on first use) and raises the row limit. Returns the new row's index.</summary>
        public static int AddDisplayRow(ROM rom, DisplayRow row)
        {
            RelocateDisplayTable(rom);
            int n = DisplayRowCount(rom);
            if (n >= MaxDisplayRows) throw new InvalidOperationException($"The display table is limited to {MaxDisplayRows} rows.");
            rom.WriteBytesAt(DisplayTableAddress(rom) + n * DisplayRow.Size, row.ToBytes());
            rom.WriteBytesAt(DisplayRowLimitImmediate, [(byte)(n + 1), 0x2A]);
            return n;
        }

        // ---- abilities ----------------------------------------------------------------------------------------
        public static int AbilityTableAddress(ROM rom) => FileOffset(U32(rom, AbilityLiterals[0]));
        public static bool AbilitiesRelocated(ROM rom) => AbilityTableAddress(rom) != OriginalAbilities;

        private static bool LooksLikeAbility(ROM rom, int a)
        {
            if (a + AbilityEntry.Size > rom.Length) return false;
            uint isReady = U32(rom, a + 8);
            return isReady is >= 0x08000000 and < 0x0A000000 && FileOffset(isReady) < rom.Length;
        }

        public static int AbilityCount(ROM rom)
        {
            int a = AbilityTableAddress(rom), n = 0;
            while (n < AbilityCapacity && LooksLikeAbility(rom, a + n * AbilityEntry.Size)) n++;
            return n;
        }

        public static List<AbilityEntry> ReadAbilities(ROM rom)
        {
            int a = AbilityTableAddress(rom), n = AbilityCount(rom);
            return Enumerable.Range(0, n).Select(i => AbilityEntry.FromBytes(rom.ReadBytesAt(a + i * AbilityEntry.Size, AbilityEntry.Size))).ToList();
        }

        public static void WriteAbility(ROM rom, int index, AbilityEntry e)
        {
            if (index < 0 || index >= AbilityCount(rom)) throw new ArgumentOutOfRangeException(nameof(index));
            rom.WriteBytesAt(AbilityTableAddress(rom) + index * AbilityEntry.Size, e.ToBytes());
        }

        /// <summary>Moves the ability table to free space with room for <see cref="AbilityCapacity"/> entries (2 code literals).</summary>
        public static int RelocateAbilityTable(ROM rom)
        {
            if (AbilitiesRelocated(rom)) return AbilityTableAddress(rom);
            int count = AbilityCount(rom);
            var block = new byte[AbilityCapacity * AbilityEntry.Size];
            rom.ReadBytesAt(AbilityTableAddress(rom), count * AbilityEntry.Size).CopyTo(block, 0);
            int addr = rom.AllocateFreeSpace(block.Length);
            rom.WriteBytesAt(addr, block);
            foreach (int lit in AbilityLiterals) W32(rom, lit, 0x08000000u | (uint)addr);
            return addr;
        }

        /// <summary>Appends an ability (relocating on first use). Its index is what a slot's abilityList stores.</summary>
        public static int AddAbility(ROM rom, AbilityEntry e)
        {
            RelocateAbilityTable(rom);
            int n = AbilityCount(rom);
            // The last slot is AbilityNames' marker, so one fewer ability fits.
            if (n >= AbilityNames.MarkerSlot) throw new InvalidOperationException($"The ability table is limited to {AbilityNames.MarkerSlot} entries.");
            rom.WriteBytesAt(AbilityTableAddress(rom) + n * AbilityEntry.Size, e.ToBytes());
            return n;
        }

        /// <summary>The "(none)" ability: what an empty ability button uses.</summary>
        public const int NoAbility = 5;

        /// <summary>
        /// Removes an ability DBZKit added (stock abilities 0-13 stay: the engine and the empty button use their indices). Later
        /// entries move down one; the default party's ability lists are remapped (a slot that used the removed one gets "(none)"),
        /// and so are the stored names. A save made with the old list keeps the old numbers. The table length is where IsReady
        /// stops being a ROM pointer, so the freed last entry is zeroed.
        /// </summary>
        public static void DeleteAbility(ROM rom, int index)
        {
            int n = AbilityCount(rom);
            if (index < OriginalAbilityCount) throw new InvalidOperationException("Stock abilities (0-13) can't be deleted: the engine uses their numbers.");
            if (index >= n) throw new ArgumentOutOfRangeException(nameof(index));
            var names = AbilityNames.ReadAll(rom, n);
            int table = AbilityTableAddress(rom);
            for (int i = index; i < n - 1; i++)
                rom.WriteBytesAt(table + i * AbilityEntry.Size, rom.ReadBytesAt(table + (i + 1) * AbilityEntry.Size, AbilityEntry.Size));
            rom.ZeroBytes(table + (n - 1) * AbilityEntry.Size, AbilityEntry.Size);

            var party = ReadDefaultParty(rom);
            for (int s = 0; s < party.Count; s++)
            {
                for (int a = 0; a < 4; a++)
                {
                    int v = party[s].Abilities[a];
                    party[s].Abilities[a] = (byte)(v == index ? NoAbility : v > index ? v - 1 : v);
                }
                WriteDefaultSlot(rom, s, party[s]);
            }
            names.RemoveAt(index);
            // Names past the removed one shift down; a default name ("Custom ability 15") would now be wrong, so keep them explicit.
            AbilityNames.WriteAll(rom, names);
        }
    }

    // (Whether a sprite has the frames an ability's animation shows: AnimationCheck, which replaced AbilityRequirements.)

    /// <summary>One verified, reversible byte patch.</summary>
    public sealed record BytePatch(string Name, string Description, int Offset, byte[] Original, byte[] Patched)
    {
        public bool IsApplied(ROM rom) => rom.ReadBytesAt(Offset, Patched.Length).AsSpan().SequenceEqual(Patched);
        public bool IsOriginal(ROM rom) => rom.ReadBytesAt(Offset, Original.Length).AsSpan().SequenceEqual(Original);

        public void Apply(ROM rom)
        {
            if (IsApplied(rom)) return;
            if (!IsOriginal(rom)) throw new InvalidOperationException($"'{Name}': the bytes at 0x{Offset:X} aren't what this patch expects (a different ROM version?).");
            rom.WriteBytesAt(Offset, Patched);
        }

        public void Revert(ROM rom)
        {
            if (IsOriginal(rom)) return;
            if (!IsApplied(rom)) throw new InvalidOperationException($"'{Name}': the bytes at 0x{Offset:X} are neither the original nor the patched form.");
            rom.WriteBytesAt(Offset, Original);
        }
    }

    public static class EnginePatches
    {
        /// <summary>
        /// Cell's defeat dialogue (Z14 A3, enemy stat 25) ends with "Hercule is now an available character!" then a script:
        /// PushByte 4; Step 91 (ClearCharacterInParty) -- which removes party slot 4 (Goku) for the rest of the game.
        /// Changing the step to 79 (SetCharacterInParty) keeps him. Verified against the ROM; not run in an emulator.
        /// </summary>
        public static readonly BytePatch KeepGokuAfterCell = new(
            "Keep Goku after Cell",
            "Cell's defeat script clears party slot 4 (Goku). This turns that Step 91 (ClearCharacterInParty) into Step 79 (SetCharacterInParty).",
            0x3EC738, [0x5B], [0x4F]);

        /// <summary>
        /// The debug menu (Music/Sample/Map Test) is unreachable in the shipped game. Idling 30 s at the title normally
        /// starts the attract video (BL GameIntroVideo_Create); this points that call at DebugMenu_Create instead.
        /// </summary>
        public static readonly BytePatch EnableDebugMenu = new(
            "Debug menu on title idle",
            "After 30 seconds idle at the title screen, open the built-in Music/Sample/Map Test menu instead of the attract video.",
            0x574, [0x1E, 0xF0, 0xE2, 0xFB], [0x05, 0xF0, 0x9C, 0xF8]);

        public static IReadOnlyList<BytePatch> All => [KeepGokuAfterCell, EnableDebugMenu];
    }

    /// <summary>
    /// The map table (g_MapEntries). Map_FindEntry scans it linearly up to Map_GetCount() (a constant in code), and the
    /// table's address lives in four code literals. Adding maps = relocate with spare room, patch those, bump the count.
    /// </summary>
    public static class MapTable
    {
        /// <summary>Every map entry, read from where the code says the table is (for tools that have no game profile loaded).</summary>
        public static List<Types.MapEntry> ReadEntries(ROM rom)
        {
            var list = new List<Types.MapEntry>();
            int n = Count(rom);
            rom.PushPosition(Address(rom));
            try { for (int i = 0; i < n; i++) list.Add(Types.MapEntry.Read(rom)); }
            finally { rom.PopPosition(); }
            return list;
        }

        public const int OriginalAddress = 0x409368, EntrySize = 0x38, OriginalCount = 327, MaxCount = 510;
        public const int CountCode = 0xE0AC;                 // FF 20 xx 30 : MOVS R0,#0xFF ; ADDS R0,#imm (327 = 0xFF + 0x48)
        public static readonly int[] BaseLiterals = [0x5ADC, 0x5D5C, 0xEBD8];
        public const int NewGameEntryLiteral = 0x195C;        // &g_MapEntries[3]: where a new game starts
        public const int NewGameEntryIndex = 3;

        private static uint U32(ROM r, int o) => BitConverter.ToUInt32(r.ReadBytesAt(o, 4));
        private static void W32(ROM r, int o, uint v) => r.WriteBytesAt(o, BitConverter.GetBytes(v));

        public static int Address(ROM rom) => (int)(U32(rom, BaseLiterals[0]) & 0x00FFFFFF);
        public static bool Relocated(ROM rom) => Address(rom) != OriginalAddress;

        public static int Count(ROM rom)
        {
            var c = rom.ReadBytesAt(CountCode, 4);
            if (c[1] != 0x20 || c[3] != 0x30) throw new InvalidOperationException("Map_GetCount doesn't have the expected encoding at 0xE0AC.");
            return c[0] + c[2];
        }

        private static void SetCount(ROM rom, int n)
        {
            if (n is < 1 or > MaxCount) throw new ArgumentOutOfRangeException(nameof(n));
            int a = Math.Min(255, n), b = n - a;
            rom.WriteBytesAt(CountCode, [(byte)a, 0x20, (byte)b, 0x30]);
        }

        /// <summary>Moves the table to free space with room for <see cref="MaxCount"/> entries and repoints all four code literals.</summary>
        public static int Relocate(ROM rom)
        {
            if (Relocated(rom)) return Address(rom);
            int count = Count(rom);
            var block = new byte[MaxCount * EntrySize];
            Array.Fill(block, (byte)0xFF);                                   // unused entries never match a real (zone, area)
            rom.ReadBytesAt(Address(rom), count * EntrySize).CopyTo(block, 0);
            int addr = rom.AllocateFreeSpace(block.Length);
            rom.WriteBytesAt(addr, block);
            foreach (int lit in BaseLiterals) W32(rom, lit, 0x08000000u | (uint)addr);
            W32(rom, NewGameEntryLiteral, 0x08000000u | (uint)(addr + NewGameEntryIndex * EntrySize));
            return addr;
        }

        /// <summary>
        /// Appends a new map entry as a copy of <paramref name="sourceIndex"/> with its own (zone, area, variation).
        /// It SHARES the source's triggers/scripts/items/objects/variation data until you edit them, so change what
        /// you need in Dragon Radar afterwards. Returns the new entry's index.
        /// </summary>
        public static int AddEntryFromCopy(ROM rom, int sourceIndex, byte zone, byte area, byte variation)
        {
            int count = Count(rom);
            if (sourceIndex < 0 || sourceIndex >= count) throw new ArgumentOutOfRangeException(nameof(sourceIndex));
            if (Find(rom, zone, area) >= 0) throw new InvalidOperationException($"Zone {zone} Area {area} already exists: the game loads the first map with that number, so a second one could never be reached.");
            if (count >= MaxCount) throw new InvalidOperationException($"The map table is limited to {MaxCount} entries.");
            Relocate(rom);
            int addr = Address(rom);
            var entry = rom.ReadBytesAt(addr + sourceIndex * EntrySize, EntrySize);
            entry[0] = zone; entry[1] = area; entry[2] = variation;
            rom.WriteBytesAt(addr + count * EntrySize, entry);
            SetCount(rom, count + 1);
            return count;
        }

        // ---- find / blank map / delete -----------------------------------------------------------------------------------
        // Maps are found by (zone, area) everywhere (Map_FindEntry: first match, and an unknown pair hangs the game in AssertionFailed):
        // door/edge triggers, ops 35/36/38/39, save files. Only the new-game literal and the debug menu use the entry's position.
        public const uint DoorHandler = 0x0800C233, EdgeHandler = 0x0800D9C3;
        private const int VariationEntrySize = 0x50;

        /// <summary>Index of the map the game would load for (zone, area), or -1.</summary>
        public static int Find(ROM rom, int zone, int area)
        {
            int t = Address(rom);
            for (int i = 0, n = Count(rom); i < n; i++) { var b = rom.ReadBytesAt(t + i * EntrySize, 2); if (b[0] == zone && b[1] == area) return i; }
            return -1;
        }

        /// <summary>Everything that sends the player to (zone, area): doors, edge exits and scripted warps with fixed numbers.</summary>
        public static List<string> References(ROM rom, int zone, int area)
        {
            var refs = new List<string>();
            int t = Address(rom);
            int Off(uint p) => p is >= 0x08000000 and < 0x0A000000 ? (int)(p & 0x01FFFFFF) : -1;
            void Slots(int at, int count, string where)
            {
                for (int i = 0; at > 0 && i < count && at + i * 8 + 8 <= rom.Length; i++)
                {
                    int rec = Off(U32(rom, at + i * 8 + 4));
                    if (rec <= 0 || rec + 0x18 > rom.Length) continue;
                    uint h = U32(rom, rec);
                    if (h != DoorHandler && h != EdgeHandler) continue;
                    var b = rom.ReadBytesAt(rec + 0x10, 3);
                    if (b[1] == zone && b[2] == area) refs.Add($"{where} {(h == DoorHandler ? "door" : "edge exit")} {i}");
                }
            }
            for (int m = 0, n = Count(rom); m < n; m++)
            {
                var e = rom.ReadBytesAt(t + m * EntrySize, EntrySize);
                if (e[0] == 0xFF && e[1] == 0xFF) continue;
                string where = $"Zone {e[0]} Area {e[1]}";
                Slots(Off(BitConverter.ToUInt32(e, 0x10)), e[3], where);
                int arr = Off(BitConverter.ToUInt32(e, 0x2C));
                for (int v = 0; arr > 0 && v < Math.Max(1, (int)e[2]); v++)
                {
                    int ve = Off(U32(rom, arr + v * 4));
                    if (ve > 0 && ve + VariationEntrySize <= rom.Length) Slots(Off(U32(rom, ve + 0x44)), (int)Math.Min(64, U32(rom, ve + 0x40)), where + $" (layout {v + 1})");
                }
            }
            foreach (var (label, addr) in Quests.ScriptScan.EnumerateScripts(rom.RawBytes))
                foreach (var (_, index, pushed) in Quests.ScriptScan.Calls(rom.RawBytes, addr))
                    if (index is 35 or 36 or 38 or 39 && pushed.Length >= 5 && pushed[^5] == zone && pushed[^4] == area)
                        refs.Add($"{label} (warp script)");
            int ng = (int)(U32(rom, NewGameEntryLiteral) & 0x01FFFFFF);
            var start = rom.ReadBytesAt(ng, 2);
            if (start[0] == zone && start[1] == area) refs.Add("the new game (the game starts there)");
            return refs;
        }

        /// <summary>
        /// Adds an EMPTY map at (zone, area): the template's look (layers, tiles, collision, music), with no doors, people, enemies, items,
        /// scripts or decorations, and its own layout entry (so editing its doors and decorations doesn't touch the template). Reach it with
        /// a door or a warp script. Returns the new entry's index.
        /// </summary>
        public static int AddBlank(ROM rom, int templateIndex, byte zone, byte area)
        {
            int count = Count(rom);
            if (templateIndex < 0 || templateIndex >= count) throw new ArgumentOutOfRangeException(nameof(templateIndex));
            if (count >= MaxCount) throw new InvalidOperationException($"The map table is limited to {MaxCount} entries.");
            if (zone == 0xFF && area == 0xFF) throw new InvalidOperationException("Zone 255 Area 255 is reserved for deleted maps.");
            if (Find(rom, zone, area) >= 0) throw new InvalidOperationException($"Zone {zone} Area {area} already exists.");
            Relocate(rom);
            int addr = Address(rom);
            var e = rom.ReadBytesAt(addr + templateIndex * EntrySize, EntrySize);
            int arr = (int)(BitConverter.ToUInt32(e, 0x2C) & 0x01FFFFFF);
            int firstLayout = (int)(U32(rom, arr) & 0x01FFFFFF);
            if (arr <= 0 || firstLayout <= 0 || firstLayout + VariationEntrySize > rom.Length) throw new InvalidOperationException("The template map has no layout to copy.");
            var layout = rom.ReadBytesAt(firstLayout, VariationEntrySize);
            BitConverter.GetBytes(0).CopyTo(layout, 0x24);   // no decorations
            BitConverter.GetBytes(0).CopyTo(layout, 0x40);   // no layout triggers (doors)
            int layoutAt = rom.AllocateFreeSpace(VariationEntrySize);
            rom.WriteBytesAt(layoutAt, layout);
            int arrAt = rom.AllocateFreeSpace(4);
            W32(rom, arrAt, 0x08000000u | (uint)layoutAt);

            e[0] = zone; e[1] = area; e[2] = 1;
            for (int i = 3; i <= 7; i++) e[i] = 0;                        // no triggers, map scripts, items, objects, gates
            for (int o = 0x10; o <= 0x20; o += 4) BitConverter.GetBytes(0).CopyTo(e, o);
            BitConverter.GetBytes(0xDD).CopyTo(e, 0x0C);                  // no name banner
            BitConverter.GetBytes(0).CopyTo(e, 0x28);                     // always layout 1
            BitConverter.GetBytes(0x08000000 | arrAt).CopyTo(e, 0x2C);
            BitConverter.GetBytes(0).CopyTo(e, 0x30);                     // no enter / leave scripts
            BitConverter.GetBytes(0).CopyTo(e, 0x34);
            rom.WriteBytesAt(addr + count * EntrySize, e);
            SetCount(rom, count + 1);
            return count;
        }

        /// <summary>Why a map can't be deleted (doors or scripts still lead there, or the game starts there), or null.</summary>
        public static string? WhyNotDelete(ROM rom, int index)
        {
            var e = rom.ReadBytesAt(Address(rom) + index * EntrySize, 2);
            var refs = References(rom, e[0], e[1]);
            return refs.Count == 0 ? null : $"{refs.Count} thing(s) still lead there: {string.Join("; ", refs.Take(5))}{(refs.Count > 5 ? "; ..." : "")}. Point them elsewhere first.";
        }

        /// <summary>
        /// Deletes a map. One added with DBZKit is removed from the table (later maps move up; the new-game pointer follows); one of the game's
        /// own becomes a tombstone (Zone 255 Area 255, never matched) so every other map keeps its place. Its data is left in the ROM (copies may
        /// share it). A save made on that map won't load (the game hangs looking for it).
        /// </summary>
        public static void Delete(ROM rom, int index)
        {
            int count = Count(rom);
            if (index < 0 || index >= count) throw new ArgumentOutOfRangeException(nameof(index));
            if (WhyNotDelete(rom, index) is { } why) throw new InvalidOperationException(why);
            Relocate(rom);
            int addr = Address(rom);
            if (index < OriginalCount) { rom.WriteBytesAt(addr + index * EntrySize, [0xFF, 0xFF]); return; }
            var start = rom.ReadBytesAt((int)(U32(rom, NewGameEntryLiteral) & 0x01FFFFFF), 2);
            for (int i = index; i < count - 1; i++) rom.WriteBytesAt(addr + i * EntrySize, rom.ReadBytesAt(addr + (i + 1) * EntrySize, EntrySize));
            rom.WriteBytesAt(addr + (count - 1) * EntrySize, Enumerable.Repeat((byte)0xFF, EntrySize).ToArray());
            SetCount(rom, count - 1);
            int ng = Find(rom, start[0], start[1]);
            if (ng >= 0) W32(rom, NewGameEntryLiteral, 0x08000000u | (uint)(addr + ng * EntrySize));
        }

        public static bool IsDeleted(ROM rom, int index) { var b = rom.ReadBytesAt(Address(rom) + index * EntrySize, 2); return b[0] == 0xFF && b[1] == 0xFF; }
    }
}
