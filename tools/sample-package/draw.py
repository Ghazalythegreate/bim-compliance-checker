"""Pictures for the sample package: a long section of the made-up storm network with one element in red,
like the add-in's snapshots. Usage: python3 draw.py <out-folder>"""
import sys, os
from PIL import Image, ImageDraw, ImageFont

out = sys.argv[1]; os.makedirs(out, exist_ok=True)
mh = {"4F1": ("SW-MH-01", 0, 101.0), "4F2": ("SW-MH-02", 60, 100.6), "4F3": ("SW-MH-03", 120, 100.2), "4F4": ("SW-MH-04", 180, 99.8)}
pipes = {"51A": ("IF-PIP-Storm-CR68", 0, 98.0, 60, 97.65), "51B": ("IF_PIP_Storm_CR68", 60, 97.60, 120, 97.25), "51C": ("Pipe - (3)", 120, 97.20, 179.3, 97.45)}
W, H = 900, 420
try:
    font = ImageFont.truetype("DejaVuSans.ttf", 15); small = ImageFont.truetype("DejaVuSans.ttf", 12)
except OSError:
    font = small = ImageFont.load_default()

def X(x): return 60 + x * (W - 120) / 185
def Y(z): return 60 + (101.6 - z) * (H - 120) / 5.2

def draw(hi):
    img = Image.new("RGB", (W, H), (33, 40, 48)); d = ImageDraw.Draw(img)
    d.line([(X(-3), Y(101.2)), (X(185), Y(99.7))], fill=(110, 160, 90), width=2)   # ground
    d.text((X(150), Y(100.15) - 22), "EG", fill=(110, 160, 90), font=small)
    for k, (n, x, rim) in mh.items():
        c = (235, 60, 50) if k == hi else (200, 205, 210)
        d.rectangle([X(x) - 7, Y(rim), X(x) + 7, Y(rim - 4)], outline=c, width=3 if k == hi else 2)
        d.text((X(x) - 26, Y(rim) - 20), n, fill=c, font=small)
    for k, (n, x0, z0, x1, z1) in pipes.items():
        c = (235, 60, 50) if k == hi else (90, 170, 230)
        for off in (0, 0.6):
            d.line([(X(x0) + 7, Y(z0 + off)), (X(x1) - 7, Y(z1 + off))], fill=c, width=4 if k == hi else 2)
        d.text(((X(x0) + X(x1)) / 2 - 50, Y((z0 + z1) / 2) + 14), n, fill=c, font=small)
    name = mh.get(hi, pipes.get(hi, ("",)))[0]
    d.rectangle([0, 0, W, 30], fill=(20, 24, 30))
    d.text((12, 7), f"Sample storm network - {name} (id {hi})  - sample data, not a real project", fill=(230, 230, 230), font=font)
    if hi in pipes or hi in mh:
        x = pipes[hi][1] if hi in pipes else mh[hi][1]
        x1 = pipes[hi][3] if hi in pipes else x
        cx, cy = (X(x) + X(x1)) / 2, Y(98.6)
        d.ellipse([cx - 70, cy - 90, cx + 70, cy + 90], outline=(235, 60, 50), width=3)
    img.save(os.path.join(out, f"{hi}.png"))

for k in list(mh) + list(pipes): draw(k)
print("pictures:", len(mh) + len(pipes))
