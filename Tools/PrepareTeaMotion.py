import argparse
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw


POSES = ('Ready', 'LookLeft', 'LookRight', 'Blink', 'WaveIn', 'Wave', 'Thumb', 'Lift',
         'Camera', 'Cup', 'Notes', 'Laptop')
SIZE = 320
SOLE = 304


def cutouts(source):
    rgb = np.asarray(source.convert('RGB'), dtype=np.float32)
    red, green, blue = rgb.transpose(2, 0, 1)
    spill = (np.minimum(red, blue) - green).clip(0, 255)
    alpha = (1 - (spill - 8) / 215).clip(0, 1)
    alpha[alpha < .055] = 0
    pink = np.array([249, 9, 251], dtype=np.float32)
    rgb = ((rgb - (1 - alpha[..., None]) * pink) / np.maximum(alpha[..., None], .02)).clip(0, 255)
    rgba = Image.fromarray(np.dstack((rgb, alpha * 255)).round().astype('uint8'))
    width, height = rgba.size
    occupancy = (alpha > .6).sum(axis=1)
    boundaries = [0]
    for target in (height // 3, 2 * height // 3):
        near = np.arange(target - 14, target + 15)
        boundaries.append(int(min(near, key=lambda row: (occupancy[row], abs(row - target)))))
    boundaries.append(height)
    for index, name in enumerate(POSES):
        row, col = divmod(index, 4)
        cell = rgba.crop((col * width // 4, boundaries[row], (col + 1) * width // 4, boundaries[row+1]))
        mask = np.asarray(cell.getchannel('A')) > 128
        rows, cols = np.where(mask)
        top, bottom = rows.min(), rows.max()
        feet = cols[rows > bottom - (bottom - top) * .08]
        anchor = (feet.min() + feet.max()) / 2 if name != 'Lift' else 185 * width / 1536
        scale = 282 / (bottom - top + 1) if name != 'Lift' else 282 / (315 * height / 1024)
        y_offset = SOLE - bottom * scale if name != 'Lift' else 20 - top * scale
        yield name, cell.transform((SIZE, SIZE), Image.Transform.AFFINE,
                                   (1 / scale, 0, anchor - 150 / scale, 0, 1 / scale, -y_offset / scale),
                                   resample=Image.Resampling.BICUBIC)


def summer_optic(source):
    sheet = source.convert('RGBA')
    lens = sheet.crop((136, 54, 161, 71))
    mask = Image.new('L', lens.size)
    ImageDraw.Draw(mask).polygon([(0, 0), (24, 1), (23, 9), (18, 15), (6, 16), (2, 12)], fill=255)
    lens.putalpha(mask)
    sheet.alpha_composite(lens.resize((18, 12), Image.Resampling.LANCZOS).rotate(-9, expand=True), (745, 51))
    sheet.alpha_composite(lens.resize((4, 8), Image.Resampling.LANCZOS), (436, 49))
    return sheet


def inbetweens(name, image, summer=False):
    axis_y, axis_x = np.mgrid[:SIZE, :SIZE].astype('float32')

    def region(cx, cy, rx, ry):
        radius = ((axis_x - cx) / rx) ** 2 + ((axis_y - cy) / ry) ** 2
        return np.maximum(0, 1 - radius) ** 2

    dx = np.zeros_like(axis_x)
    dy = -2.4 * region(150, 116, 113, 155)
    tail_left = name == 'LookRight'
    tail = region(46 if tail_left else 260, 228 if name != 'Lift' else 196, 78, 66)
    dx += (-4 if tail_left else 4) * tail
    dy -= 12 * tail
    if name in ('Ready', 'Blink', 'LookLeft', 'LookRight'):
        dy -= 2.8 * region(153, 29, 43, 32)
    elif name == 'Wave':
        palm = region(75, 68, 70, 80)
        dx -= 15 * palm
        dy += 3 * palm
    elif name == 'Thumb':
        dy -= 7 * region(98, 111, 46, 55)
    elif name == 'Camera':
        dy -= 4 * region(128, 80, 73, 65)
        if summer:
            fan = region(112, 85, 52, 72)
            dx -= 12 * fan
            dy -= 7 * fan
    elif name == 'Cup':
        dy -= 5 * region(120, 87, 68, 59)
    elif name in ('Laptop', 'Notes'):
        paw = region(148 if name == 'Laptop' else 113, 120, 48, 35)
        dx += (3 if name == 'Notes' else 1) * paw
        dy += 4 * paw
    elif name == 'Lift':
        dx += 5 * region(145, 230, 85, 75)
        dy -= 5 * region(145, 240, 83, 65)

    strip = Image.new('RGBA', (SIZE * 5, SIZE))
    strip.paste(image, (0, 0))
    for stage in range(1, 5):
        factor = stage / 4
        source_x, source_y = axis_x - factor * dx, axis_y - factor * dy
        mesh = []
        for top in range(0, SIZE, 8):
            for left in range(0, SIZE, 8):
                right, bottom = left + 8, top + 8
                corners = ((left, top), (left, bottom), (right, bottom), (right, top))
                quad = tuple(value for col, row in corners for value in (
                    source_x[min(row, SIZE-1), min(col, SIZE-1)] + int(col == SIZE),
                    source_y[min(row, SIZE-1), min(col, SIZE-1)] + int(row == SIZE)))
                mesh.append(((left, top, right, bottom), quad))
        frame = image.transform(image.size, Image.Transform.MESH, mesh, Image.Resampling.BICUBIC)
        strip.paste(frame, (stage * SIZE, 0))
    return strip


def main():
    parser = argparse.ArgumentParser(description='Prepare the twelve sunburst poses as registered, alpha-only motion strips.')
    parser.add_argument('source', type=Path)
    parser.add_argument('destination', type=Path)
    parser.add_argument('--summer', action='store_true')
    args = parser.parse_args()
    args.destination.mkdir(parents=True, exist_ok=True)
    with Image.open(args.source) as original:
        for name, frame in cutouts(summer_optic(original) if args.summer else original):
            inbetweens(name, frame, args.summer).save(args.destination / (name + '.png'), optimize=True)
            if name == 'Ready':
                land = Image.new('RGBA', (SIZE * 5, SIZE))
                for stage in range(5):
                    width, height = 1 + .006 * stage, 1 - .012 * stage
                    compressed = frame.transform(frame.size, Image.Transform.AFFINE,
                                                 (1 / width, 0, 150 * (1 - 1 / width),
                                                  0, 1 / height, SOLE * (1 - 1 / height)),
                                                 resample=Image.Resampling.BICUBIC)
                    land.paste(compressed, (SIZE * stage, 0))
                land.save(args.destination / 'Land.png', optimize=True)


if __name__ == '__main__':
    main()
