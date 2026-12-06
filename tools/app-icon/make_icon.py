"""StatForge app icon: a 3D (isometric) histogram with a normal curve on a rounded tile."""
import math, sys
from PIL import Image, ImageDraw, ImageFilter

S = 1024  # master size, downsampled for every icon size


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))


def hexc(h, a=255):
    h = h.lstrip('#')
    return (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16), a)


def vgradient(size, top, bottom):
    w, h = size
    g = Image.new('RGBA', size)
    d = ImageDraw.Draw(g)
    for y in range(h):
        d.line([(0, y), (w, y)], fill=lerp(top, bottom, y / max(1, h - 1)))
    return g


def fill_poly_gradient(img, poly, top, bottom):
    xs = [p[0] for p in poly]; ys = [p[1] for p in poly]
    x0, y0, x1, y1 = int(min(xs)), int(min(ys)), int(math.ceil(max(xs))), int(math.ceil(max(ys)))
    mask = Image.new('L', img.size, 0)
    ImageDraw.Draw(mask).polygon(poly, fill=255)
    grad = Image.new('RGBA', img.size, (0, 0, 0, 0))
    grad.paste(vgradient((x1 - x0 + 1, y1 - y0 + 1), top, bottom), (x0, y0))
    img.paste(grad, (0, 0), mask)


def main(out_ico, out_png):
    img = Image.new('RGBA', (S, S), (0, 0, 0, 0))

    # Tile: rounded square, deep blue gradient, soft top highlight.
    m = 40
    tile_mask = Image.new('L', (S, S), 0)
    ImageDraw.Draw(tile_mask).rounded_rectangle([m, m, S - m, S - m], radius=200, fill=255)
    shadow = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(shadow).rounded_rectangle([m, m + 18, S - m, S - m + 18], radius=200, fill=(0, 0, 0, 120))
    img.alpha_composite(shadow.filter(ImageFilter.GaussianBlur(18)))
    img.paste(vgradient((S, S), hexc('#2B4C9B'), hexc('#0E1A3A')), (0, 0), tile_mask)
    hl = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(hl).ellipse([-200, -620, S + 200, 430], fill=(255, 255, 255, 34))
    img.paste(Image.alpha_composite(img, hl), (0, 0), tile_mask)

    # Floor shadow under the bars.
    fs = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(fs).ellipse([170, 760, 880, 880], fill=(0, 0, 0, 110))
    img.alpha_composite(fs.filter(ImageFilter.GaussianBlur(22)))

    # Isometric bars (histogram of a roughly normal distribution).
    base_y = 805
    w, dx, dy = 118, 62, 40          # front width, depth offset
    x0, gap = 200, 24
    heights = [190, 380, 520, 330]
    colors = ['#38BDF8', '#22C55E', '#F59E0B', '#F43F5E']
    tops = []
    for i, (h, c) in enumerate(zip(heights, colors)):
        x = x0 + i * (w + gap)
        y = base_y - h
        base = hexc(c)
        dark = lerp(base, (0, 0, 0, 255), 0.42)
        light = lerp(base, (255, 255, 255, 255), 0.38)
        front = [(x, y), (x + w, y), (x + w, base_y), (x, base_y)]
        side = [(x + w, y), (x + w + dx, y - dy), (x + w + dx, base_y - dy), (x + w, base_y)]
        top = [(x, y), (x + dx, y - dy), (x + w + dx, y - dy), (x + w, y)]
        fill_poly_gradient(img, side, lerp(dark, base, 0.25), lerp(dark, (0, 0, 0, 255), 0.3))
        fill_poly_gradient(img, front, lerp(base, light, 0.35), lerp(base, dark, 0.35))
        fill_poly_gradient(img, top, light, lerp(light, base, 0.4))
        d = ImageDraw.Draw(img)
        d.line(front + [front[0]], fill=(255, 255, 255, 60), width=4)
        tops.append((x + (w + dx) / 2, y - dy / 2))

    # Normal curve over the bars, with a soft glow.
    cx, sd, peak, floor_y = 525, 175, 505, 810
    pts = [(xx, floor_y - peak * math.exp(-((xx - cx) ** 2) / (2 * sd * sd)) - 40) for xx in range(150, 905, 5)]
    glow = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(glow).line(pts, fill=(255, 236, 160, 200), width=46, joint='curve')
    img.alpha_composite(glow.filter(ImageFilter.GaussianBlur(16)))
    ImageDraw.Draw(img).line(pts, fill=(255, 255, 255, 255), width=24, joint='curve')
    # Mean marker.
    my = floor_y - peak - 40
    ImageDraw.Draw(img).ellipse([cx - 26, my - 26, cx + 26, my + 26], fill=(255, 214, 90, 255), outline=(255, 255, 255, 255), width=8)

    # Clip everything to the tile + its shadow region.
    img.save(out_png)
    sizes = [(256, 256), (128, 128), (64, 64), (48, 48), (40, 40), (32, 32), (24, 24), (20, 20), (16, 16)]
    img.save(out_ico, format='ICO', sizes=sizes)


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
