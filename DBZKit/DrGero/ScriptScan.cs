using DrGero.IO;

namespace DrGero.Quests
{
    /// <summary>
    /// Finds the game's event scripts and reads simple facts out of them. Every script is reachable from the map table: trigger
    /// dialogue tables and plain trigger scripts, item / object dialogue, NPC conversations and enemies whose defeat action runs a
    /// dialogue table (the same places Legacy lists). Moved here from Legacy's OpcodeUsage so DBZKit can use it too.
    /// </summary>
    public static class ScriptScan
    {
        private const uint RomBase = 0x08000000;
        private const uint DialogHandlerA = 0x0800D7E1, ScriptTriggerHandler = 0x0800C2C3;
        private const uint NpcSpriteHandler = 0x0800B711, EnemyHandler = 0x0800E77F, EnemyRunDialogFunc = 0x080106B3;

        /// <summary>Every mode-0 (script) dialog entry reachable from the map table, as (label, address of the bytecode).</summary>
        public static List<(string Label, uint Addr)> EnumerateScripts(byte[] rom)
        {
            var scripts = new List<(string, uint)>();
            bool Ok(uint a) => a >= RomBase && a + 4 <= RomBase + rom.Length;
            uint U32(uint a) => BitConverter.ToUInt32(rom, (int)(a - RomBase));
            byte U8(uint a) => rom[a - RomBase];

            void Walk(uint arr, string label)
            {
                if (!Ok(arr)) return;
                uint first = U32(arr);
                if (first == 0 || !Ok(first) || U8(first + 2) > 5) return;
                // Same extent rule as Legacy.WalkDialogArray: the table runs at least to the highest Index seen, and the first non-pointer
                // slot past that ends it. A script entry can also send the conversation to a slot past a 0 end marker (DialogBranches),
                // so the walk goes on through 0 slots up to the highest slot that is reachable.
                int extent = 0;
                bool pastEnd = false;
                int reach = DialogBranches.ReachableSlotCount(rom, (int)(arr - RomBase));
                for (int n = 1; Ok(arr + (uint)(n * 4) - 4); n++)
                {
                    uint p = U32(arr + (uint)((n - 1) * 4));
                    if (p == 0) { if (n >= reach) break; continue; }
                    if (!Ok(p)) { if (n - 1 > extent && n - 1 >= reach) pastEnd = true; continue; }
                    if (pastEnd) continue;
                    extent = Math.Max(extent, BitConverter.ToUInt16(rom, (int)(p - RomBase)));
                    if (U8(p + 2) == 0) scripts.Add(($"{label} - Dialog #{n}", p + 3));
                }
            }

            uint table = 0x08409368;
            int count = 0x147;
            try
            {
                var view = ROM.FromBytes(rom);
                if (Engine.RosterTables.IsSupportedRom(view))
                {
                    table = RomBase | (uint)Engine.MapTable.Address(view);
                    count = Engine.MapTable.Count(view);
                }
            }
            catch (InvalidOperationException) { }

            for (int i = 0; i < count; i++)
            {
                uint e = table + (uint)(i * 0x38);
                if (!Ok(e + 0x38)) break;
                string L = $"Zone {U8(e)} Area {U8(e + 1)}";
                byte tc = U8(e + 3), sc = U8(e + 4), ic = U8(e + 5), oc = U8(e + 6);
                uint tp = U32(e + 0x10), sp = U32(e + 0x14), ip = U32(e + 0x18), op = U32(e + 0x1C);
                if (tc != 0 && Ok(tp))
                    for (int t = 0; t < tc; t++)
                    {
                        uint x = U32(tp + (uint)(t * 8 + 4));
                        if (!Ok(x + 0x14)) continue;
                        // Trigger kinds: 0x0800D7E1 = dialog table, 0x0800C2C3 = one plain script.
                        if (U32(x) == DialogHandlerA) Walk(U32(x + 16), $"{L} Trigger[{t}]");
                        else if (U32(x) == ScriptTriggerHandler && Ok(U32(x + 16))) scripts.Add(($"{L} Trigger[{t}] - Script", U32(x + 16)));
                    }
                if (ic != 0 && Ok(ip))
                    for (int t = 0; t < ic; t++)
                    {
                        uint x = U32(ip + (uint)(t * 4));
                        if (Ok(x + 0x10)) Walk(U32(x + 0xC), $"{L} Item {t}");
                    }
                if (oc != 0 && Ok(op))
                    for (int t = 0; t < oc; t++)
                    {
                        uint x = U32(op + (uint)(t * 4));
                        if (Ok(x + 0x18)) Walk(U32(x + 0x14), $"{L} Object {t}");
                    }
                if (sc != 0 && Ok(sp))
                    for (int k = 0; k < sc; k++)
                    {
                        uint r = U32(sp + (uint)(k * 4));
                        if (!Ok(r + 0x1C)) continue;
                        uint h = U32(r);
                        if (h == NpcSpriteHandler) Walk(U32(r + 0xC), $"{L} NPC {k}");
                        else if (h == EnemyHandler)
                        {
                            uint ao = U32(r + 0x14);
                            if (Ok(ao + 8) && U32(ao) == EnemyRunDialogFunc) Walk(U32(ao + 4), $"{L} Enemy {k}");
                        }
                    }
            }
            return scripts;
        }

        /// <summary>
        /// Every action call in one script: (call address, opcode index, the literal values pushed since the previous call, oldest first).
        /// Arguments are pushed right before their call, so a call's arguments are the last N of those (N = its arity); a value computed at
        /// run time shows as null. Needs no opcode table. Bytecode encoding as ZenkaiDisassembler.
        /// </summary>
        public static List<(uint Addr, int Index, long?[] Pushed)> Calls(byte[] rom, uint addr)
        {
            var result = new List<(uint, int, long?[])>();
            var pushed = new List<long?>();
            int pos = (int)(addr - RomBase);
            if (pos < 0 || pos >= rom.Length) return result;
            int limit = Math.Min(rom.Length, pos + 0x800);

            // Varint: 7-bit groups, MOST significant first; the low bit is the sign (odd = negative).
            long Varint(ref int p)
            {
                long v = 0;
                while (p < limit) { byte b = rom[p++]; v = (v << 7) | (uint)(b & 0x7F); if ((b & 0x80) == 0) break; }
                return (v & 1) != 0 ? -(v >> 1) : (v >> 1);
            }

            while (pos < limit)
            {
                int start = pos;
                byte op = rom[pos++];
                if (op == 0x00) pushed.Add(rom[pos++]);
                else if (op == 0x01) pushed.Add(Varint(ref pos));
                else if (op == 0x02) { result.Add((RomBase + (uint)start, rom[pos++], [.. pushed])); pushed.Clear(); }
                else if (op == 0x03) pos++;
                else if (op is >= 0x04 and <= 0x10) pushed.Add(null); // arithmetic / compare: a computed value
                else if (op == 0x11) break;
                else if (op is 0x12 or 0x1C) pos++;
                else if (op == 0x13) pos++;
                else if (op is 0x14 or 0x1B) { }
                else if (op is >= 0x15 and <= 0x1A) pos++;
                else if (op == 0x1D) { int c = rom[pos++]; for (int i = 0; i < c && pos < limit; i++) pushed.Add(Varint(ref pos)); }
                else break; // not script bytecode
            }
            return result;
        }

        /// <summary>The script action that makes a party slot take another form (BytecodeVM_SetCharacterTransformation(slot, spriteId)).</summary>
        public const int SetCharacterTransformation = 73;

        /// <summary>Every (party slot, sprite id, where) a script puts a party slot into, with literal arguments.</summary>
        public static List<(int Slot, int Sprite, string Where)> FormAssignments(ROM rom) => FormAssignments(rom.RawBytes);

        /// <summary>Every (party slot, sprite id, where) a script puts a party slot into, with literal arguments.</summary>
        public static List<(int Slot, int Sprite, string Where)> FormAssignments(byte[] rom)
        {
            var found = new List<(int, int, string)>();
            foreach (var (label, addr) in EnumerateScripts(rom))
                foreach (var (_, index, pushed) in Calls(rom, addr))
                    if (index == SetCharacterTransformation && pushed.Length >= 2 && pushed[^2] is long slot && pushed[^1] is long sprite)
                        found.Add(((int)slot, (int)sprite, label));
            return found;
        }
    }
}
