/* SPDX-License-Identifier: GPL-3.0-or-later
 * A private lobby with the game's own Online mode in it: Battle Arenas (sit out, watch, take turns) and Quickplay among friends.
 *
 * The host's game used to be the relay itself (SSBU_NET_HOST), and such a room has no game server, so Online said 2306. Here this
 * add-in, inside the host's game, is the relay instead and has the game server beside it. Both are OpenSmash's own code: the relay
 * is that of runtime/net_relay.c (the same messages, version 2, the same UDP port), the server is runtime/net_nex_*.c (nex\).
 * The games all join as they join any relay; netcode, rollback and input delay are not touched.
 *
 * The game talks to its server over TCP. Nobody has that port open, so the one connection it makes is taken over on its way out
 * (connect, below) and carried to the host inside UDP datagrams of the relay's own port (tunnel.c).
 *
 * The game logs in with the account number of netplay_id.txt, which is as good as a password on the official lobby. A friend's PC
 * must not get it: in a private lobby the game is given a number derived from it that cannot be turned back (account, below).
 *
 * OSF_LOBBY: host   this game keeps the lobby (SSBU_NET_RELAY is then 127.0.0.1:<port>)
 *            join   it is a guest in one
 * Without it nothing is installed. */
#define _CRT_RAND_S
#define COBJMACROS
#include <winsock2.h>
#include <ws2tcpip.h>
#include <mstcpip.h>
#include <bcrypt.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "nex/net_nex.h"
#include "tunnel.h"
#pragma comment(lib, "ws2_32.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "oleaut32.lib")
#pragma comment(lib, "bcrypt.lib")

typedef uint8_t u8; typedef uint16_t u16; typedef uint32_t u32; typedef uint64_t u64;
typedef struct Ctx { u64 x[31], sp; } Ctx;   /* (the beginning of it: hook.h) */
typedef void (*HookFn)(Ctx *c, void *user);
typedef void (*HookOrig)(Ctx *c);
typedef struct HookApi {
    u32 size, version;
    int (*install)(u64 address, HookFn replacement, void *user, HookOrig *orig);
    int (*install_name)(const char *name, HookFn replacement, void *user, HookOrig *orig);
    int (*remove)(int id);
    int (*enable)(int id);
    long long (*calls)(int id);
    u64 (*address)(const char *name);
    void (*call)(Ctx *c, u64 address);
    void (*log)(const char *text);
    const char *(*error)(void);
} HookApi;

static u16 get16(const u8 *p) { return (u16)(p[0] << 8 | p[1]); }
static u32 get32(const u8 *p) { return (u32)p[0] << 24 | (u32)p[1] << 16 | (u32)p[2] << 8 | p[3]; }
static u64 get64(const u8 *p) { return (u64)get32(p) << 32 | get32(p + 4); }
static void put16(u8 *p, u16 v) { p[0] = (u8)(v >> 8); p[1] = (u8)v; }
static void put32(u8 *p, u32 v) { p[0] = (u8)(v >> 24); p[1] = (u8)(v >> 16); p[2] = (u8)(v >> 8); p[3] = (u8)v; }
static void put64(u8 *p, u64 v) { put32(p, (u32)(v >> 32)); put32(p + 4, (u32)v); }
static u64 now_ms(void) { return GetTickCount64(); }

/* ---- the relay (runtime/net_relay.c, "the relay (host mode)"), with one room: this lobby's */

enum { T_JOIN = 1, T_WELCOME, T_REJECT, T_PING, T_PONG, T_DATA, T_MEMBERS, T_LEAVE };
#define NET_PROTOCOL 2
#define NET_BROADCAST 0x0A0DFFFFu
#define NAME_LEN 32
#define BUILD_LEN 40
#define JOIN_SIZE (4 + 8 + 2 * NAME_LEN + BUILD_LEN)
#define MODS_MAX 32
#define MOD_NAME 31
#define MOD_SET_MAX (1 + MODS_MAX * (5 + MOD_NAME))
#define REJECT_SIZE (4 + 8 + 1 + 64)
#define R_OTHER 6
#define ROOM_MEMBERS 8
#define TIMEOUT_MS 10000

typedef struct Member { struct sockaddr_in at; u64 nonce, seen; u32 ip; char name[NAME_LEN + 1]; } Member;
static struct { char name[NAME_LEN + 1]; u8 build[BUILD_LEN]; int tail; u32 sim; u8 mods[MOD_SET_MAX]; int mods_len; Member members[ROOM_MEMBERS]; int count; } lobby;
static SOCKET relay_sock = INVALID_SOCKET;
static u16 port = 39420;
static NexServer *server;

static void relay_header(u8 *p, int type) { p[0] = 'S'; p[1] = 'N'; p[2] = NET_PROTOCOL; p[3] = (u8)type; }
static void send_udp(const void *p, int n, const struct sockaddr_in *to) { sendto(relay_sock, (const char *)p, n, 0, (const struct sockaddr *)to, sizeof *to); }

static int mod_set_size(const u8 *p, int n) {
    if (n < 1 || p[0] > MODS_MAX) return -1;
    int o = 1;
    for (int i = 0; i < p[0]; i++) {
        if (o + 5 > n || p[o + 4] > MOD_NAME || o + 5 + p[o + 4] > n) return -1;
        o += 5 + p[o + 4];
    }
    return o;
}
static int u32_cmp(const void *a, const void *b) { u32 x = *(const u32 *)a, y = *(const u32 *)b; return x < y ? -1 : x > y; }
static int mod_sets_same(const u8 *a, const u8 *b) {
    if (a[0] != b[0]) return 0;
    u32 ha[MODS_MAX], hb[MODS_MAX];
    int oa = 1, ob = 1;
    for (int i = 0; i < a[0]; i++) {
        ha[i] = get32(a + oa); oa += 5 + a[oa + 4];
        hb[i] = get32(b + ob); ob += 5 + b[ob + 4];
    }
    qsort(ha, a[0], sizeof *ha, u32_cmp);
    qsort(hb, b[0], sizeof *hb, u32_cmp);
    return !memcmp(ha, hb, sizeof *ha * a[0]);
}
static int join_tail(const u8 *p, int n, u32 *sim, const u8 **mods) {
    if (n < JOIN_SIZE + 2 + 4 + 1 || p[JOIN_SIZE] != 'W' || p[JOIN_SIZE + 1] != 'S') return 0;
    int l = mod_set_size(p + JOIN_SIZE + 6, n - JOIN_SIZE - 6);
    if (l <= 0) return 0;
    *sim = get32(p + JOIN_SIZE + 2);
    *mods = p + JOIN_SIZE + 6;
    return l;
}
static int same_addr(const struct sockaddr_in *a, const struct sockaddr_in *b) { return a->sin_addr.s_addr == b->sin_addr.s_addr && a->sin_port == b->sin_port; }
static int member_list(u8 *p) {
    p[0] = (u8)lobby.count;
    for (int i = 0; i < lobby.count; i++) {
        put32(p + 1 + i * (4 + NAME_LEN), lobby.members[i].ip);
        memcpy(p + 5 + i * (4 + NAME_LEN), lobby.members[i].name, NAME_LEN);
    }
    return 1 + lobby.count * (4 + NAME_LEN);
}
static void tell_members(void) {
    u8 p[4 + 1 + ROOM_MEMBERS * (4 + NAME_LEN)];
    relay_header(p, T_MEMBERS);
    int n = 4 + member_list(p + 4);
    for (int i = 0; i < lobby.count; i++) send_udp(p, n, &lobby.members[i].at);
}
static void close_streams(u32 ip);
static void drop_member(int i) {
    u32 ip = lobby.members[i].ip;
    fprintf(stderr, "[net] relay: %s left room private\n", lobby.members[i].name);
    lobby.members[i] = lobby.members[--lobby.count];
    tell_members();
    close_streams(ip);
}

static void relay_packet(const u8 *p, int n, const struct sockaddr_in *from) {
    if (n < 4 || p[0] != 'S' || p[1] != 'N') return;
    u8 out[4 + 8 + 4 + 8 + 1 + 1 + ROOM_MEMBERS * (4 + NAME_LEN)];
    if (p[2] != NET_PROTOCOL) {
        if (n >= 4 + 8 + 2 * NAME_LEN && p[3] == T_JOIN) {   /* (only to a whole JOIN: no small packet gets a bigger answer) */
            memset(out, 0, 4 + 8 + 1 + 64);
            relay_header(out, T_REJECT);
            memcpy(out + 4, p + 4, 8);
            out[12] = 2;
            snprintf((char *)out + 13, 64, "different netplay version (relay %d, you %d)", NET_PROTOCOL, p[2]);
            send_udp(out, 4 + 8 + 1 + 64, from);
        }
        return;
    }
    int m = -1;
    for (int j = 0; j < lobby.count; j++) if (same_addr(&lobby.members[j].at, from)) { m = j; break; }
    switch (p[3]) {
    case T_JOIN: {
        if (n < JOIN_SIZE) return;
        u64 nonce = get64(p + 4);
        const u8 *build = p + 12 + 2 * NAME_LEN;
        char want[NAME_LEN + 1] = {0}, who[NAME_LEN + 1] = {0};
        memcpy(want, p + 12, NAME_LEN);
        memcpy(who, p + 12 + NAME_LEN, NAME_LEN);
        for (char *w = who; *w; w++) if ((u8)*w < 32) *w = ' ';
        int ours = !strcmp(want, lobby.name);   /* (another name is no guest of this lobby: it hears that nobody is here) */
        if (m >= 0 && lobby.members[m].nonce != nonce) { drop_member(m); m = -1; }
        if (m < 0 && ours) for (int j = 0; j < lobby.count; j++) if (lobby.members[j].nonce == nonce) { m = j; lobby.members[j].at = *from; break; }
        if (m < 0) {
            u32 jsim = 0;
            const u8 *jmods = NULL;
            int jlen = join_tail(p, n, &jsim, &jmods), other_build = ours && lobby.count && memcmp(lobby.build, build, BUILD_LEN);
            int other_sim = ours && lobby.count && lobby.tail && jlen && jsim != lobby.sim;
            int other_mods = ours && lobby.count && lobby.tail && jlen && !other_sim && !mod_sets_same(lobby.mods, jmods);
            const char *why = !ours ? "the relay is full" : lobby.count == ROOM_MEMBERS ? "the room is full (8 players)"
                            : other_build ? "the host has another game version" : other_sim ? "the host has another OpenSmash version"
                            : other_mods ? "the host runs other mods" : NULL;
            if (why) {
                u8 rej[REJECT_SIZE + 2 + BUILD_LEN + 5 + MOD_SET_MAX];
                int len = REJECT_SIZE;
                memset(rej, 0, REJECT_SIZE);
                relay_header(rej, T_REJECT);
                put64(rej + 4, nonce);
                rej[12] = !ours || lobby.count == ROOM_MEMBERS ? 1 : other_build ? 3 : R_OTHER;
                snprintf((char *)rej + 13, 64, "%s", why);
                if (ours && lobby.count && lobby.count < ROOM_MEMBERS) {
                    rej[len] = 'W';
                    rej[len + 1] = 'D';
                    memcpy(rej + len + 2, lobby.build, BUILD_LEN);
                    put32(rej + len + 2 + BUILD_LEN, lobby.tail ? lobby.sim : 0);
                    rej[len + 2 + BUILD_LEN + 4] = lobby.tail ? 1 : 0;
                    len += 2 + BUILD_LEN + 5;
                    if (lobby.tail) { memcpy(rej + len, lobby.mods, (size_t)lobby.mods_len); len += lobby.mods_len; }
                }
                if (ours) fprintf(stderr, "[net] relay: refused %s in room private: %s\n", who, why);
                send_udp(rej, len, from);
                return;
            }
            if (!lobby.count) {   /* the host (the first): its game's, which the others' are held to */
                memcpy(lobby.build, build, BUILD_LEN);
                lobby.tail = jlen > 0;
                lobby.sim = jsim;
                lobby.mods_len = jlen;
                if (jlen) memcpy(lobby.mods, jmods, (size_t)jlen);
            }
            u32 ip = 0;
            for (u32 cand = NEX_HOST + 1; !ip; cand++) {
                int used = 0;
                for (int j = 0; j < lobby.count; j++) used |= lobby.members[j].ip == cand;
                if (!used) ip = cand;
            }
            m = lobby.count++;
            memset(&lobby.members[m], 0, sizeof lobby.members[m]);
            lobby.members[m].at = *from;
            lobby.members[m].nonce = nonce;
            lobby.members[m].ip = ip;
            snprintf(lobby.members[m].name, sizeof lobby.members[m].name, "%s", who);
            fprintf(stderr, "[net] relay: %s joined room private as 10.13.%u.%u\n", who, ip >> 8 & 255, ip & 255);
            tell_members();
        }
        lobby.members[m].seen = now_ms();
        relay_header(out, T_WELCOME);
        put64(out + 4, nonce);
        put32(out + 12, lobby.members[m].ip);
        put64(out + 16, 0);
        out[24] = 0;
        int len = 25 + member_list(out + 25);
        send_udp(out, len, from);
        return;
    }
    case T_PING:
        if (m < 0 || n < 20) return;
        lobby.members[m].seen = now_ms();
        relay_header(out, T_PONG);
        memcpy(out + 4, p + 12, 8);
        put16(out + 12, (u16)lobby.count);
        put16(out + 14, 0);
        out[16] = 0;
        send_udp(out, 17, from);
        return;
    case T_LEAVE:
        if (m >= 0) drop_member(m);
        return;
    case T_DATA: {
        if (m < 0 || n < 16) return;
        lobby.members[m].seen = now_ms();
        if (get32(p + 4) != lobby.members[m].ip) return;
        u32 dst = get32(p + 8);
        for (int j = 0; j < lobby.count; j++)
            if (j != m && (dst == NET_BROADCAST || dst == 0xFFFFFFFFu || lobby.members[j].ip == dst)) send_udp(p, n, &lobby.members[j].at);
        if (server && (dst == NEX_HOST || dst == NEX_NAT_SECOND))   /* (the match service's "which router do I have" questions) */
            nex_datagram(server, get32(p + 4), get16(p + 12), get16(p + 14), dst, p + 16, (size_t)n - 16);
        return;
    }
    }
}

/* ---- the game server's streams: each comes through a tunnel, and begins with the 16 bytes the game writes to a lobby
 * ("SSBUNEX1", its address in the lobby, its port, the server's port: runtime/hle_online.c) */

#define STREAMS 32
static struct Stream { int used, headed; u64 id; struct sockaddr_in at; u32 ip; u16 vport, sport; u8 head[16]; size_t have; Tunnel tunnel; } *streams;
static u64 gone[64];   /* (ids that are over: a late opening of one is not a new stream, as tunnel.h asks) */
static int gone_at;
static void forget(struct Stream *s) { s->used = 0; gone[gone_at++ % 64] = s->id; }

static void tunnel_out(void *user, const u8 *d, size_t n) { struct Stream *s = user; send_udp(d, (int)n, &s->at); }

static void stream_out(void *ctx, u32 ip, u16 vport, u16 sport, const u8 *data, size_t n) {
    (void)ctx;
    for (int i = 0; i < STREAMS; i++) {
        struct Stream *s = &streams[i];
        if (!s->used || !s->headed || s->ip != ip || s->vport != vport || s->sport != sport) continue;
        if (tun_room(&s->tunnel) < n) { tun_abort(&s->tunnel); return; }   /* (a guest that does not read any more) */
        tun_write(&s->tunnel, data, n, now_ms());
        return;
    }
}
static void datagram_out(void *ctx, u32 ip, u16 vport, u32 src_ip, u16 sport, const u8 *data, size_t n) {
    u8 p[16 + 1500];
    (void)ctx;
    if (n > sizeof p - 16) return;
    relay_header(p, T_DATA);
    put32(p + 4, src_ip); put32(p + 8, ip); put16(p + 12, sport); put16(p + 14, vport);
    memcpy(p + 16, data, n);
    for (int j = 0; j < lobby.count; j++) if (lobby.members[j].ip == ip) send_udp(p, (int)n + 16, &lobby.members[j].at);
}
static const char *part_of(void *ctx, u32 ip) { (void)ctx; (void)ip; return "friends"; }   /* (the relay lets in only games of one kind) */
static void nex_log(void *ctx, int level, const char *line) { (void)ctx; if (level > 0) fprintf(stderr, "[friends lobby] %s\n", line); }

static void stream_end(struct Stream *s) {
    if (!s->used) return;
    if (s->headed && server) nex_stream_closed(server, s->ip, s->vport, s->sport);
    forget(s);
}
static void close_streams(u32 ip) {
    if (streams) for (int i = 0; i < STREAMS; i++) if (streams[i].used && streams[i].headed && streams[i].ip == ip) { tun_abort(&streams[i].tunnel); stream_end(&streams[i]); }
}

static void stream_read(struct Stream *s) {
    u8 data[4096];
    size_t n;
    while (s->used && s->have < 16 && (n = tun_read(&s->tunnel, s->head + s->have, 16 - s->have)) > 0) s->have += n;
    if (s->used && s->have == 16 && !s->headed) {
        int known = 0;
        s->ip = get32(s->head + 8); s->vport = get16(s->head + 12); s->sport = get16(s->head + 14);
        /* (only a guest of the lobby, from where it plays, and only in its own name) */
        for (int j = 0; j < lobby.count; j++) known |= lobby.members[j].ip == s->ip && lobby.members[j].at.sin_addr.s_addr == s->at.sin_addr.s_addr;
        if (memcmp(s->head, "SSBUNEX1", 8) || !known || !nex_stream_open(server, s->ip, s->vport, s->sport)) { tun_abort(&s->tunnel); forget(s); return; }
        s->headed = 1;
    }
    while (s->used && s->headed && (n = tun_read(&s->tunnel, data, sizeof data)) > 0)
        if (!nex_stream_bytes(server, s->ip, s->vport, s->sport, data, n)) { tun_abort(&s->tunnel); stream_end(s); return; }
    if (s->used && tun_state(&s->tunnel) == TUN_CLOSED) stream_end(s);
}

static int tunnel_packet(const u8 *p, int n, const struct sockaddr_in *from) {   /* 1: it was one */
    u64 id;
    int kind, free = -1, theirs = 0;
    u16 to;
    if (!tun_peek(p, (size_t)n, &id, &kind, &to)) return 0;
    if (!server) return 1;
    for (int i = 0; i < STREAMS; i++) {
        struct Stream *s = &streams[i];
        if (!s->used) { if (free < 0) free = i; continue; }
        if (s->id == id && s->at.sin_addr.s_addr == from->sin_addr.s_addr) { s->at = *from; tun_input(&s->tunnel, p, (size_t)n, now_ms()); stream_read(s); return 1; }
        theirs += s->at.sin_addr.s_addr == from->sin_addr.s_addr;
    }
    for (int i = 0; i < 64; i++) if (gone[i] == id) return 1;
    int guest = 0;
    for (int j = 0; j < lobby.count; j++) guest |= lobby.members[j].at.sin_addr.s_addr == from->sin_addr.s_addr;
    if (kind != 1 || !guest || free < 0 || theirs >= STREAMS / 2) return 1;
    struct Stream *s = &streams[free];
    memset(s, 0, offsetof(struct Stream, tunnel));
    s->used = 1; s->id = id; s->at = *from;
    tun_accept(&s->tunnel, id, to, now_ms(), tunnel_out, s);
    tun_input(&s->tunnel, p, (size_t)n, now_ms());
    stream_read(s);
    return 1;
}

/* ---- where friends reach it: UPnP, else what a STUN server sees (runtime/net_relay.c), told in netplay_address.txt */

static volatile LONG stun_got;
static char stun_ip[64], lan_ip[64], share[MAX_PATH];
static u16 stun_port;
static u8 stun_id[12];

static int stun_answer(const u8 *p, int n) {
    if (n < 20 || p[0] != 0x01 || p[1] != 0x01 || get32(p + 4) != 0x2112A442u || memcmp(p + 8, stun_id, 12)) return 0;
    int len = p[2] << 8 | p[3];
    for (int at = 20; at + 4 <= 20 + len && at + 4 <= n;) {
        int type = get16(p + at), alen = get16(p + at + 2);
        if ((type == 0x0020 || type == 0x0001) && alen >= 8 && at + 12 <= n && p[at + 5] == 1) {
            u16 seen = get16(p + at + 6);
            u32 ip = get32(p + at + 8);
            if (type == 0x0020) { seen ^= 0x2112; ip ^= 0x2112A442u; }
            snprintf(stun_ip, sizeof stun_ip, "%u.%u.%u.%u", ip >> 24, ip >> 16 & 255, ip >> 8 & 255, ip & 255);
            stun_port = seen;
            InterlockedExchange(&stun_got, 1);
            return 1;
        }
        at += 4 + ((alen + 3) & ~3);
    }
    return 1;
}
static int stun_query(void) {
    const char *e = getenv("SSBU_ONLINE_STUN");
    char name[128];
    snprintf(name, sizeof name, "%s", e && *e ? e : "stun.l.google.com:19302");
    if (!_stricmp(name, "off") || !strcmp(name, "0")) return 0;
    u16 sport = 3478;
    char *colon = strrchr(name, ':');
    if (colon) { *colon = 0; if (atoi(colon + 1) > 0) sport = (u16)atoi(colon + 1); }
    struct addrinfo hints = {0}, *res = NULL;
    hints.ai_family = AF_INET;
    hints.ai_socktype = SOCK_DGRAM;
    if (getaddrinfo(name, NULL, &hints, &res) || !res) return 0;
    struct sockaddr_in to = *(struct sockaddr_in *)res->ai_addr;
    freeaddrinfo(res);
    to.sin_port = htons(sport);
    u8 ask[20] = {0x00, 0x01, 0x00, 0x00, 0x21, 0x12, 0xA4, 0x42};
    BCryptGenRandom(NULL, stun_id, 12, BCRYPT_USE_SYSTEM_PREFERRED_RNG);
    memcpy(ask + 8, stun_id, 12);
    for (int tries = 0; tries < 3 && !stun_got; tries++) {
        send_udp(ask, sizeof ask, &to);
        for (int w = 0; w < 50 && !stun_got; w++) Sleep(20);
    }
    return stun_got != 0;
}
static void lan_address(void) {
    SOCKET s = socket(AF_INET, SOCK_DGRAM, 0);
    struct sockaddr_in a = {0};
    a.sin_family = AF_INET;
    a.sin_port = htons(53);
    inet_pton(AF_INET, "8.8.8.8", &a.sin_addr);
    int len = sizeof a;
    if (s != INVALID_SOCKET && !connect(s, (struct sockaddr *)&a, sizeof a) && !getsockname(s, (struct sockaddr *)&a, &len)) inet_ntop(AF_INET, &a.sin_addr, lan_ip, sizeof lan_ip);   /* (no packet is sent) */
    if (s != INVALID_SOCKET) closesocket(s);
}
static int unreachable_address(const char *text) {
    unsigned a, b, c, d;
    if (sscanf(text, "%u.%u.%u.%u", &a, &b, &c, &d) != 4) return 0;
    return a == 10 || (a == 172 && (b & 0xF0) == 16) || (a == 192 && b == 168) || (a == 100 && (b & 0xC0) == 64) || a == 0;
}
static int code_of(const char *text, u16 p, char out[12]) {   /* runtime/room_code.h */
    static const char DIGITS[] = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    unsigned a, b, c, d;
    char t[10];
    out[0] = 0;
    if (sscanf(text, "%u.%u.%u.%u", &a, &b, &c, &d) != 4) return 0;
    u64 v = (u64)(a << 24 | b << 16 | c << 8 | d) << 16 | p;
    for (int i = 9; i >= 0; i--) { t[i] = DIGITS[v & 31]; v >>= 5; }
    memcpy(out, t, 5); out[5] = '-'; memcpy(out + 6, t + 5, 5); out[11] = 0;
    return 1;
}
/* The words are the game's own (net_relay.c write_share_file): the launcher and the companion read them. */
static DWORD WINAPI address_run(void *unused) {
    char code[12], lan_code[12];
    /* Ports.cs alone owns leases, renewals and cleanup. Never displace a manual rule. */
    const char *upnp = getenv("SSBU_NET_UPNP"), *mapped = getenv("OSF_MAPPED_ADDRESS");
    (void)unused;
    lan_address();
    int enabled = !upnp || strcmp(upnp, "0");
    struct in_addr addr;
    int ready = enabled && mapped && inet_pton(AF_INET, mapped, &addr) == 1 && !unreachable_address(mapped);
    int seen = enabled && !ready && stun_query() && !unreachable_address(stun_ip);
    fprintf(stderr, "[net] UPnP: %s\n", !enabled ? "disabled" : ready ? "managed by Friends" : seen ? "address learned through STUN" : "no public address confirmed");
    FILE *f = fopen(share, "w");
    if (!f) return 0;
    code_of(lan_ip, port, lan_code);
    if (ready && code_of(mapped, port, code)) fprintf(f, "Give your friends this room code to join: %s (or the address %s:%u)\n", code, mapped, port);
    else if (seen && code_of(stun_ip, stun_port, code)) fprintf(f, "Give your friends this room code: %s. It works if your router keeps that mapping for everyone.\n", code);
    else fprintf(f, "%s\nFriends on the same network can join %s:%u.\n", enabled ? "No public address confirmed." : "UPnP is disabled.", lan_ip, port);
    if (lan_code[0]) fprintf(f, "Friends on the same network can also use the room code %s.\n", lan_code);
    fprintf(f, "Room: %s\n", lobby.name);
    fclose(f);
    return 0;
}

static DWORD WINAPI relay_run(void *unused) {
    static u8 buf[65536];
    u64 swept = now_ms(), ticked = 0;
    (void)unused;
    SetThreadDescription(GetCurrentThread(), L"friends lobby");
    for (;;) {
        int busy = 0;
        for (int i = 0; server && i < STREAMS; i++) busy |= streams[i].used;
        WSAPOLLFD w = {relay_sock, POLLRDNORM, 0};
        if (WSAPoll(&w, 1, busy ? 10 : 100) > 0) for (int k = 0; k < 64; k++) {
            struct sockaddr_in from;
            int len = sizeof from, n = recvfrom(relay_sock, (char *)buf, sizeof buf, 0, (struct sockaddr *)&from, &len);
            if (n <= 0) break;   /* (the socket does not block) */
            if (server) nex_server_set_now(server, (double)now_ms() / 1000.0);
            if (stun_answer(buf, n) || tunnel_packet(buf, n, &from)) continue;
            relay_packet(buf, n, &from);
        }
        u64 now = now_ms();
        if (now - ticked >= 10) {
            ticked = now;
            for (int i = 0; server && i < STREAMS; i++) if (streams[i].used) { tun_tick(&streams[i].tunnel, now); stream_read(&streams[i]); }
        }
        if (now - swept >= 1000) {
            swept = now;
            for (int j = 0; j < lobby.count;) if (now - lobby.members[j].seen > TIMEOUT_MS) drop_member(j); else j++;
            if (server) nex_server_tick(server, (double)now / 1000.0);
        }
    }
}

static int host_start(const char *room) {
    WSADATA wsa;
    WSAStartup(MAKEWORD(2, 2), &wsa);
    const char *v = getenv("SSBU_NET_PORT"), *only = getenv("SSBU_NET_BIND"), *root = getenv("SSBU_DATA_ROOT");
    if (v && atoi(v) > 0 && atoi(v) < 65536) port = (u16)atoi(v);
    snprintf(lobby.name, sizeof lobby.name, "%s", room);
    snprintf(share, sizeof share, "%s%snetplay_address.txt", root ? root : "", root ? "/" : "");   /* (the game's folder is where it runs) */
    struct sockaddr_in a = {0};
    a.sin_family = AF_INET;
    a.sin_port = htons(port);
    if (only && *only) inet_pton(AF_INET, only, &a.sin_addr);
    relay_sock = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (relay_sock == INVALID_SOCKET || bind(relay_sock, (struct sockaddr *)&a, sizeof a)) { fprintf(stderr, "[net] cannot use port %u for the relay (in use?)\n", port); return 0; }
    BOOL off = FALSE;
    DWORD bytes = 0;
    u_long nb = 1;
    int big = 1 << 20;
    WSAIoctl(relay_sock, _WSAIOW(IOC_VENDOR, 12), &off, sizeof off, NULL, 0, &bytes, NULL, NULL);   /* SIO_UDP_CONNRESET */
    ioctlsocket(relay_sock, FIONBIO, &nb);
    setsockopt(relay_sock, SOL_SOCKET, SO_RCVBUF, (const char *)&big, sizeof big);
    streams = calloc(STREAMS, sizeof *streams);
    NexIo io = {NULL, stream_out, datagram_out, part_of, nex_log, NULL, NULL, NULL};
    if (streams) server = nex_server_new(&io, nex_store_local(), 1);
    if (server) nex_server_set_idle_timeout(server, 0);   /* (the tunnel knows when a guest is gone; runtime/hle_online.c says why the clock does not) */
    HANDLE t = CreateThread(NULL, 0, relay_run, NULL, 0, NULL);
    if (!t) return 0;
    SetThreadPriority(t, THREAD_PRIORITY_ABOVE_NORMAL);
    CloseHandle(t);
    fprintf(stderr, "[net] hosting the relay on UDP port %u, private room\n", port);
    if ((t = CreateThread(NULL, 0, address_run, NULL, 0, NULL))) CloseHandle(t);
    return 1;
}

/* ---- the game's one TCP connection: it is given a socket of this PC, whose bytes go through the tunnel */

typedef int (WSAAPI *Connect)(SOCKET, const struct sockaddr *, int);
static Connect connect_real;
static HookOrig id_orig, token_orig;
static int installed;
static int protected_login(void) { return installed && id_orig && token_orig; }
static struct sockaddr_in relay_target;
/* GameStart expands a room code locally. Only the exact numeric relay is eligible. */
static int relay_endpoint(const char *text, struct sockaddr_in *out) {
    char ip[INET_ADDRSTRLEN];
    const char *colon = text ? strchr(text, ':') : NULL;
    if (!colon || colon == text || colon - text >= sizeof ip) return 0;
    memcpy(ip, text, colon - text);
    ip[colon - text] = 0;
    unsigned value = 0;
    for (const char *s = colon + 1; *s; ++s) {
        if (*s < '0' || *s > '9') return 0;
        value = value * 10 + (*s - '0');
        if (value > 65535) return 0;
    }
    if (!value || inet_pton(AF_INET, ip, &out->sin_addr) != 1) return 0;
    out->sin_family = AF_INET;
    out->sin_port = htons((u16)value);
    return 1;
}
typedef struct Pipe { SOCKET listener, udp; struct sockaddr_in to, client; Tunnel tunnel; } Pipe;

static void pipe_out(void *user, const u8 *d, size_t n) { Pipe *p = user; sendto(p->udp, (const char *)d, (int)n, 0, (struct sockaddr *)&p->to, sizeof p->to); }

static DWORD WINAPI pipe_run(void *arg) {
    Pipe *p = arg;
    u8 buf[4096];
    u64 id = 0;
    SOCKET s = INVALID_SOCKET;
    WSAPOLLFD w = {p->listener, POLLRDNORM, 0};
    struct sockaddr_in peer;
    int peer_len = sizeof peer;
    if (WSAPoll(&w, 1, 10000) > 0) s = accept(p->listener, (struct sockaddr *)&peer, &peer_len);
    if (s != INVALID_SOCKET && !same_addr(&peer, &p->client)) { closesocket(s); s = INVALID_SOCKET; }
    closesocket(p->listener);
    if (s == INVALID_SOCKET) goto end;
    u_long nb = 1;
    int one = 1, ended = 0;
    if (ioctlsocket(s, FIONBIO, &nb) || ioctlsocket(p->udp, FIONBIO, &nb)) goto end;
    setsockopt(s, IPPROTO_TCP, TCP_NODELAY, (const char *)&one, sizeof one);
    if (BCryptGenRandom(NULL, (u8 *)&id, 8, BCRYPT_USE_SYSTEM_PREFERRED_RNG) || !id) goto end;
    tun_open(&p->tunnel, id, 0, now_ms(), pipe_out, p);
    u8 held[4096];
    int hold = 0, from = 0;   /* (what the game has not taken yet) */
    for (;;) {
        WSAPOLLFD both[2] = {{p->udp, POLLRDNORM, 0}, {s, (SHORT)((!ended && tun_room(&p->tunnel) >= sizeof buf ? POLLRDNORM : 0) | (hold ? POLLWRNORM : 0)), 0}};
        if (WSAPoll(both, both[1].events ? 2 : 1, 10) == SOCKET_ERROR) break;
        for (int k = 0; k < 64; k++) {
            struct sockaddr_in at;
            int len = sizeof at, n = recvfrom(p->udp, (char *)buf, sizeof buf, 0, (struct sockaddr *)&at, &len);
            if (n <= 0) break;
            u64 whose; int kind; u16 to;
            if (same_addr(&at, &p->to) && tun_peek(buf, (size_t)n, &whose, &kind, &to) && whose == id) tun_input(&p->tunnel, buf, (size_t)n, now_ms());
        }
        while (!ended && tun_room(&p->tunnel) >= sizeof buf) {
            int n = recv(s, (char *)buf, sizeof buf, 0);
            if (n > 0) { tun_write(&p->tunnel, buf, (size_t)n, now_ms()); continue; }
            if (n == 0 || WSAGetLastError() != WSAEWOULDBLOCK) { ended = 1; tun_finish(&p->tunnel, now_ms()); }
            break;
        }
        for (;;) {
            if (!hold) { hold = (int)tun_read(&p->tunnel, held, sizeof held); from = 0; }
            if (!hold) break;
            int n = send(s, (const char *)held + from, hold, 0);
            if (n > 0) { from += n; hold -= n; continue; }
            if (WSAGetLastError() != WSAEWOULDBLOCK) { hold = 0; tun_abort(&p->tunnel); }
            break;
        }
        tun_tick(&p->tunnel, now_ms());
        if (!hold && tun_state(&p->tunnel) == TUN_CLOSED) break;
    }
    shutdown(s, SD_SEND);
end:
    if (s != INVALID_SOCKET) closesocket(s);
    closesocket(p->udp);
    free(p);
    return 0;
}

static int WSAAPI connect_ours(SOCKET s, const struct sockaddr *to, int len) {
    int type = 0, tlen = sizeof type;
    if (!to || len < (int)sizeof(struct sockaddr_in) || to->sa_family != AF_INET ||
        !same_addr(&relay_target, (const struct sockaddr_in *)to)) return connect_real(s, to, len);
    if (getsockopt(s, SOL_SOCKET, SO_TYPE, (char *)&type, &tlen)) return SOCKET_ERROR;
    if (type != SOCK_STREAM) return connect_real(s, to, len);
    /* install_name can return a pending id before the game resolves a symbol. */
    if (!protected_login()) { WSASetLastError(WSAEACCES); return SOCKET_ERROR; }
    Pipe *p = calloc(1, sizeof *p);
    struct sockaddr_in here = {0};
    int hlen = sizeof here;
    if (!p) { WSASetLastError(WSAENOBUFS); return SOCKET_ERROR; }
    p->to = *(const struct sockaddr_in *)to;
    here.sin_family = AF_INET;
    here.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    p->listener = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    p->udp = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    HANDLE t = NULL;
    int clen = sizeof p->client;
    if (p->listener != INVALID_SOCKET && p->udp != INVALID_SOCKET &&
        !bind(s, (struct sockaddr *)&here, sizeof here) && !getsockname(s, (struct sockaddr *)&p->client, &clen) &&
        !bind(p->listener, (struct sockaddr *)&here, sizeof here) && !listen(p->listener, 1)
        && !getsockname(p->listener, (struct sockaddr *)&here, &hlen)) t = CreateThread(NULL, 0, pipe_run, p, 0, NULL);
    if (!t) { if (p->listener != INVALID_SOCKET) closesocket(p->listener); if (p->udp != INVALID_SOCKET) closesocket(p->udp); free(p); WSASetLastError(WSAECONNREFUSED); return SOCKET_ERROR; }
    CloseHandle(t);
    return connect_real(s, (struct sockaddr *)&here, sizeof here);
}

/* The game program's own table of imported functions, in memory only. */
static int take_connect(void) {
    u8 *base = (u8 *)GetModuleHandleW(NULL);
    IMAGE_NT_HEADERS *nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
    IMAGE_DATA_DIRECTORY dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    HMODULE ws = GetModuleHandleW(L"ws2_32.dll");
    connect_real = ws ? (Connect)(void *)GetProcAddress(ws, "connect") : NULL;
    if (!connect_real || !dir.VirtualAddress) return 0;
    for (IMAGE_IMPORT_DESCRIPTOR *i = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir.VirtualAddress); i->Name; i++)
        for (void **f = (void **)(base + i->FirstThunk); *f; f++) {
            DWORD was;
            if (*f != (void *)connect_real || !VirtualProtect(f, sizeof *f, PAGE_READWRITE, &was)) continue;
            *f = (void *)connect_ours;
            VirtualProtect(f, sizeof *f, was, &was);
            return 1;
        }
    return 0;
}

/* ---- the account number a friend's PC sees */

static u64 masked(u64 id) {
    static const char SALT[] = "OpenSmash Friends private lobby 1";
    u8 text[sizeof SALT + 8], hash[32];
    memcpy(text, SALT, sizeof SALT);
    put64(text + sizeof SALT, id);
    NTSTATUS result = BCryptHash(BCRYPT_SHA256_ALG_HANDLE, NULL, 0, text, sizeof text, hash, sizeof hash);
    SecureZeroMemory(text, sizeof text);
    if (result) return 0;
    u64 v = get64(hash);
    return v ? v : 1;
}
static void account_id(Ctx *c, void *user) {
    u64 *to = (u64 *)(uintptr_t)c->x[0];
    (void)user;
    id_orig(c);
    if (!(u32)c->x[0]) {
        *to = protected_login() ? masked(*to) : 0;
        if (!*to) c->x[0] = 1;
    }
}
/* "ssbu-port.1.<16 hex digits>.<name>": anything else is not sent at all */
static void account_token(Ctx *c, void *user) {
    char *text = (char *)(uintptr_t)c->x[1], hex[17] = "";
    (void)user;
    u64 *size = (u64 *)(uintptr_t)c->x[0], capacity = c->x[2];
    if (protected_login()) token_orig(c);
    else c->x[0] = 1;
    if ((u32)c->x[0]) {
        *size = 0;
        SecureZeroMemory(text, (size_t)(capacity < 160 ? capacity : 160));
        return;
    }
    u64 id = 0;
    if (*size > 28 && *size < capacity && *size < 160 && !memcmp(text, "ssbu-port.1.", 12) && text[28] == '.') { memcpy(hex, text + 12, 16); id = strspn(hex, "0123456789abcdef") == 16 ? masked(_strtoui64(hex, NULL, 16)) : 0; }
    SecureZeroMemory(hex, sizeof hex);
    if (!id) {
        SecureZeroMemory(text, (size_t)(capacity < 160 ? capacity : 160));
        *size = 0;
        c->x[0] = 1;
        return;
    }
    snprintf(hex, sizeof hex, "%016llx", (unsigned long long)id);
    memcpy(text + 12, hex, 16);
}

__declspec(dllexport) void mod_init(const HookApi *api) {
    char way[16] = "", room[NAME_LEN + 1] = "";
    DWORD n = GetEnvironmentVariableA("OSF_LOBBY", way, sizeof way);
    SetEnvironmentVariableA("OSF_LOBBY", NULL);
    if (!n || n >= sizeof way || api->version != 1 || api->size < sizeof(HookApi)) return;
    int host = !strcmp(way, "host");
    if ((!host && strcmp(way, "join")) || !relay_endpoint(getenv("SSBU_NET_RELAY"), &relay_target)) return;
    int guarded = take_connect();
    int token = api->install_name("_ZN2nn7account37LoadNetworkServiceAccountIdTokenCacheEPmPcmRKNS0_10UserHandleE", account_token, NULL, &token_orig);
    int account = api->install_name("_ZN2nn7account26GetNetworkServiceAccountIdEPNS0_23NetworkServiceAccountIdERKNS0_10UserHandleE", account_id, NULL, &id_orig);
    n = GetEnvironmentVariableA("SSBU_NET_ROOM", room, sizeof room);
    if (!guarded || !token || !account || !n || n >= sizeof room) {
        api->log("friends lobby: unavailable, private login disabled");
        return;
    }
    installed = 1;
    if (!host) return;
    if (host_start(room)) api->log(server ? "friends lobby: open, with arenas" : "friends lobby: open");
}
