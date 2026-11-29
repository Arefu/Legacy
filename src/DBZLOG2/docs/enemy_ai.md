# Enemy AI and attacks (LoG2 US, ALFE)

How field enemies decide what to do, where their attacks live, and how to edit them.
Names match the IDA database. Editor: **DBZKit > Enemy AI** (`DBZKit/DBZKit/EnemyAiEditor.cs`, library `DBZKit/DrGero/EnemyAI.cs`).
Text dump of everything: `python -I src/DBZLOG2/tools/dump_enemy_ai.py <ALFE rom> out.txt`.

Story scenes are separate. When Frieza, Cell and the other bosses act in cutscenes, the map script (bytecode VM) drives them:
`BytecodeVM_NPCFireKiBlast`, `BytecodeVM_NPCFireKiBlastAtEntity`, `BytecodeVM_NPCFireBigBangAtEntity`, `BytecodeVM_NPCFireKamehameha`.
This page covers the AI that runs during real fights.

## Where an enemy's AI comes from

```
MapScriptEnemyRecord (map script, handler 0x0800E77F)
  +0x08 statIndex ──► g_ScouterStatDatabase[statIndex]   EnemyStatEntry, 24 bytes, 0x086D56AC, 109 entries
                        +0x00 exp   +0x04 hp
                        +0x08 aiState      ◄── the AI state the enemy starts in
                        +0x0C STR +0x0D POW +0x0E END
                        +0x0F physTaken    (128 = normal; 0 = immune to physical)
                        +0x10 kiTaken      (128 = normal; 0 = immune to ki)
                        +0x14 defeatNode   (what happens at 0 HP: g_AINode_DefeatDefault = EXP, smoke and drop;
                                             g_AINode_Null for bosses)
  +0x18 behaviour list ──► patrol waypoints, run only by the RunPatrol leaf
```

`CombatEntity_Create` (0x0800E280) builds the 496-byte enemy. At +0x19C it creates the **AIBrain**,
then calls `AIBrain_Push(brain, stat->aiState)`. That function used to be named ScouterTarget_Register; +0x08 is not a scouter id.

```
struct AIBrain {           // entity+0x19C
  Entity *owner;
  int depth;               // up to 5
  struct { void *node; AIStateEntry *state; } stack[5];
  int freedCount; void *freed[];   // replaced nodes are freed next frame (AIBrain_FlushFreed)
};
struct AIStateEntry { AINodeTemplate *behaviour; AINodeTemplate *whenHit; };   // g_AIStateTable
```

**g_AIStateTable** is at 0x086D5194 and holds **152** entries. The code reaches it through three literals: 0x0801AB4C, 0x0801B538 and 0x0801C484.

* Every frame the top state's behaviour node is ticked.
* When the enemy is hit, `CombatEntity_OnCollision` calls `AIBrain_SendHitEvent`, which hands the DamageInfo to the top state's when-hit tree.
* `AIBrain_Push`, `AIBrain_Replace` (used by ChangeAIState) and `AIBrain_Pop` move between states.

## Node templates

Every node is a ROM template: `{create, onEvent, onAbort, params..., children...}`. The first three words are Thumb function pointers.
`create(template, entity)` returns a runtime node. That node has a base-relative vtable whose slots are 0 start, 1 tick (returns done) and 2 abort.
`onEvent(template, entity, DamageInfo*)` is the when-hit handler.
A leaf with no parameters is one shared template; its create returns an IWRAM singleton (the `g_AIAction_*` objects).

Flow and conditions:

| Node | Template fns | Params / children | Does |
|---|---|---|---|
| Sequence | 0x0801B63F / 0x0801B689 / 0x0801B6BD | n, child[n] | children in order; when hit: offer to each |
| RaceAny | 0x0801B887 | n, child[n] | tick in order, done when one finishes (short-circuit) |
| ParallelAny | 0x0801B861 | n, child[n] | tick all, done when any finishes |
| IfPlayerWithin | 0x0801AEF3 / 0x0801AF2B | distSq, near, far | distance switch |
| IfSpottedPlayer | 0x0801D749 | distSq, spotted, notSpotted | within range and not behind (`AI_IsPlayerUnnoticed`) |
| Chance | 0x0801BA47 / 0x0801BA69 | chance/65536, child | random gate |
| WhileMeleeRange(B) | 0x0801C05B / 0x0801EA59 | child | while the player touches the front box |
| ChangeAIState | 0x0801AB65 / 0x0801AB7B / 0x0801AB8F | state | `AIBrain_Replace` |
| PushAIState | 0x0801A71D / 0x0801A733 | state | `AIBrain_Push` |
| UseAIState | 0x0801B511 / 0x0801B525 | state | run or delegate to another state's trees |
| Wait | 0x0801BBAD | frames | |
| OnHitBy (when hit) | 0 / 0x0801A805 | kind, child | AttackDef isKi or id must match |
| IfWallBehind (when hit) | 0 / 0x0801ACD5 | wall, noWall | knockback check |
| HealOnHit (when hit) | 0 / 0x0801C489 | fraction/65536 | |
| ApplyDamage (when hit) | static 0x086FF3B0 | | `CombatEntity_TakeDamage` |
| InheritBaseEvents (when hit) | static 0x086FF4C4 | | use the start state's when-hit tree |

Movement: ChasePlayer 0x0801B333, LineUpWithPlayer 0x0801B15F, BackAwayFromPlayer 0x0801B4F3, FleeFromPlayer 0x0801C2AD and RetreatAlongAxis 0x0801C431 take a speed (256 = 1 px/frame). KnockbackSlide is 0x0801A947 / 0x0801ACB7. RunPatrol is static 0x086FF3E0.

## Attacks

Every attack sends a hit message (`EntityList_AnyMatch`/`FindByTypeAndIndex`, type 0 = facing hitbox, type 1 = body).
The message is `HitMessage {u8 team; rect; DamageInfo}`. Team 0 hurts the player, 1 hurts enemies, 2 hurts everyone.
The `AttackDef` (g_AttackDefTable, 0x086DB2CC, `{u8 isKi; u8 id; s32 power}`, power 1024 = 1.0x) chooses STR or POW in `Combat_CalcDamage`.

| Attack (editor name) | Template | Runtime / projectile | Hit | Used by (AI state) |
|---|---|---|---|---|
| FireKiBlast | static 0x086FF478 | `AIAction_FireKiBlast_Start` → `g_EnemyState_FireKiBlast` (frame 16) → `KiBlastShot_Create` 0x0800E8B0 | owner team, ki, AttackDef 3 | Androids, Cell, Cell Jr, Cooler, Krillin, Tien, Yamcha |
| FireWaveShot | static 0x086FF460 | `g_EnemyState_FireWaveShot` (frame 8) → `WaveShot_Create` 0x080160C0 | team 0, ki, AttackDef 1 | Warlord's Henchman (14) |
| FireSmallShot | static 0x086FFC24 | `g_EnemyState_FireSmallShot` (frame 8) → `SmallShot_Create` 0x0801A0B0 | team 0, ki, AttackDef 1 | Ninja (55) |
| ThrowBomb | static 0x086FF8C8 | `AIAction_ThrowBomb_Start` → `EnemyState_ThrowBomb_Update` (frame 16) → `Bomb_Create` 0x0801CCC8 (arc with gravity) → `Bomb_Explode` | lands: team 2, ki, AttackDef 1 | Tiger Bandit (48) |
| SelfDestruct | static 0x086FF894 | `AIAction_SelfDestruct_Start` 0x0801C988 + `ExplosionEffect_Create` | team 2, 32x32, AttackDef 3 | state 44 |
| GrabAndDrain | static 0x08701E1C | `AIAction_GrabAndDrain_Start`: player → `g_PlayerState_Grabbed`, self → `g_EnemyState_GrabDrain` | 0.25x then 0.125x every 16 frames, heals self | Cell (89, 127) |
| BreatheFire | static 0x08701E4C | `g_EnemyState_BreatheFire` for 124 frames → `FireBreathParticle_Create` | direct, ki | Destroyer (94) |
| HitboxStrike(B) | static 0x08704788 / 0x087047D4 | custom hitbox melee | phys | Perfect Cell |
| SpecialAttack | static 0x08703914 | not traced | | General Tao (131) |
| MeleeStrike | 0x0801BE8B | animCount | phys, AttackDef 2 | most enemies |
| LungeAtPlayer | 0x0801C7F3 | speed, range | phys | Hawk, Pterodactyl |
| DashTackle | 0x0801D255 | speed, range | body, phys | T-Rex, Triceratops, Warthog |
| ContactDamage | static 0x086FF430 | at most every 48 frames | body, phys | Triceratops (15) |
| EnergyWaveAttack | 0x0801E145 | config pointer | | Ladybug (109) |

How the game builds a ranged attacker (Tiger Bandit, states 45 to 49):
`45` spots the player (IfSpottedPlayer) → `46/47` decide by range → `47` runs `Sequence(LineUpWithPlayer, IdleAnim, Chance(5%) → ChangeAIState 48)`
→ `48` runs `Sequence(ThrowBomb, Wait 16, ChangeAIState 46)`.
The editor's "Add attack" builds the same shape.

## Editing (DBZKit > Gameplay > Enemies)

**Behaviour tab (the simple way)** (`DrGero/EnemyDesign.cs`): notice distance, give-up distance, how it moves while fighting
(chase / keep its distance / stand still), speed, and a list of attacks with "how often" and "rest after". It is read from the
enemy's current AI (the real chance and Wait values), and Apply writes fresh states in the game's own shape:
`idle: IfSpottedPlayer ? ChangeAIState(fight) : RunPatrol` · `fight: RaceAny(Chance(p) -> attack state ..., IfPlayerWithin(leash) ? movement : back to idle)`
· `attack: Sequence(LineUpWithPlayer / FacePlayer, attack, Wait, ChangeAIState(fight))`. Close attacks are gated by WhileMeleeRange,
charges by IfPlayerWithin(notice), ContactDamage runs all the time, SelfDestruct uses the game's own state-44 sequence (ends in Defeat).
The when-hit tree reuses the old AI's hurt state (UseAIState, usually 3), so damage, knockback and defeat are unchanged. Only that
stat entry changes. Attacks the model can't express (Cell's HitboxStrike, Tao's special) are listed and dropped only after a warning.

There is no Apply button: changes are written into DBZKit's working ROM about half a second after you stop typing (and at once when
you switch enemy, leave the page or save). Rewriting a design reuses the states the last design made for that enemy
(`EnemyDesign.OwnedStates`), so editing again and again doesn't grow the AI table. Enemies with moves the plain view can't
express (Cell, Tao) are locked there until you choose "Use the simple view anyway".

**Will the sprite show the attack?** How frames are picked is in `DBZKit/Roster-and-Abilities.md` ("How animations pick their
frames") and `DrGero/AnimationCheck.cs`: each attack's state points the enemy at one group of its sprite record (FireKiBlast group 5,
wave shot 6, fire 7, small shot / bomb 8, grab 19, punches 6/7/8, swoop 6, charge = walk 1) and steps through N frames per facing.
The "Its sprite" column checks the enemy's placed sprites have all four facings with N valid frames inside their own record; a
missing pose shows "NO ... POSE: will glitch" with a "Fix..." link to the Sprite editor at that sprite and group. Checked on the
stock game: every enemy/attack pair it ships passes; only 14 of 59 enemy sprites have ki-blast frames.

**AI tree tab (advanced)**: the raw trees below.

* The list shows every enemy stat entry with its start AI state and the attacks reachable from it.
* The tree shows every reachable state with its behaviour and when-hit trees. States marked `[also used by N]` are shared.
  Use **Give this enemy its own AI** (`EnemyAI.CloneGraph`) before editing if only this enemy type should change.
* Change a node's type to swap an attack, for example ThrowBomb → FireKiBlast. You can also edit parameters, add or remove children, and **Remove this attack from the enemy**.
* **Apply to ROM** writes the changed states as new templates in free space and repoints their table entries. It never edits a template in place,
  because templates are shared. Adding a state grows the table once: it moves behind `{"DRAI", capacity}` and the three literals are repointed.
* Every one of the 152 original states reads back and re-encodes to the same tree. An edited ROM (wolves given FireKiBlast) boots to the title screen.
