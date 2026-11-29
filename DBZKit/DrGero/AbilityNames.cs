using DrGero.IO;

namespace DrGero.Engine
{
    /// <summary>
    /// Names for abilities. The game itself has none (the HUD only shows icons), so the 14 stock abilities use
    /// <see cref="RosterTables.OriginalAbilityNames"/> and names given in DBZKit are kept in a block DBZKit writes into the ROM:
    /// "DBZKANM2", u32 count, u32 capacity, then capacity x 32-byte zero-padded ASCII names (index = ability index; empty = default).
    ///
    /// Finding it is one read: the relocated ability table (room for <see cref="RosterTables.AbilityCapacity"/> entries) keeps its
    /// last slot as a marker {"ANMS", ptr to the names block, 0, 0}. The game never reaches that slot (the ability count stops at
    /// the first entry whose IsReady (+8) isn't a ROM pointer, and the marker's +8 is 0), and adding abilities stops one short of it.
    /// A ROM whose ability table was never relocated has no names (stock names only). The game never reads any of this.
    /// </summary>
    public static class AbilityNames
    {
        private static readonly byte[] Magic = "DBZKANM2"u8.ToArray(), Marker = "ANMS"u8.ToArray();
        private const int NameSize = 32, HeaderSize = 16;

        /// <summary>The table slot that holds the marker (the last one).</summary>
        public const int MarkerSlot = RosterTables.AbilityCapacity - 1;

        private static int MarkerAddress(ROM rom) => RosterTables.AbilityTableAddress(rom) + MarkerSlot * AbilityEntry.Size;

        /// <summary>File offset of the names block, or -1.</summary>
        public static int Find(ROM rom)
        {
            if (!RosterTables.AbilitiesRelocated(rom)) return -1;
            var m = rom.ReadBytesAt(MarkerAddress(rom), 8);
            if (!m.AsSpan(0, 4).SequenceEqual(Marker)) return -1;
            int at = BitConverter.ToInt32(m, 4) & 0x01FFFFFF;
            return at > 0 && at + HeaderSize <= rom.Length && rom.ReadBytesAt(at, 8).AsSpan().SequenceEqual(Magic) ? at : -1;
        }

        public static string Default(int index) =>
            index < RosterTables.OriginalAbilityNames.Length ? RosterTables.OriginalAbilityNames[index] : $"Custom ability {index}";

        /// <summary>The names DBZKit stored, by index (missing or empty entries fall back to <see cref="Default"/>).</summary>
        public static List<string> ReadAll(ROM rom, int count)
        {
            var stored = new List<string>();
            int at = Find(rom);
            if (at >= 0)
            {
                int n = Math.Min(BitConverter.ToInt32(rom.ReadBytesAt(at + 8, 4)), RosterTables.AbilityCapacity);
                var names = rom.ReadBytesAt(at + HeaderSize, Math.Max(0, n) * NameSize);
                for (int i = 0; i < n; i++)
                    stored.Add(System.Text.Encoding.ASCII.GetString(names, i * NameSize, NameSize).TrimEnd('\0').Trim());
            }
            return [.. Enumerable.Range(0, count).Select(i => i < stored.Count && stored[i].Length > 0 ? stored[i] : Default(i))];
        }

        /// <summary>
        /// Writes the whole list (names equal to the default are stored empty). Relocates the ability table first if it is still the
        /// original (as adding an ability does), so the marker slot exists. Rewrites the block in place once it exists.
        /// </summary>
        public static void WriteAll(ROM rom, IReadOnlyList<string> names)
        {
            RosterTables.RelocateAbilityTable(rom);
            int capacity = RosterTables.AbilityCapacity;
            var block = new byte[HeaderSize + capacity * NameSize];
            Magic.CopyTo(block, 0);
            BitConverter.GetBytes(Math.Min(names.Count, capacity)).CopyTo(block, 8);
            BitConverter.GetBytes(capacity).CopyTo(block, 12);
            for (int i = 0; i < names.Count && i < capacity; i++)
            {
                string s = names[i] == Default(i) ? "" : names[i];
                var bytes = System.Text.Encoding.ASCII.GetBytes(new string([.. s.Select(c => c < 128 ? c : '?')]));
                Array.Copy(bytes, 0, block, HeaderSize + i * NameSize, Math.Min(bytes.Length, NameSize - 1));
            }
            int at = Find(rom);
            if (at < 0) at = rom.AllocateFreeSpace(block.Length);
            rom.WriteBytesAt(at, block);
            var marker = new byte[AbilityEntry.Size];
            Marker.CopyTo(marker, 0);
            BitConverter.GetBytes(0x08000000 | at).CopyTo(marker, 4);
            rom.WriteBytesAt(MarkerAddress(rom), marker);
        }
    }
}
