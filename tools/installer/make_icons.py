"""Draws the ribbon icons (a green tick on a blue square) for the Revit button."""
import sys
from PIL import Image, ImageDraw

out = sys.argv[1]
for size in (16, 32):
    s = size * 4
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([2, 2, s - 3, s - 3], radius=s // 6, fill=(31, 95, 168, 255))
    w = max(4, s // 9)
    d.line([(s * 0.24, s * 0.52), (s * 0.43, s * 0.72), (s * 0.78, s * 0.30)], fill=(255, 255, 255, 255), width=w, joint="curve")
    img.resize((size, size), Image.LANCZOS).save(f"{out}/check{size}.png")
