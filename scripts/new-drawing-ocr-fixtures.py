from io import BytesIO
import json
from pathlib import Path
import sys
import pymupdf
from PIL import Image, ImageDraw, ImageFont

out = Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=True)
fonts = (ImageFont.truetype(r"C:\Windows\Fonts\msyh.ttc", 145),
         ImageFont.truetype(r"C:\Windows\Fonts\arial.ttf", 145))
titles = ["建筑平面图", "结构平面图", "防水构造图", "建筑立面图",
          "墙身大样图", "屋面布置图", "门窗详图", "楼梯剖面图"]
expected = {}
for index, title in enumerate(titles, 1):
    number = f"A-{index:03}"
    name = f"{index:02}.pdf"
    expected[name] = [number, title]
    with pymupdf.open() as pdf:
        page = pdf.new_page(width=841.89, height=595.28)
        for text, font, box in [(number, fonts[1], (440, 494, 540, 524)),
                                (title, fonts[0], (555, 494, 755, 524))]:
            img = Image.new("RGB", ((box[2] - box[0]) * 6, 180), "white")
            ImageDraw.Draw(img).text((16, 90), text, fill="black", font=font, anchor="lm")
            buffer = BytesIO()
            img.save(buffer, format="PNG")
            page.insert_image(pymupdf.Rect(box), stream=buffer.getvalue())
        page.insert_text(pymupdf.Point(445, 560), "REV Z", fontsize=16)
        if index == 2:
            page.add_freetext_annot(pymupdf.Rect(440, 494, 540, 524), "THIS IS AN ANNOTATION",
                                    fontsize=8, fill_color=(1, 1, 1), opacity=1)
        pdf.save(out / name, deflate=True)
(out / "expected.json").write_text(json.dumps(expected, ensure_ascii=False), encoding="utf-8")
