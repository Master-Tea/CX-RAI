import argparse
from pathlib import Path

import cv2
import numpy as np
from PIL import Image, ImageDraw

from BakeTeaTransitions import tweens


SIZE, SOLE, HEIGHT = 256, 244, 224
ROW, COL = np.indices((SIZE, SIZE), dtype='float32')


def cells(path, columns):
    with Image.open(path) as source:
        rgb = np.asarray(source.convert('RGB'), dtype='float32')
    blue = rgb[..., 2] - rgb[..., :2].max(axis=2)
    matte = np.median(rgb[blue > 140], axis=0)
    alpha = (1 - (blue - 3) / (matte[2] - max(matte[:2]) - 5)).clip(0, 1)
    alpha[alpha < .045] = 0
    color = ((rgb - (1 - alpha[..., None]) * matte) / np.maximum(alpha[..., None], .01)).clip(0, 255)
    color[..., 2] = np.minimum(color[..., 2], color[..., :2].max(axis=2) + 3)
    rgba = np.dstack((color, alpha * 255)).round().astype('uint8')
    count, labels, stats, centers = cv2.connectedComponentsWithStats((alpha > 0).astype('uint8'))
    main = sorted(range(1, count), key=lambda label: stats[label, 4], reverse=True)[:columns * 3]
    if len(main) != columns * 3 or min(stats[label, 4] for label in main) < 1500:
        raise ValueError(f'Expected {columns * 3} separate full-body drawings in {path}')
    groups = {label: [label] for label in main}
    for label in range(1, count):
        if label in groups or stats[label, 4] < 8:
            continue
        left, top, width, height = stats[label, :4]
        def gap(other):
            ox, oy, ow, oh = stats[other, :4]
            return np.hypot(max(0, ox-left-width, left-ox-ow), max(0, oy-top-height, top-oy-oh))
        nearest = min(main, key=gap)
        if gap(nearest) < rgb.shape[1] / columns * .12:
            groups[nearest].append(label)
    main.sort(key=lambda label: centers[label, 1])
    result = []
    for row in range(3):
        for label in sorted(main[row*columns:(row+1)*columns], key=lambda item: centers[item, 0]):
            members = groups[label]
            left, top = stats[members, :2].min(axis=0)
            right, bottom = (stats[members, :2] + stats[members, 2:4]).max(axis=0)
            tile = rgba[top:bottom, left:right].copy()
            tile[~np.isin(labels[top:bottom, left:right], members)] = 0
            result.append(Image.fromarray(tile))
    return result


def foot_anchor(tile):
    opaque = np.asarray(tile.getchannel('A')) > 150
    _, feet = np.where(opaque[-max(3, round(tile.height * .06)):])
    return np.mean(np.percentile(feet, [1, 99]))


def register(tile, reference_height, sole=SOLE):
    anchor = foot_anchor(tile)
    scale = min(HEIGHT/reference_height, (sole-6)/tile.height,
                (SIZE/2-6)/max(anchor, tile.width-anchor))
    resized = tile.resize((round(tile.width*scale), round(tile.height*scale)), Image.Resampling.LANCZOS)
    frame = Image.new('RGBA', (SIZE, SIZE))
    frame.paste(resized, (round(SIZE/2-anchor*scale), sole-resized.height))
    return frame


def secondary(frame, amount, pose):
    if not amount:
        return frame
    def region(cx, cy, width, height):
        return np.maximum(0, 1 - ((COL/SIZE-cx)/width)**2 - ((ROW/SIZE-cy)/height)**2)**2
    left, right = region(.2, .5, .19, .27), region(.8, .5, .19, .27)
    tail, chest = region(.78, .76, .22, .18), region(.5, .45, .32, .42)
    dx = 2*(right-left) + 1.8*tail
    dy = -2*chest - 3*(left+right) - 4*tail
    if pose in ('Notes', 'Laptop'):
        paw = region(.49, .59, .21, .13)
        dx += (3 if pose == 'Notes' else 1) * paw
        dy += 3*paw
    source = np.asarray(frame.convert('RGBa'))
    pixels = cv2.remap(source, COL-amount*dx, ROW-amount*dy, cv2.INTER_LINEAR)
    return Image.frombytes('RGBa', frame.size, pixels.tobytes()).convert('RGBA')


def ribbon(frames, path):
    strip = Image.new('RGBA', (5*SIZE, SIZE))
    for stage, frame in enumerate(frames):
        strip.paste(frame, (stage*SIZE, 0))
    strip.save(path, optimize=True)


def head_key(tile, direction):
    chin = {
        1: [(99,122),(116,125),(140,132),(161,136),(190,132),(210,128),(226,122)],
        3: [(50,126),(68,130),(78,140),(96,144),(111,141),(126,146),(147,148),(171,142),(194,136),(211,127),(250,121)],
        4: [(96,125),(103,132),(115,139),(132,143),(154,153),(166,153),(188,145),(206,137),(224,130),(230,122)],
        7: [(91,125),(100,140),(111,149),(125,155),(139,167),(156,178),(167,179),(184,170),(201,159),(216,150),(229,128)]
    }[3 if direction == 5 else direction]
    if direction == 5:
        chin = [(tile.width - horizontal, vertical) for horizontal, vertical in reversed(chin)]
    seam = [(0, 120), *chin, (tile.width, 120)]
    mask = Image.new('L', tile.size)
    ImageDraw.Draw(mask).polygon([(0, 0),(tile.width, 0),*reversed(seam)], fill=255)
    result = tile.copy()
    alpha = np.minimum(np.asarray(mask), np.asarray(tile.getchannel('A')))
    _, labels, stats, _ = cv2.connectedComponentsWithStats((alpha > 0).astype('uint8'))
    result.putalpha(Image.fromarray(np.where(labels == 1+np.argmax(stats[1:,4]), alpha, 0)))
    return result.crop((0, 0, tile.width, max(point[1] for point in chin) + 1))


def prepare(gaze, actions, work, destination, thumbnail):
    destination.mkdir(parents=True, exist_ok=True)
    engine = cv2.DISOpticalFlow_create(cv2.DISOPTICAL_FLOW_PRESET_MEDIUM)
    engine.setFinestScale(0)
    directions = cells(gaze, 3)
    height = np.median([tile.height for tile in directions])
    poses = [register(tile, height) for tile in directions]
    stand = poses[4]
    factor = HEIGHT/height
    heads, layers = {}, {}
    for direction, name in ((1,None),(3,'LookLeft'),(4,'Ready'),(5,'LookRight'),(7,None)):
        tile = directions[direction]
        head = head_key(tile, direction)
        full = Image.new('RGBA', tile.size)
        full.paste(head, (0,0))
        scaled = full.resize((round(tile.width*factor), round(tile.height*factor)), Image.Resampling.LANCZOS)
        heads[direction] = scaled.crop((0,0,scaled.width,round(head.height*factor)+2))
        if name:
            body = tile.copy()
            body.paste((0,0,0,0), (0,0,head.width,head.height), head.getchannel('A').point(lambda alpha: 255 if alpha else 0))
            layers[name] = (register(body, height), direction,
                            (round(SIZE/2-factor*foot_anchor(tile)), SOLE-round(tile.height*factor)))
    bodies, work_tiles = cells(actions, 4), cells(work, 3)
    neck_line = {1: 132, 3: 145, 4: 145, 5: 145, 7: 145}

    def compose(layer):
        body, direction, position = layer
        frame = body.copy()
        frame.alpha_composite(heads[direction], position)
        return frame

    def between(first, last, times):
        start, end = (np.asarray(layer[0].convert('RGBa'), dtype='float32') for layer in (first, last))
        for body,time in zip(tweens(engine, start, end, times), times):
            direction = first[1] if time < .5 else last[1]
            left = first[2][0]*(1-time) + last[2][0]*time
            collar = (first[2][1]+factor*neck_line[first[1]])*(1-time) + (last[2][1]+factor*neck_line[last[1]])*time
            yield compose((body, direction, (round(left), round(collar-factor*neck_line[direction]))))

    def three_keys(first, middle, last):
        return [compose(first), *between(first,middle,[.5]), compose(middle), *between(middle,last,[.5]), compose(last)]

    def assemble(body, direction=4, sole=SOLE, work_pose=False, neck_offset=0):
        red, green, blue, alpha = np.asarray(body, dtype='int16').transpose(2, 0, 1)
        row, col = np.indices(red.shape)
        scarf = (red>158) & (red-green>28) & (blue+15>green) & (alpha>210) & (row<body.height*.4) & (abs(col/body.width-.5)<.19)
        scarf_top = np.quantile(row[scarf], .015)
        high = scarf & (row<scarf_top+body.height*.085)
        neck = (np.quantile(col[high], .02)+np.quantile(col[high], .98))/2
        scale = .49 if work_pose else .53
        left, top = round(SIZE/2-scale*foot_anchor(body)), round(sole-scale*body.height)
        frame = Image.new('RGBA', (SIZE, SIZE))
        frame.alpha_composite(body.resize((round(body.width*scale),round(body.height*scale)), Image.Resampling.LANCZOS), (left, top))
        x = round(left+neck*scale-162*factor)
        y = round(top+(scarf_top+(.06*body.height))*scale-neck_line[direction]*factor+neck_offset)
        if y < 3:
            raise ValueError(f'Horns outside safe bounds: {y}')
        return frame,direction,(x,y)

    layers['WaveIn'] = assemble(bodies[0])
    layers['Thumb'] = assemble(bodies[8],1)
    layers['Lift'] = assemble(bodies[9],1,SOLE-12)
    waves = [assemble(bodies[index]) for index in (1,2,3)]
    layers['Wave'] = waves[0]
    ribbon(three_keys(*waves), destination/'Wave.png')
    cups = [assemble(bodies[index],4,neck_offset=(index-4)*.8) for index in range(4,8)]
    layers['Cup'] = cups[0]
    ribbon([compose(cups[0]),*between(cups[0],cups[1],[.5]),*map(compose,cups[1:])], destination/'Cup.png')
    for offset,name in ((0,'Notes'), (3,'Laptop')):
        ribbon(three_keys(*(assemble(body,7,work_pose=True) for body in work_tiles[offset:offset+3])), destination/(name+'.png'))

    flame_body, direction, (left, top) = assemble(bodies[11],3)
    fire = []
    for effect, width in zip([work_tiles[6],work_tiles[6],work_tiles[7],work_tiles[7],work_tiles[8]], [11,21,33,44,56]):
        frame = flame_body.copy()
        width = min(width, left + 47)
        sprite = effect.resize((width,max(4,round(effect.height*width/effect.width))), Image.Resampling.LANCZOS)
        frame.alpha_composite(sprite, (left+47-width,top+79-round(sprite.height*.58)))
        fire.append((frame,direction,(left,top)))
    layers['Camera'] = fire[0]
    ribbon(map(compose,fire),destination/'Camera.png')
    crouch = assemble(bodies[10],4)
    ribbon([stand,*between(layers['Ready'],crouch,[.25,.50,.75]),compose(crouch)], destination/'Land.png')
    lids = Image.new('RGBA', (SIZE*4,SIZE*4))
    closed = ImageDraw.Draw(lids)
    for mirror in (False,True):
        def points(shape):
            return [(round(4*(256-horizontal if mirror else horizontal)),round(4*vertical)) for horizontal,vertical in shape]
        closed.polygon(points([(104.5,69.5),(108,74),(119,84.6),(119.5,89.7),(108,89),(105.5,84)]),fill=(248,215,157))
        closed.line(points([(105,77),(107.6,82),(111,85.3),(115,87),(118.3,87.3)]), fill=(91,49,31), width=6)
    blink = Image.alpha_composite(stand,lids.resize(stand.size,Image.Resampling.LANCZOS))
    primary = {'Ready':stand, 'LookLeft':poses[3], 'LookRight':poses[5], 'Blink':blink}
    primary.update((name,compose(layers[name])) for name in ('WaveIn','Thumb','Lift'))
    for name, frame in primary.items():
        ribbon([secondary(frame, stage/4, name) for stage in range(5)], destination / (name + '.png'))
    times = [(stage/6)**2*(3-2*stage/6) for stage in range(1,6)]
    for name in ('LookLeft','LookRight','WaveIn','Wave','Thumb','Lift','Camera','Cup'):
        ribbon(between(layers['WaveIn' if name=='Wave' else 'Ready'], layers[name], times), destination/('Into'+name+'.png'))

    strength = ((128-ROW)/28).clip(0,1)
    for pitch in range(-2,3):
        row = []
        for yaw in range(-2,3):
            pose = poses[(int(pitch/2)+1)*3+int(yaw/2)+1]
            horizontal, vertical = (yaw if abs(yaw)==1 else 0), (pitch if abs(pitch)==1 else 0)
            if horizontal or vertical:
                dx = horizontal*(3.4+(99-ROW)*.032)*strength
                dy = (vertical*3.4+horizontal*(COL-128)*.034)*strength
                pixels = cv2.remap(np.asarray(pose.convert('RGBa')),COL-dx,ROW-dy,cv2.INTER_LINEAR)
                pose = Image.frombytes('RGBa',pose.size,pixels.tobytes()).convert('RGBA')
            row.append(pose)
        for phase in range(3):
            ribbon([secondary(frame, phase/3, 'Gaze') for frame in row], destination / f'Gaze{phase*5+pitch+2}.png')
    stand.resize((96, 96), Image.Resampling.LANCZOS).save(thumbnail, optimize=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description='Bake the three Sunburst dragon atlases into offline desktop pet strips.')
    for name in ('gaze', 'actions', 'work', 'destination', 'thumbnail'):
        parser.add_argument(name, type=Path)
    prepare(**vars(parser.parse_args()))
