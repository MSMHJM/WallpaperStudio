"""Bounded, read-only Wallpaper Engine assets.

PKGV/TEX layout and bcn decoding adapted from WPE2M main.py and
scene_renderer.py, created by Creator Xv (@XvRendering, github.com/MamadXV).
Copyright (c) 2026 Wallpaper Engine to Lively Converter Contributors.
See LICENSE-WPE2M.
"""
import io
import json
import re
import stat
import struct
from pathlib import Path

from lz4 import block
from PIL import Image

MAX_ASSET = 192 * 1024 * 1024
MAX_JSON = 8 * 1024 * 1024
MAX_PIXELS = 36_000_000
_IMAGE_FORMATS = ('PNG', 'JPEG', 'BMP', 'TGA', 'WEBP', 'DDS')


class RenderError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


def invalid(message):
    raise RenderError('INVALID_INPUT', message)


def unsupported(message):
    raise RenderError('UNSUPPORTED_SCENE', message)


def resource_name(name):
    if not isinstance(name, str):
        invalid('Asset reference must be a string.')
    name = name.replace('\\', '/')
    parts = name.split('/')
    if any(not p or p in ('.', '..') or p.endswith(('.', ' ')) or
           any(ord(c) < 32 or c in ':*?"<>|' for c in p) for p in parts):
        invalid('Invalid relative asset path.')
    if any(re.fullmatch(r'(?i)(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])', p.split('.')[0].rstrip())
           for p in parts):
        invalid('Reserved device names cannot be used as assets.')
    return name


def local_file(root, name):
    """Reject traversal, symlinks and Windows junctions before opening anything."""
    name = resource_name(name)
    path = root
    for part in name.split('/'):
        path /= part
        try:
            st = path.lstat()
        except FileNotFoundError:
            return None
        if stat.S_ISLNK(st.st_mode) or getattr(st, 'st_file_attributes', 0) & 0x400:
            invalid(f'Linked or reparse-point asset is unsupported: {name}.')
    if stat.S_ISREG(st.st_mode):
        return path
    return None


def json_object(raw, name):
    try:
        value = json.loads(raw.decode('utf-8-sig'))
    except (UnicodeError, ValueError, RecursionError):
        invalid(f'Invalid UTF-8 JSON: {name}.')
    if not isinstance(value, dict):
        invalid(f'Expected a JSON object: {name}.')
    return value


def read_bounded(path, limit):
    if path.stat().st_size > limit:
        invalid(f'Asset exceeds the size limit: {path.name}.')
    with path.open('rb') as file:
        data = file.read(limit + 1)
    if len(data) > limit:
        invalid(f'Asset exceeds the size limit: {path.name}.')
    return data


class Package:
    def __init__(self, path):
        self.path = path
        self.entries = {}
        with path.open('rb') as package:
            size = path.stat().st_size

            def read(length):
                data = package.read(length)
                if len(data) != length:
                    invalid('Truncated Scene package directory.')
                return data

            def text(limit):
                length, = struct.unpack('<I', read(4))
                if length > limit:
                    invalid('Overlong Scene package directory entry.')
                try:
                    return read(length).decode('utf-8')
                except UnicodeDecodeError:
                    invalid('Scene package directory is not UTF-8.')

            if not re.fullmatch(r'PKGV\d{4}', text(16)):
                unsupported('Expected a PKGV Scene package.')
            entries, = struct.unpack('<I', read(4))
            if entries > 100_000 or entries > size // 13:
                invalid('Invalid Scene package entry count.')
            for _ in range(entries):
                name = resource_name(text(4096)).casefold()
                offset, length = struct.unpack('<II', read(8))
                if name in self.entries:
                    invalid(f'Duplicate Scene package entry: {name}.')
                self.entries[name] = (offset, length)
            self.base = package.tell()
            if any(self.base + offset + length > size for offset, length in self.entries.values()):
                invalid('Scene package entry extends beyond end of file.')

    def read_prefix(self, name, length):
        entry = self.entries.get(name.casefold())
        if entry is None:
            return None
        offset, size = entry
        with self.path.open('rb') as package:
            package.seek(self.base + offset)
            return package.read(min(size, length))

    def read(self, name, limit):
        entry = self.entries.get(name.casefold())
        if entry is None:
            return None
        offset, length = entry
        if length > limit:
            invalid(f'Asset exceeds the size limit: {name}.')
        with self.path.open('rb') as package:
            package.seek(self.base + offset)
            data = package.read(length)
        if len(data) != length:
            invalid(f'Truncated package asset: {name}.')
        return data


class Assets:
    def __init__(self, root, project, engine):
        self.root = root
        entry = resource_name(project.get('file') or 'scene.json')
        extension = Path(entry).suffix.lower()
        if extension not in ('.pkg', '.json'):
            unsupported('The Scene entry must be a JSON document or PKGV package.')
        package_file = local_file(root, entry if extension == '.pkg' else 'scene.pkg')
        self.package = Package(package_file) if package_file else None
        self.scene_name = 'scene.json' if extension == '.pkg' else entry
        self.engine = None
        if engine:
            candidate = engine.parent if engine.is_file() else engine
            if candidate.name.lower() != 'assets':
                candidate /= 'assets'
            if candidate.is_dir():
                self.engine = candidate.resolve()
            else:
                invalid('--engine must point to a Wallpaper Engine installation or its assets folder.')

    def read(self, name, limit, allow_engine=True):
        name = resource_name(name)
        if self.package:
            data = self.package.read(name, limit)
            if data is not None:
                return data
        path = local_file(self.root, name)
        if not path and allow_engine and self.engine:
            path = local_file(self.engine, name)
        return read_bounded(path, limit) if path else None

    def json(self, name, allow_engine=True):
        data = self.read(name, MAX_JSON, allow_engine)
        if data is None:
            unsupported(f'Missing Scene asset: {name}.')
        return json_object(data, name)

    @staticmethod
    def texture_options(name):
        name = resource_name(name)
        suffix = Path(name).suffix.lower()
        base = name if name.startswith('materials/') else f'materials/{name}'
        if suffix in ('.tex', '.png', '.jpg', '.jpeg', '.webp', '.bmp', '.tga', '.dds'):
            return tuple(dict.fromkeys((base, name)))
        return f'{base}.tex', f'{base}.png', f'{base}.jpg'

    def texture(self, name):
        for option in self.texture_options(name):
            data = self.read(option, MAX_ASSET)
            if data is not None:
                return decode_texture(data, option)
        unsupported(f'Missing texture: {name}.')

    def texture_size(self, name):
        for option in self.texture_options(name):
            if option.lower().endswith('.tex'):
                header = self.package.read_prefix(option, 46) if self.package else None
                if header is None:
                    path = local_file(self.root, option)
                    if path:
                        with path.open('rb') as file:
                            header = file.read(46)
                if header and len(header) >= 46 and re.match(rb'TEXV\d{4}\0TEXI\d{4}\0', header):
                    _, _, tex_w, tex_h, width, height, _ = struct.unpack_from('<7I', header, 18)
                    size = width or tex_w, height or tex_h
                    if all(0 < dim <= 32_768 for dim in size):
                        return size
            else:
                try:
                    data = self.read(option, MAX_ASSET, allow_engine=False)
                    if data:
                        with Image.open(io.BytesIO(data), formats=_IMAGE_FORMATS) as image:
                            return image.size
                except (OSError, Image.DecompressionBombError):
                    pass
        return None


def image_size(width, height, name):
    if not 0 < width <= 16_384 or not 0 < height <= 16_384 or width * height > MAX_PIXELS:
        unsupported(f'Texture dimensions exceed the renderer limits: {name}.')


def decode_image(data, name):
    with Image.open(io.BytesIO(data), formats=_IMAGE_FORMATS) as image:
        image_size(*image.size, name)
        if getattr(image, 'is_animated', False):
            unsupported(f'Animated image container is unsupported: {name}.')
        return image.convert('RGBA')


def decode_texture(data, name):
    try:
        if not name.lower().endswith('.tex'):
            return decode_image(data, name)
        if not re.match(rb'TEXV\d{4}\0TEXI\d{4}\0', data):
            unsupported(f'Unknown TEX header: {name}.')
        fmt, flags, _, _, img_width, img_height, _ = struct.unpack_from('<7I', data, 18)
        marker = data.find(b'TEXB', 46, 64)
        if marker == -1:
            unsupported(f'Missing TEXB header: {name}.')
        version, offset = data[marker:marker + 9], marker + 9
        images, = struct.unpack_from('<I', data, offset)
        offset += 4
        container = -1
        if version in (b'TEXB0003\0', b'TEXB0004\0'):
            container, = struct.unpack_from('<i', data, offset)
            offset += 4
        if version == b'TEXB0004\0':
            is_video, = struct.unpack_from('<I', data, offset)
            offset += 4
            if is_video:
                unsupported(f'Embedded video texture is unsupported: {name}.')
        if version not in (b'TEXB0001\0', b'TEXB0002\0', b'TEXB0003\0', b'TEXB0004\0'):
            unsupported(f'Unknown TEXB version: {name}.')
        mipmaps, = struct.unpack_from('<I', data, offset)
        offset += 4
        if images != 1 or mipmaps == 0 or flags & 4:
            unsupported(f'Sprite sheets or empty textures are unsupported: {name}.')
        if version == b'TEXB0001\0':
            width, height, packed = struct.unpack_from('<3I', data, offset)
            offset += 12
            compressed, unpacked = 0, 0
        else:
            width, height, compressed, unpacked, packed = struct.unpack_from('<5I', data, offset)
            offset += 20
        image_size(width, height, name)
        if not 0 < packed <= len(data) - offset or compressed not in (0, 1):
            invalid(f'Malformed texture payload: {name}.')
        raw = data[offset:offset + packed]
        if compressed:
            if not 0 < unpacked <= MAX_ASSET:
                invalid(f'Malformed texture decompression size: {name}.')
            raw = block.decompress(raw, uncompressed_size=unpacked)
            if len(raw) != unpacked:
                invalid(f'Texture decompression size mismatch: {name}.')
        if container >= 0 or raw.startswith((b'\x89PNG', b'\xff\xd8\xff', b'RIFF')):
            image = decode_image(raw, name)
        elif fmt in (7, 6, 4):  # DXT1/3/5
            image = Image.frombytes('RGBA', (width, height), raw, 'bcn', {7: 1, 6: 2, 4: 3}[fmt])
        elif fmt == 0:
            image = Image.frombytes('RGBA', (width, height), raw)
        elif fmt == 8:  # RG88
            r = Image.frombytes('L', (width, height), raw[::2])
            g = Image.frombytes('L', (width, height), raw[1::2])
            image = Image.merge('RGBA', (r, g, Image.new('L', r.size), Image.new('L', r.size, 255)))
        elif fmt == 9:
            image = Image.frombytes('L', (width, height), raw).convert('RGBA')
        else:
            unsupported(f'Unsupported texture format {fmt}: {name}.')
        crop = (min(img_width or image.width, image.width), min(img_height or image.height, image.height))
        return image.crop((0, 0, *crop)) if crop != image.size else image
    except (struct.error, ValueError, OSError, Image.DecompressionBombError, block.LZ4BlockError):
        invalid(f'Unable to decode wallpaper texture: {name}.')
