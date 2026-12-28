#!/usr/bin/env python3
"""Makes a test list of a model's objects from a DWG, without Civil 3D.

    dwgread -O JSON -o model.json model.dwg      (LibreDWG)
    model_objects.py model.json out.objects.json [east-min east-max north-min north-max]

LibreDWG does not understand Civil 3D objects, but it lists them with their handle, class and layer, which is what
the export check matches on. With the coordinate range of the site, pipe ends are found in the raw data of each pipe
(plan only), so positions can be tested too; structures get no position. The add-in itself reads all of this
through the Civil 3D API: this script only feeds the tests.
"""
import json, struct, sys, datetime

src, out = sys.argv[1], sys.argv[2]
rng = [float(x) for x in sys.argv[3:7]] if len(sys.argv) >= 7 else None
pairs = []


def hook(items):
    pairs.extend(i for i in items if i[0] == 'TDUPDATE')
    return dict(items)


d = json.loads(open(src, encoding='utf-8', errors='replace').read(), object_pairs_hook=hook)
O = d['OBJECTS']
by = {o['handle'][-1]: o for o in O if o.get('handle')}
layers = {h: o.get('name') for h, o in by.items() if o.get('object') == 'LAYER'}
ms = next(o for o in O if o.get('object') == 'BLOCK_HEADER' and (o.get('name') or '').lower() == '*model_space')
kind = lambda o: o.get('dxfname') or o.get('entity') or o.get('object')


def ends(hexs):
    b = bytes.fromhex(hexs[:len(hexs) // 2 * 2]); n = int.from_bytes(b, 'big'); L = len(b); e = []; no = []
    for sh in range(8):
        bb = b if sh == 0 else ((n << sh) & ((1 << 8 * L) - 1)).to_bytes(L, 'big')
        for i in range(min(L - 8, 600)):
            x = struct.unpack_from('<d', bb, i)[0]
            if rng[0] < x < rng[1]: e.append(x)
            elif rng[2] < x < rng[3]: no.append(x)
    # a stray number can fall in the range: a pipe is short, so keep what lies near the first value
    return [x for x in e if abs(x - e[0]) < 500], [y for y in no if abs(y - no[0]) < 500]


objs = []
# Civil 3D objects are listed by LibreDWG as unknown entities: those of model space have entmode 2.
for o in O:
    h = o['handle'][-1] if o.get('handle') else None
    owner = (o.get('ownerhandle') or [None])[-1]
    if h is None or not (owner == ms['handle'][-1] or (o.get('entmode') == 2 and (o.get('entity') or '').startswith('UNKNOWN')) or
                         (o.get('object') == 'UNKNOWN_OBJ' and o.get('dxfname') in ('AECC_PIPE', 'AECC_STRUCTURE', 'AECC_PRESSURE_PIPE', 'AECC_PRESSURE_FITTING', 'AECC_PRESSURE_APPURTENANCE'))):
        continue
    k = kind(o)
    if k in ('BLOCK', 'ENDBLK', 'DICTIONARY') or any(w in k for w in ('STYLE', 'SETTINGS', 'NODE', 'DISP_REP', 'PART_DEF', 'PART_LIST', 'PART_FAMILY', 'FILTER', 'RULE', 'CRITERIA')):
        continue
    m = {'handle': '%X' % h, 'class': k, 'layer': layers.get((o.get('layer') or [None])[-1])}
    if rng and k == 'AECC_PIPE' and o.get('unknown_bits'):
        e, no = ends(o['unknown_bits'])
        if e and no:
            m.update(min=[min(e), min(no)], max=[max(e), max(no)], slack=1.5)
    objs.append(m)
for h, name in layers.items():
    objs.append({'handle': '%X' % h, 'class': 'LAYER', 'name': name})
saved = None
t = next((v for k, v in pairs if k == 'TDUPDATE' and v and v[0]), None)
if t and t[0]:
    saved = (datetime.datetime(2000, 1, 1, 12) + datetime.timedelta(days=t[0] - 2451545, milliseconds=t[1]) - datetime.timedelta(hours=12)).isoformat()
json.dump({'savedAt': saved, 'objects': objs}, open(out, 'w'), indent=1)
print(len(objs), 'objects', saved)
