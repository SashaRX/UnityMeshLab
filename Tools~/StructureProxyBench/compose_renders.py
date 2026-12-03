"""Stack the bench runner's Unity renders (source.png, <variant>.png) into one labelled image.

  python compose_renders.py BENCH_DIR MODEL OUT.png VARIANT [VARIANT ...] [--scale 0.5]

Each row is one mesh (source first) with its triangle count and, when BENCH_DIR
has scores.json (score_bench.py), its silhouette error.
"""
import argparse
import json
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('bench', type=Path)
    parser.add_argument('model')
    parser.add_argument('output')
    parser.add_argument('variants', nargs='+')
    parser.add_argument('--scale', type=float, default=0.5)
    args = parser.parse_args()
    folder = args.bench / args.model
    report = json.loads((args.bench / 'report.json').read_text())
    rows = {(r['model'], r['variant']): r for r in report['rows']}
    scores_path = args.bench / 'scores.json'
    scores = json.loads(scores_path.read_text()).get(args.model, {}) if scores_path.exists() else {}
    entries = []
    for name in ['source'] + args.variants:
        png = folder / f'{name}.png'
        # A reused folder can hold a picture from an earlier run: only show what this run made.
        if not png.exists() or (name != 'source' and rows.get((args.model, name), {}).get('status') != 'ok'):
            continue
        image = Image.open(png).convert('RGB')
        image = image.resize((int(image.width * args.scale), int(image.height * args.scale)), Image.LANCZOS)
        if name == 'source':
            label = f"source  {next((r['sourceTriangles'] for (m, _), r in rows.items() if m == args.model), 0)} tris"
        else:
            r = rows.get((args.model, name), {})
            s = scores.get(name)
            label = f"{name}  {r.get('triangles', '?')} tris" + (f"  silhouette {s['meanError'] * 100:.2f}%" if s else '')
        entries.append((label, image))
    try:
        font = ImageFont.truetype('arial.ttf', 16)
    except OSError:
        font = ImageFont.load_default()
    band = 24
    width = max(i.width for _, i in entries)
    sheet = Image.new('RGB', (width, sum(i.height + band for _, i in entries)), 'white')
    draw = ImageDraw.Draw(sheet)
    y = 0
    for label, image in entries:
        draw.text((6, y + 3), label, fill='black', font=font)
        sheet.paste(image, (0, y + band))
        y += image.height + band
    sheet.save(args.output)


if __name__ == '__main__':
    main()
