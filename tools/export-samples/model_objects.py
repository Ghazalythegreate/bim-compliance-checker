#!/usr/bin/env python3
"""Makes a test list of a model's objects from a DWG, without Civil 3D.

    dwgread -O JSON -o model.json model.dwg      (LibreDWG)
    model_objects.py model.json out.objects.json [east-min east-max north-min north-max]

LibreDWG does not understand Civil 3D objects, but it lists them with their handle, class and layer, which is what
the export check matches on. With the coordinate range of the site, the values of pipes and structures are found in
the raw data of each object: a pipe's two ends with their levels, a structure's position with its rim level. Sizes
and sump levels are not found this way and stay empty. The add-in itself reads all of this through the Civil 3D API:
this script only feeds the tests, with values that come from the DWG and not from an export.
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


class Bits:
    """The raw data of an object as a row of bits; DWG writes a number as 2 bits (00 = 8 bytes follow, 01 = 1.0, 10 = 0.0)."""
    def __init__(self, hexs):
        b = bytes.fromhex(hexs if len(hexs) % 2 == 0 else hexs + '0'); self.n = int.from_bytes(b, 'big'); self.L = len(b) * 8

    def raw(self, bit, cnt): return (self.n >> (self.L - bit - cnt)) & ((1 << cnt) - 1) if bit + cnt <= self.L else 0

    def rd(self, bit): return struct.unpack('<d', self.raw(bit, 64).to_bytes(8, 'big'))[0]

    def bd(self, bit):
        c = self.raw(bit, 2)
        return (self.rd(bit + 2), bit + 66) if c == 0 else (1.0, bit + 2) if c == 1 else (0.0, bit + 2) if c == 2 else (None, bit + 2)

    def point(self, bit):
        x = self.rd(bit); y, nb = self.bd(bit + 64); z, nb = self.bd(nb)
        return [x, y, z] if y is not None and z is not None and rng[2] < y < rng[3] and abs(z) < 1e5 else None

    def eastings(self):
        return [bit for bit in range(0, self.L - 64) if rng[0] < self.rd(bit) < rng[1]]


def pipe(hexs):
    """Start and end: two points written 198 bits apart (x as 8 bytes, y and z each after 2 bits, then the next point)."""
    b = Bits(hexs); e = b.eastings()
    for i in e:
        if i + 198 in e and b.point(i) and b.point(i + 198): return b.point(i), b.point(i + 198)
    return None


def structure(hexs):
    """The first point of a structure is its position, with the rim level."""
    b = Bits(hexs)
    for i in b.eastings():
        if b.point(i): return b.point(i)
    return None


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
        se = pipe(o['unknown_bits'])
        if se:
            a, b = se
            m.update(min=[min(a[0], b[0]), min(a[1], b[1])], max=[max(a[0], b[0]), max(a[1], b[1])], line=[a[0], a[1], b[0], b[1]], slack=0.5, values={'start': a, 'end': b})
    if rng and k == 'AECC_STRUCTURE' and o.get('unknown_bits'):
        at = structure(o['unknown_bits'])
        if at:
            m.update(min=[at[0] - 0.6, at[1] - 0.6], max=[at[0] + 0.6, at[1] + 0.6], values={'at': at[:2], 'rim': at[2]})
    objs.append(m)
for h, name in layers.items():
    objs.append({'handle': '%X' % h, 'class': 'LAYER', 'name': name})
saved = None
t = next((v for k, v in pairs if k == 'TDUPDATE' and v and v[0]), None)
if t and t[0]:
    saved = (datetime.datetime(2000, 1, 1, 12) + datetime.timedelta(days=t[0] - 2451545, milliseconds=t[1]) - datetime.timedelta(hours=12)).isoformat()
json.dump({'savedAt': saved, 'objects': objs}, open(out, 'w'), indent=1)
print(len(objs), 'objects', saved)
