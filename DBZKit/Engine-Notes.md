# Engine notes (US ROM, ALFE) -- toward adding maps, scripts and dialogue

Everything here was read from IDA (2026-09-19) and, where it says **verified**, checked against the
ROM's own data. Certainty is marked: **HIGH** (decompile + data agree), **MEDIUM** (decompile only),
**LOW** (inferred). All names below exist in the IDB.

## 1. What spawns things on a map

**Level gates** (CONFIRMED against ALFE data, 2026-11): the 8-byte `npcArray` record
(`x, y, graphicId, style, level, character`) only draws the number (LevelGate_Create /
sub_8010304); nothing compares `level`. The barrier is the MapItem whose +4 equals the gate's
`graphicId` (also the id `EntityList_FindByTypeAndIndex(6, id)` finds); its +0 condition script is
`02 0B 00 cc 0B 00 cc 02 16 00 ll 0E|0D ...` -- `char == cc && StackGetCharLevel(cc) >= ll`
(or `> ll-1` with 0x0D). ALFE maps 28/55 and 217/317 share one script; map 67 has no item and
keeps the check inline in the triggers round the gate. Dragon Radar keeps all of this in step
(`EntityReader.FindLevelGateChecks` / `SyncLevelGateChecks`).

The rest of a gate (CONFIRMED on all 22 US gates, 2026-11-27; code in `DrGero/LevelGates.cs`):

- **The rock** is the layout's `graphicObjects[graphicId]`. `Map_InitTilemap` spawns every
  decoration as an entity with its list index, before the gates and items look them up, so
  decorations can't be removed or reordered without breaking whatever refers to them by index.
- **The barrier item**: 16 bytes, `condition, graphicId, 1, u16 3, handler 0x0800F9A3, hit script`.
  It only spawns when the condition passes (right character, high enough level), and that version
  is the breakable one. Its hit script is `PlayAudio(47); SetCollisionRect(r); RemoveRectFromMask2(r);
  SetStoryFlag(F)`. Ops 71 and 117 make `r` passable (walk grid and shot mask).
- **Staying broken**: the map's entry script (MapEntry +0x30) has, per gate,
  `if (TestStoryFlag(F)) { op30(graphicId); SetCollisionRect(r); RemoveRectFromMask2(r) }`.
  op30 broadcasts message 4 to the rock, which removes it. The shipped gates use flags 272-286.
- **Blocking**: the walk grid (+0x34) is closed under `r` until it breaks. The shot mask (+0x38)
  is already open under 20 of the 22 rocks.
- Four story gates (Z8A48, Z10A1, Z12A15, Z14A1) test a story flag in the condition instead and
  their hit script ends in `ReloadMap`.

Script numbers are big-endian LEB128 with zigzag (`PushVarint` 0x01, `PushMultiVarint` 0x1D).

Dragon Radar treats a gate as the whole set. **Move** shifts the rock, both script rects and the
blocked tiles. **Delete** removes the number and the barrier item, and makes the entry block always
run (the game's own "already broken" state), because the rock itself can't be taken out of the
list. **Place** (Decor tab) builds a new set: a rock copied from a decoration on the layout, the
barrier item, an entry block on the first story flag at or above 500 that no script uses, and a
closed walk grid under the rock. That only works on single-layout maps, because the gate finds its
rock by index and each layout has its own decoration list.

**Decorations from other maps** (`DrGero/Decorations.cs`): a decoration's `+0x14` is a tile index
into its layout's own sprite sheet (`+0x2C`, 8bpp, 2 OAM units per 64-byte tile), and the whole
sheet goes into sprite VRAM (`ObjVram_Alloc(sheet size)`, which returns -1 when it's full). The OBJ
palette is shared by the whole game, so only the tiles have to be copied. A decoration (or gate
rock) from another map appends its frame to this layout's sheet, or reuses it if it's already
there. The sheet is written back as a stored resource and only this layout is repointed. Sheets
are 128-18432 bytes (median 2112); an import is refused past 10240, the largest a regular field
map uses (Z8A48).

**Record +0x17 is "visible"** (`GraphicObject_IsOnScreenAndVisible` 0x80071FA skips a decoration
whose flag is 0). Scripts change it with message 4 (`GraphicObject_HandleMessage` 0x8007298,
argument `index*2 + visible`). Opcode 30 sends `index*2`, so it hides decoration n. Some shipped
decorations start hidden and are shown by their map's scripts (event objects). Copying one of
those as a template gave an invisible decoration, so placed decorations and gate rocks are now
always saved visible. Dragon Radar draws hidden ones faded and has a "Shown when the map loads"
checkbox.

`Map_LoadInternal` (0x800C390) runs, in order: LevelGates (`npcArray`), items, objects, triggers,
music, then **`mapScripts[]`** -- each record's first word is a handler called after its
`flags` condition passes. Handlers seen in the ROM:

| Handler | Function | Records | Result |
|---|---|---|---|
| 0x0800B711 | `MapScript_CreateNpcSprite` | 245 | **talkable, solid town NPC** |
| 0x0800D6DF | `MapScript_CreateCharacter` | 197 | script-driven actor: not solid, not talkable |
| 0x0800E77F | `MapScript_CreateEnemy` | 666 | enemy / Scouter target |

Records (all HIGH, verified on the whole ROM):

```
NPC sprite  (0xB711)   +0 handler  +4 flags  +8 x,y(int16)  +0xC dialogSeq*  +0x10 spriteId
                       +0x14 behavior count  +0x18 behavior ptr[count]      (size 0x18+4n)
Actor       (0xD6DF)   +0 handler  +4 flags  +8 x,y          +0xC spriteId
                       +0x10 behavior count  +0x14 ptr[count]  (its one inline behavior sits at +0x18)
Enemy       (0xE77F)   +0 handler  +4 flags  +8 statIndex  +0xC x,y  +0x10 spriteId
                       +0x14 actionObj*{func,payload}  +0x18 count  +0x1C ptr[count]
```

- `spriteId` goes through `Character_GetSpriteId`: 0 = the player, 1-6 = party slots (dynamic),
  >= 7 = `g_CharacterSpriteIndex[id]` (frames, hit boxes).
- **Talking:** the NPC-sprite vtable (`NpcSprite_vtable` 0x80255CC) has
  `MapEntity_HandleCollisionInteract` in its OnCollision slot, so collision type 3 opens the dialog
  sequence at record+0xC (0 = not talkable). 242 of 245 records have one. The old "no character
  can talk, only trigger zones can" conclusion came from checking the wrong vtable (0x802560C).
- **Solid:** `NpcSprite_Create` registers the NPC in `g_WorldCollisionMap` and `g_EntityBlockList`;
  actors (0xD6DF) do not.
- Enemy `actionObj.func`: 0x0801069B run bytecode, 0x080106B3 open a dialog sequence, 0x08010699
  nothing. **When the game fires it: not traced (LOW).**

## 2. Behavior lists (movement / AI)

`EntityBehaviorList_Tick` (0x800D156) cycles `{count, entries[]}` forever: run the current
behavior's update (vtable slot 2) until it returns nonzero, call finish (slot 1), advance and wrap,
create the next through `entry[0]` (a create function). Behavior records seen (counts = uses):

| create fn | name | rec after fn | meaning |
|---|---|---|---|
| 0x08010099 (112) | `NpcBehavior_StandWait_Create` | ticks | animation 0, wait N ticks (0x7D00 ~ 9 min) |
| 0x0800CB0F (390) | `NpcBehavior_FaceAndWait_Create` | flags: byte2 = facing, low16 = ticks | face a direction, wait |
| 0x0800CFDD (57) | `NpcBehavior_WanderSolid_Create` | speed (0x59) | wander, blocked by walls **and the player** |
| 0x0800D061 (32) | `NpcBehavior_WanderWorld_Create` | speed | wander, walls only |
| 0x0800D0AF (93) | `NpcBehavior_WanderEnemyBlocked_Create` | speed | wander, enemy move test |
| 0x0800D0FD (27) | `NpcBehavior_WanderAnimTable_Create` | speed | wander, own anim table |
| 0x0800D00F (28) | `NpcBehavior_WanderRect_Create` | speed + 4 x int16 rect | wander inside a rect |
| 0x0800D5FF (227) | `NpcBehavior_WalkTo_Create` | u16 x, u16 y, speed | walk to a point |
| 0x0800D625 (1096) | `NpcBehavior_WalkToAnimated_Create` | u16 x, u16 y, speed | walk animation + walk to a point |
| 0x080100BF, 0x08011E1D, 0x0800CB47, 0x0800D093, 0x0800D0E0 | ... | | rare, see IDB |

`WanderBehavior_Init(obj, speed)`: step = `((32*speed+2047)&~0x7FF)>>8` px, chance = `16*speed`.
"Idle NPCs don't move and can be walked through" was because Dragon Radar placed **actors** (0xD6DF)
with a 9-minute face-and-wait. Placed NPCs now use 0xB711 with StandWait or WanderSolid. (HIGH)

## 3. The map system

- `g_MapEntries` (0x08409368) is an array of 0x38-byte `MapEntry`. `Map_FindEntry(zone, area)` is a
  **linear scan** of `Map_GetCount()` entries; `Map_GetCount` is the constant 327 encoded as
  `FF 20 48 30` (`MOVS R0,#0xFF; ADDS R0,#0x48`) at file offset 0xE0AC. (HIGH)
- The table address appears in **four code literals**: file offsets 0x5ADC (`Draw_DebugTestMenu`), 0x5D5C
  (`Debug_LoadMapFromSelection`), 0xEBD8 (`Map_FindEntry`) and 0x195C, which is `&g_MapEntries[3]` (the new-game
  map). To add maps: copy the table to free space with room, patch those four words and the count. (HIGH;
  a ROM-wide search found no other pointer into the table from code.)
- Two maps can NOT share `(zone, area)`: `Map_FindEntry` matches only zone and area and returns the first (corrected
  2026-11-29). `variation` is a parameter of the load (warps pass it), picking a layout from the ONE entry's
  `variationArray` (`Map_VariationEntry*`, 0x50 bytes, index `variation-1`, no bounds check). Entry +2 is display-only.
- **A new game starts on entry index 3** (Z1A4) at that variation's `defaultSpawn`. (HIGH)
- `Map_Load(state, zone, area, spawn*, variation, flag)`; warp opcode
  `BytecodeVM_WarpToMapWithEntities` pops `y, x, variation, area, zone`.
- `PartyState_SetMemberFlag` marks a (zone, area) visited only if it is in `g_AreaVisitTable`;
  new maps are silently ignored there, so they work without touching it. (HIGH)
- `MapEntry.mapNameIndex` is an id (< 0x10000) or a VM script pointer returning the id;
  221 (0xDD) = no title banner.

`Map_VariationEntry` (fields HIGH unless noted):

```
+0x00 bgBlendConfig   +0x04 bgPriorityPacked   +0x08 width u16   +0x0A height u16
+0x0C layerSlotCount  +0x10 layerSlots*        (purpose LOW)
+0x14..+0x20 bgLayer0..3 descriptors           (first word = create function)
+0x24 graphicObjectCount  +0x28 graphicObjects (24-byte records, decorations)
+0x2C spriteSheetData (LOW)   +0x30 defaultSpawn = INLINE Point (x,y int16)
+0x34 collisionMapData   +0x38 "tilemapGraphicsData" (both ResourceHeader*, 0x2000 bytes each; +0x38 is
                       probably a SECOND walkability-style bitmap edited by opcodes 117/118, see IDA -- MEDIUM)
+0x3C useAffineBg   +0x40 variationTriggerCount  +0x44 variationTriggers
+0x48 staticTilesetDeltaData   +0x4C tileBankTable (shared, 0x084DF574)
```

- **ResourceHeader** `{u32 mode, u32 size}` then data: **mode 0 = raw memcpy**, mode 1/2 = JCALG1.
  So new map data can be stored **uncompressed** -- no compressor needed. (HIGH)
- Layer descriptors: 0x080056A1 `TiledLayer` (standard), 0x08004FCD `AffineEffectLayer` (rain etc.),
  three rare ones on entry 176 only.
- Static tileset: `staticTilesetDeltaData` decodes to u16[]; delta `e[i]=e[i-1]+e[i]+1`; high byte =
  bank in `tileBankTable`, low byte = 64-byte tile inside a 256-tile bank; DMA'd sequentially into VRAM.
- **Collision** is a 256x256-tile bitmap (2048x2048 px, 8 u32 per row); **set bit = walkable**.
  `Collision_CheckRect` treats out-of-range as blocked.

### To add a map (recipe, not yet automated)
1. Author width/height, the four layer descriptors (reuse the TiledLayer format), collision bitmap,
   the +0x38 bitmap (copy an existing one) and the delta list; store blobs as ResourceHeader mode 0.
2. Build a `Map_VariationEntry` (copy an existing one and change fields) and a `variationArray`.
3. Append a `MapEntry`; relocate `g_MapEntries` if there is no room; patch the four literals and
   `Map_GetCount`.
4. Reach it by a warp opcode script or the debug menu below.

## 4. Debug menu (Music / Sample / Map Test)

`DebugMenu_Create` (0x80056B0, was `NewGame_Create`) is a leftover menu with a **Map Test** that loads any
map with a level-40 party (`Debug_LoadMapFromSelection`). The title screen only reaches it with reason
code 2, which `TitleScreen_HandleInput` never produces. To enable: patch file offset **0x574**
`1E F0 E2 FB` (`BL GameIntroVideo_Create`) to `05 F0 9C F8` (`BL DebugMenu_Create`); then idling 30 s at
the title opens the debug menu. Encoding verified by regenerating the original bytes. (HIGH; not run in
an emulator)

## 5. Still unknown
- What runs `EnemyAction`, and `layerSlots` (+0x10).
- `spriteSheetData` (+0x2C), `graphicObjects` record layout.
- The save-slot and options screens beyond their entry points.

## 6. IDA naming status (2026-09-19, autonomous pass)

Convention for uncertain names: `BytecodeVM_EntityCmd_<vtable>_<n>arg` = a script opcode that pops a
charIdx plus n args and enqueues a command object (vtable `0x<vtable>`) on `g_CommandQueue`; what the command
does is in that vtable's slots (**relative** offsets: function = word + vtable address). Every renamed
function carries a `[certainty ...]` tag in its IDA comment; treat LOW as a hypothesis.

Done: entity spawning/behaviors, the scene manager (`EntityList_*`, `ObjVram_*`), collision (`Collision_*`,
`CollisionList_InsertRemove`), the map loader/renderer setup, the resource loader, the title/debug flow, and
all but a handful of the VM opcode handlers (the leftovers now have structural names). The IDB types
`MapScriptNpcRecord`, `MapScriptSpawnMultiConditional`, `MapScriptEnemyRecord`, `EntityBehaviorList`,
`EntityBehaviorState`, `ResourceHeader` and a corrected `Map_VariationEntry` are declared and applied.

Good next targets: the `EntityCmd` vtables above (decode slots), `sub_8011FA6`/`sub_8012840` (entry-176
layers), `MapRenderer` VRAM/palette upload, the save/load code (`SaveSlot_*`), the sound engine, and
`Dialog_ProcessNext`'s mode handlers. About 1,500 functions are still `sub_XXXX`.

## 7. Goku is removed after Cell (and the one-byte fix)

Cell (Z14 A3, enemy stat 25, sprite 30) has an enemy action object `{EnemyAction_RunDialog, 0x083EC758}` -- so this
is the dialog that runs when he is beaten. The end of that 55-entry sequence is "Hercule is now an available
character!", a script, then "Journal Updated!". The script does `PushByte 4; Step 91` = **ClearCharacterInParty(slot 4)**,
which removes Goku permanently. Changing the step byte at file offset **0x3EC738** from 0x5B (91) to 0x4F (79,
SetCharacterInParty) keeps him. DBZKit (Engine > Patches) has this as a checked, reversible patch. (HIGH that this is
the removal; not run in an emulator, and nothing else was found that clears him.) It also shows enemy action
objects DO fire -- at least this one, on defeat.

## 8. DBZKit: the Gameplay and Engine pages
`DBZKit/GameplayPages.cs` over `DrGero/EngineTables.cs` (replaced the single "Engine tools" tab, 2026-11-29). Sidebar:
- **Gameplay > Party**: the six NEW GAME slots (form, stats, four ability buttons with icons, sprite/ability warnings).
- **Gameplay > Abilities**: create (copy, or a transformation), edit (name, HUD icons, animation, raw pointers), delete
  (custom abilities only; party slots are remapped), give to a party slot. Names live in a DBZKit block in the ROM
  (`DrGero/AbilityNames.cs`, magic "DBZKANM2"); the game never reads it.
- **Gameplay > Characters & forms**: the display rows (sprite, portrait, transformation links, advanced fields), add a copy.
- **Gameplay > Enemies**: enemy stats and AI (`DBZKit/EnemyAiEditor.cs`, `src/DBZLOG2/docs/enemy_ai.md`).
- **Engine > Patches** (EnginePatches.All: Keep Goku, debug menu on title idle) and **Engine > Map table** (extender).
New engine-level tools go in the Engine section (add the page in DBZKit.cs and a line in NavigationBar.Known).
Every page edits the shared EditSession ROM and marks it unsaved; File > Save As writes it. Dragon Radar reads the map
table's location and count from the ROM, so it loads extended ROMs.

## 9. Legacy's dialogue tree now covers NPCs and enemies
Legacy used to index dialogue only from triggers, items and objects (76 trigger dialogues), so it missed **242 town-NPC
conversations** (`mapScripts[]` handler 0x0800B711, record+0xC) and **27 enemy dialogues** (handler 0x0800E77F whose action
object is `EnemyAction_RunDialog`), e.g. Cell's defeat dialogue in Z14 A3. It now walks `mapScripts[]` too, and reads the map
table's address and count from the ROM so extended ROMs load. Verified by running its tree builder against the ROM.
