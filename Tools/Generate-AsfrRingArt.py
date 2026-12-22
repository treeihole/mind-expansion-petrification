"""Generate the original R6 static solidification-ring art.

No external image is used. Run from any directory:
    python Tools/Generate-AsfrRingArt.py
Outputs four 256x256 RGBA directional textures under the ASFR mod.
The north texture has its guide rail at the top (the facing/support direction);
east/south/west are exact quarter-turn variants of that same static device.
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

S = 4
N = 256
SIZE = N * S
OUT = Path(__file__).resolve().parents[1] / "MindExpansion_ASFR" / "Textures" / "Things" / "Building"


def box(x0, y0, x1, y1):
    return tuple(int(round(v * S)) for v in (x0, y0, x1, y1))


def scale_points(points):
    return [(int(round(x * S)), int(round(y * S))) for x, y in points]


def ellipse(draw, bounds, fill=None, outline=None, width=1):
    draw.ellipse(box(*bounds), fill=fill, outline=outline, width=max(1, int(round(width * S))))


def line(draw, points, fill, width=1):
    draw.line(scale_points(points), fill=fill, width=max(1, int(round(width * S))), joint="curve")


def build_base():
    img = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    # Soft contact shadow, painted below the hardware.
    shadow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    ellipse(sd, (39, 110, 217, 209), fill=(0, 5, 9, 150))
    shadow = shadow.filter(ImageFilter.GaussianBlur(7 * S))
    img.alpha_composite(shadow)

    d = ImageDraw.Draw(img)

    # Wall-facing vertical guide rail (north edge).
    # Mounting plate touches the support side and remains inside the 1x1 cell.
    d.rounded_rectangle(box(99, 4, 157, 32), radius=6 * S, fill=(30, 46, 55, 255), outline=(118, 163, 166, 255), width=3 * S)
    d.rounded_rectangle(box(106, 9, 150, 25), radius=4 * S, fill=(21, 72, 81, 255), outline=(112, 222, 211, 255), width=1 * S)
    for bx, by in ((108, 16), (148, 16), (112, 28), (144, 28)):
        ellipse(d, (bx - 2.2, by - 2.2, bx + 2.2, by + 2.2), fill=(190, 222, 215, 255), outline=(32, 48, 55, 255), width=1)
    # Two steel uprights with an inner cyan-lit lift track.
    for x0, x1 in ((112, 119), (137, 144)):
        d.rounded_rectangle(box(x0, 27, x1, 143), radius=3 * S, fill=(55, 82, 92, 255), outline=(144, 185, 185, 255), width=int(1.3 * S))
        d.rectangle(box(x0 + 2.5, 35, x1 - 2.5, 137), fill=(35, 55, 67, 255))
    d.rounded_rectangle(box(124, 31, 132, 139), radius=3 * S, fill=(26, 147, 151, 255), outline=(140, 250, 231, 255), width=int(1.2 * S))
    for y in (48, 70, 92, 114, 132):
        d.rounded_rectangle(box(109, y, 147, y + 4), radius=2 * S, fill=(105, 135, 139, 240), outline=(23, 40, 49, 255), width=1 * S)
        d.rectangle(box(125, y + 1, 131, y + 3), fill=(176, 255, 234, 255))
    # Small cable/charge hoses running from the rail foot toward the ring housing.
    line(d, [(120, 130), (102, 136), (92, 148), (96, 163)], (18, 35, 43, 255), 4)
    line(d, [(136, 130), (155, 136), (164, 149), (160, 163)], (18, 35, 43, 255), 4)
    line(d, [(121, 128), (104, 135), (95, 146)], (56, 184, 178, 220), 1.5)
    line(d, [(135, 128), (153, 135), (161, 146)], (56, 184, 178, 220), 1.5)

    # Circular lifting platform: layered ellipses form a beveled metal/ceramic base.
    ellipse(d, (44, 112, 212, 204), fill=(21, 32, 40, 255), outline=(84, 120, 126, 255), width=2.2)
    ellipse(d, (49, 115, 207, 199), fill=(43, 64, 74, 255), outline=(149, 188, 179, 255), width=2.0)
    ellipse(d, (56, 119, 200, 193), fill=(24, 45, 55, 255), outline=(41, 163, 163, 255), width=2.0)
    ellipse(d, (62, 123, 194, 188), fill=(34, 57, 67, 255), outline=(195, 150, 72, 255), width=1.3)
    ellipse(d, (71, 128, 185, 182), fill=(20, 39, 49, 255), outline=(82, 130, 136, 255), width=1.5)
    ellipse(d, (86, 135, 170, 176), fill=(24, 55, 64, 255), outline=(104, 220, 208, 190), width=1.3)
    # Emitter annulus at the exact stand centre.
    ellipse(d, (111, 148, 145, 164), fill=(14, 30, 39, 255), outline=(202, 160, 79, 255), width=1.7)
    ellipse(d, (119, 152, 137, 160), fill=(78, 224, 206, 255), outline=(209, 255, 242, 255), width=1.0)

    # Platform grip marks, cyan power seams, and brass status jewels around the rim.
    for i in range(16):
        import math
        a = (i / 16.0) * math.tau
        cx = 128 + 70 * math.cos(a)
        cy = 153 + 35 * math.sin(a)
        if i % 4 == 0:
            ellipse(d, (cx - 2.5, cy - 2.5, cx + 2.5, cy + 2.5), fill=(255, 214, 116, 255), outline=(86, 53, 22, 255), width=0.8)
        else:
            ellipse(d, (cx - 1.05, cy - 1.05, cx + 1.05, cy + 1.05), fill=(117, 232, 216, 255))
    for side in (-1, 1):
        line(d, [(128 + side * 40, 170), (128 + side * 32, 177), (128 + side * 16, 180)], (64, 197, 191, 140), 1.2)

    # Horizontal ring in its neutral raised/hovering silhouette around the future occupant.
    # Soft cyan glow under the solid metal.
    glow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    ellipse(gd, (51, 98, 205, 172), outline=(58, 245, 226, 190), width=5.5)
    glow = glow.filter(ImageFilter.GaussianBlur(4 * S))
    img.alpha_composite(glow)

    d = ImageDraw.Draw(img)
    # Rear half is darker; front half gets warm metal highlight and a pale upper lip.
    ellipse(d, (53, 99, 203, 171), outline=(19, 46, 56, 255), width=8.5)
    d.arc(box(53, 99, 203, 171), start=0, end=180, fill=(73, 163, 164, 255), width=int(6.5 * S))
    d.arc(box(53, 99, 203, 171), start=18, end=162, fill=(104, 245, 224, 255), width=int(2.0 * S))
    d.arc(box(53, 99, 203, 171), start=190, end=350, fill=(222, 164, 79, 255), width=int(2.1 * S))
    # Ring clamp blocks at the sides.
    for cx in (54, 198):
        d.rounded_rectangle(box(cx - 5, 126, cx + 7, 146), radius=3 * S, fill=(53, 86, 95, 255), outline=(185, 225, 214, 255), width=int(1.2 * S))
        ellipse(d, (cx - 1.6, 133, cx + 3.6, 138.6), fill=(255, 208, 102, 255))

    # Built-in console outside the ring but wholly inside this 1x1 cell's art.
    console_shadow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    csd = ImageDraw.Draw(console_shadow)
    csd.polygon(scale_points([(12, 174), (56, 157), (72, 189), (58, 229), (22, 233), (8, 202)]), fill=(0, 5, 8, 160))
    console_shadow = console_shadow.filter(ImageFilter.GaussianBlur(3 * S))
    img.alpha_composite(console_shadow)
    d = ImageDraw.Draw(img)
    body = [(13, 171), (55, 158), (68, 187), (55, 224), (24, 228), (10, 198)]
    d.polygon(scale_points(body), fill=(35, 56, 66, 255))
    d.line(scale_points(body + [body[0]]), fill=(147, 183, 179, 255), width=2 * S, joint="curve")
    d.line(scale_points([(17, 175), (52, 164), (62, 187), (52, 218), (27, 221), (16, 197), (17, 175)]), fill=(24, 40, 49, 255), width=int(1.5 * S))
    # Screen.
    screen = [(21, 178), (49, 170), (57, 186), (49, 204), (28, 209), (21, 193)]
    d.polygon(scale_points(screen), fill=(14, 83, 92, 255))
    d.line(scale_points(screen + [screen[0]]), fill=(107, 245, 225, 255), width=int(1.6 * S), joint="curve")
    # A simple material-crystal glyph and two status bars.
    crystal = [(41, 177), (46, 182), (42, 191), (36, 188), (37, 181)]
    d.polygon(scale_points(crystal), fill=(255, 213, 109, 255))
    d.line(scale_points([(38, 181), (43, 184), (42, 190)]), fill=(255, 247, 199, 230), width=int(1.0 * S))
    line(d, [(26, 182), (33, 180)], (142, 250, 231, 255), 1.6)
    line(d, [(29, 196), (39, 193)], (142, 250, 231, 230), 1.4)
    d.line(scale_points([(28, 200), (37, 197)]), fill=(83, 175, 168, 230), width=int(1.1 * S))
    # Three physical buttons below the screen.
    for bx, by, color in ((31, 218, (255, 198, 93, 255)), (39, 216, (113, 225, 207, 255)), (47, 213, (113, 135, 144, 255))):
        ellipse(d, (bx - 3.1, by - 2.4, bx + 3.1, by + 2.4), fill=color, outline=(22, 38, 46, 255), width=1)
    # A short feed conduit from console to platform edge.
    line(d, [(58, 185), (73, 179), (85, 183)], (19, 36, 45, 255), 4)
    line(d, [(59, 184), (73, 178), (84, 181)], (74, 195, 184, 230), 1.4)

    # Restrained final glints, kept original and readable at map scale.
    d.arc(box(58, 102, 198, 168), start=198, end=244, fill=(195, 255, 239, 180), width=int(1.2 * S))
    d.arc(box(62, 121, 194, 190), start=24, end=74, fill=(255, 231, 170, 185), width=int(1.1 * S))
    ellipse(d, (124, 104, 132, 112), fill=(208, 255, 244, 240))

    return img.resize((N, N), Image.Resampling.LANCZOS)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    north = build_base()
    variants = {
        "north": north,
        "east": north.rotate(-90, expand=True),
        "south": north.rotate(180, expand=True),
        "west": north.rotate(90, expand=True),
    }
    for suffix, image in variants.items():
        path = OUT / ("MEASFR_SolidificationRing_" + suffix + ".png")
        image.save(path, format="PNG", optimize=True)
        print(path.name, image.size, image.mode, path.stat().st_size)


if __name__ == "__main__":
    main()
