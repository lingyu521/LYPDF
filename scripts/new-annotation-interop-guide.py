import argparse
import json
from pathlib import Path

import pymupdf as pdf


PAGES = [
    ("Shapes and revision clouds", 3, [
        ("rect", "Transparent rectangle"), ("ellipse", "Dashed ellipse"),
        ("polygon", "Concave polygon"), ("cloudrect", "Rectangular cloud"),
        ("cloudpolygon", "Polygonal cloud"), ("cloudellipse", "Elliptic cloud"),
    ]),
    ("Line styles and arrowheads", 4, [
        *[(f"line:{style}", style) for style in ("Solid", "Dash", "DashDot", "LongDashDot", "LongDashDotDot", "Wavy")],
        ("pen", "Freehand"), ("polyline", "Polyline"),
        *[(f"arrow:{style}", f"Arrow / {style}") for style in
          ("None", "Full", "Half", "Hollow", "FilledCircle", "HollowCircle", "Filled45", "Filled30")],
    ]),
    ("Filled shapes and engineering patterns", 4, [
        *[(f"fill:{style}", style) for style in ("None", "Solid", "Hatch", "Diag135", "Cross", "Concrete", "Brick",
          "Reinforced", "Earth", "Sand", "Dots", "Horizontal", "Vertical", "DiagonalBrick", "Grid", "Weave")],
    ]),
    ("Text boxes and leader callouts", 3, [
        ("free:left", "Plain multilingual text"), ("free:center", "Centered text with fill"),
        ("free:rotated", "Rotated mixed-size text"),
        ("callout:Left", "Arrow on left"), ("callout:Right", "Arrow on right"), ("callout:Top", "Arrow on top"),
        ("callout:Bottom", "Arrow on bottom"), ("callout:CloudTop", "Cloud with top entry"),
        ("callout:CloudBottom", "Cloud with bottom entry"),
    ]),
    ("Text markups", 3, [
        *[(f"markup:{kind}:{angle}", f"{kind.title()} / {angle} deg")
          for kind in ("highlight", "underline", "strikeout", "squiggly") for angle in (0, 34)],
        ("fillhighlight", "Translucent area highlighter"),
    ]),
    ("Measurements and dimensions", 3, [
        *[(f"measure:{kind}", kind) for kind in
          ("Length", "Horizontal", "Vertical", "Polylength", "Perimeter", "Area", "Angle")],
        ("measure:AreaHatch", "Hatched area in square feet"), ("measure:LengthIn", "Angled dimension in inches"),
    ]),
    ("Stamps, snapshots and review notes", 3, [
        ("stamp", "Text stamp"), ("imagestamp", "Image stamp with outline"), ("transparentstamp", "Transparent PNG stamp"),
        ("vector", "Vector snapshot"), ("raster", "Raster snapshot"), ("group", "Grouped review items"),
        ("note", "Review comment and reply"), ("link", "Internal link to page 1"),
    ]),
]


def guide(output):
    output.mkdir(parents=True, exist_ok=True)
    cases = []
    with pdf.open() as doc:
        for index, (heading, columns, items) in enumerate(PAGES):
            rows = (len(items) + columns - 1) // columns
            page = doc.new_page(width=792, height=540)
            page.insert_text((26, 37), heading, fontsize=23, fontname="hebo", color=(0.12, 0.17, 0.24))
            page.insert_text((668, 38), f"PAGE {index + 1} / {len(PAGES)}", fontsize=9, fontname="hebo")
            width = (792 - 2 * 26) / columns
            height = (540 - 82) / rows
            for i, (key, title) in enumerate(items):
                x = 26 + i % columns * width
                y = 66 + i // columns * height
                page.draw_rect(pdf.Rect(x, y, x + width - 7, y + height - 7), color=(0.73, 0.77, 0.83), width=0.65)
                page.insert_text((x + 9, y + 16), f"{i + 1:02d}  {title}", fontsize=10, fontname="hebo",
                                 color=(0.16, 0.23, 0.33))
                box = [x + 14, y + 24, x + width - 20, y + height - 13]
                marker = f"READ{(index+1)*100+i+1}TEXT"
                if key.startswith("markup:"):
                    angle = int(key.split(":")[-1])
                    at = pdf.Point(x + 30, y + height * 0.77)
                    page.insert_text(at, marker, fontsize=16, fontname="hebo",
                                     morph=(at, pdf.Matrix(angle)), color=(0.14, 0.16, 0.2))
                elif key == "fillhighlight":
                    page.draw_line((x + 30, y + 58), (x + width - 32, y + 106), color=(0.15, 0.25, 0.4), width=2)
                elif key == "link":
                    label = pdf.Rect(box[0] + 14, box[1] + 20, box[2] - 10, box[3] - 15)
                    page.insert_text((label.x0, label.y0 + 20), "Return to the first page", fontsize=14, color=(0.08, 0.28, 0.55))
                cases.append({"Page": index, "Id": f"{index+1:02d}-{i+1:02d}", "Key": key,
                              "Title": title, "Marker": marker, "Box": box})
        for case in cases:
            if case["Key"] == "link":
                page = doc[case["Page"]]
                page.insert_link({"kind": pdf.LINK_GOTO, "page": 0, "from": pdf.Rect(*case["Box"])})
        doc.set_metadata({"title": "LYPDF annotation interoperability", "author": "LYPDF test fixture"})
        doc.set_toc([[1, title, index + 1] for index, (title, _, _) in enumerate(PAGES)])
        doc.save(output / "annotation-guide.pdf", garbage=4, deflate=True)
    with pdf.open() as vector:
        p = vector.new_page(width=160, height=70)
        p.draw_rect(pdf.Rect(4, 4, 156, 66), color=(0.05, 0.24, 0.48), fill=(0.86, 0.93, 0.99), width=1.5)
        p.draw_circle((28, 35), 16, color=(0.08, 0.49, 0.37), width=2.5)
        p.insert_text((53, 41), "VECTOR", fontname="hebo", fontsize=19, color=(0.05, 0.24, 0.48))
        vector.save(output / "vector-asset.pdf")
    (output / "annotation-guide.json").write_text(json.dumps(cases, indent=2), encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("output", type=Path)
    guide(parser.parse_args().output)
