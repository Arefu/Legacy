using System.Text;
using DrGero.IO;
using Game = DrGero.Config.Game;

namespace DrGero.Engine
{
    /// <summary>
    /// The game's main string table, g_StringTable (US ROM: 0x080E2840, 260 absolute char* pointers, strings packed right after it up
    /// to 0x080E4090 where the audio starts, so nothing grows in place). Indices: 0-47 menus/UI, 48-53 party names and 54-59 the same in
    /// capitals (VM ops 12/75 read [48+slot] / [54+slot]), 60-151 item name/description pairs (item record +0x04/+0x06 are u16 indices),
    /// 152-185 technique names/descriptions, 186-259 location names (map entry +0x0C). Strings are Latin-1, NUL-terminated, 0x0A = new
    /// line, %d/%s are filled in by the code. Several indices share one pointer, so an edit to a shared string gets its own copy.
    /// Code reads it through 20 literals (no count, no bounds check); adding strings moves the table once to free space with spare room,
    /// behind a header {"DTXT", count, capacity}. A new string is only shown by something that refers to its index (an item, a map).
    /// HIGH certainty on all of the above (read from the ROM; code literals match the disassembly).
    /// </summary>
    public static class GameText
    {
        public const int OriginalAddress = 0x0E2840, OriginalCount = 260, Spare = 256;
        public static readonly int[] Literals =
            [0x4F8, 0x9B0, 0x1268, 0x1B38, 0x1D88, 0x2524, 0x28A8, 0x3230, 0x3794, 0x3B10, 0x460C, 0x49BC, 0x4C98, 0x95AC, 0xCAE4, 0x10F44, 0x1172C, 0x17A34, 0x1960C, 0x1A688];
        private static readonly byte[] Magic = "DTXT"u8.ToArray();
        private static readonly Encoding Latin1 = Encoding.Latin1;

        private static int U32(ROM rom, int a) => BitConverter.ToInt32(rom.ReadBytesAt(a, 4));
        private static int Off(int p) => p & 0x01FFFFFF;
        private static bool IsPtr(int p) => (uint)p is >= 0x08000000 and < 0x0A000000;

        /// <summary>True when this ROM has the table where its code says (US ROM, stock or moved by DBZKit).</summary>
        public static bool IsSupported(ROM rom) =>
            Literals.All(l => l + 4 <= rom.Length && U32(rom, l) == U32(rom, Literals[0])) && IsPtr(U32(rom, Literals[0]));

        public static int Address(ROM rom) => Off(U32(rom, Literals[0]));
        private static bool IsMoved(ROM rom, int table) => table >= 12 && rom.ReadBytesAt(table - 12, 4).SequenceEqual(Magic);
        public static int Count(ROM rom) { int t = Address(rom); return IsMoved(rom, t) ? U32(rom, t - 8) : OriginalCount; }
        private static int Capacity(ROM rom) { int t = Address(rom); return IsMoved(rom, t) ? U32(rom, t - 4) : OriginalCount; }

        public static int Pointer(ROM rom, int index) => U32(rom, Address(rom) + index * 4);

        public static string Read(ROM rom, int index) => ReadAt(rom, Pointer(rom, index));

        /// <summary>A Latin-1 C string at a ROM pointer ("" when the pointer isn't into the ROM). Line breaks come back as "\n".</summary>
        public static string ReadAt(ROM rom, int pointer)
        {
            if (!IsPtr(pointer)) return "";
            int s = Off(pointer), end = s;
            var raw = rom.RawBytes;
            while (end < raw.Length && end - s < 8192 && raw[end] != 0) end++;
            return Latin1.GetString(raw, s, end - s);
        }

        /// <summary>Bytes for a string: Latin-1 (characters outside it become '?'), Windows line breaks folded to 0x0A, NUL-terminated.</summary>
        public static byte[] Encode(string text) => [.. Latin1.GetBytes(text.Replace("\r\n", "\n").Replace('\r', '\n')), 0];

        /// <summary>Other indices that use the same pointer as <paramref name="index"/>.</summary>
        public static List<int> SharedWith(ROM rom, int index)
        {
            int p = Pointer(rom, index), n = Count(rom);
            return [.. Enumerable.Range(0, n).Where(i => i != index && Pointer(rom, i) == p)];
        }

        /// <summary>
        /// Writes a string at a pointer slot (a table entry, a Scouter field...) the safe way: in place when it fits in the old string's
        /// bytes and no other slot shares that pointer, else to free space with the slot repointed. Returns the pointer now in the slot.
        /// </summary>
        public static int WriteString(ROM rom, int slotAddress, string text, bool sharedElsewhere)
        {
            var bytes = Encode(text);
            int p = U32(rom, slotAddress);
            if (IsPtr(p) && !sharedElsewhere)
            {
                int old = Encode(ReadAt(rom, p)).Length;
                if (bytes.Length <= old)
                {
                    var padded = new byte[old];
                    bytes.CopyTo(padded, 0);
                    rom.WriteBytesAt(Off(p), padded);
                    return p;
                }
            }
            int at = rom.AllocateFreeSpace(bytes.Length);
            rom.WriteBytesAt(at, bytes);
            rom.PatchInt32(slotAddress, 0x08000000 | at);
            return 0x08000000 | at;
        }

        public static void Write(ROM rom, int index, string text) =>
            WriteString(rom, Address(rom) + index * 4, text, SharedWith(rom, index).Count > 0);

        /// <summary>Adds a string at the end of the table (moving the table once, with room for <see cref="Spare"/> more). Returns its index.</summary>
        public static int Add(ROM rom, string text)
        {
            int table = Address(rom), count = Count(rom);
            if (count >= Capacity(rom))
            {
                int capacity = count + Spare;
                var block = new byte[12 + capacity * 4];
                Magic.CopyTo(block, 0);
                BitConverter.GetBytes(count).CopyTo(block, 4);
                BitConverter.GetBytes(capacity).CopyTo(block, 8);
                rom.ReadBytesAt(table, count * 4).CopyTo(block, 12);
                int at = rom.AllocateFreeSpace(block.Length);
                rom.WriteBytesAt(at, block);
                table = at + 12;
                foreach (int lit in Literals) rom.PatchInt32(lit, 0x08000000 | table);
            }
            var bytes = Encode(text);
            int s = rom.AllocateFreeSpace(bytes.Length);
            rom.WriteBytesAt(s, bytes);
            rom.PatchInt32(table + count * 4, 0x08000000 | s);
            rom.PatchInt32(table - 8, count + 1);
            return count;
        }

        /// <summary>What a stock index is for.</summary>
        public static string Kind(int index) => index switch
        {
            < 48 => "Menu / screen text",
            < 54 => "Party name",
            < 60 => "Party name (capitals)",
            < 152 => index % 2 == 0 ? "Item name" : "Item description",
            < 186 => index % 2 == 0 ? "Technique name" : "Technique description",
            < OriginalCount => "Location name",
            _ => "Added",
        };
    }

    /// <summary>
    /// The Scouter database (g_ScouterDatabase, US 0x086F8E40, 128 x 20 bytes {char* name; char* description; s32 sprite; s32 portrait;
    /// s32 statIndex}). An enemy gets the FIRST page whose statIndex is its stat entry (GetScouterIndexEntry compares stat pointers; the
    /// sprite is ignored), an NPC the first page whose sprite record matches (op 141 RegisterScouterEntry). The list merges neighbouring
    /// scanned pages that share the exact same name pointer into one page, so variants (Human x21, Cell x7) share their text: editing a
    /// page's text edits it for every entry that shares that pointer. Growing past 128 would move the "scanned" bits (PartyState +0x11A)
    /// and change the save format, so pages are retargeted, not added. HIGH certainty (ROM + disassembly).
    /// </summary>
    public static class ScouterPages
    {
        public const int EntrySize = 20;

        public sealed record Page(int Index, int NamePtr, int DescPtr, int Sprite, int Portrait, int Stat, string Name, string Description);

        private static int U32(ROM rom, int a) => BitConverter.ToInt32(rom.ReadBytesAt(a, 4));

        public static bool IsSupported(ROM rom, Game game) => game.ScouterTableOffset != 0 && game.ScouterTableOffset + game.ScouterCount * EntrySize <= rom.Length;

        public static int Address(Game game, int index) => game.ScouterTableOffset + index * EntrySize;

        public static Page Read(ROM rom, Game game, int index)
        {
            int at = Address(game, index);
            int name = U32(rom, at), desc = U32(rom, at + 4);
            return new Page(index, name, desc, U32(rom, at + 8), U32(rom, at + 12), U32(rom, at + 16), GameText.ReadAt(rom, name), GameText.ReadAt(rom, desc));
        }

        public static List<Page> ReadAll(ROM rom, Game game) => [.. Enumerable.Range(0, game.ScouterCount).Select(i => Read(rom, game, i))];

        /// <summary>The page an enemy with this stat entry shows, the game's way (first page with that statIndex), or -1 (can't be scanned).</summary>
        public static int ForEnemy(ROM rom, Game game, int stat)
        {
            for (int i = 0; i < game.ScouterCount; i++) if (U32(rom, Address(game, i) + 16) == stat) return i;
            return -1;
        }

        /// <summary>Sets a text field (0 = name, 4 = description) of every entry sharing <paramref name="index"/>'s pointer.</summary>
        public static void SetText(ROM rom, Game game, int index, int field, string text)
        {
            int old = U32(rom, Address(game, index) + field);
            var group = Enumerable.Range(0, game.ScouterCount).Where(i => U32(rom, Address(game, i) + field) == old).ToList();
            int other = field == 0 ? 4 : 0; // a name and a description never share bytes in the stock ROM, but check anyway
            bool sharedOutside = Enumerable.Range(0, game.ScouterCount).Any(i => U32(rom, Address(game, i) + other) == old);
            int now = GameText.WriteString(rom, Address(game, index) + field, text, sharedOutside);
            foreach (int i in group) rom.PatchInt32(Address(game, i) + field, now);
        }

        public static void SetNumbers(ROM rom, Game game, int index, int sprite, int portrait, int stat)
        {
            int at = Address(game, index);
            rom.PatchInt32(at + 8, sprite);
            rom.PatchInt32(at + 12, portrait);
            rom.PatchInt32(at + 16, stat);
        }

        /// <summary>Makes this entry a page of its own: its own copies of the name and description (so editing it no longer changes its variants).</summary>
        public static void Separate(ROM rom, Game game, int index)
        {
            var p = Read(rom, game, index);
            foreach (var (field, text) in new[] { (0, p.Name), (4, p.Description) })
            {
                var bytes = GameText.Encode(text);
                int at = rom.AllocateFreeSpace(bytes.Length);
                rom.WriteBytesAt(at, bytes);
                rom.PatchInt32(Address(game, index) + field, 0x08000000 | at);
            }
        }
    }
}
