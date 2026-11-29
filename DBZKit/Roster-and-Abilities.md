# Roster, sprites and abilities (US ROM, ALFE)

Read from IDA (2026-09-20). Certainty: **HIGH** = decompile and ROM data agree, **MEDIUM** = decompile only,
**LOW** = inferred. File offset = ROM address - 0x08000000.

## 1. The three tables that define a character

| Table | ROM address | File offset | Layout |
|---|---|---|---|
| `CharacterDefaultStats_Table` | 0x081D9548 | 0x1D9548 | 6 x `CharacterEntry` (28 bytes): the party at New Game |
| `Character_DisplayData` | 0x081D967C | 0x1D967C | **22** x `CharacterDisplayData` (20 bytes): every playable *form* |
| `g_AbilityTable` | 0x081D9900 | 0x1D9900 | **14** x `AbilityDef` (16 bytes) |

The display table ends exactly where the EXP table begins (0x1D9834) and the ability table is followed by
unrelated data at 0x1D99E0, so **neither can grow in place** -- both must be relocated. (HIGH)

### `CharacterEntry` (one party slot, also what is saved)
```
+0x00 currentHp u16   +0x02 maxHp u16   +0x04 currentEp u16   +0x06 maxEp u16
+0x08 displayDataIndex u8   -> row in Character_DisplayData (which character/form this slot IS right now)
+0x09 abilityIndex u8       -> which of the 4 abilities is selected
+0x0A str u16  +0x0C pow u16  +0x0E end u16   (growth is scaled: 256 = 1.0; capped at 25600)
+0x10 currentEXP u32   +0x14 flags u32 (bit0 = in party, bit1 = ?, ... see the SetCharacterFlag opcodes)
+0x18 abilityList[4] u8     -> four indices into g_AbilityTable
```

### `CharacterDisplayData` (one row = one character *form*, e.g. base and Super Saiyan are separate rows)
```
+0x00 flags  (bit0 = "is a transformed form", bit1 = ?)   +0x01 spriteId  (g_CharacterSpriteIndex id)
+0x02 portraitIndex (Portrait_Table)   +0x03 unk3 (per-character family id, 8..25; meaning LOW)
+0x04 transformedDataIndex  +0x05 detransformedDataIndex   (row links: SSJ <-> base)
+0x06 minFrames +0x07 maxFrames   +0x08 transformedDataIndex2   (transform timing; MEDIUM)
+0x0A u16 unk  +0x0C u32 unk   +0x10 ppVTable (RAM pointer 0x030021E0..0x030021F0 -- picks the
                                               flight/ground behaviour variant, copy from a similar row)
```

## 2. Who is in the default party (HIGH for the data, names inferred from their abilities)

| slot | displayIdx -> sprite | stats (hp/str/pow/end) | abilityList | looks like |
|---|---|---|---|---|
| 0 | 3 -> 57 | 85 / 3 / 5 / 3 | Masenkoball, Kamehameha, Transformation, KiBlast | Gohan |
| 1 | 6 -> 103 | 95 / 4 / 4 / 5 | SpecialBeamCannon, ScatterShot, Transformation, KiBlast | Piccolo |
| 2 | 8 -> 137 | 105 / 6 / 4 / 6 | BigBang, EnergyPunch, Transformation, KiBlast | Vegeta |
| 3 | 18 -> 135 | 110 / 6 / 3 / 4 | BurningAttack, SwordBlast, Transformation, KiBlast | Trunks |
| 4 | 19 -> 60 | 100 / 5 / 7 / 6 | Kamehameha, SpiritBomb, Transformation, KiBlast | Goku |
| 5 | 21 -> 72 | 50 / 8 / 1 / 6 | Hercules x4 | Mr. Satan |

(stats shown /256.) `Character_ResetCharacter_Impl` copies this whole table over the party on a new game.

## 3. Abilities

`AbilityDef = { readyIcon*, coolingIcon*, isReady fn, onUse fn }` -- the first two are 0x200-byte icon
resources for the HUD (`HUD_UpdateAbilityPanel`), the last two are **compiled Thumb functions**.
`Player_UseAbility` runs `abilityList[abilityIndex]`: if `isReady` returns true it calls `onUse`, else it
plays the "can't" sound. Table contents (index -> ability), all HIGH:

`0 BigBang  1 Burning  2 KiBlast  3 Kamehameha  4 Masenkoball  5 (none)  6 Hercules  7 EnergyPunch
 8 ScatterShot  9 SpecialBeamCannon  10 SpiritBomb  11 Transformation  12 Transformation(B)  13 SwordBlast`

Every function is named in the IDB (`*_IsReady`, `*_OnUse`).

**What that means for editing**
- *Reassigning existing abilities* is pure data: change a slot's `abilityList` bytes (index 0-13). Do it
  in the default table for new games. **Existing saves keep their own copy**, so they need a new game (or a
  script that rewrites the slot).
- *A new combination* (e.g. new icon + existing attack code) is also pure data: add an `AbilityDef` to a
  relocated table (only **2** code words point at the table: file offsets 0x8024 and 0x8E8C).
- *A genuinely new attack* needs new Thumb code (an `onUse` that spawns the projectile). Not data.

## 4. How a slot's identity works at runtime (HIGH)

`BytecodeVM_SetCharacterTransformation(slot, spriteId)` calls `CharacterData_FindBySprite`, which scans
`Character_DisplayData` for the row whose `spriteId` matches and stores that row in
`characters[slot].displayDataIndex`, then refreshes the player sprite. So **a script can already make any
slot become any display row** -- the SSJ mechanic is just this. Sprite, portrait and form links follow the
row; **stats and abilities stay with the slot**.

`Character_GetSpriteId(1..6)` = the sprite of party slot 1..6 and `>= 7` = an NPC sprite, and
`Character_GetPortraitResource(2..7)` = portrait of slot 0..5, `> 7` = `Portrait_Table[id]`. So the
number 6 is baked into the sprite-id and portrait-id spaces as well as the data.

## 5. Why the *party* can't simply grow (HIGH on the constraint, not exhaustively counted)

`PartyState` is 356 bytes (0x164) at IWRAM 0x03000E90, copied to/from each of 3 SRAM save slots, and
ends at 0x03000FF4 where other globals begin. The 6 `CharacterEntry` records sit at +0x0C, followed by
story flags (+0xB4), visited-area bits (+0xE7) and the inventory (+0x12B) -- all addressed by absolute
offset from many functions. Loops hard-code 6 (`Character_GetActiveCount`, `PartyState_ResetTransformedSlots`,
the debug loader, the character-select UI). Widening it means relocating the struct, changing the save
format and touching every one of those. **Not recommended.**

## 6. Recommended way to a much larger roster: keep 6 active slots, widen the *pool*

1. **Add display rows** (new characters/forms). Relocate `Character_DisplayData` to free space and patch:
   - the **18** literal words containing 0x081D967C -- file offsets
     `1954 1B3C 3B30 414C 42F0 854C 886C 8B04 A77C AA04 B050 C804 10F18 112BC 13574 14FF4 26458 26474`;
   - the row limit `CMP R2,#0x16` in `CharacterData_FindBySprite` at file offset **0x42D6** (byte 0x16 -> new count;
     Thumb `CMP #imm8`, so up to 255 rows).
   Each new row needs a `spriteId` that exists in `g_CharacterSpriteIndex`, a `portraitIndex` in
   `Portrait_Table` (0x083EC9D4), and a `ppVTable` copied from a row of the same kind.
2. **Swap who occupies a slot** with the existing opcode (section 4). No engine change.
3. **Abilities per character** are the one gap: they belong to the slot, so a swapped-in character inherits
   the slot's four abilities. Options, easiest first:
   a. accept it and choose slot abilities that suit the characters that will use the slot;
   b. rewrite the slot's `abilityList` when swapping (needs a small new opcode = new code);
   c. (DONE 2026-11-29, DrGero/CharacterAbilities.cs: row +0x09 = ability set id, hook in CharacterData_FindBySprite. NOTE `unk_C`
      is NOT spare: the transform animation reads it as a u32 multiplier; +0x03 is the stat-card portrait; only +0x09..+0x0B are unused.)
      Original idea: move the ability list into the display row and
      patch `Player_UseAbility` and `HUD_UpdateAbilityPanel` to read it from the row -- about two small
      Thumb edits, but they need testing.
4. **Default party**: edit `CharacterDefaultStats_Table` (0x1D9548). Its single code reference is at 0x3EA0.

## 7. Not verified / next steps
- `unk3`, `unk_A`, `unk_C` and flag bit1 of a display row; what `Portrait_Table` ends at.
- The character-select UI layout (`UI_CharacterSelect_*`) -- assumed 6.
- Nothing here was run in an emulator. The cheapest safe first experiment: edit the ability bytes of the
  default table (section 3) and start a new game.

## 8. Tooling
DBZKit's Gameplay pages (Party, Abilities, Characters & forms) implement sections 3, 4 and 6 (steps 1 and 4): edit the
default party and abilities, add display rows (relocation + the 18 literals + the row limit are handled), add, rename
and delete abilities, all on DBZKit's working ROM copy. Deleting is only offered for added abilities (14+): later ones
move down and the default party's ability lists are remapped (a save made earlier keeps the old numbers). Verified headlessly against the real ROM: table round trips, relocation, and reads after
relocation. The swap-in-game mechanic (section 4) needs no tool -- it is the existing script opcode.

## How animations pick their frames (worked out 2026-11-29, `DrGero/AnimationCheck.cs`)
1. An animation state's Enter sets `entity+0x4C = spriteRecord + 0x4C + 16*group` (record = `g_CharacterSpriteIndex[sprite]`).
2. Its Update steps the frame number `entity+0x14`; `entity+0x10` is the facing (0 down, 1 up, 2 left, 3 right).
3. Every frame `sub_8007A84` takes `descriptor = *(entity+0x4C + 4*facing) + 12*frame` (each facing points at an ARRAY of 12-byte
   descriptors `{s8 x, s8 y, u8 w, u8 h, u32 attr, ResourceHeader* tiles}`) and `sub_8007772` decompresses its tiles to VRAM.

Colour variants: record header +0x08 is a colour remap table (0 = none). When set, `Entity_UploadFrameTiles` decodes the tiles through it
(`Resource_DecodeWithColourRemap`: every non-zero palette index p becomes table[p]), so several sprites share one set of frames in
different colours. The four snakes are one example: 115 purple (no table), 116 blue, 118 green, 119 red, same frames. 45 sprites have a
table. DBZKit's previews and dumps apply it (`FrameImport.ColourRemap`), and frames imported into a variant are recoloured by the game too.

So an animation needs all four facings of its group to point at arrays with at least as many frames as it steps through, inside the
sprite's own record (past a short record the bytes are the next sprite's). Groups and frame counts, from each state's Enter/Update:
player Ki Blast g5 x3, Scatter Shot g5 x2, Masenko / Big Bang / Burning g5 x1, Kamehameha / Special Beam Cannon g18 x1,
Sword Blast g18 x4, Spirit Bomb g19 x1; enemy ki blast g5 x2, wave shot g6 x4, small shot / bomb throw g8 x4, fire breath g7 x4,
grab g19 x4, punches g6/g7/g8 x4, swoop g6 x4, Ladybug energy g6 x4 (cycles: the decompiler hides the `& 3`).

The starting party is not the whole story: scripts move a slot to other forms with `SetCharacterTransformation(slot, sprite)`
(found with `ScriptScan.FormAssignments`), e.g. Gohan's sprite 57 is replaced by 53 on the first map, and Trunks' 135 by 128/129/132.
So a slot is checked in every form it can be in (start, script-assigned, and their transformation links). Checked on the stock game:
every enemy/attack pair passes; for the party only Gohan's Kamehameha in his starting form (57) and his Saiyan-armour form (55) lack the
pose, and Gohan's ability buttons unlock with story progress (HUD_UpdateAbilityPanel), so he presumably doesn't have it yet there.
DBZKit shows each problem with a "Fix..." link that opens the Sprite editor on that sprite and group (groups the record doesn't have
yet are offered as "empty: add frames"; writing copies the record with room for groups 0-20).
- Default-party edits only apply to a NEW GAME and only reach disk via Save ROM As.
- Animation picker (Gameplay > Abilities, "Animation"): stock OnUse is a 24-byte routine with `movs r1,#ANIM`; picking another animation writes a 24-byte clone to free space (tail-call via `ldr r3,[pc]; bx r3`, because free space is beyond BL's +-4 MB reach) and repoints OnUse. HIGH certainty on the byte patterns (verified on the ROM), untested in an emulator. Only animations 34, 44-51 are offered (their init and block are known); EP cost is left alone (IsReady has its own copy of the cost).
- PNG -> frames (the Sprite editor tab): PNG -> blob {u32 1, u32 size, literal-only JCALG1 stream} + 12-byte descriptor {xoff,yoff,w,h,attr0|attr1<<16,ptr}. Two things the engine REQUIRES (found by crash, 2026-09-20; HIGH, decoder run in an emulator + IDA): (1) the game's JCALG1 decoder (IWRAM 0x3000000) never initialises its literal width, so every stream must start with the 9-bit literal-size op 0 0 1 0000 0 1 or it decodes junk and smashes the stack; (2) a record slot points at an ARRAY of descriptors indexed by frame (sub_800775A: *(rec+0x4C+4*dir) + 12*frameIdx; walk cycles use 0-1, the ki-blast pose 0-2), so writing one descriptor makes frameIdx 1+ read junk. WriteFrameArray writes as many descriptors as the stock array had. 'Write into ROM copy' copies the sprite record to free space and fills the chosen group.

## New transformation abilities (added 2026-09-20)
Gameplay > Abilities > "New transformation..." (`DrGero/TransformationAbility.cs`) adds a NEW ability entry that turns the active
character straight into a chosen display row (e.g. Goku base -> a new SSJ God row) for an EP cost, without touching the stock Transformation.

- Stock Transformation (`isReady` 0x080134F2, `onUse` 0x080134C0/0x0801353C, both identical for abilities 11 and 12) only plays animation 0x25
  (0x24 when the row is already flagged "transformed"); the destination is whatever the row's own links say, so it can't reach a second form.
- The switch itself is `BytecodeVM_SetCharacterTransformation` (0x0800A8EC, script opcode 73): pops (slot, spriteId), `CharacterData_FindBySprite`
  (first row with that sprite id), writes the slot's displayDataIndex, refreshes the entity sprite. (HIGH, read from the ROM.)
- Generated code: `isReady(entry)` = currentEp >= cost && displayDataIndex != targetRow (28 bytes); `onUse(entry, entity)` subtracts the EP, builds
  a fake VM stack {2, activeSlot, spriteId} on the Thumb stack and calls that handler with `mov lr` + `bx` (ARM7 has no BLX register; free space is
  also beyond BL range) (60 bytes). Both are written to free space; the ability table is relocated as usual.
- Verified by running the generated bytes from the real (edited) ROM in an emulator against a stub of the handler: EP 80 -> 50, VM words
  (2, 4, sprite), stack pointer and r4 preserved, isReady true/false for the expected cases. NOT verified: playing it in a real emulator.
- "Make revertible" flags the target row as a transformed form (flag bit0) with `detransformedIndex` = a chosen row, so the stock Transformation
  ability reverts it. The target row needs its OWN sprite id (the game finds a form by sprite id, first match); the ability stores that id, so if
  you change the row's sprite later, add the ability again. Only the Default party tab assigns it (new game); it shares the icons of an existing
  ability until you give it its own.
- A new row's frames come from the Sprite editor (export a sprite's PNGs, recolour, import).

### New forms and new sprite ids (added 2026-09-20)
- "Add transformation ability..." can also **create the form**: with "Create it as a NEW form" it copies the chosen row (e.g. Goku's SSJ row 20) into a
  new display row with a NEW sprite id, flags it as a transformed form that reverts to a chosen row, and adds the ability for it. The new sprite is
  a copy of the source sprite's record, so its frames start identical; export its PNGs in the Sprite editor, recolour, and import them back.
- New sprite ids need room in `g_CharacterSpriteIndex` (file 0x3B4E74, ids 3..156 in use, followed by unrelated data). Its only reference is ONE code
  literal: `Character_GetSpriteId` (0x08009324) loads 0x083B4E90 (= table + 7 words) from file offset 0x959C and indexes it with no bounds check
  (HIGH: no other word in the ROM points near the table). `FrameImport.CloneSprite` relocates the table to free space (256 ids) and patches that
  literal; `FrameImport.IndexAddress(rom)` reads it back, so every DBZKit tool follows a relocated table. Verified by running the game's own
  `Character_GetSpriteId` on the edited ROM in an emulator: ids 7, 61, 156 and the new 157 all resolve to the right records.
- Headless check of the whole chain on the real ROM: clone sprite 61 -> id 157 (272 frames, 0 differing pixels), new row 22 (sprite 157, flag 1,
  reverts to 19), ability 14; importing an edited dump into sprite 157 leaves sprite 61 untouched.

### Sprite records are not a fixed size (found 2026-09-20)
A record is the 0x4C-byte header followed by as many 16-byte groups (Down/Up/Left/Right frame-array pointers) as the sprite has: 21 groups for 140 of the 150
sprites, 22 for 7, 23 for 3 (sprite 61, Goku SSJ, has 22). The record ends at the first non-zero word that is not a frame pointer (its descriptor arrays follow
it). Earlier DBZKit builds copied a fixed 0x1A0 bytes when relocating or cloning a record, which silently dropped the groups beyond 0x1A0 for those 10 sprites,
and the dump / editor stopped at group 19, hiding group 20 (0x18C, "extra frames": 662 more frames across all sprites; possibly the idle / blink frames, not
confirmed). `FrameImport.RecordExtent / RecordLimit / GroupsIn` now size everything from the record itself, and the Sprite editor's group list is exactly the
groups the dump walks for the picked sprite (it opens on the first sprite and the first group).
