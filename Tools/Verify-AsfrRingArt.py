"""Read-only checks for the four generated R6 static ring textures (Pillow required)."""
from pathlib import Path
from PIL import Image, ImageChops
import hashlib
import sys

OUT = Path(__file__).resolve().parents[1] / "MindExpansion_ASFR" / "Textures" / "Things" / "Building"


def main():
    names = ["north", "east", "south", "west"]
    images = {}
    passed = 0
    failed = 0

    def check(name, ok, detail=""):
        nonlocal passed, failed
        print(("[PASS] " if ok else "[FAIL] ") + name + ((" | " + detail) if detail else ""))
        if ok:
            passed += 1
        else:
            failed += 1

    for name in names:
        p = OUT / ("MEASFR_SolidificationRing_" + name + ".png")
        check("exists " + name, p.is_file(), str(p))
        if not p.is_file():
            continue
        im = Image.open(p)
        images[name] = im.convert("RGBA")
        alpha = im.convert("RGBA").getchannel("A").tobytes()
        nontransparent = sum(1 for a in alpha if a > 0)
        check("RGBA 256x256 " + name, im.size == (256, 256) and im.mode == "RGBA", str(im.size) + " " + im.mode)
        check("substantial original silhouette " + name, nontransparent > 25000, "opaque/partial pixels=" + str(nontransparent))
        bbox = im.convert("RGBA").getbbox()
        check("art stays inside the 1x1 cell " + name, bbox is not None and bbox[0] >= 1 and bbox[1] >= 1 and bbox[2] <= 255 and bbox[3] <= 255, str(bbox))
        print("  sha256=" + hashlib.sha256(p.read_bytes()).hexdigest().upper() + " bytes=" + str(p.stat().st_size))

    if all(n in images for n in names):
        expected = {
            "east": images["north"].transpose(Image.Transpose.ROTATE_270),
            "south": images["north"].transpose(Image.Transpose.ROTATE_180),
            "west": images["north"].transpose(Image.Transpose.ROTATE_90),
        }
        for name, rotated in expected.items():
            diff = ImageChops.difference(images[name], rotated)
            check(name + " is exact quarter-turn of north", diff.getbbox() is None)
        # The guide rail is at the top in north art, then on the facing/support side.
        rail_north = sum(1 for y in range(4, 32) for x in range(95, 161) if images["north"].getpixel((x, y))[3] > 0)
        rail_east = sum(1 for y in range(95, 161) for x in range(224, 252) if images["east"].getpixel((x, y))[3] > 0)
        rail_south = sum(1 for y in range(224, 252) for x in range(95, 161) if images["south"].getpixel((x, y))[3] > 0)
        rail_west = sum(1 for y in range(95, 161) for x in range(4, 32) if images["west"].getpixel((x, y))[3] > 0)
        check("rail faces north/east/south/west respectively",
              min(rail_north, rail_east, rail_south, rail_west) > 100,
              f"{rail_north},{rail_east},{rail_south},{rail_west}")

    print("RINGART_SUMMARY passed=" + str(passed) + " failed=" + str(failed) + " total=" + str(passed + failed))
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
