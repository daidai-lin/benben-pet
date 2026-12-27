#!/usr/bin/env python3
"""Crop the 8-pose design sheet into transparent PNG sprites.

Background removal: flood fill from the cell borders over near-white
pixels, so white parts inside the character (apron, headdress) survive.
"""
import os
from collections import deque

from PIL import Image

SRC = os.path.expanduser(
    "~/workspace/imagine_media/"
    "media-generation-create-a-desktop-pet-character-0-398c8a50-621c-4f45-a791-1946e062e36e.webp"
)
OUT = os.path.expanduser("~/workspace/benben-pet/assets")
os.makedirs(OUT, exist_ok=True)

# (name, col, row) in the 4x2 sheet
POSES = [
    ("idle", 0, 0), ("thinking", 1, 0), ("reading", 2, 0), ("working", 3, 0),
    ("happy", 0, 1), ("sleepy", 1, 1), ("dizzy", 2, 1), ("sulking", 3, 1),
]
# cell geometry on the 1600x1600 sheet, labels excluded
COL_X = [(0, 400), (400, 800), (800, 1200), (1200, 1600)]
ROW_Y = [(90, 775), (825, 1450)]


def remove_bg(img, tol=28):
    img = img.convert("RGBA")
    w, h = img.size
    px = img.load()
    seen = [[False] * w for _ in range(h)]
    q = deque()
    for x in range(w):
        q.append((x, 0)); q.append((x, h - 1))
    for y in range(h):
        q.append((0, y)); q.append((w - 1, y))
    while q:
        x, y = q.popleft()
        if seen[y][x]:
            continue
        r, g, b, a = px[x, y]
        if r < 255 - tol or g < 255 - tol or b < 255 - tol:
            continue
        seen[y][x] = True
        px[x, y] = (255, 255, 255, 0)
        for nx, ny in ((x+1, y), (x-1, y), (x, y+1), (x, y-1)):
            if 0 <= nx < w and 0 <= ny < h and not seen[ny][nx]:
                q.append((nx, ny))
    return img


sheet = Image.open(SRC).convert("RGB")
print("sheet", sheet.size)
for name, col, row in POSES:
    x0, x1 = COL_X[col]
    y0, y1 = ROW_Y[row]
    cell = sheet.crop((x0, y0, x1, y1))
    sprite = remove_bg(cell)
    bbox = sprite.getbbox()
    if bbox:
        # small padding, keep bottom edge as ground line
        pad = 6
        bbox = (max(0, bbox[0]-pad), max(0, bbox[1]-pad),
                min(sprite.width, bbox[2]+pad), min(sprite.height, bbox[3]+pad))
        sprite = sprite.crop(bbox)
    # normalize height to 640, keep aspect
    scale = 640 / sprite.height
    sprite = sprite.resize((round(sprite.width * scale), 640), Image.LANCZOS)
    path = os.path.join(OUT, name + ".png")
    sprite.save(path)
    print(name, sprite.size, path)
