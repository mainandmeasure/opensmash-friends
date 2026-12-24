# SPDX-License-Identifier: GPL-3.0-or-later
"""The sounds of the Mario Kart notices, read from the player's own Mario Kart World: none of them comes with Friends.

    python kartsounds.py <the game's romfs folder> <the folder for the sounds>

Writes invite.wav, online.wav, opened.wav, request.wav, message.wav, select.wav and back.wav. made.txt, written last, says
which version of this list was made. The Friends app plays them on the desktop, the mod in the game.
"""
import array
import os
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from sounds import adpcm, save, trimmed   # noqa: E402

MADE = "1"
SOUNDS = {   # file: ((archive, sound in it, seconds of it or 0 for all), ...), how loud its loudest moment gets (of 32767)
    "invite": ((("UI_GlobalSound", "SE_UI_Roulette_Normal00", 1.3), ("UI_GlobalSound", "SE_UI_ItemRoulette_Decide00", 0)), 17000),
    "online": ((("Obj_Static", "Coin_Get01", 0),), 14000),
    "opened": ((("UI_Static", "SE_UI_Footer_GameStart_00", 0),), 17000),
    "request": ((("UI_Static", "SE_UI_FriendButtonDecide_00", 0),), 15000),
    "message": ((("", "SE_Kart_StandardBike_Horn_00", 0),), 13000),
    "select": ((("UI_Static", "SE_UI_Cmn_DecideMiddle", 0),), 11000),
    "back": ((("UI_Static", "SE_UI_Cmn_CancelMiddle", 0),), 11000),
}


def read(sound):
    """(rate, samples) of a BWAV, its channels together."""
    if sound[:4] != b"BWAV":
        raise ValueError("not a sound")
    channels, out, rate = struct.unpack_from("<H", sound, 14)[0], None, 0
    for c in range(min(channels, 2)):
        at = 16 + 0x4C * c
        kind, _, rate, _, count = struct.unpack_from("<2H3I", sound, at)
        if kind != 1 or count > 48000 * 10:
            raise ValueError("a sound of another kind")
        one = adpcm(sound, struct.unpack_from("<I", sound, at + 0x34)[0], count, struct.unpack_from("<16h", sound, at + 0x10))
        out = one if out is None else array.array("h", ((a + b) // 2 for a, b in zip(out, one)))
    return rate, out


def from_archive(data, name):
    count = struct.unpack_from("<I", data, 12)[0]
    for i in range(count):
        about, at = struct.unpack_from("<iI", data, 16 + 4 * count + 8 * i)
        if about < 0 or at >= len(data):
            continue
        start = about + 0x24 + struct.unpack_from("<I", data, about + 0x24)[0]
        if data[start:data.index(b"\0", start)] == name.encode():
            return data[at:]
    raise ValueError(name + " is not there")


def find(romfs, archives, archive, name):
    folder = os.path.join(romfs, "Sound", "Resource")
    whole = os.path.join(folder, "Stream", name + ".bwav")   # (longer sounds: the archive has only their start)
    if os.path.isfile(whole):
        with open(whole, "rb") as f:
            return f.read(4 << 20)
    if archive not in archives:
        import zstandard
        with open(os.path.join(folder, archive + ".bars.zs"), "rb") as f:
            archives[archive] = zstandard.ZstdDecompressor().decompress(f.read(64 << 20), max_output_size=256 << 20)
    return from_archive(archives[archive], name)


def main(romfs, folder):
    os.makedirs(folder, exist_ok=True)
    archives = {}
    for name, (parts, loudest) in SOUNDS.items():
        rate, all_ = 0, array.array("h")
        for archive, sound, seconds in parts:
            r, samples = read(find(romfs, archives, archive, sound))
            if rate not in (0, r):
                raise ValueError(name + " has two rates")
            rate = r
            all_ += samples[:int(seconds * rate)] if seconds else samples
        all_ = trimmed(all_)
        peak = max(1, max(abs(v) for v in all_))
        for i in range(min(len(all_), rate // 50)):   # (no click where it ends)
            all_[-1 - i] = all_[-1 - i] * i * 50 // rate
        save(folder, name, rate, array.array("h", (v * loudest // peak for v in all_)), 0)
    with open(os.path.join(folder, "made.txt"), "w") as f:
        f.write(MADE)
    print("ok")


if __name__ == "__main__":
    main(*sys.argv[1:3])
