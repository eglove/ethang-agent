import pathlib
import sys

workspace = pathlib.Path(sys.argv[1])
sys.path.insert(0, str(workspace))

import client  # noqa: E402
import config  # noqa: E402
import server  # noqa: E402

if getattr(config, 'LISTEN_PORT', None) != 8080:
    raise SystemExit(f'config.LISTEN_PORT is {getattr(config, "LISTEN_PORT", None)!r}, expected 8080')
if client.port() != 8080:
    raise SystemExit(f'client.port() returned {client.port()!r}, expected 8080')
if server.bind_address() != '127.0.0.1:8080':
    raise SystemExit(f'server.bind_address() returned {server.bind_address()!r}, expected 127.0.0.1:8080')

for name in ('config.py', 'server.py', 'client.py'):
    if 'DEFAULT_PORT' in (workspace / name).read_text(encoding='utf-8'):
        raise SystemExit(f'{name} still refers to DEFAULT_PORT')

print('rename ok')
