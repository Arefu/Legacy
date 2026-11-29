using DrGero.IO;

namespace DrGero.Engine
{
    /// <summary>
    /// Abilities per character instead of per party slot. Stock: CharacterEntry.abilities[4] belongs to the slot, so a script that swaps
    /// a slot to another character (op 73 SetCharacterTransformation -> CharacterData_FindBySprite) keeps the old character's buttons.
    /// This patch makes a display row optionally carry its own 4 abilities, copied into the slot when the slot is switched to that row:
    ///   * row +0x09 (no reader anywhere, 0 in all stock rows) = ability set id, 0 = keep the slot's abilities;
    ///   * sets live in a DBZKit block {"DABS", capacity, u8[4] x capacity} (set 0 unused);
    ///   * hook: CharacterData_FindBySprite's "strb r2,[r0,#8]; pop {r4,pc}" at 0x080042D0 becomes "b 0x08004338"; a veneer over the tail of
    ///     its debug assert string ("...in characte" + NUL) stores the row, then ldr/bx to the hook in free space, which (when the row has a set
    ///     and isn't a transformed form, flag bit 0) writes the 4 bytes to entry+0x18 and returns.
    /// Stock transformations (Character_SetTransformation, ResetTransformedSlots, the timer revert) never call FindBySprite, and transformed
    /// rows are skipped, so SSJ keeps its abilities. The selected button (entry+9) and the unlock bits stay as they were. Saves are unchanged.
    /// Researched from the ROM (HIGH on the bytes and callers); not yet run in an emulator.
    /// </summary>
    public static class CharacterAbilities
    {
        private const int HookSite = 0x42D0, Veneer = 0x4338, StringEnd = 0x4337, RowSetOffset = 9, Capacity = 255;
        private static readonly byte[] SiteOriginal = [0x02, 0x72, 0x10, 0xBD], SitePatched = [0x32, 0xE0, 0x10, 0xBD];
        private static readonly byte[] VeneerOriginal = " display dat"u8.ToArray(); // "...index in character| display dat|a\n"
        private static readonly byte[] Magic = "DABS"u8.ToArray();

        private static int U32(ROM rom, int a) => BitConverter.ToInt32(rom.ReadBytesAt(a, 4));

        public static bool IsInstalled(ROM rom) => rom.ReadBytesAt(HookSite, 4).SequenceEqual(SitePatched);

        public static bool CanInstall(ROM rom) =>
            IsInstalled(rom) || (rom.ReadBytesAt(HookSite, 4).SequenceEqual(SiteOriginal) && rom.ReadBytesAt(Veneer, 12).SequenceEqual(VeneerOriginal));

        // The table the hook reads: entry n at +n*4.
        private static int SetsAddress(ROM rom)
        {
            int hook = (U32(rom, Veneer + 8) & 0x01FFFFFF) & ~1;
            return U32(rom, hook + 32) & 0x01FFFFFF;
        }

        /// <summary>Installs the hook (once). Returns false if this ROM's bytes aren't the expected ones.</summary>
        public static bool Install(ROM rom)
        {
            if (IsInstalled(rom)) return true;
            if (!CanInstall(rom)) return false;
            var sets = new byte[8 + Capacity * 4 + 4];
            Magic.CopyTo(sets, 0);
            BitConverter.GetBytes(Capacity).CopyTo(sets, 4);
            int setsAt = rom.AllocateFreeSpace(sets.Length);
            rom.WriteBytesAt(setsAt, sets);
            int table = setsAt + 8; // entry n at table + n*4 (entry 0 unused)

            ushort[] code =
            [
                0x0093, // lsls r3,r2,#2
                0x189B, // adds r3,r3,r2        r3 = row*5
                0x009B, // lsls r3,r3,#2        r3 = row*20
                0x191B, // adds r3,r3,r4        r3 = &row (r4 = display table, from the function's own literal)
                0x7A59, // ldrb r1,[r3,#9]      ability set id
                0x2900, // cmp  r1,#0
                0xD006, // beq  done
                0x781A, // ldrb r2,[r3,#0]      flags
                0x07D2, // lsls r2,r2,#31       bit 0 = transformed form
                0xD103, // bne  done
                0x4B02, // ldr  r3,[pc,#8]      sets
                0x0089, // lsls r1,r1,#2
                0x5859, // ldr  r1,[r3,r1]      the 4 ability bytes
                0x6181, // str  r1,[r0,#0x18]   entry->abilities
                0xBD10, // done: pop {r4,pc}
                0x46C0, // nop (pool alignment)
            ];
            var hook = code.SelectMany(BitConverter.GetBytes).Concat(BitConverter.GetBytes(0x08000000 | table)).ToArray();
            int hookAt = rom.AllocateFreeSpace(hook.Length);
            rom.WriteBytesAt(hookAt, hook);

            // Veneer: strb r2,[r0,#8]; ldr r3,[pc,#4]; bx r3; nop; .word hook|1
            rom.WriteBytesAt(Veneer, [0x02, 0x72, 0x01, 0x4B, 0x18, 0x47, 0xC0, 0x46, .. BitConverter.GetBytes(0x08000000 | hookAt | 1)]);
            rom.WriteBytesAt(StringEnd, [0x00]);
            rom.WriteBytesAt(HookSite, SitePatched[..2]);
            return true;
        }

        /// <summary>A form's own abilities (4 ability indices), or null when it keeps the slot's.</summary>
        public static byte[]? Get(ROM rom, int row)
        {
            if (!IsInstalled(rom)) return null;
            int id = rom.ReadBytesAt(RosterTables.DisplayTableAddress(rom) + row * DisplayRow.Size + RowSetOffset, 1)[0];
            return id == 0 ? null : rom.ReadBytesAt(SetsAddress(rom) + id * 4, 4);
        }

        /// <summary>Gives a form its own abilities (installing the hook first), or takes them away (null).</summary>
        public static void Set(ROM rom, int row, byte[]? abilities)
        {
            int at = RosterTables.DisplayTableAddress(rom) + row * DisplayRow.Size + RowSetOffset;
            if (abilities == null) { if (IsInstalled(rom)) rom.WriteBytesAt(at, [0]); return; }
            if (abilities.Length != 4) throw new ArgumentException("Four abilities.", nameof(abilities));
            if (!Install(rom)) throw new InvalidOperationException("This ROM's character code isn't the expected one, so forms can't have their own abilities.");
            int sets = SetsAddress(rom); // the table the hook indexes (its literal), past the block header
            int id = rom.ReadBytesAt(at, 1)[0];
            var ids = Enumerable.Range(0, RosterTables.DisplayRowCount(rom))
                .Select(i => (int)rom.ReadBytesAt(RosterTables.DisplayTableAddress(rom) + i * DisplayRow.Size + RowSetOffset, 1)[0]).ToList();
            if (id == 0 || ids.Where((v, i) => i != row && v == id).Any()) // none yet, or shared with a copied form: take a set of its own
            {
                var used = ids.ToHashSet();
                id = Enumerable.Range(1, Capacity - 1).FirstOrDefault(i => !used.Contains(i));
                if (id == 0) throw new InvalidOperationException("No room for more ability sets.");
            }
            rom.WriteBytesAt(sets + id * 4, abilities);
            rom.WriteBytesAt(at, [(byte)id]);
        }
    }
}
