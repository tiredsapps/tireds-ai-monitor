"""Draw AI Monitor's icon (a neon ring gauge) as a multi-size .ico. usage: python -I make_icon.py OUT.ico"""
import sys
from PIL import Image, ImageDraw, ImageFilter
S = 256
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
bg = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(bg).rounded_rectangle([8, 8, S - 8, S - 8], 56, fill=(8, 14, 32, 255))
img.alpha_composite(bg)
glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(glow)
box = [44, 44, S - 44, S - 44]
d.arc(box, 135, 405, fill=(255, 255, 255, 30), width=22)
for i in range(60):                       # gradient cyan -> violet along the arc
    a0 = 135 + i * 3.5; t = i / 59
    col = (int(0 + t * 180), int(229 - t * 152), 255, 255)
    d.arc(box, a0, a0 + 4.5, fill=col, width=22)
img.alpha_composite(glow.filter(ImageFilter.GaussianBlur(9)))
img.alpha_composite(glow)
ImageDraw.Draw(img).ellipse([S/2 - 16, S/2 - 16, S/2 + 16, S/2 + 16], fill=(234, 255, 255, 255))
img.save(sys.argv[1], sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print("ok")
