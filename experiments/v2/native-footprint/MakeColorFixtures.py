"""Generate original offscreen QA fixtures; no downloaded font files or installed fonts."""
import argparse
from pathlib import Path
from fontTools.colorLib.builder import buildCOLR, buildCPAL
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen

order = [".notdef", "probe", "coral", "teal"]

def rectangle(x0, y0, x1, y1):
    pen = TTGlyphPen(None)
    pen.moveTo((x0, y0))
    pen.lineTo((x0, y1))
    pen.lineTo((x1, y1))
    pen.lineTo((x1, y0))
    pen.closePath()
    return pen.glyph()

def make_fixture(out, color):
    build = FontBuilder(1000, isTTF=True)
    build.setupGlyphOrder(order)
    build.setupCharacterMap({0xE1F0: "probe"})
    build.setupGlyf({
        ".notdef": TTGlyphPen(None).glyph(),
        "probe": rectangle(80, 100, 800, 780),
        "coral": rectangle(95, 150, 390, 765),
        "teal": rectangle(485, 210, 790, 710),
    })
    build.setupHorizontalMetrics({name: (900, 0) for name in order})
    build.setupHorizontalHeader(ascent=880, descent=-120)
    family = "MelosSpikeCOLR" if color else "MelosSpikeMono"
    build.setupNameTable({
        "familyName": family,
        "styleName": "Regular",
        "uniqueFontIdentifier": family + "QA1",
        "fullName": family + " Regular",
        "psName": family + "-Regular",
        "version": "Version 1.000",
    })
    build.setupOS2(sTypoAscender=880, sTypoDescender=-120, usWinAscent=880, usWinDescent=120)
    build.setupPost()
    if color:
        build.font["COLR"] = buildCOLR(
            {"probe": [("coral", 0), ("teal", 1)]},
            version=0,
            glyphMap=build.font.getReverseGlyphMap(),
        )
        build.font["CPAL"] = buildCPAL([[(0.94, 0.21, 0.27, 1.0), (0.20, 0.71, 0.69, 1.0)]])
    build.font.recalcTimestamp = False
    build.font["head"].created = 3800000000
    build.font["head"].modified = 3800000000
    build.save(out)

if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("out", type=Path)
    ns = ap.parse_args()
    ns.out.mkdir(parents=True, exist_ok=True)
    make_fixture(ns.out / "probe-v0.ttf", True)
    make_fixture(ns.out / "probe-mono.ttf", False)
