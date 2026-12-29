# The mod's own icon and banner: a map with places found (green), left (gold) and a link between game and tracker.
from PIL import Image, ImageDraw, ImageFont
import os, sys
here = os.path.dirname(os.path.abspath(__file__)); out = os.path.join(here, '..', 'Package')
K = 4
INK, PAPER, LINE = (22, 30, 38), (38, 54, 62), (62, 86, 96)
GREEN, GOLD, WHITE = (92, 214, 130), (246, 190, 72), (240, 244, 242)

def grid(d, x, y, w, h, step):
    for i in range(int(x), int(x + w) + 1, step): d.line([(i, y), (i, y + h)], fill=LINE, width=K)
    for j in range(int(y), int(y + h) + 1, step): d.line([(x, j), (x + w, j)], fill=LINE, width=K)

def mark(d, x, y, r, done):
    c = GREEN if done else GOLD
    d.rounded_rectangle([x - r, y - r, x + r, y + r], radius=r // 3, fill=c, outline=INK, width=max(K, r // 6))
    if done: d.line([(x - r * .5, y), (x - r * .1, y + r * .42), (x + r * .55, y - r * .42)], fill=INK, width=max(K, r // 3), joint='curve')

def icon():
    s = 256 * K; im = Image.new('RGB', (s, s), INK); d = ImageDraw.Draw(im)
    d.rounded_rectangle([14 * K, 14 * K, s - 14 * K, s - 14 * K], radius=34 * K, fill=PAPER)
    grid(d, 40 * K, 40 * K, 176 * K, 176 * K, 44 * K)
    path = [(66, 186), (106, 126), (156, 150), (190, 74)]
    d.line([(x * K, y * K) for x, y in path], fill=WHITE, width=9 * K, joint='curve')
    for i, (x, y) in enumerate(path): mark(d, x * K, y * K, (27 if i < 3 else 33) * K, i < 3)
    im.resize((256, 256), Image.LANCZOS).save(os.path.join(out, 'icon.png'))

def banner():
    w, h = 1050 * K, 300 * K; im = Image.new('RGB', (w, h), INK); d = ImageDraw.Draw(im)
    grid(d, 0, 0, w, h, 50 * K)
    d.rectangle([0, 0, 640 * K, h], fill=INK)
    path = [(700, 220), (770, 130), (860, 180), (930, 90), (1000, 150)]
    d.line([(x * K, y * K) for x, y in path], fill=WHITE, width=9 * K, joint='curve')
    for i, (x, y) in enumerate(path): mark(d, x * K, y * K, 26 * K, i < 3)
    big = ImageFont.truetype('segoeuib.ttf', 74 * K); small = ImageFont.truetype('segoeui.ttf', 28 * K)
    d.text((52 * K, 28 * K), 'Hutch Tracker', font=big, fill=WHITE)
    d.text((52 * K, 108 * K), 'Connector', font=big, fill=WHITE)
    d.text((56 * K, 216 * K), "Hutch's ALTTPR Tracker follows your game", font=small, fill=GREEN)
    im.resize((1050, 300), Image.LANCZOS).save(os.path.join(out, 'banner.png'))

icon(); banner()
