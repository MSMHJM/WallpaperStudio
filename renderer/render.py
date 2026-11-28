"""Unattended Wallpaper Engine render entry point."""
import argparse
import os
import subprocess
import sys
import tempfile
from decimal import Decimal, DecimalException, ROUND_HALF_UP
from pathlib import Path

# CPython's embeddable distribution uses an explicit _pth file.
# Only add our own module directory, never the working directory or input folder.
sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent))

NOWIN = subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0


class ArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(2, f'ERROR INVALID_ARGUMENT: {message}\n')


def decimal_seconds(value):
    try:
        return Decimal(value)
    except (DecimalException, ValueError) as exc:
        raise argparse.ArgumentTypeError('expected a decimal number') from exc


def parse_args():
    parser = ArgumentParser(description='Render a local Wallpaper Engine wallpaper to MP4 or PNG.')
    parser.add_argument('--probe', type=Path, help='Print the orthographic Scene canvas size for this wallpaper folder')
    parser.add_argument('--kind', choices=('Scene', 'Web'))
    parser.add_argument('--input', type=Path, help='Wallpaper folder')
    parser.add_argument('--output', type=Path, help='Output MP4 or PNG path')
    parser.add_argument('--width', type=int)
    parser.add_argument('--height', type=int)
    parser.add_argument('--fps', type=int)
    parser.add_argument('--seconds', type=decimal_seconds)
    parser.add_argument('--image-at', type=decimal_seconds, help='Render one lossless PNG at this time in seconds')
    parser.add_argument('--ffmpeg', type=Path, help='Path to FFmpeg with libx264')
    parser.add_argument('--engine', type=Path, help='Wallpaper Engine installation or its assets directory')
    args = parser.parse_args()
    required = ('kind', 'input', 'output', 'width', 'height', 'fps', 'seconds', 'ffmpeg')
    if args.probe is not None:
        if any(getattr(args, item) is not None for item in (*required, 'engine', 'image_at')):
            parser.error('--probe cannot be combined with render arguments.')
        return args
    missing = [f'--{item}' for item in required if getattr(args, item) is None]
    if missing:
        parser.error(f'Missing required render arguments: {", ".join(missing)}.')
    width, height = args.width, args.height
    if (not 2 <= width <= 8192 or not 2 <= height <= 8192 or
            width * height > 34_000_000):
        parser.error('Width and height must be between 2 and 8192, with at most 34 million pixels.')
    if not 1 <= args.fps <= 240:
        parser.error('FPS must be an integer in 1..240.')
    if not args.seconds.is_finite() or not 0 < args.seconds <= 3600:
        parser.error('Seconds must be a decimal in (0, 3600].')
    try:
        args.count = max(1, int((args.seconds * args.fps).to_integral_value(rounding=ROUND_HALF_UP)))
    except (DecimalException, OverflowError, ValueError):
        parser.error('Seconds cannot be converted to a frame count.')
    if args.count > 216_000:
        parser.error('The requested video exceeds 216,000 frames.')
    if args.image_at is not None and (not args.image_at.is_finite() or not 0 <= args.image_at <= 3600):
        parser.error('Image time must be a decimal in [0, 3600].')
    extension = '.mp4' if args.image_at is None else '.png'
    if args.output.suffix.lower() != extension:
        parser.error(f'Output must have a {extension} suffix.')
    return args


def encode(args, frames, stage, stderr, render_error):
    input_options = ['-f', 'rawvideo', '-pixel_format', 'rgb24', '-video_size', f'{args.width}x{args.height}']
    cmd = [str(args.ffmpeg.resolve()), '-y', '-nostdin', '-hide_banner', '-loglevel', 'error',
           *input_options, '-framerate', str(args.fps), '-i', 'pipe:0', '-an', '-c:v', 'libx264',
           '-preset', 'fast', '-crf', '17', '-pix_fmt', 'yuv444p' if args.width % 2 or args.height % 2 else 'yuv420p', '-movflags', '+faststart',
           '-f', 'mp4', str(stage)]
    with subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL,
                          stderr=stderr, creationflags=NOWIN) as process:
        broken_pipe = False
        done = 0
        try:
            print(f'PROGRESS 0 {args.count}', flush=True)
            cadence = max(1, (args.count + 99) // 100)
            for frame in frames:
                process.stdin.write(frame)
                done += 1
                if done == 1 or done == args.count or done % cadence == 0:
                    print(f'PROGRESS {done} {args.count}', flush=True)
        except BrokenPipeError:
            broken_pipe = True
        except BaseException:
            process.kill()
            raise
        finally:
            frames.close()
            try:
                process.stdin.close()
            except BrokenPipeError:
                broken_pipe = True
        code = process.wait(timeout=90)
        if code != 0 or broken_pipe:
            stderr.seek(max(0, stderr.seek(0, os.SEEK_END) - 8192))
            diagnostic = stderr.read().decode('utf-8', errors='replace').strip()
            raise render_error('FFMPEG_FAILED', diagnostic or f'FFmpeg exited with code {code}.')
        if done != args.count or not stage.is_file() or stage.stat().st_size == 0:
            raise render_error('FFMPEG_FAILED', 'Encoding did not produce the requested video.')


def main():
    sys.stdout.reconfigure(encoding='utf-8', errors='replace')
    sys.stderr.reconfigure(encoding='utf-8', errors='replace')
    args = parse_args()
    try:
        from assets import MAX_JSON, RenderError, invalid, json_object, local_file, read_bounded
    except ImportError:
        print('ERROR MISSING_DEPENDENCY: Build the portable Python runtime before rendering.', file=sys.stderr)
        return 5
    try:
        folder = (args.probe or args.input).resolve(strict=True)
        if not folder.is_dir():
            invalid('Input must be a wallpaper folder.')
        project_path = local_file(folder, 'project.json')
        if project_path is None:
            invalid('The wallpaper folder has no project.json.')
        project = json_object(read_bounded(project_path, MAX_JSON), 'project.json')
        kind = project.get('type')
        if args.probe is not None:
            if not isinstance(kind, str) or kind.strip().casefold() != 'scene':
                invalid('Only Scene projects have a probeable native canvas.')
            from scene import probe_size
            width, height = probe_size(folder, project)
            print(f'SIZE {width} {height}', flush=True)
            return 0
        if not isinstance(kind, str) or kind.strip().casefold() != args.kind.casefold():
            invalid('The project type does not match --kind.')
        if not args.ffmpeg.is_file():
            invalid('--ffmpeg must point to an FFmpeg executable.')
        parent = args.output.parent.resolve(strict=True)
        if not parent.is_dir():
            invalid('The output parent must be a directory.')
        output = parent / args.output.name
        if not output.is_absolute() or output.is_symlink() or (output.exists() and not output.is_file()):
            invalid('The output must be a regular file path.')
        if args.kind == 'Web':
            raise RenderError('UNSUPPORTED_WEB', 'A portable Web backend is unavailable.')
        from scene import Scene
        scene = Scene(folder, project, args.engine)
        with tempfile.TemporaryDirectory(prefix='.we-render-', dir=parent) as temp:
            stage = Path(temp) / output.name
            if args.image_at is None:
                frames = scene.frames(args.width, args.height, args.fps, args.count)
                with (Path(temp) / 'ffmpeg.log').open('w+b') as stderr:
                    encode(args, frames, stage, stderr, RenderError)
            else:
                scene.image_at(args.width, args.height, float(args.image_at)).save(stage, format='PNG')
            os.replace(stage, output)
        print('OK', flush=True)
        return 0
    except RenderError as exc:
        error(exc.code, exc)
        return {'INVALID_INPUT': 2, 'UNSUPPORTED_SCENE': 3, 'UNSUPPORTED_WEB': 3,
                'FFMPEG_FAILED': 4}.get(exc.code, 5)
    except ImportError as exc:
        error('MISSING_DEPENDENCY', exc)
        return 5
    except (OSError, ValueError, TypeError, RecursionError, MemoryError, subprocess.SubprocessError) as exc:
        error('RENDER_FAILED', exc)
        return 5
    except KeyboardInterrupt:
        error('CANCELLED', 'Render cancelled.')
        return 130


def error(code, message):
    line = ' '.join(str(message).split())[:2000]
    print(f'ERROR {code}: {line}', file=sys.stderr, flush=True)


if __name__ == '__main__':
    sys.exit(main())
