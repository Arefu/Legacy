using DrGero.IO;

namespace DrGero.Engine
{
    /// <summary>
    /// How the party levels up (HIGH certainty, read from the ROM and CharStats.s):
    ///  * EXP table: 50 x u32 total EXP to reach level L (table[L-1]), 0x081D9834, reached through ONE literal at 0x42EC. Level is never
    ///    stored: CharStats_GetLevel works it out from the slot's EXP. table[0] must be 0 and values must rise. Max level 50 is hard-coded.
    ///  * STR/POW/END (+0x0A/+0x0C/+0x0E, 8.8 fixed point) grow per party slot: CharStats_ApplyGrowth adds a random amount between min and
    ///    max per level (one draw for the whole range); {u16 min, u16 max} x 3 stats x 6 slots at default-stats table + 0xA8 (0x1D95F0).
    ///    Capped at movs r1,#imm (0x3C92) &lt;&lt; 10 = 100.0 stock.
    ///  * Max HP (shared by all slots): maxHP += maxHP * (0xE14 + rand(0x51F)) >> 16 per level = +5.5% to +7.5%, literals at 0x3EB0 (base)
    ///    and 0x3EAC (range). Max HP is read signed, so keep it at 32767 or less.
    ///  * Max EP (shared): += 2 + rand(3) per level: movs r0,#3 at 0x3D1A (range), adds r0,#2 at 0x3D22 (base).
    /// </summary>
    public static class LevelUps
    {
        public const int MaxLevel = 50, ExpLiteral = 0x42EC, GrowthOffset = 0xA8;
        public const int HpRangeLiteral = 0x3EAC, HpBaseLiteral = 0x3EB0, EpRangeImm = 0x3D1A, EpBaseImm = 0x3D22, StatCapImm = 0x3C92;
        public static readonly string[] StatNames = ["STR", "POW", "END"];

        private static int U32(ROM rom, int a) => BitConverter.ToInt32(rom.ReadBytesAt(a, 4));
        private static int U16(ROM rom, int a) => BitConverter.ToUInt16(rom.ReadBytesAt(a, 2));

        /// <summary>True when the code bytes this edits are the ones expected (US ROM).</summary>
        public static bool IsSupported(ROM rom) =>
            rom.Length > 0x1D9900 && rom.ReadBytesAt(EpRangeImm + 1, 1)[0] == 0x20 && rom.ReadBytesAt(EpBaseImm + 1, 1)[0] == 0x30
            && rom.ReadBytesAt(StatCapImm + 1, 1)[0] == 0x21 && (U32(rom, ExpLiteral) & 0xFF000000) == 0x08000000;

        public static int ExpTableAddress(ROM rom) => U32(rom, ExpLiteral) & 0x01FFFFFF;

        public static int[] ReadExp(ROM rom)
        {
            int t = ExpTableAddress(rom);
            return [.. Enumerable.Range(0, MaxLevel).Select(i => U32(rom, t + i * 4))];
        }

        /// <summary>Why a table can't be used, or null.</summary>
        public static string? CheckExp(IReadOnlyList<int> exp)
        {
            if (exp.Count != MaxLevel) return $"Needs {MaxLevel} levels.";
            if (exp[0] != 0) return "Level 1 must need 0 EXP.";
            for (int i = 1; i < exp.Count; i++) if (exp[i] <= exp[i - 1]) return $"Level {i + 1} must need more EXP than level {i}.";
            return null;
        }

        public static void WriteExp(ROM rom, IReadOnlyList<int> exp)
        {
            if (CheckExp(exp) is { } why) throw new InvalidOperationException(why);
            int t = ExpTableAddress(rom);
            for (int i = 0; i < MaxLevel; i++) rom.PatchInt32(t + i * 4, exp[i]);
        }

        public static int GrowthAddress(ROM rom, int slot) => RosterTables.DefaultStatsAddress(rom) + GrowthOffset + slot * 12;

        /// <summary>Per stat (STR, POW, END): min and max gained per level, in 1/256 points.</summary>
        public static (int Min, int Max)[] ReadGrowth(ROM rom, int slot)
        {
            int a = GrowthAddress(rom, slot);
            return [.. Enumerable.Range(0, 3).Select(s => (U16(rom, a + s * 4), U16(rom, a + s * 4 + 2)))];
        }

        public static void WriteGrowth(ROM rom, int slot, IReadOnlyList<(int Min, int Max)> g)
        {
            int a = GrowthAddress(rom, slot);
            for (int s = 0; s < 3; s++)
            {
                int min = Math.Clamp(g[s].Min, 0, 65535), max = Math.Clamp(g[s].Max, min, 65535);
                rom.WriteBytesAt(a + s * 4, BitConverter.GetBytes((ushort)min));
                rom.WriteBytesAt(a + s * 4 + 2, BitConverter.GetBytes((ushort)max));
            }
        }

        /// <summary>Max HP growth per level, as percentages (min, max).</summary>
        public static (double Min, double Max) ReadHp(ROM rom)
        {
            int b = U32(rom, HpBaseLiteral), r = U32(rom, HpRangeLiteral);
            return (b * 100.0 / 65536, (b + r - 1) * 100.0 / 65536);
        }

        public static void WriteHp(ROM rom, double minPercent, double maxPercent)
        {
            int b = (int)Math.Round(Math.Clamp(minPercent, 0, 100) * 65536 / 100);
            int top = (int)Math.Round(Math.Clamp(maxPercent, minPercent, 100) * 65536 / 100);
            rom.PatchInt32(HpBaseLiteral, b);
            rom.PatchInt32(HpRangeLiteral, Math.Max(1, top - b + 1));
        }

        /// <summary>Max EP gained per level (min, max).</summary>
        public static (int Min, int Max) ReadEp(ROM rom)
        {
            int r = rom.ReadBytesAt(EpRangeImm, 1)[0], b = rom.ReadBytesAt(EpBaseImm, 1)[0];
            return (b, b + Math.Max(1, r) - 1);
        }

        public static void WriteEp(ROM rom, int min, int max)
        {
            min = Math.Clamp(min, 0, 255); max = Math.Clamp(max, min, min + 254);
            rom.WriteBytesAt(EpBaseImm, [(byte)min]);
            rom.WriteBytesAt(EpRangeImm, [(byte)Math.Min(255, max - min + 1)]);
        }

        /// <summary>Highest STR/POW/END (whole points): imm &lt;&lt; 10 in 1/256 points = imm * 4.</summary>
        public static int ReadStatCap(ROM rom) => rom.ReadBytesAt(StatCapImm, 1)[0] * 4;

        public static void WriteStatCap(ROM rom, int points) => rom.WriteBytesAt(StatCapImm, [(byte)Math.Clamp((points + 3) / 4, 1, 255)]);

        /// <summary>Average stats at each level 1..50 for a slot starting from its new-game stats (for a preview). Stats in whole points.</summary>
        public static List<(int Level, int Exp, double Hp, double Ep, double[] Stats)> Preview(ROM rom, int slot)
        {
            var start = RosterTables.ReadDefaultParty(rom)[slot];
            var exp = ReadExp(rom);
            var g = ReadGrowth(rom, slot);
            var (hpMin, hpMax) = ReadHp(rom);
            var (epMin, epMax) = ReadEp(rom);
            double cap = ReadStatCap(rom);
            double hp = start.MaxHp, ep = start.MaxEp;
            double[] st = [start.Str / 256.0, start.Pow / 256.0, start.End / 256.0];
            int level0 = Enumerable.Range(0, MaxLevel).Last(i => exp[i] <= start.Exp) + 1;
            var rows = new List<(int, int, double, double, double[])>();
            for (int level = 1; level <= MaxLevel; level++)
            {
                if (level > level0)
                {
                    hp = Math.Min(32767, hp + Math.Floor(hp * (hpMin + hpMax) / 200));
                    ep += (epMin + epMax) / 2.0;
                    for (int s = 0; s < 3; s++) st[s] = Math.Min(cap, st[s] + (g[s].Min + g[s].Max) / 512.0);
                }
                rows.Add((level, exp[level - 1], hp, ep, [.. st]));
            }
            return rows;
        }
    }
}
