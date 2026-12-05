import argparse
from pathlib import Path

import cv2
import numpy as np
from PIL import Image


def load_pose(directory, name):
    with Image.open(directory / (name + '.png')) as strip:
        return np.asarray(strip.crop((0, 0, strip.height, strip.height)).convert('RGBa')).astype('float32')


def features(frame):
    image = frame[:, :, :3] + (255 - frame[:, :, 3:4]) * .57
    return cv2.cvtColor(image.astype('uint8'), cv2.COLOR_RGB2GRAY)


def tweens(engine, start, end, times):
    source, target = features(start), features(end)
    forward = engine.calc(source, target, None)
    backward = engine.calc(target, source, None)
    height, width = source.shape
    grid = np.dstack(np.meshgrid(np.arange(width), np.arange(height))).astype('float32')
    for time in times:
        left = cv2.remap(start, grid-forward*time, None, cv2.INTER_LINEAR)
        right = cv2.remap(end, grid-backward*(1-time), None, cv2.INTER_LINEAR)
        blended = left * (1-time) + right * time
        sharp = np.abs(left[:, :, 3] - right[:, :, 3]) > 120
        blended[sharp] = (left if time < .5 else right)[sharp]
        blended[:, :, :3] *= 255 / np.maximum(1, blended[:, :, 3:4])
        yield Image.fromarray(blended.clip(0, 255).astype('uint8'))


def bake(directory):
    engine = cv2.DISOpticalFlow_create(cv2.DISOPTICAL_FLOW_PRESET_MEDIUM)
    engine.setFinestScale(0)
    times = [(stage / 6)**2 * (3 - 2*stage/6) for stage in range(1, 6)]
    for name in ('LookLeft', 'LookRight', 'WaveIn', 'Wave', 'Thumb', 'Lift', 'Camera', 'Cup'):
        start = load_pose(directory, 'WaveIn' if name == 'Wave' else 'Ready')
        end = load_pose(directory, name)
        height, width = start.shape[:2]
        strip = Image.new('RGBA', (width * 5, height))
        for stage, frame in enumerate(tweens(engine, start, end, times)):
            strip.paste(frame, (width*stage, 0))
        strip.save(directory / ('Into' + name + '.png'), optimize=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description='Bake bidirectional motion in-betweens for both desktop styles, offline.')
    parser.add_argument('directories', nargs='+', type=Path)
    for directory in parser.parse_args().directories:
        bake(directory)
