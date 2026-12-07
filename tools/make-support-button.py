"""Draws the README's "Support on Ko-fi" button as an animated picture: the app's character holds
a cup of Ko-fi coffee, lifts it for a sip and then stays a while with its eyes closed, at peace.
GitHub shows SVG pictures with their animations but runs no scripts, so all of it is CSS inside
the file. The character is the icon's own drawing, taken from make-icon.py; only its eyes are
drawn here, so that they can close.

Needs Python with Pillow (make-icon.py does). From the repository folder:

    python tools/make-support-button.py docs

Writes support-en.svg and support-es.svg.
"""
import importlib.util
import os
import sys

TEXTS = {
    "en": ("Support Dropnaut on Ko-fi", "Every coffee keeps it free and updated"),
    "es": ("Apoya a Dropnaut en Ko-fi", "Cada café lo mantiene gratis y al día"),
}
WIDTH, HEIGHT = 520, 168
FACE_TOP, FACE_HEIGHT = 36, 96     # the button itself; the disc with the character is taller
DISC_RADIUS = 76
DISC_X = 4 + DISC_RADIUS           # the disc takes the button's left end
TEXT_X = DISC_X + DISC_RADIUS + 18
FONT = "'Segoe UI', system-ui, -apple-system, 'Helvetica Neue', Arial, sans-serif"
TITLE_SIZE, DETAIL_SIZE = 22, 14
CHARACTER_HEIGHT = 112
LOOK_AT = (208, 144)               # the point of the drawing that sits in the middle of the disc
CUP_AT = (336, 318)                # where the cup rests, in the drawing's own units
SIP = (-138, 0)                    # how far it travels to the mouth
CORAL = "#ff5e5b"
INK = "#35246e"
RIM = "#4a2fb8"

# One loop is 8 s: waits, lifts the cup (18-28 %), sips with the eyes closed (28-52 %), lowers it
# and stays at peace (62-88 %), opens the eyes again.
STYLE = """
    .bob { animation: bob 2.8s ease-in-out infinite alternate; }
    .lean { animation: lean 8s ease-in-out infinite; }
    .open { animation: open 8s linear infinite; }
    .closed { opacity: 0; animation: closed 8s linear infinite; }
    .smile { opacity: 0; animation: smile 8s ease-in-out infinite; }
    .cup { animation: cup 8s ease-in-out infinite; }
    .steam { animation: steam 8s linear infinite; }
    .wisp { opacity: 0; animation: wisp 2.4s ease-out infinite; }
    .wisp.late { animation-delay: 1.2s; }
    .beat { animation: beat 1.6s ease-in-out infinite; }
    .float { opacity: 0; animation: float 8s ease-out infinite; }
    .float.late { animation-name: float-late; }
    .shine { animation: shine 8s ease-in-out infinite; }
    .nudge { animation: nudge 1.1s ease-in-out infinite alternate; }
    @keyframes bob { from { transform: translateY(3px); } to { transform: translateY(-5px); } }
    @keyframes lean {
      0%, 20% { transform: rotate(0deg) scale(1, 1); }
      30%, 50% { transform: rotate(-4deg) scale(1, 1); }
      60% { transform: rotate(0deg) scale(1, 1); }
      70% { transform: rotate(1.6deg) scale(1.02, 0.98); }
      80% { transform: rotate(-1.2deg) scale(0.99, 1.012); }
      90%, 100% { transform: rotate(0deg) scale(1, 1); }
    }
    @keyframes open {
      0%, 7% { transform: translateY(0px) scaleY(1); opacity: 1; }
      8.5% { transform: translateY(14px) scaleY(0.12); opacity: 1; }
      10%, 23% { transform: translateY(0px) scaleY(1); opacity: 1; }
      26% { transform: translateY(14px) scaleY(0.12); opacity: 1; }
      26.4%, 89.6% { transform: translateY(14px) scaleY(0.12); opacity: 0; }
      90% { transform: translateY(14px) scaleY(0.12); opacity: 1; }
      93%, 100% { transform: translateY(0px) scaleY(1); opacity: 1; }
    }
    @keyframes closed { 0%, 26% { opacity: 0; } 26.4%, 89.6% { opacity: 1; } 90%, 100% { opacity: 0; } }
    @keyframes smile { 0%, 56% { opacity: 0; } 63%, 86% { opacity: 1; } 90%, 100% { opacity: 0; } }
    @keyframes cup {
      0%, 18% { transform: translate(0px, 0px) rotate(0deg); }
      28% { transform: translate(SIP_X, SIP_Y) rotate(-8deg); }
      36%, 46% { transform: translate(SIP_X, SIP_UP) rotate(-18deg); }
      52% { transform: translate(SIP_X, SIP_Y) rotate(-8deg); }
      62%, 100% { transform: translate(0px, 0px) rotate(0deg); }
    }
    @keyframes steam { 0%, 15% { opacity: 1; } 19%, 62% { opacity: 0; } 68%, 100% { opacity: 1; } }
    @keyframes wisp {
      0% { opacity: 0; transform: translateY(12px); }
      30% { opacity: 0.95; }
      100% { opacity: 0; transform: translateY(-30px); }
    }
    @keyframes beat {
      0%, 28%, 56%, 100% { transform: scale(1); }
      14% { transform: scale(1.22); }
      42% { transform: scale(1.14); }
    }
    @keyframes float {
      0%, 60% { opacity: 0; transform: translate(0px, 0px) scale(0.4); }
      66% { opacity: 1; transform: translate(6px, -26px) scale(1); }
      86%, 100% { opacity: 0; transform: translate(-8px, -120px) scale(1.1); }
    }
    @keyframes float-late {
      0%, 68% { opacity: 0; transform: translate(0px, 0px) scale(0.4); }
      74% { opacity: 1; transform: translate(-6px, -22px) scale(0.8); }
      92%, 100% { opacity: 0; transform: translate(8px, -100px) scale(0.9); }
    }
    @keyframes shine { 0%, 62% { transform: translateX(-140px); } 88%, 100% { transform: translateX(700px); } }
    @keyframes nudge { from { transform: translateX(-2px); } to { transform: translateX(3px); } }
    @media (prefers-reduced-motion: reduce) {
      * { animation: none !important; }
      .open { opacity: 0; }
      .closed, .smile, .wisp { opacity: 1; }
    }
""".replace("SIP_X", "%dpx" % SIP[0]).replace("SIP_Y", "%dpx" % SIP[1]).replace("SIP_UP", "%dpx" % (SIP[1] - 6))

HEART = "M0 6.5 l-6.2 -6.2 a3.9 3.9 0 0 1 6.2 -4.7 a3.9 3.9 0 0 1 6.2 4.7 z"
HANDLE = "M60 -26 h14 a25 25 0 0 1 0 50 h-16"
WISP = "q-12 -14 0 -28 q12 -14 0 -28"


def icon_module():
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "make-icon.py")
    spec = importlib.util.spec_from_file_location("make_icon", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def thinned(shape, apart=3.0):
    """Drops the points too close together to matter at the size the character is shown."""
    kept = [shape[0]]
    for point in shape[1:]:
        if (point[0] - kept[-1][0]) ** 2 + (point[1] - kept[-1][1]) ** 2 >= apart ** 2:
            kept.append(point)
    return kept


def hexa(colour):
    return "#%02x%02x%02x" % tuple(colour)


def box(shapes):
    xs = [x for shape in shapes for x, _ in shape]
    ys = [y for shape in shapes for _, y in shape]
    return min(xs), min(ys), max(xs), max(ys)


def character(icon):
    """The icon's drawing as SVG, without its eyes: its colour fades, its shapes, the box they take
    up and the box of each eye."""
    layers = icon.character()
    white, eyes = layers.pop()         # the eyes are the last thing the icon paints
    if white != icon.WHITE or len(eyes) != 2:
        raise SystemExit("make-icon.py no longer paints the two eyes last: this script needs to know where they are")
    left, top, right, bottom = box([shape for _, shapes in layers for shape in shapes])
    fades, defs, body = {}, [], []
    for fill, shapes in layers:
        if isinstance(fill, icon.Fade):
            if fill not in fades:
                fades[fill] = "fade%d" % len(fades)
                ends = (right, top, left, bottom) if fill.diagonal else (left, top, left, bottom)
                defs.append('<linearGradient id="%s" gradientUnits="userSpaceOnUse" x1="%.0f" y1="%.0f" x2="%.0f" y2="%.0f">'
                            '<stop offset="0" stop-color="%s"/><stop offset="1" stop-color="%s"/></linearGradient>'
                            % ((fades[fill],) + ends + (hexa(fill.start), hexa(fill.end))))
            paint = "url(#%s)" % fades[fill]
        else:
            paint = hexa(fill)
        for shape in shapes:
            points = " ".join("%.0f,%.0f" % point for point in thinned(shape))
            body.append('<polygon fill="%s" points="%s"/>' % (paint, points))
    return defs, body, (left, top, right, bottom), [box([eye]) for eye in eyes]


def face(eyes):
    """The eyes, open as the icon has them and closed in two soft arcs, and the smile that goes
    with the closed ones."""
    parts = []
    for left, top, right, bottom in eyes:
        wide, tall = right - left, bottom - top
        parts.append('<g transform="translate(%.1f %.1f)"><g class="open"><rect x="%.1f" y="%.1f" width="%.1f" height="%.1f" '
                     'rx="%.1f" fill="#ffffff"/></g></g>'
                     % ((left + right) / 2, (top + bottom) / 2, -wide / 2, -tall / 2, wide, tall, wide * 0.2))
    parts.append('<g class="closed" fill="none" stroke="#ffffff" stroke-width="17" stroke-linecap="round">')
    for left, top, right, bottom in eyes:
        parts.append('  <path d="M%.1f %.1f q30 30 60 0"/>' % ((left + right) / 2 - 30, (top + bottom) / 2 + 5))
    parts.append('</g>')
    middle = (eyes[0][0] + eyes[1][2]) / 2
    parts.append('<path class="smile" d="M%.1f %.1f q20 17 40 0" fill="none" stroke="#ffffff" stroke-width="12" '
                 'stroke-linecap="round"/>' % (middle - 20, eyes[0][3] + 24))
    return parts


def measured(text, size, bold):
    """How wide the text is in the first font of the list, so that it takes that room everywhere."""
    try:
        from PIL import ImageFont
        font = ImageFont.truetype("C:/Windows/Fonts/%s.ttf" % ("segoeuib" if bold else "segoeui"), size * 4)
        return font.getlength(text) / 4
    except OSError:
        return len(text) * size * (0.56 if bold else 0.5)


def button(icon, title, detail):
    defs, shapes, (left, top, right, bottom), eyes = character(icon)
    scale = CHARACTER_HEIGHT / (bottom - top)
    middle = FACE_TOP + FACE_HEIGHT / 2
    foot = ((left + right) / 2, bottom)           # the character leans and breathes around this point
    return """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {height}" width="{width}" height="{height}" role="img" aria-label="{title}">
  <title>{title}</title>
  <defs>
    <linearGradient id="face" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0" stop-color="#a98dff"/><stop offset="1" stop-color="#6c49f4"/>
    </linearGradient>
    <clipPath id="inside"><rect x="4" y="{face_top}" width="{inner}" height="{face_height}" rx="{round}"/></clipPath>
    {defs}
  </defs>
  <style>{style}  </style>

  <rect x="4" y="{rim_top}" width="{inner}" height="{face_height}" rx="{round}" fill="{rim}"/>
  <rect x="4" y="{face_top}" width="{inner}" height="{face_height}" rx="{round}" fill="url(#face)"/>
  <rect x="5.5" y="{line_top}" width="{line}" height="{line_height}" rx="{line_round}" fill="none" stroke="#ffffff" stroke-opacity="0.3" stroke-width="1.5"/>
  <g clip-path="url(#inside)">
    <g class="shine"><rect x="0" y="0" width="64" height="{height}" fill="#ffffff" fill-opacity="0.22" transform="skewX(-20)"/></g>
  </g>

  <circle cx="{disc_x}" cy="{disc_low}" r="{disc}" fill="{rim}"/>
  <circle cx="{disc_x}" cy="{middle}" r="{disc}" fill="#ffffff"/>
  <circle cx="{disc_x}" cy="{middle}" r="{disc_line}" fill="none" stroke="#8f6fff" stroke-width="3"/>

  <g transform="translate({disc_x} {middle}) scale({scale:.4f}) translate({shift_x} {shift_y})">
    <ellipse cx="{foot_x:.0f}" cy="{shadow:.0f}" rx="150" ry="13" fill="{rim}" fill-opacity="0.14"/>
    <g class="bob">
      <g transform="translate({foot_x:.0f} {foot_y:.0f})"><g class="lean"><g transform="translate({unfoot_x:.0f} {unfoot_y:.0f})">
        {shapes}
        {face}
        <g transform="translate({cup_x} {cup_y})">
          <g class="steam" fill="none" stroke-linecap="round">
            <g class="wisp">
              <path d="M-18 -62 {wisp}" stroke="{ink}" stroke-opacity="0.3" stroke-width="16"/>
              <path d="M-18 -62 {wisp}" stroke="#ffffff" stroke-width="9"/>
            </g>
            <g class="wisp late">
              <path d="M18 -62 {wisp}" stroke="{ink}" stroke-opacity="0.3" stroke-width="16"/>
              <path d="M18 -62 {wisp}" stroke="#ffffff" stroke-width="9"/>
            </g>
          </g>
          <g class="cup">
            <path d="{handle}" fill="none" stroke="{ink}" stroke-width="31" stroke-linecap="round"/>
            <path d="{handle}" fill="none" stroke="#ffffff" stroke-width="13" stroke-linecap="round"/>
            <path d="M-62 -48 h124 v52 a50 50 0 0 1 -50 50 h-24 a50 50 0 0 1 -50 -50 z" fill="#ffffff" stroke="{ink}" stroke-width="9" stroke-linejoin="round"/>
            <g transform="translate(0 2) scale(4)"><g class="beat"><path d="{heart}" fill="{coral}"/></g></g>
          </g>
        </g>
      </g></g></g>
    </g>
    <g transform="translate(424 110)"><g class="float"><path d="{heart}" transform="scale(4.6)" fill="{coral}" stroke="#ffffff" stroke-width="0.9" stroke-linejoin="round"/></g></g>
    <g transform="translate(-30 96)"><g class="float late"><path d="{heart}" transform="scale(3.4)" fill="{coral}" stroke="#ffffff" stroke-width="0.9" stroke-linejoin="round"/></g></g>
  </g>

  <g fill="#ffffff" font-family="{font}">
    <text x="{text_x}" y="{title_y}" font-size="{title_size}" font-weight="700" textLength="{title_width:.0f}" lengthAdjust="spacingAndGlyphs">{title}</text>
    <text x="{text_x}" y="{detail_y}" font-size="{detail_size}" fill-opacity="0.92" textLength="{detail_width:.0f}" lengthAdjust="spacingAndGlyphs">{detail}</text>
  </g>

  <g transform="translate({arrow} {middle})">
    <g class="nudge">
      <circle r="14" fill="#ffffff" fill-opacity="0.2"/>
      <path d="M-3.5 -6.5 L3.5 0 L-3.5 6.5" fill="none" stroke="#ffffff" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>
    </g>
  </g>
</svg>
""".format(width=WIDTH, height=HEIGHT, inner=WIDTH - 8, face_top=FACE_TOP, face_height=FACE_HEIGHT,
           round=FACE_HEIGHT / 2, rim_top=FACE_TOP + 6, rim=RIM, line=WIDTH - 11, line_top=FACE_TOP + 1.5,
           line_height=FACE_HEIGHT - 3, line_round=FACE_HEIGHT / 2 - 1.5, middle=middle,
           disc_x=DISC_X, disc=DISC_RADIUS, disc_low=middle + 5, disc_line=DISC_RADIUS - 1.5,
           scale=scale, shift_x=-LOOK_AT[0], shift_y=-LOOK_AT[1], shadow=bottom + 50,
           foot_x=foot[0], foot_y=foot[1], unfoot_x=-foot[0], unfoot_y=-foot[1],
           shapes="\n        ".join(shapes), face="\n        ".join(face(eyes)), defs="\n    ".join(defs),
           cup_x=CUP_AT[0], cup_y=CUP_AT[1], wisp=WISP, handle=HANDLE, heart=HEART, ink=INK, coral=CORAL,
           style=STYLE, font=FONT, title=title, detail=detail, text_x=TEXT_X,
           title_y=middle - 2, detail_y=middle + 22, title_size=TITLE_SIZE, detail_size=DETAIL_SIZE,
           title_width=measured(title, TITLE_SIZE, True), detail_width=measured(detail, DETAIL_SIZE, False),
           arrow=WIDTH - 34)


def main():
    folder = sys.argv[1]
    icon = icon_module()
    for language, (title, detail) in TEXTS.items():
        path = os.path.join(folder, "support-%s.svg" % language)
        with open(path, "w", encoding="utf-8", newline="\n") as file:
            file.write(button(icon, title, detail))
        print(path, os.path.getsize(path), "bytes")


if __name__ == "__main__":
    main()
