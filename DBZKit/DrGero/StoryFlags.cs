using System.Text;
using DrGero.IO;
using DrGero.Quests;

namespace DrGero.Engine
{
    /// <summary>
    /// Story flags (HIGH, PartyState.s / CharStats.s): flag n = PartyState[0xB4 + n/8] bit n&amp;7, saved with the game. Flags 0-407 are story
    /// flags; 408 and up are the SAME bits as the visited-area bits (PartyState +0xE7, set on every map load), so they must not be used
    /// for story. Set/clear: ops 27/28; test: ops 19/20; condition words 0x0001nnnn (set) / 0x0002nnnn (clear) / 0x0003nnnn (test and
    /// clear) on triggers, map scripts, items and objects. The stock game uses flags up to 306, so 307-407 (plus 32, 135, 207) are free.
    /// Names are the user's own, kept in a DBZKit block ("DBZKFLN1", found by a magic scan of the free space); the game never reads them.
    /// </summary>
    public static class StoryFlags
    {
        public const int Count = 408, FirstFree = 307, VisitedAlias = 408;

        public enum Use { Sets, Clears, Checks }
        public sealed record Site(int Flag, Use Kind, string Where);

        /// <summary>Every place a flag is set, cleared or checked: script ops (with a literal flag) and condition words.</summary>
        public static List<Site> Scan(ROM rom)
        {
            var sites = new List<Site>();
            byte[] b = rom.RawBytes;
            foreach (var (label, addr) in ScriptScan.EnumerateScripts(b))
                foreach (var (_, index, pushed) in ScriptScan.Calls(b, addr))
                    if (index is 19 or 20 or 27 or 28 && pushed.Length >= 1 && pushed[^1] is long f && f is >= 0 and < 4096)
                        sites.Add(new Site((int)f, index switch { 27 => Use.Sets, 28 => Use.Clears, _ => Use.Checks }, label));

            int U32(int a) => a >= 0 && a + 4 <= b.Length ? BitConverter.ToInt32(b, a) : 0;
            int Off(int p) => (uint)p is >= 0x08000000 and < 0x0A000000 ? p & 0x01FFFFFF : -1;
            void Condition(int word, string where)
            {
                int kind = (int)((uint)word >> 16);
                if (kind is >= 1 and <= 3) sites.Add(new Site(word & 0xFFFF, Use.Checks, where + (kind == 2 ? " (needs it clear)" : kind == 3 ? " (and clears it)" : "")));
            }
            int table = MapTable.Address(rom);
            for (int mi = 0, mc = MapTable.Count(rom); mi < mc; mi++)
            {
                var raw = rom.ReadBytesAt(table + mi * MapTable.EntrySize, MapTable.EntrySize);
                string at = $"Zone {raw[0]} Area {raw[1]}";
                int triggers = raw[3], scripts = raw[4], items = raw[5], objects = raw[6];
                int tp = Off(BitConverter.ToInt32(raw, 0x10)), sp = Off(BitConverter.ToInt32(raw, 0x14)), ip = Off(BitConverter.ToInt32(raw, 0x18)), op = Off(BitConverter.ToInt32(raw, 0x1C));
                for (int i = 0; tp > 0 && i < triggers; i++) Condition(U32(tp + i * 8), $"{at} Trigger[{i}]");
                for (int i = 0; sp > 0 && i < scripts; i++) { int r = Off(U32(sp + i * 4)); if (r > 0) Condition(U32(r + 4), $"{at} map object {i}"); }
                for (int i = 0; ip > 0 && i < items; i++) { int r = Off(U32(ip + i * 4)); if (r > 0) Condition(U32(r), $"{at} Item {i}"); }
                for (int i = 0; op > 0 && i < objects; i++) { int r = Off(U32(op + i * 4)); if (r > 0) Condition(U32(r), $"{at} Object {i}"); }
            }
            return sites;
        }

        /// <summary>Story flags (below 408) nothing uses, lowest first.</summary>
        public static List<int> Free(IEnumerable<Site> sites, ISet<int>? alsoTaken = null)
        {
            var used = sites.Select(s => s.Flag).ToHashSet();
            if (alsoTaken != null) used.UnionWith(alsoTaken);
            return [.. Enumerable.Range(0, Count).Where(f => !used.Contains(f)).OrderBy(f => f < FirstFree ? 1 : 0).ThenBy(f => f)];
        }

        // ---- names --------------------------------------------------------------------------------------------------------------
        private static readonly byte[] Magic = "DBZKFLN1"u8.ToArray();
        private const int NameSize = 32, Capacity = 1024, Header = 16;

        private static int FindBlock(ROM rom)
        {
            byte[] b = rom.RawBytes;
            for (int p = 0x700000; p + Header <= b.Length; p += 4)
                if (b[p] == Magic[0] && b.AsSpan(p, 8).SequenceEqual(Magic)) return p;
            return -1;
        }

        public static string[] ReadNames(ROM rom)
        {
            var names = new string[Capacity];
            int at = FindBlock(rom);
            for (int i = 0; i < Capacity; i++)
            {
                if (at < 0) { names[i] = ""; continue; }
                var raw = rom.ReadBytesAt(at + Header + i * NameSize, NameSize);
                int len = Array.IndexOf(raw, (byte)0); if (len < 0) len = NameSize;
                names[i] = Encoding.Latin1.GetString(raw, 0, len);
            }
            return names;
        }

        public static void WriteName(ROM rom, int flag, string name)
        {
            if (flag is < 0 or >= Capacity) return;
            int at = FindBlock(rom);
            if (at < 0)
            {
                var block = new byte[Header + Capacity * NameSize];
                Magic.CopyTo(block, 0);
                BitConverter.GetBytes(Capacity).CopyTo(block, 8);
                BitConverter.GetBytes(Capacity).CopyTo(block, 12);
                at = rom.AllocateFreeSpace(block.Length);
                rom.WriteBytesAt(at, block);
            }
            var bytes = new byte[NameSize];
            var text = Encoding.Latin1.GetBytes(name.Trim());
            Array.Copy(text, bytes, Math.Min(text.Length, NameSize - 1));
            rom.WriteBytesAt(at + Header + flag * NameSize, bytes);
        }
    }
}
