"""Draws the app icon: a drop wearing a pilot's cap. The drop is the squared body of a chat
bubble with two bars for eyes and a bead of liquid on top; the cap is a leather flying cap with
its goggles pushed up. Everything is drawn from shapes at a large size and scaled down, so each
size comes out sharp.

Needs Python with Pillow. From the repository folder:

    python tools/make-icon.py src/Dropnaut.App/Assets [preview.png]

Writes app.ico (16 to 256 px; up to 24 px a simpler drawing with thicker shapes), app-256.png
(the whole drawing) and app-mark.png (the simpler one, for small spots in the window). The
optional preview shows every size over a dark and a light background.
"""
import io
import math
import struct
import sys
from collections import namedtuple

from PIL import Image, ImageDraw

Fade = namedtuple("Fade", "start end diagonal")   # diagonal: from top right to bottom left; else top to bottom

MASTER = 2048                      # every size is drawn at this size and scaled down
PURPLE = Fade((176, 148, 255), (116, 82, 255), True)
LEATHER = Fade((222, 160, 96), (176, 110, 58), False)
SEAM = (176, 110, 58)
STRAP = (112, 66, 34)
RIM = (255, 236, 200)
LENS = Fade((84, 72, 160), (50, 42, 104), False)
WHITE = (255, 255, 255)
ICO_SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)
SIMPLE_UP_TO = 24                  # at these sizes fine detail turns to mud
W, H = 384, 320                    # the drop's body, in the units the shapes use
CORNER = 0.21 * W
OUT = 12                           # the cap sits this far outside the body


def arc(cx, cy, r, start, end, steps=28):
    return [(cx + r * math.cos(math.radians(start + (end - start) * i / steps)),
             cy + r * math.sin(math.radians(start + (end - start) * i / steps))) for i in range(steps + 1)]


def circle(cx, cy, r):
    return arc(cx, cy, r, 0, 360, 64)


def rounded(x0, y0, x1, y1, r):
    r = min(r, (x1 - x0) / 2, (y1 - y0) / 2)
    return (arc(x1 - r, y0 + r, r, -90, 0) + arc(x1 - r, y1 - r, r, 0, 90)
            + arc(x0 + r, y1 - r, r, 90, 180) + arc(x0 + r, y0 + r, r, 180, 270))


def character(simple=False):
    """The drawing as layers, painted in order: each one a fill and the shapes that take it."""
    middle = W / 2
    brow = (0.40 if simple else 0.37) * H          # where the cap ends and the face starts
    bead = 50 if simple else 42
    layers = [(PURPLE, [rounded(0, 0, W, H, CORNER)]),
              (PURPLE, [circle(middle, -OUT - bead * 0.55, bead)])]   # half hidden behind the cap

    # The cap: the top of the head and a flap over each ear.
    r = CORNER + OUT
    crown = (arc(W + OUT - r, -OUT + r, r, -90, 0) + [(W + OUT, brow), (-OUT, brow)]
             + arc(-OUT + r, -OUT + r, r, 180, 270))
    flap = 66 if simple else 60
    flaps = [rounded(-OUT, brow - 60, flap, 0.74 * H, 30), rounded(W - flap, brow - 60, W + OUT, 0.74 * H, 30)]
    layers.append((LEATHER, [crown] + flaps))

    # The goggles, pushed up on the cap: a strap and one wide lens.
    level = (brow - OUT) / 2 + 2
    layers.append((STRAP, [rounded(-OUT, level - 15, W + OUT, level + 15, 6)]))
    if not simple:
        layers.append((SEAM, [rounded(middle - 4, -OUT, middle + 4, level - 15, 2)]))
    half, tall, edge = (150, 48, 16) if simple else (148, 45, 13)
    layers += [(RIM, [rounded(middle - half, level - tall, middle + half, level + tall, tall * 0.8)]),
               (LENS, [rounded(middle - half + edge, level - tall + edge, middle + half - edge, level + tall - edge,
                               (tall - edge) * 0.8)])]
    if not simple:                                 # the dip over the nose
        layers += [(RIM, [rounded(middle - 17, level + tall - 26, middle + 17, level + tall - 4, 11)]),
                   (LEATHER, [circle(middle, level + tall + 4, 11)])]

    # The eyes: two bars.
    bar, gap, face = 0.12 * W, 0.115 * W, H - brow
    top, bottom = brow + 0.20 * face, brow + 0.66 * face
    layers.append((WHITE, [rounded(middle - gap - bar, top, middle - gap, bottom, bar * 0.2),
                           rounded(middle + gap, top, middle + gap + bar, bottom, bar * 0.2)]))
    return layers


def fade(size, fill):
    """A square that fades from one colour to the other."""
    small = 128
    data = []
    for y in range(small):
        for x in range(small):
            t = ((small - 1 - x) + y) / (2 * (small - 1)) if fill.diagonal else y / (small - 1)
            data.append(tuple(round(a + (b - a) * t) for a, b in zip(fill.start, fill.end)))
    image = Image.new("RGB", (small, small))
    image.putdata(data)
    return image.resize((size, size), Image.BICUBIC)


def paint(layers, box=0.94):
    """Scales and centres the drawing into the middle `box` share of the canvas and paints it."""
    xs = [x for _, shapes in layers for shape in shapes for x, _ in shape]
    ys = [y for _, shapes in layers for shape in shapes for _, y in shape]
    scale = MASTER * box / max(max(xs) - min(xs), max(ys) - min(ys))
    dx = MASTER / 2 - scale * (max(xs) + min(xs)) / 2
    dy = MASTER / 2 - scale * (max(ys) + min(ys)) / 2
    image = Image.new("RGBA", (MASTER, MASTER), (0, 0, 0, 0))
    for fill, shapes in layers:
        mask = Image.new("L", (MASTER, MASTER), 0)
        pen = ImageDraw.Draw(mask)
        for shape in shapes:
            pen.polygon([(x * scale + dx, y * scale + dy) for x, y in shape], fill=255)
        colour = fade(MASTER, fill) if isinstance(fill, Fade) else Image.new("RGB", (MASTER, MASTER), fill)
        image.paste(colour, (0, 0), mask)
    return image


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
    big, small = paint(character()), paint(character(simple=True))
    sized = {n: (small if n <= SIMPLE_UP_TO else big).resize((n, n), Image.LANCZOS) for n in ICO_SIZES}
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
            x = column + 500
            for n in (128, 64):
                sheet.paste(sized[n], (x, 60), sized[n])
                x += n + 24
            alone = small.resize((128, 128), Image.LANCZOS)
            sheet.paste(alone, (column + 500, 260), alone)
            x = column + 40
            for n in ICO_SIZES[:6]:
                sheet.paste(sized[n], (x, 480), sized[n])
                zoom = sized[n].resize((n * 4, n * 4), Image.NEAREST)
                sheet.paste(zoom, (x, 560), zoom)
                x += n * 4 + 20
        sheet.save(sys.argv[2])


if __name__ == "__main__":
    main()
