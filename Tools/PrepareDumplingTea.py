import argparse
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

from PrepareTeaMotion import POSES, SIZE


def original_body(source):
    body = source.convert('RGB').crop((0, 490, 940, 1248))
    ink = body.convert('L').point(lambda level: 0 if level < 100 else 255)
    ImageDraw.floodfill(ink, (0, 0), 127)
    alpha = ink.point(lambda level: 0 if level == 127 else 255).filter(ImageFilter.GaussianBlur(.6))
    body.putalpha(alpha)
    body = body.crop(alpha.getbbox())
    body.thumbnail((272, 230), Image.Resampling.LANCZOS)
    result = Image.new('RGBA', (SIZE, SIZE))
    result.paste(body, ((SIZE - body.width) // 2, 282 - body.height))
    return result


def props(atlas):
    rgb = np.asarray(atlas.convert('RGB'), dtype='float32')
    saturation = np.minimum(rgb[..., 0], rgb[..., 2]) - rgb[..., 1]
    alpha = ((215 - saturation) / 195).clip(0, 1)
    rgb = ((rgb - (1-alpha[..., None]) * [249, 9, 251]) / np.maximum(.02, alpha[..., None])).clip(0, 255)
    clean = Image.fromarray(np.dstack((rgb, 255 * alpha)).astype('uint8'))
    masks = {
        'Camera': ((119, 896), (142, 884), (161, 881), (169, 855), (176, 846), (207, 846), (215, 861), (238, 862), (248, 876), (249, 893), (260, 896), (270, 913), (276, 937), (267, 957), (247, 969), (126, 969), (108, 958), (103, 941), (104, 917)),
        'Cup': ((507, 900), (527, 890), (553, 887), (581, 889), (611, 886), (630, 891), (638, 902), (642, 918), (661, 917), (666, 925), (663, 944), (647, 957), (634, 955), (621, 971), (607, 977), (571, 979), (545, 974), (527, 959), (510, 959), (500, 951), (495, 932)),
        'Notes': ((853, 980), (882, 959), (914, 945), (944, 947), (977, 951), (1050, 833), (1070, 818), (1082, 822), (1094, 831), (1099, 840), (1096, 850), (1054, 908), (1066, 917), (1067, 935), (1055, 947), (1039, 949), (1010, 944), (1002, 955), (1040, 954), (1060, 955), (1073, 964), (1062, 989), (991, 987), (969, 999), (938, 993), (852, 989)),
        'Laptop': ((1206, 897), (1321, 900), (1330, 905), (1355, 964), (1409, 956), (1432, 965), (1432, 978), (1375, 998), (1236, 994), (1227, 987))
    }
    for name, polygon in masks.items():
        mask = Image.new('L', clean.size)
        ImageDraw.Draw(mask).polygon(polygon, fill=255)
        prop = clean.copy()
        prop.putalpha(Image.fromarray(np.minimum(np.asarray(clean.getchannel('A')), np.asarray(mask))))
        prop = prop.crop(prop.getbbox())
        prop.thumbnail({'Camera': (97, 77), 'Cup': (100, 61), 'Notes': (118, 84), 'Laptop': (138, 68)}[name], Image.Resampling.LANCZOS)
        yield name, prop


def pose(body, name, amount, accessories):
    axis_x, axis_y = np.meshgrid(np.arange(0, SIZE+1, 8), np.arange(0, SIZE+1, 8))

    def field(cx, cy, rx, ry):
        return np.maximum(0, 1 - ((axis_x-cx)/rx)**2 - ((axis_y-cy)/ry)**2) ** 2

    tail = field(261, 239, 69, 52)
    face = field(141, 177, 132, 87)
    tongue = field(140, 252, 84, 77)
    ear = field(87, 84, 60, 48)
    dx = 4 * amount * tail
    dy = -8 * amount * tail - 2 * amount * ear + 5 * amount * tongue
    if name in ('LookLeft', 'LookRight'):
        side = -1 if name == 'LookLeft' else 1
        dx += side * (7 + 9 * amount) * (face + .65 * tongue)
        dy -= (3 + 6 * amount) * (ear if side < 0 else field(208, 86, 60, 45))
    elif name == 'Blink':
        for eye in (94, 183):
            dy -= (axis_y - 166) * .98 * field(eye, 165, 36, 20)
        dy -= 8 * tongue
    elif name == 'Thumb':
        dy -= (24 + 13 * amount) * tongue
        dx += (7 + 8 * amount) * tongue
    elif name in ('WaveIn', 'Wave'):
        paw = field(214, 249, 59, 60)
        dy -= ((13 if name == 'WaveIn' else 32) + 12 * amount) * paw
        dx += (4 + 6 * amount) * paw
        dy -= 6 * (1 + amount) * ear
    elif name == 'Lift':
        dy += (.11 + .027 * amount) * (axis_y - 188) - 18
        dx -= .06 * (axis_x - 154)
    elif name in ('Land', 'Cup'):
        strength = .048 * (4 * amount) if name == 'Land' else .035 + .024 * amount
        dx += strength * .55 * (axis_x - 150)
        dy -= strength * (axis_y - 280)
    elif name == 'Notes':
        dx += 4 * amount * face
    sx, sy = axis_x - dx, axis_y - dy
    mesh = []
    for row in range(SIZE//8):
        for col in range(SIZE//8):
            corners = ((row,col), (row+1,col), (row+1,col+1), (row,col+1))
            mesh.append(((col*8,row*8,(col+1)*8,(row+1)*8), tuple(val for point in corners for val in (sx[point], sy[point]))))
    frame = body.transform(body.size, Image.Transform.MESH, mesh, Image.Resampling.BICUBIC)
    if name in accessories:
        prop = accessories[name]
        x, y = {'Camera': (134, 218), 'Cup': (139, 246), 'Notes': (151, 260), 'Laptop': (152, 264)}[name]
        frame.alpha_composite(prop, (x - prop.width//2, y - prop.height//2 - round(3*amount)))
    return frame


def main():
    parser = argparse.ArgumentParser(description='Animate the actual foreground QQ mascot; only props come from the generated atlas.')
    parser.add_argument('reference', type=Path)
    parser.add_argument('atlas', type=Path)
    parser.add_argument('destination', type=Path)
    args = parser.parse_args()
    args.destination.mkdir(parents=True, exist_ok=True)
    with Image.open(args.reference) as reference, Image.open(args.atlas) as art:
        body = original_body(reference)
        accessories = dict(props(art))
        for name in (*POSES, 'Land'):
            strip = Image.new('RGBA', (SIZE*5, SIZE))
            for stage in range(5):
                frame = body if name == 'Ready' and stage == 0 else pose(body, name, stage/4, accessories)
                strip.paste(frame, (SIZE*stage, 0))
            strip.save(args.destination / (name + '.png'), optimize=True)


if __name__ == '__main__':
    main()
