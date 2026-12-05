from pathlib import Path
import sys

import cv2
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'Tools'))
from PrepareScarfDragon import cells, register


def frame(name, stage):
    with Image.open(ROOT / 'CXRAIHelper/Assets/Dragon' / (name + '.png')) as strip:
        size = strip.height
        return np.array(strip.crop((stage*size, 0, (stage+1)*size, size)))


def main():
    tiles = cells(ROOT / 'docs/design/scarf-dragon/gaze.png', 3)
    height = np.median([tile.height for tile in tiles])
    approved = [np.array(register(tile, height)) for tile in tiles]
    for index, original in enumerate(approved):
        row, column = divmod(index, 3)
        assert np.array_equal(frame('Gaze' + str(2*row), 2*column), original), ('gaze', index)

    eye_regions = {1:(101,52,154,78), 3:(96,64,144,87), 4:(103,69,152,91), 7:(105,83,150,110)}
    checks = [('Wave',4,4), ('Camera',4,3), ('Cup',4,4), ('Notes',0,7), ('Laptop',2,7), ('Lift',0,1)]
    for name, turned in (('IntoCamera',3), ('IntoLift',1)):
        checks.extend((name, stage, 4 if stage < 2 else turned) for stage in range(5))
    for name, stage, direction in checks:
        left, top, right, bottom = eye_regions[direction]
        expected = approved[direction][top:bottom,left:right,:3].copy()
        actual = frame(name,stage)[:,:,:3].copy()
        scores = cv2.matchTemplate(actual, expected, cv2.TM_CCOEFF_NORMED)
        _, score, _, (col,row) = cv2.minMaxLoc(scores)
        matched = actual[row:row+bottom-top,col:col+right-left]
        assert score > .995 and np.mean(np.all(matched == expected,axis=2)) > .98, (name,stage,score)
    print(f'PASS: nine approved views and {len(checks)} action/transition faces retain the original eyes and muzzle.')


if __name__ == '__main__':
    main()
