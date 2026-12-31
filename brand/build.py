"""Draws every Pathly logo file from one set of shapes. Needs Python 3 and Pillow: python brand/build.py

The mark is a P made of a stem and a lens: Pathly looks through a list of paths and finds what is really there.
"""
import io
import pathlib
import struct

from PIL import Image, ImageChops, ImageDraw

HERE = pathlib.Path(__file__).parent
REPO = HERE.parent
SITE = REPO / "website" / "assets"

TOP, BOTTOM = "#3F86FF", "#1238D0"                    # the tile, from top to bottom
WHITE, SKY, DEEP = "#FFFFFF", "#86DBFF", "#1C49DC"    # stem, lens, and where they overlap
MID = "#5BB8FF"                                       # the lens without a tile on a light background
INK, SNOW = "#0F172A", "#E8ECF2"
SIZES = 16, 20, 24, 32, 40, 48, 64, 128, 256
RADIUS = 58

# On a 256 x 256 square. Up to 24 pixels the overlap would eat into the stem, so small icons have a gap instead.
STEM, STEM_RADIUS, LENS = (68, 50, 114, 208), 23, (138, 106, 56)
SMALL_STEM, SMALL_STEM_RADIUS, SMALL_LENS, SMALL_EDGE = (58, 40, 110, 216), 22, (146, 104, 64), 122


def points(polygon):
    return " ".join(f"{x:.2f},{y:.2f}" for x, y in polygon)


def svg(width, height, body, title="Pathly"):
    return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {height}" role="img" aria-label="{title}">\n{body}</svg>\n'


def shape_svg(stem, lens, overlap):
    x, y, right, bottom = STEM
    rect = f'<rect x="{x}" y="{y}" width="{right - x}" height="{bottom - y}" rx="{STEM_RADIUS}"'
    circle = '<circle cx="{}" cy="{}" r="{}"'.format(*LENS)
    return (f'  <defs><clipPath id="stem">{rect}/></clipPath></defs>\n  {circle} fill="{lens}"/>\n'
            f'  {rect} fill="{stem}"/>\n  {circle} fill="{overlap}" clip-path="url(#stem)"/>\n')


def icon_svg():
    return (f'  <defs><linearGradient id="tile" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{TOP}"/>'
            f'<stop offset="1" stop-color="{BOTTOM}"/></linearGradient></defs>\n'
            f'  <rect width="256" height="256" rx="{RADIUS}" fill="url(#tile)"/>\n' + shape_svg(WHITE, SKY, DEEP))


def mark_svg(stem, lens, overlap):
    return svg(126, 158, f'  <g transform="translate(-68 -50)">\n{shape_svg(stem, lens, overlap)}  </g>\n')


def word(colour, dx, dy):
    """The name, drawn for this logo rather than set in a typeface."""
    strokes = ("M-4.5 100V7.5H22a25 25 0 0 1 0 50H-4.5",           # P
               "M99 37.5a27.5 27.5 0 1 1 0 55a27.5 27.5 0 1 1 0-55M126.5 30V100",  # a
               "M156 10V77a15.5 15.5 0 0 0 15.5 15.5H178M142 37.5H178",  # t
               "M199.5 0V100M199.5 63a25.5 25.5 0 0 1 51 0V100",      # h
               "M276.5 0V100")                                   # l
    y = [(294, 30), (311, 30), (325.5, 66.25), (340, 30), (357, 30), (317.8, 128), (300.8, 128), (317, 87.5)]
    return (f'  <g transform="translate({dx} {dy})">\n    <path d="{"".join(strokes)}" fill="none" stroke="{colour}" stroke-width="15"/>\n'
            f'    <polygon points="{points(y)}" fill="{colour}"/>\n  </g>\n')


def draw(size, radius=RADIUS, small=None):
    """A bitmap of the icon. Sizes up to 24 pixels use the simpler drawing."""
    small = size <= 24 if small is None else small
    big = size * 16 if size < 128 else size * 4
    k = big / 256
    first, last = (tuple(int(c[i:i + 2], 16) for i in (1, 3, 5)) for c in (TOP, BOTTOM))
    column = Image.new("RGB", (1, big))
    column.putdata([tuple(round(a + (b - a) * y / (big - 1)) for a, b in zip(first, last)) for y in range(big)])
    image = column.resize((big, big))

    def mask(paint):
        layer = Image.new("L", (big, big), 0)
        paint(ImageDraw.Draw(layer))
        return layer

    box, corner, (cx, cy, r) = (SMALL_STEM, SMALL_STEM_RADIUS, SMALL_LENS) if small else (STEM, STEM_RADIUS, LENS)
    stem = mask(lambda pen: pen.rounded_rectangle([v * k for v in box], corner * k, fill=255))
    lens = mask(lambda pen: pen.ellipse([(cx - r) * k, (cy - r) * k, (cx + r) * k, (cy + r) * k], fill=255))
    if small:
        ImageDraw.Draw(lens).rectangle((0, 0, SMALL_EDGE * k, big), fill=0)
    image.paste(SKY, (0, 0), lens)
    image.paste(WHITE, (0, 0), stem)
    if not small:
        image.paste(DEEP, (0, 0), ImageChops.multiply(stem, lens))
    if radius:
        image.putalpha(mask(lambda pen: pen.rounded_rectangle((0, 0, big - 1, big - 1), radius * k, fill=255)))
    # Pillow weighs the colours by their opacity here, so the corners get no dark or light fringe.
    return image.convert("RGBA").resize((size, size), Image.LANCZOS)


def ico(path, sizes):
    pictures = []
    for size in sizes:
        data = io.BytesIO()
        draw(size).save(data, "PNG")
        pictures.append(data.getvalue())
    offset, head = 6 + 16 * len(sizes), struct.pack("<3H", 0, 1, len(sizes))
    for size, data in zip(sizes, pictures):
        head += struct.pack("<4B2H2I", size % 256, size % 256, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    path.write_bytes(head + b"".join(pictures))


def write(path, text):
    path.write_text(text, encoding="utf-8", newline="\n")


def main():
    SITE.mkdir(parents=True, exist_ok=True)
    write(HERE / "pathly-icon.svg", svg(256, 256, icon_svg()))
    write(HERE / "pathly-mark-light.svg", mark_svg(BOTTOM, MID, TOP))
    write(HERE / "pathly-mark-dark.svg", mark_svg(WHITE, SKY, DEEP))
    for theme, colour in ("light", INK), ("dark", SNOW):
        write(HERE / f"pathly-logo-{theme}.svg", svg(532, 140, f'  <g transform="scale(0.5)">\n{icon_svg()}  </g>\n' + word(colour, 172, 12)))
    draw(512).save(HERE / "pathly-icon-512.png", optimize=True)
    assets = REPO / "src" / "Pathly" / "Assets"
    ico(assets / "Pathly.ico", SIZES)
    # The title bar shows 16 pixels, scaled by Windows' display setting, so it uses the simple drawing.
    draw(64, small=True).save(assets / "Pathly-titlebar.png", optimize=True)
    # Inno Setup shows this at the top right of its pages, on white.
    page = Image.new("RGB", (138, 140), WHITE)
    icon = draw(120)
    page.paste(icon, (9, 10), icon)
    page.save(REPO / "installer" / "Pathly-small.bmp")

    write(SITE / "favicon.svg", svg(256, 256, icon_svg()))
    ico(SITE / "favicon.ico", (16, 32, 48))
    draw(180, radius=0).convert("RGB").save(SITE / "apple-touch-icon.png", optimize=True)
    for theme in "light", "dark":
        write(SITE / f"logo-{theme}.svg", (HERE / f"pathly-logo-{theme}.svg").read_text(encoding="utf-8"))


if __name__ == "__main__":
    main()
