"""Bake Vinque lettering into a shared overlay for the native wood texture."""

import argparse
import json
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


WIDTH = 768
ROW_HEIGHT = 128


def read_labels(manifest):
    data = json.loads(manifest.read_text(encoding="utf-8-sig"))
    signs = data["signs"] if isinstance(data, dict) else data
    labels = {board["text"] for sign in signs for board in sign["boards"]}
    if not labels or any(not isinstance(label, str) or not label or label != label.strip() for label in labels):
        raise ValueError("The signs manifest must contain nonempty board labels without surrounding spaces.")
    return sorted(labels)


def letter(image, label, font_path):
    draw = ImageDraw.Draw(image)
    for size in range(70, 27, -1):
        font = ImageFont.truetype(str(font_path), size)
        a, b, c, d = draw.textbbox((0, 0), label, font=font, stroke_width=1)
        if c - a <= 388 and d - b <= 82:
            break
    else:
        raise ValueError(f"The board text {label!r} cannot fit in one line at readable size.")

    # Either face can be mapped with the blade pointing left or right.
    x = int(WIDTH * .5 - (a + c) / 2)
    y = int(ROW_HEIGHT * .49 - (b + d) / 2)
    draw.text((x + 1, y + 2), label, font=font, fill=(47, 31, 22, 255), stroke_width=2)
    draw.text((x, y), label, font=font, fill=(248, 233, 199, 255), stroke_width=1, stroke_fill=(223, 203, 160, 255))


def make_atlas(labels, png_path, index_path, font_path):
    used_height = (len(labels) + 1) * ROW_HEIGHT
    height = 1 << (used_height - 1).bit_length()
    background = (248, 233, 199, 0)
    atlas = Image.new("RGBA", (WIDTH, height), color=background)

    def rectangle(row):
        # UVs use Unity's lower-left origin. Four texels per edge leave room for filtering.
        gutter = 4.5
        return {
            "row": row,
            "uMin": gutter / WIDTH,
            "vMin": 1 - ((row + 1) * ROW_HEIGHT - gutter) / height,
            "uMax": (WIDTH - gutter) / WIDTH,
            "vMax": 1 - (row * ROW_HEIGHT + gutter) / height,
        }

    for row, label in enumerate(labels, 1):
        cell = Image.new("RGBA", (WIDTH, ROW_HEIGHT), color=background)
        letter(cell, label, font_path)
        atlas.paste(cell, (0, row * ROW_HEIGHT))

    png_path.parent.mkdir(parents=True, exist_ok=True)
    index_path.parent.mkdir(parents=True, exist_ok=True)
    atlas.save(png_path, format="PNG", optimize=True)
    index = {
        "width": WIDTH,
        "height": height,
        "rowHeight": ROW_HEIGHT,
        "labelOrder": labels,
        "labels": {label: rectangle(row) for row, label in enumerate(labels, 1)},
    }
    index_path.write_text(json.dumps(index, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("png", type=Path)
    parser.add_argument("index", type=Path)
    parser.add_argument("--font", type=Path, required=True)
    args = parser.parse_args()
    make_atlas(read_labels(args.manifest), args.png, args.index, args.font)
