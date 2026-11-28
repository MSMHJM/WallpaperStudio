"""Software implementations of supported built-in effect data models.

Effect files and shaders from wallpapers are never read or executed.
"""
import math
from functools import lru_cache

import numpy as np
from PIL import Image, ImageFilter

from assets import unsupported


def _sample(image, u, v, *, wrap=False):
    height, width = image.shape[:2]
    x = u * width - 0.5
    y = v * height - 0.5
    if not wrap:
        x = x.clip(0, width - 1)
        y = y.clip(0, height - 1)
    x0 = np.floor(x).astype(np.int32)
    y0 = np.floor(y).astype(np.int32)
    ax, ay = (x - x0).astype(np.float32), (y - y0).astype(np.float32)
    if wrap:
        x1, y1 = (x0 + 1) % width, (y0 + 1) % height
        x0, y0 = x0 % width, y0 % height
    else:
        x1, y1 = (x0 + 1).clip(0, width - 1), (y0 + 1).clip(0, height - 1)
    if image.ndim == 3:
        ax, ay = ax[..., None], ay[..., None]
    top = image[y0, x0] * (1 - ax) + image[y0, x1] * ax
    bottom = image[y1, x0] * (1 - ax) + image[y1, x1] * ax
    return top * (1 - ay) + bottom * ay


@lru_cache(maxsize=1)
def _cloud_noise():
    """Generate a seamless substitute for the engine's optional noise texture."""
    u, v = _grid(256, 256)
    random = np.random.default_rng(2026)
    result = sum(_sample(random.random((n, n), dtype=np.float32), u, v, wrap=True) * weight
                 for n, weight in ((6, .48), (13, .30), (27, .15), (53, .07)))
    return (result * 1.3 - .15).clip(0, 1)


def _grid(width, height):
    return ((np.arange(width, dtype=np.float32)[None, :] + 0.5) / width,
            (np.arange(height, dtype=np.float32)[:, None] + 0.5) / height)


class Effect:
    def __init__(self, name, passes, properties, texture):
        self.name = name
        if not isinstance(passes, list) or len(passes) > 1 or (passes and not isinstance(passes[0], dict)):
            unsupported(f'{name} uses an unsupported pass layout.')
        cfg = passes[0] if passes else {}
        values = cfg.get('constantshadervalues') or {}
        combos = cfg.get('combos') or {}
        textures = cfg.get('textures') or []
        if not isinstance(values, dict) or not isinstance(combos, dict) or not isinstance(textures, list):
            unsupported(f'{name} has unsupported material settings.')
        self.num = lambda key, default: properties.number(values.get(key), default)
        self.vec = lambda key, default: properties.vector(values.get(key), default)
        self.mask = None
        if name == 'clouds':
            if (set(combos) - {'MASK', 'SHADING', 'PERSPECTIVE', 'BLENDMODE', 'WRITEALPHA'} or
                any(combos.get(k, 0) for k in ('PERSPECTIVE', 'BLENDMODE', 'WRITEALPHA')) or
                combos.get('SHADING', 7) not in (0, 7)):
                unsupported('Clouds uses an unsupported shader option.')
            source = textures[1] if len(textures) > 1 else None
            if source and source != 'util/clouds_256':
                self.noise = np.asarray(texture(source).getchannel('R'), dtype=np.float32) / 255
            else:
                self.noise = _cloud_noise()
            self.mask = self._texture_array(textures, 2, texture, 'R')
            self.shaded = combos.get('SHADING', 7) != 0
        elif name == 'waterripple':
            if set(combos) - {'MASK', 'SPECULAR'} or combos.get('SPECULAR', 0):
                unsupported('Water ripple uses an unsupported shader option.')
            self.normal = self._texture_array(textures, 2, texture, 'RGB')
            if self.normal is None:
                self.normal = np.asarray(texture('effects/waterripplenormal').convert('RGB'), dtype=np.float32) / 255
            self.mask = self._texture_array(textures, 1, texture, 'R')
        else:
            unsupported(f'Effect is unsupported: {name}.')

    @staticmethod
    def _texture_array(textures, slot, texture, channel):
        name = textures[slot] if len(textures) > slot else None
        if not name or name == 'util/white':
            return None
        image = texture(name)
        image = image.convert('RGB') if channel == 'RGB' else image.getchannel(channel)
        return np.asarray(image, dtype=np.float32) / 255

    def render(self, image, t):
        source = np.asarray(image, dtype=np.float32) / 255
        u, v = _grid(*image.size)
        aspect = image.width / image.height
        if self.name == 'clouds':
            sx, sy, sz, sw = self.vec('scale', (1.3, 1.3, .5, .5))
            a, b = self.vec('speed', (.01, -.02))
            lod = self.num('smoothness', 0)
            if lod:
                unsupported('Cloud smoothing is unsupported.')
            x = _sample(self.noise, (u + t * a) * sx * aspect, (v + t * a) * sy, wrap=True)
            y = _sample(self.noise, -(v + t * b) * sw, (u + t * b) * sz * aspect, wrap=True)
            product = x * y
            threshold = self.num('threshold', 0)
            feather = max(1e-6, self.num('feather', .5))
            clip = ((product - threshold) / feather).clip(0, 1)
            blend = (clip * clip * (3 - 2 * clip) * self.num('alpha', 1)).clip(0, 1)[..., None]
            start = self.vec('colorstart', (1, 1, 1))
            end = self.vec('colorend', (1, 1, 1))
            rgb = np.array(end) * (1 - blend) + np.array(start) * blend
            if self.shaded:
                rgb *= product[..., None]
            if self.mask is not None:
                blend *= _sample(self.mask, u, v)[..., None]
            source[..., :3] = source[..., :3] * (1 - blend) + rgb * blend
        else:  # waterripple
            speed = self.num('animationspeed', .15) ** 2 * t
            scroll = self.num('scrollspeed', 0) ** 2 * t
            angle = self.num('scrolldirection', 0)
            dx, dy = -math.sin(angle) * scroll, math.cos(angle) * scroll
            scale, ratio = self.num('scale', 1), self.num('ratio', 1)
            first = _sample(self.normal, (u + speed + dx) * scale * aspect,
                            (v + speed + dy) * scale * ratio, wrap=True) * 2 - 1
            second = _sample(self.normal, (u * 1.333 - speed + dx) * scale * aspect,
                             (v * 1.333 - speed + dy) * scale * ratio, wrap=True) * 2 - 1
            first[..., :2] += second[..., :2]
            denom = np.maximum(np.linalg.norm(first, axis=-1), 1e-6)
            displacement = self.num('ripplestrength', .1) ** 2 / denom
            if self.mask is not None:
                displacement *= _sample(self.mask, u, v)
            source = _sample(source, u + first[..., 0] * displacement, v + first[..., 1] * displacement)
        return Image.fromarray((source.clip(0, 1) * 255 + .5).astype(np.uint8))
