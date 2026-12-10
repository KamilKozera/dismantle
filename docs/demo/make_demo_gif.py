"""Builds the README animation (docs/images/demo.gif): Dismantle moving from sentence to sentence.

The sentence rectangles come from Dismantle itself (Windows OCR + its sentence detection), and the dimming
uses the same math as the overlay shader (rounded rectangles with a soft edge), so the animation shows what
the app really does. Needs Python 3 with numpy and Pillow.

    msedge --headless=new --window-size=960,430 --screenshot=page.png docs/demo/article.html
    dismantle ocr file page.png --json > page.json
    python docs/demo/make_demo_gif.py page.png page.json docs/images/demo.gif
"""

import json
import sys

import numpy as np
from PIL import Image, ImageDraw

FPS = 15
OPACITY = 0.74     # how dark the rest of the screen gets
RADIUS = 10.0      # rounded corners of the bright area
FEATHER = 5.0      # soft edge of a sentence highlight
HOLD = 0.95        # seconds on each sentence
MOVE = 0.35        # seconds to move to the next one


def parse_rect(text):
    left, top, right, bottom = (float(v) for v in text.split(","))
    return np.array([left, top, right, bottom])


def sentences_from(ocr):
    page = ocr["data"]["files"][0]
    found = []
    for paragraph in page["paragraphs"]:
        if len(paragraph["sentences"]) < 2:
            continue  # headings and short lines: the animation reads the body text
        for sentence in paragraph["sentences"]:
            found.append([parse_rect(r) for r in sentence["rects"]])
    return found


def ease(t):
    return t * t * (3 - 2 * t)


def blend(a, b, t):
    """Morph one list of rectangles into another (missing ones grow out of the last one)."""
    n = max(len(a), len(b))
    a = a + [a[-1]] * (n - len(a))
    b = b + [b[-1]] * (n - len(b))
    return [ra + (rb - ra) * t for ra, rb in zip(a, b)]


def dim(image, rects):
    """Same signed-distance formula as the overlay shader: bright inside the rectangles, dark outside."""
    h, w = image.shape[:2]
    ys, xs = np.mgrid[0:h, 0:w].astype(np.float32) + 0.5
    d = np.full((h, w), 1e9, dtype=np.float32)
    for left, top, right, bottom in rects:
        hx, hy = (right - left) / 2, (bottom - top) / 2
        r = min(RADIUS, hx, hy)
        qx = np.abs(xs - (left + hx)) - hx + r
        qy = np.abs(ys - (top + hy)) - hy + r
        outside = np.sqrt(np.maximum(qx, 0) ** 2 + np.maximum(qy, 0) ** 2)
        inside = np.minimum(np.maximum(qx, qy), 0)
        d = np.minimum(d, outside + inside - r)
    t = np.clip(d / FEATHER, 0, 1)
    keep = 1 - OPACITY * t * t * (3 - 2 * t)
    return (image * keep[..., None]).astype(np.uint8)


def draw_cursor(frame, x, y):
    """Windows-style arrow pointer."""
    shape = [(0, 0), (0, 17), (4, 13), (7, 20), (10, 19), (7, 12), (12, 12)]
    points = [(x + px, y + py) for px, py in shape]
    draw = ImageDraw.Draw(frame)
    draw.polygon(points, fill=(255, 255, 255), outline=(0, 0, 0))


def main(page_png, ocr_json, out_gif):
    page = np.asarray(Image.open(page_png).convert("RGB")).astype(np.float32)
    with open(ocr_json, encoding="utf-8-sig") as f:
        sentences = sentences_from(json.load(f))
    if len(sentences) < 2:
        sys.exit("Need at least two sentences in the OCR output.")
    sentences = sentences[:4]

    # Cursor rests in the first line of each sentence, a little in from the left.
    stops = [(s[0][0] + min(90.0, (s[0][2] - s[0][0]) * 0.35), (s[0][1] + s[0][3]) / 2) for s in sentences]

    frames = []
    for i, current in enumerate(sentences):
        nxt = sentences[(i + 1) % len(sentences)]
        for k in range(int(HOLD * FPS)):
            frames.append((current, stops[i], k / (HOLD * FPS)))
        for k in range(int(MOVE * FPS)):
            t = ease((k + 1) / (MOVE * FPS))
            cx = stops[i][0] + (stops[(i + 1) % len(stops)][0] - stops[i][0]) * t
            cy = stops[i][1] + (stops[(i + 1) % len(stops)][1] - stops[i][1]) * t
            frames.append((blend(current, nxt, t), (cx, cy), 1.0))

    images = []
    for rects, (cx, cy), drift in frames:
        frame = Image.fromarray(dim(page, rects))
        # The pointer drifts slowly along the line while reading, like a hand on a mouse.
        draw_cursor(frame, int(cx + drift * 26), int(cy - 6))
        images.append(frame)

    # One shared palette for all frames: no colour flicker between frames.
    palette = images[0].quantize(colors=255, method=Image.Quantize.MEDIANCUT)
    gif = [im.quantize(palette=palette, dither=Image.Dither.NONE) for im in images]
    gif[0].save(out_gif, save_all=True, append_images=gif[1:], duration=int(1000 / FPS), loop=0, optimize=True, disposal=1)
    print(f"{out_gif}: {len(gif)} frames, {len(gif) / FPS:.1f} s")


if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
