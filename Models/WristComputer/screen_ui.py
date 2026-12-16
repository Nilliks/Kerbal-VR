"""Draws the mock touch-screen layout for the wrist unit (1024x640)."""
import sys
from PIL import Image, ImageDraw, ImageFont

W, H = 1024, 640
out = sys.argv[1]
PAGE = sys.argv[2] if len(sys.argv) > 2 else "SUIT"
B = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"
R = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
M = "/usr/share/fonts/truetype/dejavu/DejaVuSansMono-Bold.ttf"
f = lambda p, s: ImageFont.truetype(p, s)

BG = (9, 16, 28)
PANEL = (18, 30, 48)
LINE = (44, 70, 100)
CYAN = (96, 214, 235)
AMBER = (255, 176, 46)
ORANGE = (255, 120, 40)
GREENOK = (120, 230, 140)
RED = (255, 84, 70)
TXT = (222, 236, 245)
DIM = (120, 150, 175)

img = Image.new("RGB", (W, H), BG)
d = ImageDraw.Draw(img)

# header
d.rectangle([0, 0, W, 62], fill=PANEL)
d.rectangle([0, 62, W, 65], fill=ORANGE)
d.text((22, 14), "JEBEDIAH KERMAN", font=f(B, 30), fill=TXT)
d.text((370, 22), "PILOT  ★★★", font=f(R, 22), fill=DIM)
d.text((W - 300, 18), "MET 00:14:32", font=f(M, 26), fill=CYAN)
d.ellipse([W - 52, 20, W - 28, 44], fill=GREENOK)

# gauges (left column)
def gauge(y, label, frac, value, sub, col):
    x0, x1 = 22, 470
    d.rounded_rectangle([x0, y, x1, y + 118], 14, fill=PANEL, outline=LINE, width=2)
    d.text((x0 + 16, y + 10), label, font=f(B, 24), fill=DIM)
    d.text((x1 - 16, y + 6), value, font=f(M, 34), fill=TXT, anchor="ra")
    bx0, by0, bx1, by1 = x0 + 16, y + 56, x1 - 16, y + 86
    d.rounded_rectangle([bx0, by0, bx1, by1], 8, fill=(6, 10, 18), outline=LINE, width=2)
    n = 20
    seg = (bx1 - bx0 - 8) / n
    for i in range(n):
        if i < round(frac * n):
            d.rectangle([bx0 + 5 + i * seg, by0 + 5, bx0 + 5 + (i + 1) * seg - 4, by1 - 5], fill=col)
    d.text((x0 + 16, y + 90), sub, font=f(R, 19), fill=DIM)

gauge(82, "JETPACK FUEL", 0.85, "85%", "EVA propellant  4.25 / 5.00", CYAN)
gauge(212, "OXYGEN", 0.6, "2h 14m", "Life support  (shown with Kerbalism etc.)", GREENOK)
gauge(342, "SUIT POWER", 0.3, "30%", "Electric charge  low", AMBER)

# small status row
d.rounded_rectangle([22, 472, 470, 548], 14, fill=PANEL, outline=LINE, width=2)
for i, (k, v, c) in enumerate([("PRESS", "101 kPa", TXT), ("TEMP", "21°C", TXT), ("RAD", "0.02", GREENOK)]):
    x = 40 + i * 148
    d.text((x, 480), k, font=f(B, 18), fill=DIM)
    d.text((x, 504), v, font=f(M, 28), fill=c)

# buttons (right, 2 x 3)
btns = [("HELMET", "ON", CYAN), ("INVENTORY", "", TXT), ("LAMP", "OFF", DIM),
        ("JETPACK", "ON", CYAN), ("CHUTE", "READY", TXT), ("PLANT FLAG", "", TXT)]
bx, by, bw, bh, gap = 494, 82, 248, 144, 12
for i, (name, state, col) in enumerate(btns):
    c, r = i % 2, i // 2
    x0, y0 = bx + c * (bw + gap), by + r * (bh + gap)
    active = state == "ON"
    d.rounded_rectangle([x0, y0, x0 + bw, y0 + bh], 18, fill=(24, 52, 74) if active else PANEL,
                        outline=CYAN if active else LINE, width=4 if active else 2)
    cx = x0 + bw / 2
    # simple icon
    ix, iy = cx, y0 + 48
    ic = col if state else TXT
    if name == "HELMET":
        d.ellipse([ix - 30, iy - 30, ix + 30, iy + 30], outline=ic, width=5)
        d.rounded_rectangle([ix - 18, iy - 12, ix + 18, iy + 10], 8, fill=ic)
    elif name == "INVENTORY":
        d.rounded_rectangle([ix - 32, iy - 20, ix + 32, iy + 28], 6, outline=ic, width=5)
        d.rectangle([ix - 12, iy - 32, ix + 12, iy - 20], outline=ic, width=5)
        d.line([ix - 32, iy, ix + 32, iy], fill=ic, width=4)
    elif name == "LAMP":
        d.polygon([(ix - 30, iy - 10), (ix - 6, iy - 22), (ix - 6, iy + 22), (ix - 30, iy + 10)], outline=ic, width=5)
        for dy in (-22, 0, 22):
            d.line([ix + 6, iy + dy * 0.5, ix + 32, iy + dy], fill=ic, width=5)
    elif name == "JETPACK":
        d.rounded_rectangle([ix - 22, iy - 30, ix + 22, iy + 14], 8, outline=ic, width=5)
        d.polygon([(ix - 16, iy + 18), (ix - 4, iy + 18), (ix - 10, iy + 34)], fill=ic)
        d.polygon([(ix + 4, iy + 18), (ix + 16, iy + 18), (ix + 10, iy + 34)], fill=ic)
    elif name == "CHUTE":
        d.pieslice([ix - 34, iy - 30, ix + 34, iy + 30], 180, 360, outline=ic, width=5)
        d.line([ix - 34, iy, ix, iy + 30], fill=ic, width=4)
        d.line([ix + 34, iy, ix, iy + 30], fill=ic, width=4)
        d.line([ix, iy, ix, iy + 30], fill=ic, width=4)
    else:
        d.line([ix - 20, iy - 30, ix - 20, iy + 32], fill=ic, width=6)
        d.polygon([(ix - 16, iy - 28), (ix + 30, iy - 16), (ix - 16, iy - 2)], fill=ic)
    d.text((cx, y0 + 92), name, font=f(B, 23), fill=TXT, anchor="ma")
    if state:
        d.text((cx, y0 + 118), state, font=f(M, 18), fill=col, anchor="ma")

if PAGE == "MODS":
    d.rectangle([0, 66, W, 563], fill=BG)
    # readouts that installed mods add (left)
    d.rounded_rectangle([22, 82, 470, 548], 14, fill=PANEL, outline=LINE, width=2)
    d.text((38, 92), "KERBALISM", font=f(B, 24), fill=ORANGE)
    d.text((454, 96), "readouts", font=f(R, 19), fill=DIM, anchor="ra")
    rows = [("Food", 0.72, "3d 4h", GREENOK), ("Water", 0.55, "2d 1h", GREENOK),
            ("CO₂ scrubber", 0.9, "OK", CYAN), ("Stress", 0.18, "18%", GREENOK),
            ("Radiation", 0.35, "0.02 rad/h", AMBER)]
    for i, (k, fr, v, c) in enumerate(rows):
        y = 136 + i * 80
        d.text((38, y), k, font=f(B, 22), fill=TXT)
        d.text((454, y - 2), v, font=f(M, 24), fill=TXT, anchor="ra")
        d.rounded_rectangle([38, y + 34, 454, y + 54], 6, fill=(6, 10, 18), outline=LINE, width=2)
        d.rounded_rectangle([42, y + 38, 42 + (408 * fr), y + 50], 4, fill=c)
    # actions that installed mods add (right)
    acts = [("KERBALISM", "Suit monitor"), ("KERBALISM", "Take sample"),
            ("KIS", "Open backpack"), ("EVA FOLLOWER", "Follow me"),
            ("CHATTERER", "Mute radio")]
    for i, (modname, act) in enumerate(acts):
        y0 = 82 + i * 82
        d.rounded_rectangle([494, y0, 1002, y0 + 70], 14, fill=PANEL, outline=LINE, width=2)
        d.text((514, y0 + 8), modname, font=f(B, 16), fill=ORANGE)
        d.text((514, y0 + 30), act, font=f(B, 26), fill=TXT)
        d.polygon([(966, y0 + 22), (984, y0 + 35), (966, y0 + 48)], fill=CYAN)
    d.text((748, 500), "▼  more", font=f(B, 22), fill=DIM, anchor="ma")
    d.text((748, 530), "Buttons appear here for whatever mods you have", font=f(R, 17), fill=DIM, anchor="ma")

# footer tabs
d.rectangle([0, 566, W, H], fill=PANEL)
d.rectangle([0, 564, W, 566], fill=LINE)
tabs = ["SUIT", "ACTIONS", "SCIENCE", "MAP", "MODS"]
sel = tabs.index(PAGE)
tw = W / len(tabs)
for i, t in enumerate(tabs):
    if i == sel:
        d.rectangle([i * tw, 566, (i + 1) * tw, H], fill=(24, 52, 74))
        d.rectangle([i * tw, 566, (i + 1) * tw, 572], fill=ORANGE)
    d.text((i * tw + tw / 2, 588), t, font=f(B, 24), fill=TXT if i == sel else DIM, anchor="ma")

img.save(out)
