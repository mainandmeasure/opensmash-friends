# SPDX-License-Identifier: GPL-3.0-or-later
"""The notification sounds, out of the player's OWN games on this PC. Nothing of Nintendo's comes with Friends.

  python sounds.py <OpenSmash folder> <folder for the sounds> [<Ocarina of Time's Sound/Resource/Stream folder>]

Run by the companion (core/Sounds.cs) with the launcher's own Python. It only reads the games. It writes invite.wav,
online.wav, message.wav, call.wav, request.wav, info.wav,
select.wav and back.wav, and navi.wav when a third folder is given. made.txt, written last, says which version of this list was made.
"""
import array
import os
import struct
import sys
import wave

MADE = "2"
MENU, VOICE = 0x250D51B024, "sound/bank/fighter_voice/vc_%s.nus3audio"   # (sound/bank/common's file of menu sounds, by its hash)
SOUNDS = {   # file: (archive, sound in it, louder or quieter in dB)
    "invite": (VOICE % "mario", "vc_mario_001", 0),            # Let's-a go!
    "online": (MENU, "se_system_2p_into", -3),
    "message": (MENU, "se_system_messege", 0),                 # (the game's own spelling)
    "call": (VOICE % "kirby", "vc_kirby_appeal01", -5),        # Hi!
    "request": (MENU, "se_online_popup", -3),
    "info": (MENU, "se_system_info", 0),
    "select": (MENU, "se_system_fixed", -4),               # (a choice in the game's menus)
    "back": (MENU, "se_system_cancel", -4),
}
NAVI = ("NV_USen_Custom_Navi_Attention01.bwav", "NV_USen_Custom_Navi_Attention00.bwav")   # Hey! Listen!


def adpcm(data, at, count, coefs):
    """DSP-ADPCM, as both games keep their sounds: 8 bytes are 14 samples."""
    out, h1, h2 = array.array("h"), 0, 0
    while len(out) < count:
        if at + 8 > len(data) and at + 1 + (count - len(out) + 1) // 2 > len(data):
            raise ValueError("the sound is cut short")
        head = data[at]
        scale, k = 1 << (head & 15), (head >> 4) & 7
        c1, c2 = coefs[2 * k], coefs[2 * k + 1]
        for i in range(min(14, count - len(out))):
            b = data[at + 1 + i // 2]
            s = b & 15 if i & 1 else b >> 4
            v = (((s - 16 if s > 7 else s) * scale << 11) + 1024 + c1 * h1 + c2 * h2) >> 11
            h2, h1 = h1, max(-32768, min(32767, v))
            out.append(h1)
        at += 8
    return out


def from_bank(bank, name):
    """(rate, samples) of one sound of a .nus3audio file (its first channel)."""
    parts, at = {}, 12
    while at + 8 <= len(bank):
        size = struct.unpack_from("<I", bank, at + 4)[0]
        parts[bank[at:at + 4]] = (at + 8, size)
        at += 8 + size
    names, size = parts[b"NMOF"]
    files, _ = parts[b"ADOF"]
    for i in range(size // 4):
        start = struct.unpack_from("<I", bank, names + 4 * i)[0]
        if bank[start:bank.index(b"\0", start)].decode("latin1") == name:
            start, size = struct.unpack_from("<2I", bank, files + 8 * i)
            sound = bank[start:start + size]
            if sound[:4] != b"IDSP":
                raise ValueError(name + " is of another kind")
            rate, count = struct.unpack_from(">2I", sound, 12)
            head, _, data = struct.unpack_from(">3I", sound, 0x20)
            return rate, adpcm(sound, data, count, struct.unpack_from(">16h", sound, head + 0x1C))
    raise ValueError(name + " is not there")


def from_bwav(path):
    with open(path, "rb") as f:
        sound = f.read(4 << 20)
    kind, _, rate, _, count = struct.unpack_from("<2H3I", sound, 16)
    if sound[:4] != b"BWAV" or kind != 1:
        raise ValueError("Navi's voice is of another kind")
    return rate, adpcm(sound, struct.unpack_from("<I", sound, 16 + 0x34)[0], count, struct.unpack_from("<16h", sound, 16 + 0x10))


def trimmed(samples, quiet=70):
    loud = [i for i, v in enumerate(samples) if abs(v) > quiet]
    return samples[loud[0]:loud[-1] + 1] if loud else samples


def save(folder, name, rate, samples, db):
    gain = 10 ** (db / 20)
    data = array.array("h", (max(-32768, min(32767, round(v * gain))) for v in samples))
    part = os.path.join(folder, name + ".part")
    with wave.open(part, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(rate)
        w.writeframes(data.tobytes())
    os.replace(part, os.path.join(folder, name + ".wav"))


def main(root, folder, zelda=""):
    os.makedirs(folder, exist_ok=True)
    made = os.path.join(folder, "made.txt")
    if not os.path.exists(made) or open(made).read().strip() != MADE:
        sys.path.insert(0, os.path.join(root, "tools"))
        import arc
        game, banks = arc.Arc(os.path.join(root, "dump", "modules", "romfs.cfg")), {}
        for name, (bank, sound, db) in SOUNDS.items():
            if bank not in banks:
                banks[bank] = game.get(bank)
                if banks[bank] is None:
                    raise ValueError("%s is not in the game" % bank)
            save(folder, name, *from_bank(banks[bank], sound), db)
        with open(made, "w") as f:
            f.write(MADE)
    if zelda:
        (rate, hey), (_, listen) = (from_bwav(os.path.join(zelda, n)) for n in NAVI)
        save(folder, "navi", rate, trimmed(hey) + array.array("h", bytes(2 * int(rate * .06))) + trimmed(listen), 11)
    print("ok")


if __name__ == "__main__":
    main(*sys.argv[1:4])
