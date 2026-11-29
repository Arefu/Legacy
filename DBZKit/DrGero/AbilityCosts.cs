using DrGero.IO;
using DrGero.Types;

namespace DrGero.Engine
{
    /// <summary>
    /// An ability's two EP numbers, both baked into its code as immediates:
    ///   Needs: IsReady's "currentEp >= N" (stock 28-byte routine: movs r3,#4; ldrsh r1,[r1,r3]; movs r0,#1; cmp r1,#N at +20; bge).
    ///   Uses:  OnUse's "currentEp -= N" (ldrh rX,[r0,#4]; ... sub rX,#N; strh rX,[r0,#4] -- the stock routine, our animation clones,
    ///          and the custom Hercules (6) / Energy Punch (7) code all have it within their first 16 bytes).
    /// They differ on purpose in the stock game: Big Bang needs 20 and takes 10, Kamehameha needs 12 and takes 2 (HIGH: read from the ROM).
    /// DBZKit's generated transformation abilities keep the cost as a literal word (TransformationAbility: IsReady +24, OnUse +44).
    /// Stock costs are 8-bit immediates, so 0-255. Code shared by several abilities is copied first so only the edited one changes.
    /// </summary>
    public static class AbilityCosts
    {
        private static int Off(uint p) => (int)(p & 0x00FFFFFF) & ~1;
        private static bool InRom(ROM rom, uint p, int n) => p is >= 0x08000000 and < 0x0A000000 && Off(p) + n <= rom.Length;

        private static readonly byte[] StockReadyHead = [0x80, 0x68, 0xC0, 0x68, 0x00, 0x28, 0x00, 0xD1, 0x70, 0x47, 0x04, 0x23, 0xC9, 0x5E, 0x01, 0x20];
        private static readonly byte[] GenReadyHead = [0x04, 0x23, 0xC1, 0x5E, 0x04, 0x4A, 0x91, 0x42];
        private static readonly byte[] GenUseHead = [0x10, 0xB5, 0x83, 0xB0, 0x09, 0x4A, 0x83, 0x88, 0x9B, 0x1A];

        private static bool StockReady(byte[] f) =>
            f.Length >= 28 && f[0] == 0x01 && f[1] == 0x1C && f[3] == 0x48 && f.AsSpan(4, 16).SequenceEqual(StockReadyHead) && f[21] == 0x29
            && f[22] == 0xF9 && f[23] == 0xDA && f[24] == 0x00 && f[25] == 0x20 && f[26] == 0x70 && f[27] == 0x47;

        /// <summary>Where the "needs" number lives: (file offset, size 1 or 4), or null.</summary>
        private static (int At, int Size)? NeedsAt(ROM rom, uint isReady)
        {
            if (!InRom(rom, isReady, 28)) return null;
            var f = rom.ReadBytesAt(Off(isReady), 28);
            if (StockReady(f)) return (Off(isReady) + 20, 1);
            if (f.AsSpan(0, 8).SequenceEqual(GenReadyHead)) return (Off(isReady) + 24, 4);
            return null;
        }

        /// <summary>Where the "uses" number lives: (file offset, size 1 or 4), or null.</summary>
        private static (int At, int Size)? UsesAt(ROM rom, uint onUse)
        {
            if (!InRom(rom, onUse, 48)) return null;
            int o = Off(onUse);
            var f = rom.ReadBytesAt(o, 48);
            if (f.AsSpan(0, 10).SequenceEqual(GenUseHead)) return (o + 44, 4);
            // sub rX,#N (0x38+X, N) with ldrh rX,[r0,#4] (0x80+X, 0x88) up to 8 bytes before and strh rX,[r0,#4] (0x80+X, 0x80) right after.
            for (int i = 2; i + 3 < 18; i += 2)
            {
                int hi = f[i + 1];
                if (hi is < 0x38 or > 0x3F) continue;
                int rd = hi - 0x38;
                if (f[i + 2] != 0x80 + rd || f[i + 3] != 0x80) continue;
                for (int j = Math.Max(0, i - 8); j < i; j += 2)
                    if (f[j] == 0x80 + rd && f[j + 1] == 0x88) return (o + i, 1);
            }
            return null;
        }

        private static int Read(ROM rom, (int At, int Size) p) => p.Size == 1 ? rom.ReadBytesAt(p.At, 1)[0] : BitConverter.ToInt32(rom.ReadBytesAt(p.At, 4));

        /// <summary>EP the player must have before the ability can be used, or null when its code isn't a known shape.</summary>
        public static int? Needs(ROM rom, AbilityEntry a) => NeedsAt(rom, a.IsReady) is { } p ? Read(rom, p) : null;

        /// <summary>EP the ability takes when used, or null when its code isn't a known shape.</summary>
        public static int? Uses(ROM rom, AbilityEntry a) => UsesAt(rom, a.OnUse) is { } p ? Read(rom, p) : null;

        /// <summary>Largest value the ability's code can hold for each number (255 for the stock 8-bit immediates).</summary>
        public static (int Needs, int Uses) Limits(ROM rom, AbilityEntry a) =>
            (NeedsAt(rom, a.IsReady) is { Size: 4 } ? 65535 : 255, UsesAt(rom, a.OnUse) is { Size: 4 } ? 65535 : 255);

        /// <summary>
        /// Sets the ability's EP numbers (null = leave). Copies IsReady / OnUse first when another ability uses the same code, and returns the
        /// entry with its (possibly new) pointers; the caller writes it with RosterTables.WriteAbility.
        /// </summary>
        /// <param name="a">The entry as it is about to be written (its pointers may differ from <paramref name="all"/>[index]).</param>
        public static AbilityEntry Set(ROM rom, IReadOnlyList<AbilityEntry> all, int index, AbilityEntry a, int? needs, int? uses)
        {
            var e = new AbilityEntry { ReadyIcon = a.ReadyIcon, CoolingIcon = a.CoolingIcon, IsReady = a.IsReady, OnUse = a.OnUse };
            bool Shared(Func<AbilityEntry, uint> f) => all.Where((x, i) => i != index && f(x) == f(a)).Any();

            if (needs is int n && Needs(rom, a) != n)
            {
                if (NeedsAt(rom, a.IsReady) is not { } p) throw new InvalidOperationException("This ability checks its EP in its own code, so it can't be changed here.");
                if (p.Size == 1 && n is < 0 or > 255) throw new InvalidOperationException("EP needed must be 0-255 for this ability.");
                if (Shared(x => x.IsReady)) { e.IsReady = CopyStockReady(rom, a.IsReady); p = NeedsAt(rom, e.IsReady)!.Value; }
                Write(rom, p, n);
            }
            if (uses is int u && Uses(rom, a) != u)
            {
                if (UsesAt(rom, a.OnUse) is not { } p) throw new InvalidOperationException("This ability spends its EP in its own code, so it can't be changed here.");
                if (p.Size == 1 && u is < 0 or > 255) throw new InvalidOperationException("EP used must be 0-255 for this ability.");
                if (Shared(x => x.OnUse))
                {
                    if (AbilityAnimations.Get(rom, a) is not int anim)
                        throw new InvalidOperationException("Another ability shares this one's custom code, so its EP can't be changed on its own.");
                    e.OnUse = AbilityAnimations.CloneWithAnimation(rom, a, anim); // same routine, its own copy
                    p = UsesAt(rom, e.OnUse)!.Value;
                }
                Write(rom, p, u);
            }
            return e;
        }

        private static void Write(ROM rom, (int At, int Size) p, int v)
        {
            if (p.Size == 1) rom.WriteBytesAt(p.At, [(byte)v]);
            else rom.WriteBytesAt(p.At, BitConverter.GetBytes(v));
        }

        // The stock IsReady loads one global through a PC-relative literal; the copy is the same 28 bytes with that literal right after it.
        private static uint CopyStockReady(ROM rom, uint isReady)
        {
            int src = Off(isReady);
            var f = rom.ReadBytesAt(src, 28);
            if (!StockReady(f)) throw new InvalidOperationException("This ability's EP check is shared and isn't the stock routine, so it can't be split.");
            int literal = ((src + 2 + 4) & ~3) + f[2] * 4;
            var copy = new byte[32];
            f.CopyTo(copy, 0);
            copy[2] = 6; // ldr r0,[pc,#24]: from +2 (pc = +4 once 4-aligned) to +28
            rom.ReadBytesAt(literal, 4).CopyTo(copy, 28);
            int dst = rom.AllocateFreeSpace(copy.Length);
            rom.WriteBytesAt(dst, copy);
            return 0x08000000u | (uint)dst | 1;
        }
    }
}
