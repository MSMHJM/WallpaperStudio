"""Render a bounded subset of orthographic Wallpaper Engine image scenes.

Scene/model/material traversal and transform semantics are adapted from WPE2M
scene_renderer.py by Creator Xv (@XvRendering, github.com/MamadXV).
Copyright (c) 2026 Wallpaper Engine to Lively Converter Contributors.
See LICENSE-WPE2M.
"""
import bisect
import math
import re
from dataclasses import dataclass, field

from PIL import Image, ImageChops

from assets import Assets, RenderError, invalid, unsupported
from effects import Effect


class Properties:
    def __init__(self, project):
        general = project.get('general') or {}
        if not isinstance(general, dict):
            invalid('Project general settings must be an object.')
        self.values = general.get('properties') or {}
        if not isinstance(self.values, dict):
            invalid('Project properties must be an object.')

    def get(self, raw, default):
        if not isinstance(raw, dict):
            return default if raw is None else raw
        user = raw.get('user')
        if isinstance(user, dict):
            key = user.get('name')
            selected = self.values.get(key) if isinstance(key, str) else None
            if isinstance(selected, dict) and 'value' in selected:
                condition = user.get('condition')
                if not isinstance(condition, (str, int, bool)):
                    unsupported('Unsupported user property condition.')
                return str(selected['value']).casefold() == str(condition).casefold()
        elif isinstance(user, str):
            selected = self.values.get(user)
            if isinstance(selected, dict) and 'value' in selected:
                return selected['value']
        if 'value' in raw:
            return raw['value']
        unsupported('Unsupported Scene property binding.')

    @staticmethod
    def as_number(value):
        try:
            parsed = float(value)
        except (TypeError, ValueError, OverflowError):
            invalid('Scene numeric property is invalid.')
        if not math.isfinite(parsed) or abs(parsed) > 1_000_000:
            invalid('Scene numeric property is out of range.')
        return parsed

    def number(self, raw, default):
        return self.as_number(self.get(raw, default))

    def vector(self, raw, default):
        value = self.get(raw, default)
        if isinstance(value, str):
            value = value.replace(',', ' ').split()
        if not isinstance(value, (tuple, list)) or not value or len(value) > 4:
            invalid('Scene vector property is invalid.')
        numbers = tuple(self.as_number(part) for part in value)
        return (numbers + default[len(numbers):])[:len(default)]

    def flag(self, raw, default=False):
        value = self.get(raw, default)
        if value in (True, 1, 'true', '1'):
            return True
        if value in (False, 0, 'false', '0'):
            return False
        invalid('Scene Boolean property is invalid.')


def reject_scripts(node, depth=0):
    if depth > 64:
        invalid('Scene data nesting limit exceeded.')
    if isinstance(node, dict):
        for key, value in node.items():
            if key.casefold() in ('script', 'scripts', 'scriptproperties') and value:
                unsupported('SceneScript is unsupported by the portable renderer.')
            reject_scripts(value, depth + 1)
    elif isinstance(node, list):
        for item in node:
            reject_scripts(item, depth + 1)


def unit(value):
    return max(0, min(1, value))


class Track:
    """Linear values for embedded frame/time property keyframes."""
    def __init__(self, properties, raw, default):
        self.default = properties.vector(raw, default) if isinstance(default, tuple) else properties.number(raw, default)
        self.times = []
        self.keys = []
        self.loop = 0
        animation = raw.get('animation') if isinstance(raw, dict) else None
        if not animation:
            return
        if not isinstance(animation, dict):
            unsupported('Unsupported timeline property binding.')
        options = animation.get('options') or {}
        frames = animation.get('frames', animation.get('keyframes'))
        if not isinstance(options, dict) or not isinstance(frames, list) or not 1 <= len(frames) <= 10_000:
            unsupported('Unsupported timeline keyframe layout.')
        fps = properties.number(options.get('fps'), 30)
        mode = options.get('mode', 'once')
        if not 0 < fps <= 1000 or mode not in ('once', 'loop'):
            unsupported('Unsupported timeline playback settings.')
        points = []
        for frame in frames:
            if not isinstance(frame, dict) or 'value' not in frame or frame.get('interpolation', 'linear') != 'linear':
                unsupported('Unsupported timeline keyframe.')
            if 'time' in frame:
                time = properties.as_number(frame['time'])
            elif 'frame' in frame:
                time = properties.as_number(frame['frame']) / fps
            else:
                unsupported('Timeline keyframe has no position.')
            value = (properties.vector(frame['value'], default) if isinstance(default, tuple) else
                     properties.number(frame['value'], default))
            points.append((time, value))
        for time, value in sorted(points, key=lambda pair: pair[0]):
            if time < 0 or (self.times and self.times[-1] == time):
                unsupported('Timeline keyframes have invalid positions.')
            self.times.append(time)
            self.keys.append(value)
        if mode == 'loop':
            self.loop = properties.number(options.get('length'), self.times[-1] * fps) / fps
            if self.loop <= 0 or self.loop < self.times[-1]:
                unsupported('Invalid looping timeline duration.')

    def value(self, time):
        if not self.times:
            return self.default
        if self.loop:
            time %= self.loop
        right = bisect.bisect_right(self.times, time)
        if right == 0 or right == len(self.times):
            return self.keys[max(0, right - 1)]
        left = right - 1
        progress = (time - self.times[left]) / (self.times[right] - self.times[left])
        lhs, rhs = self.keys[left], self.keys[right]
        if isinstance(lhs, tuple):
            return tuple(a + (b - a) * progress for a, b in zip(lhs, rhs))
        return lhs + (rhs - lhs) * progress


@dataclass
class Layer:
    image: Image.Image
    origin: Track
    scale: Track
    angle: Track
    alpha: Track
    size: tuple
    blending: str
    alignment: str
    effects: list = field(default_factory=list)

    @property
    def animated(self):
        return self.effects or any(track.times for track in (self.origin, self.scale, self.angle, self.alpha))

    def composite(self, canvas, t, scene_size):
        xfactor, yfactor = canvas.width / scene_size[0], canvas.height / scene_size[1]
        origin, scale, angles = self.origin.value(t), self.scale.value(t), self.angle.value(t)
        if abs(angles[0]) > 1e-4 or abs(angles[1]) > 1e-4:
            unsupported('3D image rotations are unsupported.')
        angle = angles[2]
        alpha = unit(self.alpha.value(t))
        if alpha == 0 or scale[0] == 0 or scale[1] == 0:
            return
        natural_width, natural_height = self.size[0] * scale[0], self.size[1] * scale[1]
        if abs(natural_width * xfactor) < .01 or abs(natural_height * yfactor) < .01:
            return
        draw_x, draw_y = origin[0], origin[1]
        cosine, sine = math.cos(angle), math.sin(angle)
        offsets = {'center': (0, 0), 'left': (.5, 0), 'right': (-.5, 0),
                   'top': (0, -.5), 'bottom': (0, .5), 'topleft': (.5, -.5),
                   'topright': (-.5, -.5), 'bottomleft': (.5, .5), 'bottomright': (-.5, .5)}
        xoff, yoff = offsets[self.alignment]
        draw_x += cosine * xoff * natural_width - sine * yoff * natural_height
        draw_y += sine * xoff * natural_width + cosine * yoff * natural_height

        image = self.image
        if self.effects:
            # Rendering at most 1080p in each effect pass keeps the per-frame CPU workspace bounded.
            pw, ph = abs(natural_width * xfactor), abs(natural_height * yfactor)
            shrink = min(1., 1920 / pw, 1080 / ph)
            working = (max(1, round(pw * shrink)), max(1, round(ph * shrink)))
            if image.size != working:
                image = image.resize(working, Image.Resampling.BILINEAR)
            for effect in self.effects:
                image = effect.render(image, t)

        # Inverse transform maps raster top-down pixel space into the texture.
        iw, ih = image.size
        a = cosine * iw / (natural_width * xfactor)
        b = -sine * iw / (natural_width * yfactor)
        d = sine * ih / (natural_height * xfactor)
        e = cosine * ih / (natural_height * yfactor)
        cx, cy = draw_x * xfactor, (scene_size[1] - draw_y) * yfactor
        rows = (a, b, iw / 2 - a * cx - b * cy, d, e, ih / 2 - d * cx - e * cy)
        transformed = image.transform(canvas.size, Image.Transform.AFFINE, rows,
                                      resample=Image.Resampling.BILINEAR)
        if alpha < 1:
            transformed.putalpha(transformed.getchannel('A').point([round(i * alpha) for i in range(256)]))
        if self.blending == 'additive':
            modulated = Image.composite(transformed.convert('RGB'), Image.new('RGB', canvas.size), transformed.getchannel('A'))
            canvas.paste(ImageChops.add(canvas.convert('RGB'), modulated))
        else:
            canvas.alpha_composite(transformed)


def load_scene(folder, project, engine=None):
    assets = Assets(folder, project, engine)
    data = assets.json(assets.scene_name, allow_engine=False)
    return assets, data


def scene_projection(data, settings):
    general = data.get('general') or {}
    if not isinstance(general, dict):
        invalid('Scene general settings are invalid.')
    ortho = general.get('orthogonalprojection')
    if not isinstance(ortho, dict):
        unsupported('The Scene has no 2D orthographic canvas.')
    size = settings.number(ortho.get('width'), 0), settings.number(ortho.get('height'), 0)
    if not all(1 <= n <= 32_768 for n in size):
        unsupported('The orthographic Scene dimensions are unsupported.')
    return general, size


def probe_size(folder, project):
    assets, data = load_scene(folder, project)
    general = data.get('general') or {}
    if not isinstance(general, dict):
        invalid('Scene general settings are invalid.')
    ortho = general.get('orthogonalprojection')
    if isinstance(ortho, dict) and ortho.get('width') and ortho.get('height'):
        _, size = scene_projection(data, Properties(project))
        return tuple(max(1, round(n)) for n in size)

    objects = data.get('objects') or []
    references = set()
    for obj in objects[:512] if isinstance(objects, list) else ():
        if not isinstance(obj, dict) or not isinstance(obj.get('image'), str) or obj.get('visible') is False:
            continue
        try:
            model = assets.json(obj['image'], allow_engine=False)
            material_name = model.get('material')
            if not isinstance(material_name, str):
                continue
            passes = assets.json(material_name, allow_engine=False).get('passes')
        except RenderError as exc:
            if exc.code != 'UNSUPPORTED_SCENE':
                raise
            continue
        for layer in passes if isinstance(passes, list) else ():
            textures = layer.get('textures') if isinstance(layer, dict) else None
            if isinstance(textures, list) and textures and isinstance(textures[0], str):
                references.add(textures[0])

    def largest_texture(texture_names):
        sizes = (assets.texture_size(name) for name in texture_names)
        return max((size for size in sizes if size), default=None, key=lambda size: (size[0] * size[1], *size))

    native = largest_texture(references)
    if not native and assets.package:
        native = largest_texture(name for name in assets.package.entries
                                 if name.startswith('materials/') and name.endswith('.tex') and
                                 not name.startswith(('materials/masks/', 'materials/effects/')))
    if not native:
        unsupported('The Scene declares no fixed canvas and has no usable native texture dimensions.')
    return native


class Scene:
    def __init__(self, folder, project, engine):
        self.assets, data = load_scene(folder, project, engine)
        reject_scripts(data)
        settings = Properties(project)
        self.settings = settings
        general, self.size = scene_projection(data, settings)
        for flag in ('hdr', 'bloom', 'cameraparallax', 'camerashake'):
            if settings.flag(general.get(flag)):
                unsupported(f'Scene setting is unsupported: {flag}.')
        if settings.number(general.get('zoom'), 1) != 1:
            unsupported('Camera zoom is unsupported.')
        clear = settings.vector(general.get('clearcolor'), (0, 0, 0)) if settings.flag(general.get('clearenabled'), True) else (0, 0, 0)
        self.background = tuple(round(unit(value) * 255) for value in clear) + (255,)
        objects = data.get('objects')
        if not isinstance(objects, list) or len(objects) > 512:
            unsupported('Scene object list exceeds the supported range.')
        self.layers = []
        self.texture_cache = {}
        self.texture_pixels = 0
        for item in objects:
            if not isinstance(item, dict):
                invalid('Scene contains a malformed object.')
            if not settings.flag(item.get('visible'), True):
                continue
            if 'sound' in item and not item.get('image'):
                continue  # renders are intentionally silent
            if any(item.get(feature) for feature in ('model', 'instance', 'particle', 'light', 'text', 'shape',
                                                      'parent', 'perspective', 'animationlayers', 'castshadow')):
                unsupported(f'Unsupported Scene object {item.get("id", "?")}.')
            image = item.get('image')
            if not isinstance(image, str):
                unsupported(f'Only image objects are supported (object {item.get("id", "?")}).')
            if image.startswith('models/util/'):
                unsupported(f'Built-in composite model is unsupported: {image}.')
            self.layers.append(self._load_layer(item, image))
        if not self.layers:
            unsupported('Scene contains no renderable image objects.')
        self.animated = any(layer.animated for layer in self.layers)

    def _texture(self, name):
        if not isinstance(name, str):
            invalid('Texture reference is not a path.')
        if name not in self.texture_cache:
            image = self.assets.texture(name)
            self.texture_pixels += image.width * image.height
            if self.texture_pixels > 64_000_000:
                unsupported('Decoded Scene texture budget exceeded.')
            self.texture_cache[name] = image
        return self.texture_cache[name]

    def _load_layer(self, item, path):
        settings = self.settings
        model = self.assets.json(path)
        reject_scripts(model)
        if model.get('mesh') or model.get('puppet') or model.get('model'):
            unsupported(f'Puppet or model-based image is unsupported: {path}.')
        material = self.assets.json(model.get('material'))
        reject_scripts(material)
        passes = material.get('passes')
        if not isinstance(passes, list) or len(passes) != 1 or not isinstance(passes[0], dict):
            unsupported(f'Multipass material is unsupported: {path}.')
        base = passes[0]
        if not re.fullmatch(r'genericimage[234]?', str(base.get('shader', 'genericimage'))):
            unsupported(f'Custom material shader is unsupported: {path}.')
        combos = base.get('combos') or {}
        if not isinstance(combos, dict) or any(v for key, v in combos.items() if key.casefold() != 'version'):
            unsupported(f'Material shader options are unsupported: {path}.')
        if (base.get('depthtest', 'disabled') != 'disabled' or base.get('depthwrite', 'disabled') != 'disabled' or
                base.get('constantshadervalues')):
            unsupported(f'Material render state is unsupported: {path}.')
        textures = base.get('textures')
        if not isinstance(textures, list) or len(textures) != 1 or not textures[0]:
            unsupported(f'Material must reference one texture: {path}.')
        image = self._texture(textures[0])
        effects = item.get('effects') or []
        if not isinstance(effects, list) or len(effects) > 16:
            unsupported('Unsupported Scene effect chain.')
        active_effects = []
        for effect in effects:
            if not isinstance(effect, dict):
                invalid('Scene contains a malformed effect.')
            if settings.flag(effect.get('visible'), True):
                supported = {'effects/clouds/effect.json': 'clouds', 'effects/waterripple/effect.json': 'waterripple'}
                reference = effect.get('file')
                name = supported.get(reference) if isinstance(reference, str) else None
                if not name:
                    unsupported(f'Unsupported Scene effect: {reference}.')
                active_effects.append(Effect(name, effect.get('passes') or [], settings, self._texture))
        blend = base.get('blending', 'translucent')
        if blend not in ('translucent', 'normal', 'additive'):
            unsupported(f'Unsupported blend mode: {blend}.')
        mode = settings.number(item.get('colorBlendMode'), 0)
        if mode not in (0, 12):
            unsupported(f'Unsupported color blend mode: {mode:g}.')
        alignment = settings.get(item.get('alignment'), 'center')
        if alignment not in ('center', 'left', 'right', 'top', 'bottom', 'topleft', 'topright', 'bottomleft', 'bottomright'):
            unsupported(f'Unsupported image alignment: {alignment}.')
        if self.layers and settings.flag(item.get('copybackground')):
            unsupported('Reading back previously rendered layers is unsupported.')
        for prop in ('size', 'color', 'brightness', 'visible', 'alignment', 'colorBlendMode'):
            val = item.get(prop)
            if isinstance(val, dict) and val.get('animation'):
                unsupported(f'Animated {prop} is unsupported.')
        color = settings.vector(item.get('color'), (1, 1, 1))
        brightness = settings.number(item.get('brightness'), 1)
        tints = tuple(max(0, channel * brightness) for channel in color)
        if tints != (1, 1, 1) or mode == 12:
            tint_source = (image.convert('L'),) * 3 if mode == 12 else image.split()[:3]
            tinted = tuple(channel.point([min(255, round(i * tint)) for i in range(256)])
                           for channel, tint in zip(tint_source, tints))
            image = Image.merge('RGBA', (*tinted, image.getchannel('A')))
        size = settings.vector(item.get('size'), tuple(map(float, image.size)))
        if min(size) <= 0:
            unsupported('Scene image has an invalid size.')
        return Layer(image, Track(settings, item.get('origin'), (self.size[0] / 2, self.size[1] / 2, 0)),
                     Track(settings, item.get('scale'), (1, 1, 1)), Track(settings, item.get('angles'), (0, 0, 0)),
                     Track(settings, item.get('alpha'), 1), size, blend, alignment, active_effects)

    def image_at(self, width, height, time):
        canvas = Image.new('RGBA', (width, height), self.background)
        for layer in self.layers:
            layer.composite(canvas, time, self.size)
        return canvas

    def frames(self, width, height, fps, count):
        frame = None
        for index in range(count):
            if self.animated or frame is None:
                frame = self.image_at(width, height, index / fps).convert('RGB').tobytes()
            yield frame
