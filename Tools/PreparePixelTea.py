import argparse
from pathlib import Path

import numpy as np
from PIL import Image

from PrepareTeaMotion import POSES, cutouts


SIZE = 128
LEGACY = {'Ready': '4', 'Wave': 'Hello', 'Camera': '1', 'Cup': '2', 'Notes': 'Chat', 'Laptop': 'Desktop'}
COLORS = ('17171b', '292629', '443c39', '61554c', '817267', 'a99685', 'cabaa1', 'e1cfb8', 'f1e4cf', 'fff1dc',
          '192a37', '203b50', '2d4a61', '385b76', '547590', '125078', '237ca6', '54b7d2', 'a2e1e5',
          '39351e', '4c4727', '655c31', '7c7043', '948559', '664922', '886025', 'a77a2b', 'c39436',
          'deb24c', 'ebc266', '514244', '995d53', 'cf917b')
SWATCH = Image.new('P', (1, 1))
SWATCH.putpalette([int(color[start:start + 2], 16) for color in COLORS for start in (0, 2, 4)])


def indexed(image):
    small = image.resize((SIZE, SIZE), Image.Resampling.LANCZOS)
    color = small.convert('RGB').quantize(palette=SWATCH, dither=Image.Dither.NONE).convert('RGBA')
    color.putalpha(small.getchannel('A').point(lambda alpha: 255 if alpha >= 120 else 0))
    return color


def legacy(source, name):
    with Image.open(source) as old:
        body = old.crop(old.getbbox())
    scale = min(282 / body.height, 293 / body.width)
    body = body.resize((round(body.width * scale), round(body.height * scale)), Image.Resampling.LANCZOS)
    rows, cols = np.where(np.asarray(body.getchannel('A')) > 128)
    feet = cols[rows > body.height * .92]
    anchor = body.width / 2 if name == 'Laptop' else (feet.min() + feet.max()) / 2
    base = Image.new('RGBA', (320, 320))
    base.paste(body, (min(316 - body.width, round(150 - anchor)), 304 - body.height))
    return indexed(base)


def tween(first, last, fraction):
    first, last = np.asarray(first), np.asarray(last)
    result = np.zeros_like(first)
    for row, (left, right) in enumerate(zip(first, last)):
        before, after = np.flatnonzero(left[:, 3]), np.flatnonzero(right[:, 3])
        selected = before if fraction < .5 else after
        if not selected.size:
            continue
        if not before.size or not after.size:
            result[row] = left if fraction < .5 else right
            continue
        start, stop = np.rint((1 - fraction) * before[[0, -1]] + fraction * after[[0, -1]]).astype(int)
        samples = np.rint(np.linspace(selected[0], selected[-1], stop - start + 1)).astype(int)
        result[row, start:stop + 1] = (left if fraction < .5 else right)[samples]
    return Image.fromarray(result)


def pulse(frame, name, amount):
    y_pixels, x_pixels = np.indices((SIZE, SIZE), dtype=float)
    row, col = y_pixels / 2, x_pixels / 2
    tail = np.clip((col - 37) / 14, 0, 1) * np.clip(1 - abs(row - 46) / 14, 0, 1)
    chest = np.maximum(0, 1 - ((col - 30) / 24)**2 - ((row - 23) / 27)**2)
    dx = 1.4 * tail
    dy = -3.3 * tail - 1.5 * chest
    if name in ('Thumb', 'WaveIn'):
        dy -= 2.2 * np.maximum(0, 1 - ((col - 18)/13)**2 - ((row - 25)/13)**2)
    if name == 'Lift':
        dy -= 2 * np.clip((row - 28)/22, 0, 1)
    if name == 'Land':
        dy, dx = .077 * (61 - row), .043 * (col - 30)
    src_y = np.rint(y_pixels - 2 * amount * dy).astype(int).clip(0, SIZE - 1)
    src_x = np.rint(x_pixels - 2 * amount * dx).astype(int).clip(0, SIZE - 1)
    return Image.fromarray(np.asarray(frame)[src_y, src_x])


def strip(destination, name, frames):
    image = Image.new('RGBA', (SIZE * 5, SIZE))
    for stage, frame in enumerate(frames):
        image.paste(frame, (stage * SIZE, 0))
    image.save(destination / (name + '.png'), optimize=True)


def main():
    parser = argparse.ArgumentParser(description='Remaster original Tea poses at native 128px with a shared swatch and hard-edged keys.')
    parser.add_argument('atlas', type=Path)
    parser.add_argument('originals', type=Path)
    parser.add_argument('destination', type=Path)
    args = parser.parse_args()
    args.destination.mkdir(parents=True, exist_ok=True)
    with Image.open(args.atlas) as atlas:
        poses = {name: indexed(frame) for name, frame in cutouts(atlas)}
    for name, suffix in LEGACY.items():
        poses[name] = legacy(args.originals / ('MasterTea' + suffix + '.png'), name)
    for name in ('LookLeft', 'LookRight', 'Blink'):
        head = poses[name]
        body = poses['Ready'].copy()
        body.paste(head.crop((0, 0, SIZE, 52)), (0, 0))
        poses[name] = body
    poses['Land'] = poses['Ready']
    for name in (*POSES, 'Land'):
        base = poses[name]
        if name in LEGACY:
            suffix = LEGACY[name]
            alternate = legacy(args.originals / ('MasterTea' + suffix + ('-1png.png' if suffix == '1' else '-1.png')), name)
            strip(args.destination, name, (pulse(tween(base, alternate, step/4), name, step/4) for step in range(5)))
        else:
            strip(args.destination, name, (pulse(base, name, step/4) for step in range(5)))
    for name in ('LookLeft', 'LookRight', 'WaveIn', 'Wave', 'Thumb', 'Lift', 'Camera', 'Cup'):
        start = poses['WaveIn' if name == 'Wave' else 'Ready']
        strip(args.destination, 'Into' + name, (tween(start, poses[name], step/6) for step in range(1, 6)))


if __name__ == '__main__':
    main()
