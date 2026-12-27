import sys

sys.path.insert(0, sys.argv[1])
import slug  # noqa: E402

CASES = {
    'Hello, World!': 'hello-world',
    '  Two   Spaces ': 'two-spaces',
    'Already-a-slug': 'already-a-slug',
}

for text, want in CASES.items():
    got = slug.slugify(text)
    if got != want:
        raise SystemExit(f'slugify({text!r}) returned {got!r}, expected {want!r}')

print('slugify ok')
