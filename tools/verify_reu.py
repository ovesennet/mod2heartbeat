import struct, sys, math

NOTE_C4 = 0x26
MOD_MIDDLE = 24
OCT1 = [856,808,762,720,678,640,604,570,538,508,480,453]
BASE = [OCT1[i%12]*(2.0**(1-(i//12))) for i in range(72)]

def period_to_note(p, ft):
    if p <= 0: return -1
    t = math.log2(p)
    best, bd = -1, 1e9
    for i in range(72):
        d = abs(t - math.log2(BASE[i]*(2.0**(-ft/96.0))))
        if d < bd: bd, best = d, i
    return best

def note_name(i):
    n = ["C-","C#","D-","D#","E-","F-","F#","G-","G#","A-","A#","B-"]
    return "---" if i < 0 else n[i%12]+str(i//12)

def read_mod(path):
    d = open(path,'rb').read()
    ch = 4
    samples = []
    off = 20
    for i in range(31):
        nm = d[off:off+22].split(b'\\x00')[0].decode('latin1'); off += 22
        ln = struct.unpack('>H', d[off:off+2])[0]*2; off += 2
        ft = d[off]; off += 1
        ft = ft-16 if ft > 7 else ft
        vol = d[off]; off += 1
        rs = struct.unpack('>H', d[off:off+2])[0]*2; off += 2
        rl = struct.unpack('>H', d[off:off+2])[0]*2; off += 2
        samples.append(dict(name=nm, len=ln, ft=ft, vol=vol, rs=rs, rl=rl))
    songlen = d[950]
    order = list(d[952:952+128])[:songlen]
    npat = max(order)+1
    base = 1084
    pats = []
    for p in range(npat):
        rows = []
        for r in range(64):
            cells = []
            for c in range(ch):
                o = base + p*1024 + r*16 + c*4
                a,b,e,f = d[o],d[o+1],d[o+2],d[o+3]
                smp = (a & 0xF0) | (e >> 4)
                per = ((a & 0x0F) << 8) | b
                cells.append((smp, per, e & 0x0F, f))
            rows.append(cells)
        pats.append(rows)
    return dict(order=order, pats=pats, samples=samples, ch=ch)

def mod_note_ons(mod):
    """Note-ons in playback order, timed in MOD rows."""
    seq = []
    held = [0]*mod['ch']
    pos = 0
    seen = set()
    t = 0
    while pos < len(mod['order']):
        if pos in seen: break
        seen.add(pos)
        pat = mod['pats'][mod['order'][pos]]
        nextpos = pos+1
        for r in range(64):
            brk = False
            for c in range(mod['ch']):
                smp, per, eff, prm = pat[r][c]
                if smp: held[c] = smp
                if per > 0 and eff not in (3,5):
                    ft = mod['samples'][held[c]-1]['ft'] if held[c] else 0
                    seq.append((t, c, period_to_note(per, ft), held[c], pos, r))
                if eff in (0x0B, 0x0D):
                    brk = True
                    if eff == 0x0B: nextpos = prm
            t += 1
            if brk: break
        pos = nextpos
    return seq

def reu_note_ons(path, channels):
    d = open(path,'rb').read()
    assert d[:9] == b'Heartbeat', d[:32]
    t = [0]
    slots = []
    for i in range(64):
        o = 0xE800 + i*32
        np_ = d[o+0x12]
        if np_ > 127: np_ -= 256
        ft = d[o+0x13]
        if ft > 127: ft -= 256
        slots.append((np_, ft))
    seqpat = d[0xE000:0xE000+254]
    transpose = d[0xE100:0xE100+254]
    seq = []
    names = []
    for i in range(64):
        o = 0xE800 + i*32
        names.append(d[o:o+16].split(b'\x00')[0].decode('latin1'))
    for step in range(254):
        p = seqpat[step]
        if p in (0, 0xFF): break
        tr = transpose[step]
        if tr > 127: tr -= 256
        base = (p + 0x0F) * 0x1000
        length = 64
        for r in range(64):
            row = d[base + r*64: base + r*64 + 64]
            cmd, par = row[62], row[63]
            if cmd == 0x85 and par: length = par
            for c in range(channels):
                n, s = row[c*2], row[c*2+1]
                if 0x02 <= n <= 0x5F and s > 0:
                    npch, ft = slots[s-1]
                    pitch = n + npch + tr + ft/64.0
                    seq.append((t[0], c, pitch - NOTE_C4 + MOD_MIDDLE, s, step, r))
            t[0] += 1
            if r+1 >= length: break
    return seq, names

modpath, reupath = sys.argv[1], sys.argv[2]
subdiv = int(sys.argv[3]) if len(sys.argv) > 3 else 2
mod = read_mod(modpath)
a = mod_note_ons(mod)
b, slotnames = reu_note_ons(reupath, mod['ch'])

# Index the emitted note-ons by (channel, MOD row time).
emitted = {}
for t, c, pitch, slot, step, r in b:
    emitted.setdefault((c, t // subdiv), (pitch, slot, step, r))

print(f"mod note-ons {len(a)}, reu note-ons {len(b)}, subdivision {subdiv}")
matched = bad = missing = wrongsample = 0
shown = 0
for t, c, want, smp, pos, r in a:
    hit = emitted.get((c, t))
    if hit is None:
        missing += 1
        continue
    matched += 1
    got = hit[0]
    if abs(want - got) > 0.2:
        bad += 1
        if shown < 12:
            shown += 1
            print(f"  ch{c+1} pos{pos} row{r} {note_name(want)} smp{smp} -> slot{hit[1]} "
                  f"{got:.2f} ({got-want:+.2f} semitones)")
    if smp:
        want_name = mod['samples'][smp-1]['name'].strip()
        got_name = slotnames[hit[1]-1].strip()
        # Slot names are truncated to 15 characters and may carry a " <volume>" suffix.
        stem = got_name
        tail = stem.rsplit(' ', 1)[-1]
        if tail.isdigit() or tail.startswith('@'):
            stem = stem.rsplit(' ', 1)[0]
        if want_name and not want_name.startswith(stem[:max(1, len(stem))]) and stem not in want_name:
            wrongsample += 1
            if wrongsample <= 6:
                print(f"  ch{c+1} pos{pos} row{r}: sample {smp} '{want_name}' played as slot "
                      f"{hit[1]} '{got_name}'")
print(f"matched {matched}, missing in reu {missing}, wrong pitch {bad}, wrong sample {wrongsample}")
