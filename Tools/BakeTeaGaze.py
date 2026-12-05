import argparse
from pathlib import Path

import cv2
import numpy as np
from PIL import Image


def key(directory, name, stage=0):
    with Image.open(directory / (name + '.png')) as strip:
        size = strip.height
        return strip.crop((size * stage, 0, size * (stage + 1), size)).convert('RGBA')


def bake(directory):
    pixel = directory.name == 'Pixel'
    dumpling = directory.name == 'Dumpling'
    poses = [key(directory, 'LookLeft', 4 if dumpling else 0), key(directory, 'IntoLookLeft', 2),
             key(directory, 'Ready'), key(directory, 'IntoLookRight', 2), key(directory, 'LookRight', 4 if dumpling else 0)]
    size = poses[2].height
    row, col = np.indices((size, size), dtype='float32') / size
    cx, cy = (.48, .54) if dumpling else (.46, .225 if pixel else .17)
    width, height = (.47, .36) if dumpling else (.24, .21 if pixel else .16)
    face = np.maximum(0, 1 - ((col - cx) / width)**2 - ((row - cy) / height)**2)**1.4
    for pitch in range(-2, 3):
        ribbons = [Image.new('RGBA', (size * 5, size)) for phase in range(3)]
        for column, image in enumerate(poses):
            yaw = column - 2
            nod = pitch * (.023 if dumpling else .016) * face
            roll = pitch * yaw * (col - cx) * .045 * face
            tail_x = .17 if directory.name == 'Tea' and yaw > 0 else .81
            tail = np.maximum(0, 1 - ((col-tail_x)/.24)**2 - ((row-.73)/.23)**2)**2
            chest = np.maximum(0, 1 - ((col-.47)/.34)**2 - ((row-.36)/.45)**2)
            for phase, ribbon in enumerate(ribbons):
                if not (pitch or phase):
                    ribbon.paste(image, (column * size, 0))
                    continue
                pixels = np.asarray(image if pixel else image.convert('RGBa'))
                warped = cv2.remap(pixels, (col - pitch * yaw * .002 * face - phase * .004 * tail) * size,
                                   (row - nod - roll + phase * (.017 * tail + .004 * chest)) * size, cv2.INTER_NEAREST if pixel else cv2.INTER_LINEAR)
                ribbon.paste(Image.frombytes('RGBA' if pixel else 'RGBa', image.size, warped.tobytes()).convert('RGBA'), (column * size, 0))
        for phase, ribbon in enumerate(ribbons):
            ribbon.save(directory / ('Gaze' + str(phase * 5 + pitch + 2) + '.png'), optimize=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description='Bake registered yaw and pitch poses, preserving pixel-art edges and the asymmetric optic.')
    parser.add_argument('directories', nargs='+', type=Path)
    for target in parser.parse_args().directories:
        bake(target)
