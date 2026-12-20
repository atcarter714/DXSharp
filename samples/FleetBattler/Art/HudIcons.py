"""Draws FleetBattler's HUD icon sheet, Art/HudIcons.png.

Every icon is drawn from the vector shapes below at three sizes: 64, 32 and 16 pixels, one strip per size, so each size
gets its own stroke weight and outline instead of a blurred copy of the large one. Icons are white with grey secondary
parts and a dark outline; the game tints them, so one picture serves every colour the HUD uses.

Run from anywhere with Pillow and NumPy installed:  python3 HudIcons.py [output.png]
The order of ICONS is the order of HudSprite in Hud/HudSprites.cs; keep the two in step.
"""
import math
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

COLUMNS = 16
LEVELS = [(64, 1.0, 2.0, 0), (32, 1.15, 1.25, 256), (16, 1.45, 1.0, 384)]  # cell, stroke boost, outline px, strip top
SHEET = (1024, 448)
SUPER = 4
MAIN, SEC, DARK = 1.0, 0.58, 0.09


def rotate(points, angle, center=(32, 32)):
    c, s = math.cos(math.radians(angle)), math.sin(math.radians(angle))
    cx, cy = center
    return [(cx + (x - cx) * c - (y - cy) * s, cy + (x - cx) * s + (y - cy) * c) for x, y in points]


class Pen:
    """Paints shapes in 64-unit icon space into a supersampled coverage mask and grey-value image."""

    def __init__(self, cell, boost):
        self.cell, self.boost = cell, boost
        self.n = cell * SUPER
        self.k = self.n / 64
        self.cover = Image.new("L", (self.n, self.n), 0)
        self.value = Image.new("L", (self.n, self.n), 0)
        self.dc, self.dv = ImageDraw.Draw(self.cover), ImageDraw.Draw(self.value)

    @property
    def big(self):
        return self.cell >= 32

    def _p(self, points):
        return [(x * self.k, y * self.k) for x, y in points]

    def width(self, w):
        return max(1, round(w * self.boost * self.k))

    def _paint(self, draw_cover, draw_value, v):
        if v is None:  # erase: a real hole
            draw_cover(0)
            draw_value(0)
        else:
            draw_cover(255)
            draw_value(round(v * 255))

    def poly(self, points, v=MAIN):
        pts = self._p(points)
        self._paint(lambda c: self.dc.polygon(pts, fill=c), lambda c: self.dv.polygon(pts, fill=c), v)

    def circle(self, cx, cy, r, v=MAIN, grow=True):
        r = r + (0.25 * (self.boost - 1) * 4 if grow else 0)
        box = [(cx - r) * self.k, (cy - r) * self.k, (cx + r) * self.k, (cy + r) * self.k]
        self._paint(lambda c: self.dc.ellipse(box, fill=c), lambda c: self.dv.ellipse(box, fill=c), v)

    def ellipse(self, cx, cy, rx, ry, angle=0, v=MAIN):
        pts = [(cx + rx * math.cos(t), cy + ry * math.sin(t)) for t in np.linspace(0, 2 * math.pi, 48, endpoint=False)]
        self.poly(rotate(pts, angle, (cx, cy)), v)

    def rect(self, x0, y0, x1, y1, v=MAIN):
        self.poly([(x0, y0), (x1, y0), (x1, y1), (x0, y1)], v)

    def rrect(self, x0, y0, x1, y1, radius, v=MAIN):
        box = [x0 * self.k, y0 * self.k, x1 * self.k, y1 * self.k]
        rr = radius * self.k
        self._paint(lambda c: self.dc.rounded_rectangle(box, rr, fill=c),
                    lambda c: self.dv.rounded_rectangle(box, rr, fill=c), v)

    def line(self, points, w, v=MAIN, caps=True):
        pts = self._p(points)
        width = self.width(w)
        self._paint(lambda c: self.dc.line(pts, fill=c, width=width, joint="curve"),
                    lambda c: self.dv.line(pts, fill=c, width=width, joint="curve"), v)
        if caps:
            r = width / 2 / self.k
            for x, y in (points[0], points[-1]):
                self.circle(x, y, r, v, grow=False)

    def arc(self, cx, cy, r, a0, a1, w, v=MAIN, rx=None, ry=None, angle=0):
        rx, ry = rx or r, ry or r
        steps = max(8, int(abs(a1 - a0) / 6))
        pts = [(cx + rx * math.cos(math.radians(a)), cy + ry * math.sin(math.radians(a))) for a in np.linspace(a0, a1, steps)]
        self.line(rotate(pts, angle, (cx, cy)), w, v)

    def capsule(self, a, b, r, v=MAIN):
        self.line([a, b], 2 * r / self.boost, v)

    def arrowhead(self, tip, direction, size, v=MAIN):
        d = math.radians(direction)
        bx, by = tip[0] - size * math.cos(d), tip[1] - size * math.sin(d)
        nx, ny = -math.sin(d) * size * 0.75, math.cos(d) * size * 0.75
        self.poly([tip, (bx + nx, by + ny), (bx - nx, by - ny)], v)

    def star(self, cx, cy, r, v=MAIN):
        pts = []
        for i in range(8):
            rad = r if i % 2 == 0 else r * 0.32
            a = math.radians(i * 45 - 90)
            pts.append((cx + rad * math.cos(a), cy + rad * math.sin(a)))
        self.poly(pts, v)

    def finish(self, outline):
        cover = np.asarray(self.cover, dtype=np.float32) / 255 > 0.5
        value = np.asarray(self.value, dtype=np.float32) / 255
        radius = outline * SUPER
        grown = np.zeros_like(cover)
        ri = int(math.ceil(radius))
        padded = np.pad(cover, ri)
        for dy in range(-ri, ri + 1):
            for dx in range(-ri, ri + 1):
                if dx * dx + dy * dy <= radius * radius:
                    grown |= padded[ri + dy:ri + dy + self.n, ri + dx:ri + dx + self.n]
        rgb = np.where(cover, value, DARK)
        alpha = grown.astype(np.float32)
        a = alpha.reshape(self.cell, SUPER, self.cell, SUPER).mean(axis=(1, 3))
        premul = (alpha * rgb).reshape(self.cell, SUPER, self.cell, SUPER).mean(axis=(1, 3))
        grey = np.where(a > 0, premul / np.maximum(a, 1e-6), DARK)
        return np.clip(grey, 0, 1), a


# ---------------------------------------------------------------- the icons, in HudSprite order

def ore(p):
    p.poly([(8, 52), (14, 44), (30, 42), (48, 43), (56, 52), (50, 58), (14, 58)], SEC)
    p.poly([(25, 46), (25, 22), (32, 8), (39, 22), (39, 46)])
    p.poly(rotate([(11, 48), (11, 30), (17, 20), (23, 30), (23, 48)], -18, (17, 48)))
    p.poly(rotate([(41, 48), (41, 32), (47, 23), (53, 32), (53, 48)], 16, (47, 48)))
    if p.big:
        p.line([(32, 10), (32, 44)], 1.6, DARK, caps=False)
        p.line([(26, 23), (38, 23)], 1.2, DARK, caps=False)


def energy(p):
    p.poly([(38, 4), (13, 36), (29, 36), (23, 60), (51, 26), (35, 26), (43, 4)])


def science(p):
    for angle in (0, 60, 120):
        p.arc(32, 32, 0, 0, 360, 3.2, MAIN, rx=26, ry=9.5, angle=angle)
    p.circle(32, 32, 6.5)
    if p.big:
        p.circle(30, 30, 2, DARK)


def colony(p):
    # A domed settlement on its pad, centred in the cell like the other tab icons.
    p.poly([(32 + 24 * math.cos(math.radians(a)), 40 - 24 * math.sin(math.radians(a))) for a in range(0, 181, 6)])
    p.rect(4, 40, 60, 48, SEC)
    p.rect(12, 48, 18, 55, SEC)
    p.rect(46, 48, 52, 55, SEC)
    if p.big:
        p.arc(32, 40, 14, 200, 340, 1.4, DARK)
        p.line([(32, 17), (32, 40)], 1.4, DARK, caps=False)


def design(p):
    p.line([(8, 18), (8, 8), (18, 8)], 3.2, SEC)
    p.line([(46, 8), (56, 8), (56, 18)], 3.2, SEC)
    p.line([(8, 46), (8, 56), (18, 56)], 3.2, SEC)
    p.line([(46, 56), (56, 56), (56, 46)], 3.2, SEC)
    p.poly([(32, 10), (38, 26), (48, 40), (48, 47), (37, 44), (35, 52), (29, 52), (27, 44), (16, 47), (16, 40), (26, 26)])
    if p.big:
        p.line([(32, 18), (32, 42)], 1.4, DARK, caps=False)


def orders(p):
    p.rrect(13, 9, 51, 59, 4)
    p.rrect(23, 5, 41, 14, 2, SEC)
    for y in (24, 35, 46):
        p.rect(18, y - 3, 24, y + 3, DARK if p.big else SEC)
        p.line([(28, y), (45, y)], 2.4, DARK, caps=False)


def log(p):
    p.poly([(13, 5), (39, 5), (51, 17), (51, 59), (13, 59)])
    p.poly([(39, 5), (39, 17), (51, 17)], SEC)
    for y in (26, 35, 44) if p.big else (28, 42):
        p.line([(20, y), (44, y)], 2.4, DARK, caps=False)


def merge(p):
    p.line([(10, 12), (22, 12), (34, 32)], 4.5)
    p.line([(10, 52), (22, 52), (34, 32)], 4.5)
    p.line([(34, 32), (48, 32)], 4.5)
    p.arrowhead((60, 32), 0, 14)


def split(p):
    p.line([(6, 32), (24, 32)], 4.5)
    p.line([(24, 32), (36, 14), (46, 14)], 4.5)
    p.line([(24, 32), (36, 50), (46, 50)], 4.5)
    p.arrowhead((59, 14), 0, 13)
    p.arrowhead((59, 50), 0, 13)


def yard(p):
    p.rect(8, 8, 56, 14)
    for x in (8, 50):
        p.rect(x, 8, x + 6, 58)
        if p.big:
            for y in (18, 30, 42):
                p.line([(x, y), (x + 6, y + 8)], 1.2, DARK, caps=False)
    p.line([(32, 14), (32, 20)], 1.6, SEC, caps=False)
    p.poly([(32, 20), (38, 32), (39, 50), (35, 56), (29, 56), (25, 50), (26, 32)], SEC)
    if p.big:
        p.circle(32, 31, 2.3, DARK)


def build(p):
    p.capsule((16, 54), (38, 26), 3.6, SEC)
    head = rotate([(22, 12), (50, 12), (50, 24), (22, 24)], 38, (36, 18))
    p.poly(head)
    if p.big:
        p.line(rotate([(43, 12), (43, 24)], 38, (36, 18)), 1.4, DARK, caps=False)


def repair(p):
    p.capsule((16, 52), (38, 28), 4.2)
    p.circle(42, 22, 13)
    p.poly(rotate([(37, 2), (47, 2), (47, 22), (37, 22)], 45, (42, 22)), None)
    p.circle(42, 22, 4.5, None)


def retreat(p):
    p.arc(32, 31, 14, -90, 90, 5)
    p.line([(32, 17), (46, 17)], 5)
    p.line([(32, 45), (22, 45)], 5)
    p.arrowhead((8, 45), 180, 15)


def health(p):
    p.rrect(25, 9, 39, 55, 3)
    p.rrect(9, 25, 55, 39, 3)


def ship(p):
    p.poly([(32, 5), (39, 22), (40, 30), (54, 44), (54, 52), (40, 48), (37, 57), (27, 57), (24, 48), (10, 52), (10, 44), (24, 30), (25, 22)])
    p.ellipse(32, 24, 3.2, 6, 0, DARK)
    if p.big:
        p.rect(28, 50, 36, 53, SEC)


def chart(p):
    p.arc(32, 32, 0, 0, 360, 2.4, SEC, rx=26, ry=14, angle=-18)
    p.arc(32, 32, 0, 0, 360, 2.0, SEC, rx=14, ry=8, angle=-18)
    p.circle(32, 32, 7)
    a = math.radians(-35)
    x, y = rotate([(32 + 26 * math.cos(a), 32 + 14 * math.sin(a))], -18)[0]
    p.circle(x, y, 5)
    x, y = rotate([(32 + 14 * math.cos(2.4), 32 + 8 * math.sin(2.4))], -18)[0]
    p.circle(x, y, 3.4)


def route(p):
    pts = [((1 - t) ** 2 * 12 + 2 * t * (1 - t) * 14 + t * t * 50, (1 - t) ** 2 * 52 + 2 * t * (1 - t) * 10 + t * t * 18)
           for t in np.linspace(0.14, 0.82, 6)]
    for x, y in pts:
        p.circle(x, y, 2.6, SEC)
    p.circle(11, 53, 6)
    p.circle(11, 53, 2.6, DARK)
    p.poly([(50, 4), (60, 18), (50, 34), (40, 18)])


def signal(p):
    p.poly([(32, 28), (40, 58), (24, 58)], SEC)
    p.circle(32, 24, 5.5)
    for r in (13, 22):
        p.arc(32, 24, r, -45, 45, 3.6)
        p.arc(32, 24, r, 135, 225, 3.6)


def rally(p):
    p.ellipse(18, 57, 10, 3, 0, SEC)
    p.line([(18, 6), (18, 56)], 3.6, SEC)
    p.poly([(20, 8), (54, 14), (43, 23), (54, 32), (20, 30)])


def launch(p):
    p.poly([(26, 42), (38, 42), (32, 61)], SEC)
    p.poly([(23, 30), (16, 44), (24, 42)], SEC)
    p.poly([(41, 30), (48, 44), (40, 42)], SEC)
    p.poly([(32, 3), (41, 16), (41, 42), (23, 42), (23, 16)])
    p.circle(32, 22, 4, DARK)


def person(p, x, y, scale, v):
    p.circle(x, y - 13 * scale, 7 * scale, v)
    p.poly([(x - 13 * scale, y + 14 * scale), (x - 13 * scale, y + 6 * scale), (x - 8 * scale, y - 2 * scale),
            (x + 8 * scale, y - 2 * scale), (x + 13 * scale, y + 6 * scale), (x + 13 * scale, y + 14 * scale)], v)


def crew(p):
    person(p, 41, 31, 0.92, SEC)
    person(p, 25, 38, 1.0, MAIN)


def play(p):
    p.poly([(19, 10), (52, 32), (19, 54)])


def pause(p):
    p.rrect(16, 11, 28, 53, 2)
    p.rrect(36, 11, 48, 53, 2)


def flyby(p):
    p.circle(26, 36, 13, SEC)
    p.arc(26, 36, 21, 120, 340, 4.2)
    a = math.radians(340)
    tip = (26 + 21 * math.cos(a) + 9 * math.cos(a + math.pi / 2), 36 + 21 * math.sin(a) + 9 * math.sin(a + math.pi / 2))
    p.arrowhead(tip, 340 + 90, 13)


def target(p):
    p.arc(32, 32, 19, 0, 360, 3.6)
    for a in (0, 90, 180, 270):
        c, s = math.cos(math.radians(a)), math.sin(math.radians(a))
        p.line([(32 + 10 * c, 32 + 10 * s), (32 + 28 * c, 32 + 28 * s)], 3.6)
    p.circle(32, 32, 3.4)


def link(p):
    for a, b in (((14, 44), (28, 30)), ((36, 34), (50, 20))):
        p.capsule(a, b, 10)
        p.capsule(a, b, 4.2, None)


def food(p):
    p.line([(32, 60), (32, 14)], 3.2, SEC)
    for i, y in enumerate((46, 37, 28)):
        p.ellipse(25, y, 4.5, 8, -40, MAIN)
        p.ellipse(39, y, 4.5, 8, 40, MAIN)
    p.ellipse(32, 14, 4.5, 8.5, 0, MAIN)


def population(p):
    person(p, 15, 38, 0.72, SEC)
    person(p, 49, 38, 0.72, SEC)
    person(p, 32, 36, 1.0, MAIN)


# structures, in PlanetFacility order

def mine(p):
    p.rect(6, 52, 58, 58, SEC)
    p.line([(18, 52), (32, 9), (46, 52)], 3.6, MAIN)
    if p.big:
        for y0, y1 in ((22, 34), (34, 46)):
            xa, xb = 32 - (y0 - 9) * 14 / 43, 32 + (y1 - 9) * 14 / 43
            p.line([(xa, y0), (xb, y1)], 1.8, SEC, caps=False)
            p.line([(64 - xa, y0), (64 - xb, y1)], 1.8, SEC, caps=False)
    p.circle(32, 9, 4.2)
    p.line([(32, 13), (32, 44)], 2.2, MAIN)
    p.poly([(28, 44), (36, 44), (32, 52)])


def lab(p):
    p.rect(26, 6, 38, 10)
    p.rect(28, 9, 36, 24)
    p.poly([(28, 22), (36, 22), (53, 51), (49, 58), (15, 58), (11, 51)])
    p.poly([(19, 40), (45, 40), (53, 51), (49, 58), (15, 58), (11, 51)], SEC)
    if p.big:
        p.circle(26, 49, 2.6, DARK)
        p.circle(36, 46, 2.0, DARK)
        p.circle(33, 53, 1.6, DARK)


def depot(p):
    for x0 in (8, 34):
        p.rect(x0, 34, x0 + 22, 56)
        if p.big:
            p.line([(x0 + 2, 45), (x0 + 20, 45)], 1.6, DARK, caps=False)
            p.line([(x0 + 11, 36), (x0 + 11, 54)], 1.6, DARK, caps=False)
    p.arc(32, 30, 16, 200, 330, 3.6, SEC)
    a = math.radians(330)
    p.arrowhead((32 + 16 * math.cos(a) + 3, 30 + 16 * math.sin(a) + 9), 70, 11, SEC)


def solar(p):
    p.line([(32, 6), (32, 58)], 3.2, SEC)
    for x0 in (7, 37):
        p.rect(x0, 13, x0 + 20, 51)
        if p.big:
            p.line([(x0 + 10, 13), (x0 + 10, 51)], 1.4, DARK, caps=False)
            for y in (22.5, 32, 41.5):
                p.line([(x0, y), (x0 + 20, y)], 1.4, DARK, caps=False)


def habitat(p):
    p.line([(3, 32), (12, 32)], 2.6, SEC)
    p.line([(52, 32), (61, 32)], 2.6, SEC)
    p.rect(14, 17, 48, 47)
    p.ellipse(14, 32, 6, 15, 0, MAIN)
    p.ellipse(48, 32, 6, 15, 0, SEC)
    for y in (24, 32, 40) if p.big else (27, 37):
        p.line([(14, y), (44, y)], 1.8, DARK, caps=False)


def observatory(p):
    p.rect(10, 42, 54, 56, SEC)
    p.circle(32, 42, 18)
    p.rect(12, 42, 52, 56, SEC)
    p.capsule((34, 30), (50, 12), 3.6)
    if p.big:
        p.line([(32, 25), (32, 42)], 1.8, DARK, caps=False)
    p.star(14, 14, 7)


def skimmer(p):
    pts = [(32 + 34 * math.cos(t), 78 + 34 * math.sin(t)) for t in np.linspace(math.pi, 2 * math.pi, 40)]
    pts = [(x, min(y, 58)) for x, y in pts if y <= 58]
    p.poly(pts + [(pts[-1][0], 58), (pts[0][0], 58)], SEC)
    if p.big:
        p.arc(32, 78, 28, 215, 325, 1.6, DARK)
    for y in (39, 32):
        p.circle(32, y, 2.4, SEC)
    p.poly([(16, 6), (48, 6), (38, 25), (26, 25)])
    if p.big:
        p.line([(22, 13), (42, 13)], 1.4, DARK, caps=False)


def surface_store(p):
    p.poly([(6, 29), (32, 9), (58, 29)], SEC)
    p.rect(11, 28, 53, 57)
    p.rect(25, 38, 39, 57, DARK if p.big else SEC)
    if p.big:
        for y in (43, 48, 53):
            p.line([(25, y), (39, y)], 1.0, SEC, caps=False)


def orbital_store(p):
    p.rect(5, 30, 59, 34, SEC)
    for x in (14, 32, 50):
        p.circle(x, 32, 9.5)
        if p.big:
            p.arc(x, 32, 0, 0, 360, 1.3, DARK, rx=9.5, ry=3)


def soletta(p):
    p.arc(56, 32, 40, 143, 217, 6.5)
    p.circle(48, 32, 9, SEC)
    for y in (12, 32, 52):
        x = 56 - math.sqrt(40 * 40 - (y - 32) ** 2) + 5
        p.line([(x, y), (40, 32 + (y - 32) * 0.25)], 2.0, MAIN, caps=False)


def platform(p):
    hexagon = [(32 + 22 * math.cos(math.radians(a)), 44 + 12 * math.sin(math.radians(a))) for a in range(0, 360, 60)]
    p.poly(hexagon, SEC)
    p.rect(26, 6, 30, 32)
    p.rect(34, 6, 38, 32)
    p.circle(32, 36, 11)
    if p.big:
        p.circle(32, 36, 3, DARK)


def mass_driver(p):
    p.capsule((10, 52), (52, 14), 4.2, SEC)
    if p.big:
        for t in (0.2, 0.4, 0.6, 0.8):
            x, y = 10 + 42 * t, 52 - 38 * t
            p.line([(x - 4, y - 4.5), (x + 4, y + 4.5)], 1.8, MAIN, caps=False)
    p.rect(4, 50, 22, 59)
    p.circle(55, 11, 5.2)


def hydroponics(p):
    p.arc(32, 32, 24, 0, 360, 4, SEC)
    leaf = [(18, 46)] + [(18 + 28 * t + 9 * math.sin(math.pi * t), 46 - 28 * t + 9 * math.sin(math.pi * t)) for t in np.linspace(0, 1, 12)] + \
           [(18 + 28 * t - 9 * math.sin(math.pi * t), 46 - 28 * t - 9 * math.sin(math.pi * t)) for t in np.linspace(1, 0, 12)]
    p.poly(leaf)
    if p.big:
        p.line([(20, 44), (44, 20)], 1.4, DARK, caps=False)


def greenhouse(p):
    p.rect(5, 50, 59, 58, SEC)
    p.circle(32, 50, 26)
    p.rect(4, 50, 60, 58, SEC)
    if p.big:
        for a in (215, 250, 290, 325):
            r = math.radians(a)
            p.line([(32, 50), (32 + 26 * math.cos(r), 50 + 26 * math.sin(r))], 1.3, DARK, caps=False)
        p.arc(32, 50, 15, 180, 360, 1.3, DARK)
    p.ellipse(27, 42, 3.5, 6, -35, SEC)
    p.ellipse(37, 42, 3.5, 6, 35, SEC)


def bioreactor(p):
    p.line([(48, 26), (58, 26), (58, 58)], 3, SEC, caps=False)
    p.rect(14, 14, 48, 54)
    p.ellipse(31, 54, 17, 5, 0, MAIN)
    p.ellipse(31, 14, 17, 5, 0, SEC)
    p.rect(17, 32, 45, 51, SEC)
    p.ellipse(31, 51, 14, 4, 0, SEC)
    for x, y, r in ((24, 42, 3), (35, 37, 2.4), (30, 47, 2)):
        p.circle(x, y, r, MAIN if p.big else SEC)


def datacenter(p):
    p.rrect(13, 5, 51, 59, 3)
    slots = (10, 22, 34, 46) if p.big else (10, 26, 42)
    for i, y in enumerate(slots):
        h = 8 if p.big else 10
        p.rect(17, y, 47, y + h, DARK)
        p.circle(41, y + h / 2, 2.1 if p.big else 2.8, MAIN if i % 2 == 0 else SEC)
        if p.big:
            p.line([(20, y + 4), (32, y + 4)], 1.3, SEC, caps=False)


def compute_station(p):
    # A truss of racks between two radiator wings.
    p.rect(26, 18, 38, 46)
    for y in ((22, 30, 38) if p.big else (24, 36)):
        p.rect(28, y, 36, y + 4, DARK)
    p.poly([(6, 14), (22, 20), (22, 44), (6, 50)], SEC)
    p.poly([(58, 14), (42, 20), (42, 44), (58, 50)], SEC)
    if p.big:
        for x in (11, 16, 48, 53):
            p.line([(x, 18 if x < 32 else 18), (x, 46)], 1.2, DARK, caps=False)
    p.line([(32, 6), (32, 18)], 2.4 if p.big else 3)
    p.circle(32, 6, 2.6 if p.big else 3.2)


# ship modules and supplies

def kinetic(p):
    for x, y in ((16, 30), (32, 22), (48, 30)):
        p.poly([(x - 5, y + 26), (x - 5, y + 2), (x, y - 10), (x + 5, y + 2), (x + 5, y + 26)])
        if p.big:
            p.line([(x - 5, y + 20), (x + 5, y + 20)], 1.4, DARK, caps=False)


def missile(p):
    p.poly(rotate([(24, 46), (18, 58), (24, 54), (28, 54)], 45, (32, 32)), SEC)
    p.poly(rotate([(40, 46), (46, 58), (40, 54), (36, 54)], 45, (32, 32)), SEC)
    p.poly(rotate([(27, 52), (27, 18), (32, 6), (37, 18), (37, 52)], 45, (32, 32)))
    p.circle(13, 51, 3.2, SEC)
    p.circle(6, 58, 2.4, SEC)


def laser(p):
    p.rrect(4, 22, 20, 42, 3, SEC)
    p.poly([(18, 26), (26, 29), (26, 35), (18, 38)])
    p.line([(26, 32), (52, 32)], 4)
    p.star(54, 32, 9)


def armor(p):
    p.poly([(32, 5), (54, 13), (52, 36), (32, 59), (12, 36), (10, 13)])
    if p.big:
        p.line([(12, 24), (52, 24)], 1.6, DARK, caps=False)
        p.line([(14, 38), (50, 38)], 1.6, DARK, caps=False)
        for x, y in ((18, 16), (46, 16), (32, 12)):
            p.circle(x, y, 1.8, SEC)


def shield(p):
    p.arc(32, 44, 26, 196, 344, 4)
    p.arc(32, 44, 17, 200, 340, 3, SEC)
    p.poly([(32, 38), (38, 54), (32, 51), (26, 54)])


def computer(p):
    for i in range(4):
        o = 22 + i * 7
        p.line([(o, 8), (o, 18)], 2.4, SEC, caps=False)
        p.line([(o, 46), (o, 56)], 2.4, SEC, caps=False)
        p.line([(8, o), (18, o)], 2.4, SEC, caps=False)
        p.line([(46, o), (56, o)], 2.4, SEC, caps=False)
    p.rrect(16, 16, 48, 48, 3)
    p.rect(24, 24, 40, 40, DARK if p.big else SEC)


def drive(p):
    p.poly([(16, 42), (48, 42), (32, 62)], SEC)
    p.poly([(24, 42), (40, 42), (32, 54)])
    p.poly([(24, 6), (40, 6), (40, 16), (49, 40), (15, 40), (24, 16)])
    if p.big:
        p.line([(24, 16), (40, 16)], 1.4, DARK, caps=False)


def propellant(p):
    p.circle(32, 40, 16)
    p.poly([(32, 4), (18, 33), (46, 33)])
    if p.big:
        p.arc(32, 40, 10, 100, 170, 2.2, SEC)


ICONS = [
    ore, energy, science, colony, design, orders, log, merge, split, yard, build, repair, retreat, health, ship, chart,
    route, signal, rally, launch, crew, play, pause, flyby, target, link, food, population,
    mine, lab, depot, solar, habitat, observatory, skimmer, surface_store, orbital_store, soletta, platform,
    mass_driver, hydroponics, greenhouse, bioreactor, datacenter, compute_station,
    kinetic, missile, laser, armor, shield, computer, drive, propellant,
]


def main():
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).with_name("HudIcons.png")
    sheet = np.zeros((SHEET[1], SHEET[0], 4), dtype=np.float32)
    sheet[..., :3] = DARK
    for cell, boost, outline, top in LEVELS:
        for index, draw in enumerate(ICONS):
            pen = Pen(cell, boost)
            draw(pen)
            grey, alpha = pen.finish(outline)
            x, y = (index % COLUMNS) * cell, top + (index // COLUMNS) * cell
            sheet[y:y + cell, x:x + cell, 0:3] = grey[..., None]
            sheet[y:y + cell, x:x + cell, 3] = alpha
    Image.fromarray(np.round(sheet * 255).astype(np.uint8), "RGBA").save(out, optimize=True)
    print(f"{len(ICONS)} icons -> {out}")


if __name__ == "__main__":
    main()
