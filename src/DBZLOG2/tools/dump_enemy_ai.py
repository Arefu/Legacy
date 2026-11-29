"""Dump LoG2 enemy AI (AIBrain state table + behaviour/event node trees) as text.

usage: python -I dump_enemy_ai.py <ALFE rom.gba> [out.txt]
See src/DBZLOG2/docs/enemy_ai.md for what the node types do.
"""
import struct, sys, collections

ROM = open(sys.argv[1], 'rb').read()
BASE = 0x08000000
AI_STATE_TABLE = 0x086D5194   # g_AIStateTable: {AINodeTemplate* behaviour; AINodeTemplate* events;}
AI_STATE_COUNT = 152
STAT_TABLE = 0x086D56AC       # g_ScouterStatDatabase, 24-byte EnemyStatEntry
STAT_COUNT = 109
SCOUTER_TABLE = 0x086F8E40    # g_ScouterDatabase, 20-byte {name, desc, spriteId, portrait, statIndex}
SCOUTER_COUNT = 128

def u32(a): return struct.unpack_from('<I', ROM, a - BASE)[0]
def s32(a): return struct.unpack_from('<i', ROM, a - BASE)[0]
def cstr(a):
    if not (BASE <= a < BASE + len(ROM)): return '?'
    e = ROM.index(b'\0', a - BASE)
    return ROM[a - BASE:e].decode('latin-1')

# key = first non-zero fn of the template (create, else check). value = (name, [param names], [child param indices])
P, C = 'p', 'c'
NODE = {
    0x801b63f: ('Sequence', [C+'n']),            # behaviour: children in order; event: offer to every child
    0x801b887: ('RaceAny', [C+'n']),             # tick children, done as soon as one is done (short-circuit)
    0x801b861: ('ParallelAny', [C+'n']),         # tick all children, done when any is done
    0x801aef3: ('IfPlayerWithin', [P+'distSq', C, C]),   # near child while dist^2<=distSq, else far child
    0x801ba47: ('Chance', [P+'chance', C]),      # Random_Chance(p) each tick / event
    0x801c05b: ('WhileMeleeRange', [C]),         # runs child while player is touching the front box
    0x801ea59: ('WhileMeleeRangeB', [C]),
    0x801d749: ('IfSpottedPlayer', [P+'distSq', C, C]),  # spotted child / unnoticed child
    0x801ab65: ('ChangeAIState', [P+'state']),
    0x801a71d: ('PushAIState', [P+'state']),
    0x801bbad: ('Wait', [P+'frames']),
    0x801b333: ('ChasePlayer', [P+'speed']),
    0x801b15f: ('LineUpWithPlayer', [P+'speed']),
    0x801b4f3: ('BackAwayFromPlayer', [P+'speed']),
    0x801c2ad: ('FleeFromPlayer', [P+'speed']),
    0x801c431: ('RetreatAlongAxis', [P+'speed']),
    0x801c7f3: ('LungeAtPlayer', [P+'speed', P+'overshoot']),
    0x801d255: ('DashTackle', [P+'speed', P+'range']),
    0x801be8b: ('MeleeStrike', [P+'animCount']),
    0x801c95f: ('PlayAnimTimed', [P+'frames']),
    0x801ca85: ('PlaySFX', [P+'sfx']),
    0x801a947: ('KnockbackSlide', []),
    0x801acb7: ('KnockbackSlideB', []),
    0x801e145: ('EnergyWaveAttack', [P+'param']),
    0x801a7df: ('Defeat_DropItem', [P+'dropParam']),
    0x801b511: ('UseAIStateBehaviour', [P+'state']),
    0x801a805: ('OnHitBy', [P+'attackKindOrId', C]),
    0x801acd5: ('IfWallBehind', [C, C]),
    0x801c489: ('HealOnHit', [P+'fraction16']),
    # static singleton leaves
    0x801b991: ('ContactDamage', []),
    0x801bb6d: ('FireWaveShot', []),
    0x801bb89: ('Done', []),
    0x801bc6f: ('FireKiBlast', []),
    0x801bca9: ('HitFlashOn', []),
    0x801bcf1: ('HitFlashOffAnim', []),
    0x801bd17: ('HitFlashOff', []),
    0x801c085: ('IdleAnim', []),
    0x801c0d7: ('FacePlayer', []),
    0x801c451: ('InheritBaseEvents', []),
    0x801c5a3: ('HitFlash12', []),
    0x801c82d: ('DisableBlocking', []),
    0x801c85b: ('SetWalkAnim', []),
    0x801ca43: ('SelfDestruct', []),
    0x801cca9: ('ThrowBomb', []),
    0x801cf73: ('FireSmallShot', []),
    0x801dbb3: ('GrabAndDrain', []),
    0x801dcdb: ('BreatheFire', []),
    0x801e5c1: ('SpecialAttack_801E5C0', []),
    0x801e77b: ('HitboxStrike', []),
    0x801a825: ('Null', []),
    0x801a98d: ('RunPatrol', []),
    0x801a9a5: ('PopAIState', []),
    0x801a6e1: ('ApplyDamage', []),
}
CHECK_ONLY = {0x801a805, 0x801acd5, 0x801c489, 0x801a6e1, 0x801b525}

def key(t):
    f0, f1 = u32(t), u32(t + 4)
    if f0: return f0
    return f1

def render(t, depth, out, seen):
    pad = '  ' * depth
    if not (BASE <= t < BASE + len(ROM)):
        out.append(f'{pad}<bad {t:#x}>'); return
    k = key(t)
    name, params = NODE.get(k, (f'Node_{k - 1:X}', []))
    if k == 0x801b525: name, params = 'DelegateEvents', [P+'state']
    args, kids = [], []
    off = 12
    for p in params:
        if p == C + 'n':
            n = u32(t + off); off += 4
            kids += [u32(t + off + 4 * i) for i in range(n)]; off += 4 * n
        elif p == C:
            kids.append(u32(t + off)); off += 4
        else:
            v = s32(t + off); off += 4
            args.append(f'{p[1:]}={v}')
    out.append(f'{pad}{name}({", ".join(args)})  @{t:#x}')
    if t in seen and kids:
        out.append(f'{pad}  ...'); return
    seen.add(t)
    for c in kids: render(c, depth + 1, out, seen)

def main():
    out = []
    names = collections.defaultdict(list)
    for i in range(SCOUTER_COUNT):
        a = SCOUTER_TABLE + 20 * i
        nm, si = u32(a), s32(a + 16)
        if BASE <= nm < BASE + len(ROM) and 0 <= si < STAT_COUNT:
            names[si].append(cstr(nm))
    users = collections.defaultdict(list)
    out.append('== Enemy stat entries (g_ScouterStatDatabase) ==')
    for s in range(STAT_COUNT):
        a = STAT_TABLE + 24 * s
        exp, hp, ai = s32(a), s32(a + 4), s32(a + 8)
        st, pw, en, pv, kv = ROM[a - BASE + 12:a - BASE + 17]
        dfeat = u32(a + 20)
        nm = '/'.join(sorted(set(names.get(s, [])))) or '?'
        users[ai].append(f'{s}:{nm}')
        out.append(f'stat {s:3}  {nm:30} exp={exp:6} hp={hp:6} STR={st:3} POW={pw:3} END={en:3} '
                   f'physTaken={pv:3} kiTaken={kv:3} aiState={ai:3} defeat={dfeat:#x}')
    out.append('')
    ATTACKS = {'ContactDamage','FireWaveShot','FireKiBlast','SelfDestruct','ThrowBomb','FireSmallShot','GrabAndDrain','BreatheFire',
               'SpecialAttack_801E5C0','HitboxStrike','MeleeStrike','LungeAtPlayer','DashTackle','EnergyWaveAttack'}
    def walk(t, acc, states):
        if not (BASE <= t < BASE + len(ROM)) or t in acc[1]: return
        acc[1].add(t)
        k = key(t); name, params = NODE.get(k, ('?', []))
        if k == 0x801b525: name, params = 'DelegateEvents', [P+'state']
        if name in ATTACKS: acc[0].add(name)
        off = 12
        for p in params:
            if p == C+'n':
                n = u32(t+off); off += 4
                for i in range(n): walk(u32(t+off+4*i), acc, states)
                off += 4*n
            elif p == C: walk(u32(t+off), acc, states); off += 4
            else:
                v = s32(t+off); off += 4
                if p[1:] == 'state' and 0 <= v < AI_STATE_COUNT: states.append(v)
    out.append('== Attacks each enemy can reach (following AI state changes) ==')
    for s in range(STAT_COUNT):
        start = s32(STAT_TABLE + 24*s + 8)
        acc = (set(), set()); seen = set(); todo = [start]
        while todo:
            st = todo.pop()
            if st in seen or not (0 <= st < AI_STATE_COUNT): continue
            seen.add(st)
            a = AI_STATE_TABLE + 8*st
            walk(u32(a), acc, todo); walk(u32(a+4), acc, todo)
        nm = '/'.join(sorted(set(names.get(s, [])))) or '?'
        out.append(f'stat {s:3} {nm:30} states={sorted(seen)} attacks={sorted(acc[0]) or "-"}')
    out.append('')
    out.append('== AI states (g_AIStateTable) ==')
    for i in range(AI_STATE_COUNT):
        a = AI_STATE_TABLE + 8 * i
        b, e = u32(a), u32(a + 4)
        out.append(f'--- AI state {i}  used by: {", ".join(users.get(i, [])) or "-"}')
        out.append(' behaviour:')
        render(b, 1, out, set())
        out.append(' events:')
        render(e, 1, out, set())
    text = '\n'.join(out) + '\n'
    if len(sys.argv) > 2: open(sys.argv[2], 'w', encoding='utf-8').write(text)
    else: sys.stdout.write(text)

main()
