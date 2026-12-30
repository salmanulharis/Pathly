"""Draws every Pathly logo file from one set of coordinates. Needs Python 3 and Pillow: python brand/build.py

The mark is a backslash and a slash, the two characters found in every Windows path and web address.
Side by side they form a check mark.
"""
import io
import pathlib
import struct

from PIL import Image, ImageDraw

HERE = pathlib.Path(__file__).parent
REPO = HERE.parent
SITE = REPO / "website" / "assets"

BLUE, PALE, WHITE = "#2563EB", "#A8C4FF", "#FFFFFF"
INK, MID, SNOW, SKY = "#0F172A", "#7FA6F8", "#E8ECF2", "#8AB0FF"
SIZES = 16, 20, 24, 32, 40, 48, 64, 128, 256


def mark(width=38, gap=8, base=190, left=114, right=66, slope=0.52):
    """The two strokes on a 256 x 256 square, with level ends like the characters themselves."""
    reach_left, reach_right = (base - left) * slope, (base - right) * slope
    middle = 128 + (reach_left - reach_right) / 2
    a, b = middle - gap / 2, middle + gap / 2
    back = [(a - width - reach_left, left), (a - reach_left, left), (a, base), (a - width, base)]
    slash = [(b + reach_right, right), (b + reach_right + width, right), (b + width, base), (b, base)]
    return back, slash


def points(polygon, scale=1.0, dx=0.0, dy=0.0):
    return " ".join(f"{x * scale + dx:.2f},{y * scale + dy:.2f}" for x, y in polygon)


def svg(width, height, body, title="Pathly"):
    return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {height}" role="img" aria-label="{title}">\n{body}</svg>\n'


def icon_svg(radius=56, scale=1.0):
    back, slash = mark()
    return (f'  <rect width="{256 * scale:g}" height="{256 * scale:g}" rx="{radius * scale:g}" fill="{BLUE}"/>\n'
            f'  <polygon points="{points(back, scale)}" fill="{PALE}"/>\n  <polygon points="{points(slash, scale)}" fill="{WHITE}"/>\n')


def mark_svg(first, second):
    back, slash = mark()
    return svg(196, 124, f'  <polygon points="{points(back, 1, -30, -66)}" fill="{first}"/>\n  <polygon points="{points(slash, 1, -30, -66)}" fill="{second}"/>\n')


def word(colour, dx, dy):
    """The name, drawn for this logo rather than set in a typeface. Its y repeats the two strokes of the mark."""
    strokes = ("M-4.5 100V7.5H22a25 25 0 0 1 0 50H-4.5",           # P
               "M99 37.5a27.5 27.5 0 1 1 0 55a27.5 27.5 0 1 1 0-55M126.5 30V100",  # a
               "M156 10V77a15.5 15.5 0 0 0 15.5 15.5H178M142 37.5H178",  # t
               "M199.5 0V100M199.5 63a25.5 25.5 0 0 1 51 0V100",      # h
               "M276.5 0V100")                                   # l
    y = [(294, 30), (311, 30), (325.5, 66.25), (340, 30), (357, 30), (317.8, 128), (300.8, 128), (317, 87.5)]
    return (f'  <g transform="translate({dx} {dy})">\n    <path d="{"".join(strokes)}" fill="none" stroke="{colour}" stroke-width="15"/>\n'
            f'    <polygon points="{points(y)}" fill="{colour}"/>\n  </g>\n')


def draw(size, radius=56.0):
    """A bitmap of the icon. Small ones get a wider gap and thicker strokes, or they would blur into one shape."""
    shape = mark(42, 15, 196, 112, 60) if size <= 24 else mark(40, 11, 192, 113, 64) if size <= 48 else mark()
    big = size * 16 if size < 128 else size * 4
    image = Image.new("RGBA", (big, big), (37, 99, 235, 0))
    pen = ImageDraw.Draw(image)
    if radius:
        pen.rounded_rectangle((0, 0, big - 1, big - 1), radius * big / 256, fill=BLUE)
    else:
        pen.rectangle((0, 0, big, big), fill=BLUE)
    for polygon, colour in zip(shape, (PALE, WHITE)):
        pen.polygon([(x * big / 256, y * big / 256) for x, y in polygon], fill=colour)
    return image.resize((size, size), Image.LANCZOS)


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
    write(HERE / "pathly-mark-light.svg", mark_svg(MID, BLUE))
    write(HERE / "pathly-mark-dark.svg", mark_svg(SKY, WHITE))
    for theme, colour in ("light", INK), ("dark", SNOW):
        write(HERE / f"pathly-logo-{theme}.svg", svg(532, 140, icon_svg(scale=0.5) + word(colour, 172, 12)))
    draw(512).save(HERE / "pathly-icon-512.png", optimize=True)
    ico(REPO / "src" / "Pathly" / "Assets" / "Pathly.ico", SIZES)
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
