# Private lobby access, against the game's real host relay (runtime/net_relay.c) with no game window:
#   deps\venv\Scripts\python.exe friends_addon\test_private_lobby.py
# Everything stays on 127.0.0.1.
import pathlib
import secrets
import sys
import tempfile
import shutil

root = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else pathlib.Path(__file__).resolve().parent.parent   # (inside the OpenSmash folder, or beside downloads)
if not (root / 'runtime').is_dir():
    root = root / 'downloads' / 'OpenSmash'
sys.path[:0] = [str(root / 'tests'), str(root / 'tools')]
from test_net_client_v3 import Game, build, free_udp_port  # noqa: E402

folder = tempfile.mkdtemp(prefix='friendlobby ')
games, failed = [], 0


def check(ok, what):
    global failed
    failed += not ok
    print(('ok   ' if ok else 'FAIL ') + what)


try:
    exe = build(folder)
    port, lan = free_udp_port(), free_udp_port()
    key = 'p-' + secrets.token_hex(10)

    def game(relay, room, name, **more):
        g = Game(exe, relay, room=room, name=name, **more)
        games.append(g)
        return g

    host = game(None, key, 'Host', SSBU_NET_HOST=1, SSBU_NET_PORT=port, SSBU_NET_BIND='127.0.0.1',
                SSBU_NET_LAN=0, SSBU_NET_LAN_PORT=lan)
    host.join()
    check('announc' not in ''.join(host.log).lower().replace('not announced', ''), 'private host does not announce itself on the LAN')
    at = f'127.0.0.1:{port}'

    for label, room in (('the default name', 'smash'), ('a guessed key', 'p-' + secrets.token_hex(10)),
                        ('the key in capitals', key.upper())):
        stranger = game(at, room, 'Stranger')
        members = stranger.join()[4]
        stranger.datagram(host.ip, b'intrude')
        stranger.datagram(0xFFFFFFFF, b'intrude')
        friend_seen = [d for d in host.received() if d[4] == b'intrude']
        check(members == 1 and not friend_seen, f'uninvited with {label}: alone in another room, nothing reaches the host')

    friend = game(at, key, 'Friend')
    check(friend.join()[4] == 2, 'invited friend with the key joins the host')
    friend.datagram(host.ip, b'hello')
    import time
    got, end = False, time.time() + 5
    while not got and time.time() < end:
        got = any(d[4] == b'hello' for d in host.received())
    check(got, 'data flows between host and invited friend')
    ip = (127 << 24 | 1) << 16 | port
    digits = '0123456789ABCDEFGHJKMNPQRSTVWXYZ'
    code = ''.join(digits[ip >> 5 * i & 31] for i in range(9, -1, -1))
    vanilla = game(code[:5] + '-' + code[5:], key, 'Vanilla')   # (what the Join .bat sets: the code and the room name)
    check(vanilla.join()[4] == 3, 'Join .bat way (room code + room name) joins the same lobby')
finally:
    for g in games:
        g.close()
    shutil.rmtree(folder, ignore_errors=True)
sys.exit(1 if failed else 0)
