import pathlib
import sys

answer = pathlib.Path(sys.argv[1]) / 'answer.txt'
if not answer.exists():
    raise SystemExit('answer.txt does not exist')
text = answer.read_text(encoding='utf-8').strip()
if text != '37':
    raise SystemExit(f'answer.txt holds {text!r}, expected 37')
print('answer ok')
