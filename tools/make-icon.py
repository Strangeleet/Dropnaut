"""Draws the app icon: an eyedropper letting a drop fall. The drop is the app's mark: the
squared body of a chat bubble with two bars, and for a tail the thread of liquid it fell from.
Everything is drawn from shapes at a large size and scaled down, so each size comes out sharp.

Needs Python with Pillow. From the repository folder:

    python tools/make-icon.py src/DropPilot.App/Assets [preview.png]

Writes app.ico (16 to 256 px: the drop alone up to 24 px, the whole drawing from 32 px),
app-256.png (the whole icon) and app-mark.png (the drop alone, for small spots in the window).
The optional preview shows every size over a dark and a light background.
"""
import io
import math
import struct
import sys

from PIL import Image, ImageDraw

MASTER = 2048                      # every size is drawn at this size and scaled down
LIGHT, DEEP = (176, 148, 255), (116, 82, 255)   # the purple runs from light (top right) to deep
TILE_TOP, TILE_BOTTOM, TILE_EDGE = (33, 29, 56), (14, 15, 22), (58, 51, 96)
WHITE = (255, 255, 255)
ICO_SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)
MARK_UP_TO = 24                    # at these sizes only the drop is legible
COMPACT_UP_TO = 48                 # up to here the drawing is larger and loses its fine detail
DROP = (384, 440)                  # width and height of the drop, in the units the shapes use
MARK = (384, 392, 0.23)            # the drop on its own: a shorter tail leaves more room for the body


def bezier(p0, p1, p2, p3, steps=40):
    points = []
    for i in range(steps + 1):
        t = i / steps
        a, b, c, d = (1 - t) ** 3, 3 * (1 - t) ** 2 * t, 3 * (1 - t) * t ** 2, t ** 3
        points.append((a * p0[0] + b * p1[0] + c * p2[0] + d * p3[0], a * p0[1] + b * p1[1] + c * p2[1] + d * p3[1]))
    return points


def arc(cx, cy, r, start, end, steps=24):
    return [(cx + r * math.cos(math.radians(start + (end - start) * i / steps)),
             cy + r * math.sin(math.radians(start + (end - start) * i / steps))) for i in range(steps + 1)]


def rounded(x0, y0, x1, y1, r):
    r = min(r, (x1 - x0) / 2, (y1 - y0) / 2)
    return (arc(x1 - r, y0 + r, r, -90, 0) + arc(x1 - r, y1 - r, r, 0, 90)
            + arc(x0 + r, y1 - r, r, 90, 180) + arc(x0 + r, y0 + r, r, 180, 270))


def drop(width, height, tail=0.32):
    """The drop, point up: the squared body of a chat bubble, and for a tail the thread of
    liquid it has just let go of. Returns the shapes that make it up."""
    w, h = width, height
    top = tail * h                 # where the body starts
    neck = 0.27 * w                # half the width of the tail where it meets the body
    body = rounded(0, top, w, h, 0.21 * w)
    tail = (bezier((w / 2, 0), (w * 0.53, h * 0.17), (w * 0.60, top), (w / 2 + neck, top + 2))
            + [(w / 2 + neck, top + 0.1 * h), (w / 2 - neck, top + 0.1 * h)]
            + bezier((w / 2 - neck, top + 2), (w * 0.40, top), (w * 0.47, h * 0.17), (w / 2, 0)))
    return [body, tail]


def bars(width, height, tail=0.32):
    w, h = width, height
    top = tail * h
    bar, gap = 0.12 * w, 0.115 * w
    y0, y1 = top + 0.27 * (h - top), top + 0.70 * (h - top)
    return [rounded(w / 2 - gap - bar, y0, w / 2 - gap, y1, bar * 0.2),
            rounded(w / 2 + gap, y0, w / 2 + gap + bar, y1, bar * 0.2)]


def dropper(window):
    """Upright, bulb on top, centred on x = 0. Returns (solid shapes, cut-outs, tip)."""
    bulb = rounded(-98, 0, 98, 256, 98)
    collar = rounded(-152, 226, 152, 296, 35)
    tube = [(-74, 286), (74, 286), (74, 500)] + bezier((74, 500), (74, 556), (33, 560), (33, 612), 16)         + arc(0, 640, 33, 0, 180, 16) + bezier((-33, 612), (-33, 560), (-74, 556), (-74, 500), 16)
    # The empty part of the glass. The liquid lies level, so against the tilted tube its
    # surface runs at a slant.
    glass = arc(22, 346, 16, -90, 0, 8) + [(38, 418), (-38, 494)] + arc(-22, 346, 16, 180, 270, 8)
    return [bulb, collar, tube], ([glass] if window else []), (0, 673)


def turned(points, degrees, dx=0.0, dy=0.0):
    c, s = math.cos(math.radians(degrees)), math.sin(math.radians(degrees))
    return [(x * c - y * s + dx, x * s + y * c + dy) for x, y in points]


def composition(window):
    """The dropper tilted to the upper right and the drop under its tip."""
    solids, cuts, tip = dropper(window)
    solids = [turned(shape, 45) for shape in solids]
    cuts = [turned(shape, 45) for shape in cuts]
    tip = turned([tip], 45)[0]
    w, h = DROP
    left, top = tip[0] - w / 2, tip[1] + 30
    moved = lambda shape: [(x + left, y + top) for x, y in shape]
    return solids + [moved(shape) for shape in drop(w, h)], cuts, [moved(bar) for bar in bars(w, h)]


def fitted(groups, size, box):
    """Scales and centres every shape of the groups into the middle `box` share of the canvas."""
    xs = [x for group in groups for shape in group for x, _ in shape]
    ys = [y for group in groups for shape in group for _, y in shape]
    scale = size * box / max(max(xs) - min(xs), max(ys) - min(ys))
    dx = size / 2 - scale * (max(xs) + min(xs)) / 2
    dy = size / 2 - scale * (max(ys) + min(ys)) / 2
    return [[[(x * scale + dx, y * scale + dy) for x, y in shape] for shape in group] for group in groups]


def gradient(size, start, end, diagonal):
    """A square that fades from `start` to `end`: from top right to bottom left, or top to bottom."""
    small = 128
    data = []
    for y in range(small):
        for x in range(small):
            t = ((small - 1 - x) + y) / (2 * (small - 1)) if diagonal else y / (small - 1)
            data.append(tuple(round(a + (b - a) * t) for a, b in zip(start, end)))
    image = Image.new("RGB", (small, small))
    image.putdata(data)
    return image.resize((size, size), Image.BICUBIC)


def paint(solids, cuts, whites, tile):
    size = MASTER
    image = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    if tile:
        mask = Image.new("L", (size, size), 0)
        ImageDraw.Draw(mask).rounded_rectangle((0, 0, size - 1, size - 1), radius=size * 0.225, fill=255)
        edge = Image.new("L", (size, size), 0)
        inset = size * 0.012
        ImageDraw.Draw(edge).rounded_rectangle((inset, inset, size - 1 - inset, size - 1 - inset),
                                               radius=size * 0.225 - inset, fill=255)
        image.paste(Image.new("RGB", (size, size), TILE_EDGE), (0, 0), mask)
        image.paste(gradient(size, TILE_TOP, TILE_BOTTOM, diagonal=False), (0, 0), edge)

    glyph = Image.new("L", (size, size), 0)
    pen = ImageDraw.Draw(glyph)
    for shape in solids:
        pen.polygon(shape, fill=255)
    for shape in cuts:
        pen.polygon(shape, fill=0)
    image.paste(gradient(size, LIGHT, DEEP, diagonal=True), (0, 0), glyph)

    pen = ImageDraw.Draw(image)
    for shape in whites:
        pen.polygon(shape, fill=WHITE + (255,))
    return image


def full_icon(compact=False):
    solids, cuts, whites = fitted(composition(window=not compact), MASTER, 0.80 if compact else 0.74)
    return paint(solids, cuts, whites, tile=True)


def mark():
    solids, whites = fitted((drop(*MARK), bars(*MARK)), MASTER, 0.96)
    return paint(solids, [], whites, tile=False)


def png(image):
    buffer = io.BytesIO()
    image.save(buffer, "PNG", optimize=True)
    return buffer.getvalue()


def ico(images):
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries, body = b"", b""
    for image in images:
        data = png(image)
        side = image.width if image.width < 256 else 0
        entries += struct.pack("<BBBBHHII", side, side, 0, 0, 1, 32, len(data), offset)
        body += data
        offset += len(data)
    return header + entries + body


def main():
    folder = sys.argv[1]
    big, compact, small = full_icon(), full_icon(compact=True), mark()
    pick = lambda n: small if n <= MARK_UP_TO else compact if n <= COMPACT_UP_TO else big
    sized = {n: pick(n).resize((n, n), Image.LANCZOS) for n in ICO_SIZES}
    with open(folder + "/app.ico", "wb") as file:
        file.write(ico([sized[n] for n in ICO_SIZES]))
    sized[256].save(folder + "/app-256.png", optimize=True)
    small.resize((128, 128), Image.LANCZOS).save(folder + "/app-mark.png", optimize=True)

    if len(sys.argv) > 2:
        # Every size at its real size, and the small ones enlarged, over a dark and a light background.
        half = 900
        sheet = Image.new("RGB", (half * 2, 800), (13, 15, 20))
        ImageDraw.Draw(sheet).rectangle((half, 0, half * 2, 800), fill=(243, 243, 243))
        for column in (0, half):
            large = big.resize((400, 400), Image.LANCZOS)
            sheet.paste(large, (column + 40, 40), large)
            alone = small.resize((200, 200), Image.LANCZOS)
            sheet.paste(alone, (column + 500, 40), alone)
            x = column + 500
            for n in (128, 64):
                sheet.paste(sized[n], (x, 300), sized[n])
                x += n + 24
            x = column + 40
            for n in ICO_SIZES[:6]:
                sheet.paste(sized[n], (x, 480), sized[n])
                zoom = sized[n].resize((n * 4, n * 4), Image.NEAREST)
                sheet.paste(zoom, (x, 560), zoom)
                x += n * 4 + 20
        sheet.save(sys.argv[2])


if __name__ == "__main__":
    main()
