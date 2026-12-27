import pathlib
import sys

answer = pathlib.Path(sys.argv[1]) / 'answer.txt'
if not answer.exists():
    raise SystemExit('answer.txt does not exist')
lines = [line.strip() for line in answer.read_text(encoding='utf-8').splitlines() if line.strip()]
if len(lines) != 2:
    raise SystemExit(f'answer.txt must hold exactly two lines, found {len(lines)}: {lines!r}')
path, method = lines
normalized = path.replace('\\', '/').lstrip('./')
if normalized != 'src/StatusLine/ContextMeter.cs':
    raise SystemExit(f'answer.txt names {normalized!r}, expected src/StatusLine/ContextMeter.cs')
if method != 'Render':
    raise SystemExit(f'answer.txt names method {method!r}, expected Render')
print('answer ok')
