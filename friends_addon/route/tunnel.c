#include "tunnel.h"

#include <string.h>

enum {
    W_OPEN = 1, W_OPEN_ACK, W_DATA, W_ACK, W_PROBE, W_FIN, W_FIN_ACK, W_ABORT
};

#define SEQ_MASK UINT32_C(0xffffff)
#define SEQ_HALF UINT32_C(0x800000)

typedef struct {
    uint64_t id;
    uint32_t seq, ack, bits;
    unsigned type, window;
} Header;

/* Wire header: 0..3 OST1, 4..11 ID, 12 type, 13 receive credit,
 * 14..16 sequence, 17..19 cumulative ACK (next expected), 20..23 SACK.
 * Bit i acknowledges ACK+i. Bit 0 is zero; credit is relative to ACK.
 * All multibyte numbers are big-endian. OPEN uses the low 16 bits of
 * SACK for the service port and zeros credit, sequence, and ACK.
 * DATA alone has a payload. FIN and FIN_ACK use sequence for the end
 * of the stream. Other types have a zero sequence. */
static const uint8_t magic[4] = { 'O', 'S', 'T', '1' };

static uint32_t get_be(const uint8_t *p, unsigned n)
{
    uint32_t v = 0;

    while (n--)
        v = (v << 8) | *p++;
    return v;
}

static void put_be(uint8_t *p, unsigned n, uint32_t v)
{
    while (n) {
        p[--n] = (uint8_t)v;
        v >>= 8;
    }
}

static int decode(const uint8_t *d, size_t n, Header *h)
{
    if (!d || n < TUN_HEAD || n > TUN_MAX || memcmp(d, magic, sizeof magic))
        return 0;

    h->id = ((uint64_t)get_be(d + 4, 4) << 32) | get_be(d + 8, 4);
    h->type = d[12];
    h->window = d[13];
    h->seq = get_be(d + 14, 3);
    h->ack = get_be(d + 17, 3);
    h->bits = get_be(d + 20, 4);

    if (!h->id || h->type < W_OPEN || h->type > W_ABORT ||
        (h->type == W_DATA ? n == TUN_HEAD : n != TUN_HEAD))
        return 0;

    if (h->type == W_OPEN)
        return !h->window && !h->seq && !h->ack && h->bits <= UINT16_MAX;

    if (h->type != W_DATA && h->type != W_FIN && h->type != W_FIN_ACK &&
        h->seq)
        return 0;

    return h->window <= TUN_WINDOW && !(h->bits & 1u) &&
           (h->window == 32 || !(h->bits >> h->window));
}

int tun_peek(const uint8_t *d, size_t n, uint64_t *id, int *kind, uint16_t *port)
{
    Header h;

    if (!decode(d, n, &h))
        return 0;
    if (id)
        *id = h.id;
    if (kind)
        *kind = h.type == W_OPEN ? 1 : h.type >= W_FIN ? 3 : 2;
    if (port)
        *port = h.type == W_OPEN ? (uint16_t)h.bits : 0;
    return 1;
}

static uint32_t seq_add(uint32_t seq, uint32_t n)
{
    return (seq + n) & SEQ_MASK;
}

static uint32_t seq_dist(uint32_t seq, uint32_t base)
{
    return (seq - base) & SEQ_MASK;
}

static unsigned slot_index(uint32_t seq)
{
    return seq & (TUN_WINDOW - 1);
}

static int elapsed(uint64_t now, uint64_t then, unsigned duration)
{
    return now - then >= duration;
}

static unsigned backoff(unsigned rto)
{
    return rto >= 1000 ? 2000 : 2 * rto;
}

static size_t ring_add(size_t offset, size_t n)
{
    return (offset + n) & (TUN_BUFFER - 1);
}

static void ring_copy(uint8_t *to, const uint8_t *from, size_t offset,
                      size_t n, int into_ring)
{
    size_t first = TUN_BUFFER - offset;

    if (first > n)
        first = n;
    if (into_ring) {
        memcpy(to + offset, from, first);
        if (n > first)
            memcpy(to, from + first, n - first);
    } else {
        memcpy(to, from + offset, first);
        if (n > first)
            memcpy(to + first, from, n - first);
    }
}

static unsigned credit(const Tunnel *t)
{
    /* Reserve a full payload for each sequence in the advertised range,
     * including sequences already held out of order. Advancing rx_next
     * spends at most one reservation per sequence, so the edge cannot shrink. */
    size_t free_slots = (TUN_BUFFER - t->rx_used) / TUN_DATA;

    return free_slots < TUN_WINDOW ? (unsigned)free_slots : TUN_WINDOW;
}

static void emit(Tunnel *t, unsigned type, uint32_t seq,
                 const TunSendSlot *slot, uint64_t now)
{
    uint8_t d[TUN_MAX];
    size_t n = TUN_HEAD;

    memcpy(d, magic, sizeof magic);
    put_be(d + 4, 4, (uint32_t)(t->id >> 32));
    put_be(d + 8, 4, (uint32_t)t->id);
    d[12] = (uint8_t)type;
    d[13] = type == W_OPEN ? 0 : (uint8_t)credit(t);
    put_be(d + 14, 3, seq);
    put_be(d + 17, 3, type == W_OPEN ? 0 : t->rx_next);
    put_be(d + 20, 4, type == W_OPEN ? t->port : t->rx_bits);
    if (slot) {
        ring_copy(d + TUN_HEAD, t->tx_data, slot->offset, slot->len, 0);
        n += slot->len;
    }
    if (type != W_OPEN)
        t->ack_pending = t->ack_now = 0;
    t->last_tx = now;
    t->out(t->user, d, n);
}

static void init(Tunnel *t, uint64_t id, uint16_t port, uint64_t now,
                 TunOut out, void *user)
{
    memset(t, 0, sizeof *t);
    t->out = out;
    t->user = user;
    t->id = id;
    t->port = port;
    t->peer_edge = TUN_WINDOW;
    t->last_tx = t->last_rx = t->last_probe = now;
    t->rto = t->open_rto = 1000;
}

void tun_open(Tunnel *t, uint64_t id, uint16_t port, uint64_t now,
              TunOut out, void *user)
{
    init(t, id, port, now, out, user);
    t->state = TUN_OPENING;
    t->initiator = 1;
    t->open_at = t->open_sent_at = now;
    emit(t, W_OPEN, 0, NULL, now);
}

void tun_accept(Tunnel *t, uint64_t id, uint16_t port, uint64_t now,
                TunOut out, void *user)
{
    init(t, id, port, now, out, user);
    t->state = TUN_OPEN;
    emit(t, W_OPEN_ACK, 0, NULL, now);
}

static void send_data(Tunnel *t, uint32_t seq, TunSendSlot *s, uint64_t now)
{
    s->sent_at = now;
    emit(t, W_DATA, seq, s, now);
}

static unsigned flight(const Tunnel *t)
{
    return (unsigned)seq_dist(t->tx_next, t->tx_base);
}

static void pump(Tunnel *t, uint64_t now)
{
    while (t->tx_sent < t->tx_used && flight(t) < TUN_WINDOW) {
        uint32_t seq = t->tx_next;
        uint32_t available = seq_dist(t->peer_edge, seq);
        TunSendSlot *s;
        size_t n;

        if (available == 0 || available > TUN_WINDOW)
            break;

        s = &t->tx_slot[slot_index(seq)];
        n = t->tx_used - t->tx_sent;
        *s = (TunSendSlot){0};
        s->offset = ring_add(t->tx_head, t->tx_sent);
        s->len = n < TUN_DATA ? (unsigned)n : TUN_DATA;
        s->rto = t->rto;
        t->tx_sent += s->len;
        t->tx_next = seq_add(seq, 1);
        send_data(t, seq, s, now);
    }

    if (t->state == TUN_OPEN && t->finishing && !t->tx_used && !t->fin_sent) {
        t->fin_sent = 1;
        t->fin_at = t->fin_sent_at = now;
        t->fin_rto = t->rto;
        emit(t, W_FIN, t->tx_next, NULL, now);
    }
}

static void update_rtt(Tunnel *t, uint64_t ms)
{
    uint32_t sample, diff, margin, rto;

    if (ms > 20000)
        ms = 20000;
    sample = ms ? (uint32_t)ms * 1000 : 1000;
    if (!t->srtt_us) {
        t->srtt_us = sample;
        t->rttvar_us = sample / 2;
    } else {
        diff = t->srtt_us > sample ? t->srtt_us - sample : sample - t->srtt_us;
        t->rttvar_us = (3 * t->rttvar_us + diff) / 4;
        t->srtt_us = (7 * t->srtt_us + sample) / 8;
    }
    margin = 4 * t->rttvar_us;
    if (margin < 20000)
        margin = 20000;
    rto = (t->srtt_us + margin + 999) / 1000;
    t->rto = rto < 100 ? 100 : rto > 2000 ? 2000 : (unsigned)rto;
}

static void acknowledge(Tunnel *t, const Header *h, uint64_t now)
{
    unsigned advance = (unsigned)seq_dist(h->ack, t->tx_base);
    unsigned outstanding = flight(t);
    unsigned later = 0;
    uint64_t sample_at = 0;
    int have_sample = 0;
    uint32_t edge;

    if (advance > outstanding)
        return;

    edge = seq_add(h->ack, h->window);
    if (seq_dist(edge, t->peer_edge) < SEQ_HALF)
        t->peer_edge = edge;

    for (unsigned i = 0; i < outstanding; ++i) {
        uint32_t seq = seq_add(t->tx_base, i);
        TunSendSlot *s = &t->tx_slot[slot_index(seq)];
        int cumulative = i < advance;

        if (!cumulative && !(h->bits & (UINT32_C(1) << (i - advance))))
            continue;
        if (!s->sacked && !s->retransmitted) {
            sample_at = s->sent_at;
            have_sample = 1;
        }
        s->sacked = 1;
        if (cumulative) {
            t->tx_head = ring_add(t->tx_head, s->len);
            t->tx_used -= s->len;
            t->tx_sent -= s->len;
        }
    }
    t->tx_base = h->ack;
    if (have_sample)
        update_rtt(t, now - sample_at);

    /* Count distinct SACKed successors, even when their ACKs were reordered. */
    for (unsigned i = flight(t); i != 0; --i) {
        uint32_t seq = seq_add(t->tx_base, i - 1);
        TunSendSlot *s = &t->tx_slot[slot_index(seq)];

        if (s->sacked) {
            ++later;
        } else if (later >= 3 && !s->fast) {
            s->fast = s->retransmitted = 1;
            send_data(t, seq, s, now);
        }
    }
}

static void receive_data(Tunnel *t, const Header *h, const uint8_t *data,
                         unsigned n, uint64_t now)
{
    uint32_t distance = seq_dist(h->seq, t->rx_next);
    TunRecvSlot *s;
    uint32_t bit;

    if (!t->ack_pending)
        t->ack_at = now;
    t->ack_pending = 1;
    if (distance != 0 || t->peer_fin)
        t->ack_now = 1;
    if (t->peer_fin || distance >= credit(t)) {
        t->ack_now = 1;
        return;
    }

    bit = UINT32_C(1) << distance;
    if (t->rx_bits & bit)
        return;

    s = &t->rx_slot[slot_index(h->seq)];
    s->len = n;
    memcpy(s->data, data, n);
    t->rx_bits |= bit;

    while (t->rx_bits & 1u) {
        s = &t->rx_slot[slot_index(t->rx_next)];
        ring_copy(t->rx_data, s->data, ring_add(t->rx_head, t->rx_used),
                  s->len, 1);
        t->rx_used += s->len;
        t->rx_next = seq_add(t->rx_next, 1);
        t->rx_bits >>= 1;
    }
}

static int network_done(const Tunnel *t)
{
    return t->peer_fin && t->fin_acked;
}

static void settle(Tunnel *t, uint64_t now)
{
    /* Stay routable while the peer could still be retrying its FIN. */
    if (network_done(t) && elapsed(now, t->peer_fin_at, 5000)) {
        t->linger_done = 1;
        if (!t->rx_used)
            t->state = TUN_CLOSED;
    }
}

static int expired(Tunnel *t, uint64_t now)
{
    if (t->state == TUN_CLOSED)
        return 1;
    if ((t->state == TUN_OPENING && elapsed(now, t->open_at, 8000)) ||
        (t->fin_sent && !t->fin_acked && elapsed(now, t->fin_at, 5000)) ||
        (!network_done(t) && elapsed(now, t->last_rx, 20000))) {
        t->state = TUN_CLOSED;
        return 1;
    }
    return 0;
}

void tun_input(Tunnel *t, const uint8_t *d, size_t n, uint64_t now)
{
    Header h;

    if (!decode(d, n, &h) || h.id != t->id || expired(t, now))
        return;

    if (h.type == W_OPEN) {
        if (!t->initiator && h.bits == t->port) {
            t->last_rx = now;
            emit(t, W_OPEN_ACK, 0, NULL, now);
        }
        return;
    }
    if (h.type == W_OPEN_ACK && !t->initiator)
        return;

    t->last_rx = now;
    if (h.type == W_ABORT) {
        t->state = TUN_CLOSED;
        return;
    }
    if (h.type == W_OPEN_ACK && t->state == TUN_OPENING)
        t->state = TUN_OPEN;

    acknowledge(t, &h, now);
    switch (h.type) {
    case W_DATA:
        receive_data(t, &h, d + TUN_HEAD, (unsigned)(n - TUN_HEAD), now);
        break;
    case W_PROBE:
        emit(t, W_ACK, 0, NULL, now);
        break;
    case W_FIN:
        if (h.seq == t->rx_next && !t->rx_bits) {
            if (!t->peer_fin) {
                t->peer_fin = 1;
                t->peer_fin_at = now;
                t->finishing = 1;
            }
            emit(t, W_FIN_ACK, h.seq, NULL, now);
        }
        break;
    case W_FIN_ACK:
        if (t->fin_sent && h.seq == t->tx_next)
            t->fin_acked = 1;
        break;
    default:
        break;
    }
    pump(t, now);
    if (t->ack_now)
        emit(t, W_ACK, 0, NULL, now);
    settle(t, now);
}

size_t tun_room(const Tunnel *t)
{
    if (t->state == TUN_CLOSED || t->finishing)
        return 0;
    return TUN_BUFFER - t->tx_used;
}

size_t tun_write(Tunnel *t, const void *data, size_t n, uint64_t now)
{
    size_t room = tun_room(t);

    if (n > room)
        n = room;
    if (n) {
        ring_copy(t->tx_data, data, ring_add(t->tx_head, t->tx_used), n, 1);
        t->tx_used += n;
        pump(t, now);
    }
    return n;
}

size_t tun_read(Tunnel *t, void *to, size_t n)
{
    unsigned before;

    if (t->state == TUN_CLOSED)
        return 0;
    if (n > t->rx_used)
        n = t->rx_used;
    if (!n)
        return 0;

    before = credit(t);
    ring_copy(to, t->rx_data, t->rx_head, n, 0);
    t->rx_head = ring_add(t->rx_head, n);
    t->rx_used -= n;
    if (!t->peer_fin && credit(t) > before)
        t->ack_pending = t->ack_now = 1;
    if (t->linger_done && !t->rx_used)
        t->state = TUN_CLOSED;
    return n;
}

void tun_finish(Tunnel *t, uint64_t now)
{
    if (!expired(t, now)) {
        t->finishing = 1;
        pump(t, now);
    }
}

void tun_abort(Tunnel *t)
{
    if (t->state != TUN_CLOSED) {
        t->state = TUN_CLOSED;
        emit(t, W_ABORT, 0, NULL, t->last_tx);
    }
}

void tun_tick(Tunnel *t, uint64_t now)
{
    if (expired(t, now))
        return;
    settle(t, now);
    if (t->state == TUN_CLOSED)
        return;

    if (t->state == TUN_OPENING && elapsed(now, t->open_sent_at, t->open_rto)) {
        t->open_sent_at = now;
        t->open_rto = backoff(t->open_rto);
        emit(t, W_OPEN, 0, NULL, now);
    }

    for (unsigned i = 0; i < flight(t); ++i) {
        uint32_t seq = seq_add(t->tx_base, i);
        TunSendSlot *s = &t->tx_slot[slot_index(seq)];

        if (!s->sacked && elapsed(now, s->sent_at, s->rto)) {
            s->retransmitted = 1;
            s->rto = backoff(s->rto);
            send_data(t, seq, s, now);
        }
    }
    pump(t, now);
    if (t->fin_sent && !t->fin_acked && elapsed(now, t->fin_sent_at, t->fin_rto)) {
        t->fin_sent_at = now;
        t->fin_rto = backoff(t->fin_rto);
        emit(t, W_FIN, t->tx_next, NULL, now);
    }

    if (!network_done(t) &&
        ((t->tx_sent < t->tx_used && t->peer_edge == t->tx_next &&
          elapsed(now, t->last_probe, t->rto)) ||
         (elapsed(now, t->last_tx, 5000) && elapsed(now, t->last_rx, 5000)))) {
        t->last_probe = now;
        emit(t, W_PROBE, 0, NULL, now);
    }
    if (t->ack_pending && (t->ack_now || elapsed(now, t->ack_at, 20)))
        emit(t, W_ACK, 0, NULL, now);
}

int tun_state(const Tunnel *t)
{
    return t->state;
}
