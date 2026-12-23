#ifndef ROUTE_TUNNEL_H
#define ROUTE_TUNNEL_H

#include <stddef.h>
#include <stdint.h>

#define TUN_HEAD 24
#define TUN_DATA 1000
#define TUN_MAX (TUN_HEAD + TUN_DATA)
#define TUN_WINDOW 32
#define TUN_BUFFER 262144

enum { TUN_OPENING = 1, TUN_OPEN, TUN_CLOSED };

typedef struct Tunnel Tunnel;
typedef void (*TunOut)(void *user, const uint8_t *datagram, size_t n);

typedef struct {
    uint64_t sent_at;
    size_t offset;
    unsigned len, rto;
    uint8_t sacked, retransmitted, fast;
} TunSendSlot;

typedef struct {
    unsigned len;
    uint8_t data[TUN_DATA];
} TunRecvSlot;

struct Tunnel {
    TunOut out;
    void *user;
    uint64_t id;
    uint16_t port;
    uint8_t state, initiator, finishing;

    /* Sequence fields are modulo 2^24. Tests can rebase an idle pair. */
    uint32_t tx_base, tx_next, peer_edge, rx_next, rx_bits;
    size_t tx_head, tx_used, tx_sent, rx_head, rx_used;
    TunSendSlot tx_slot[TUN_WINDOW];
    TunRecvSlot rx_slot[TUN_WINDOW];
    uint8_t tx_data[TUN_BUFFER], rx_data[TUN_BUFFER];

    uint64_t last_tx, last_rx, last_probe, ack_at;
    uint64_t open_at, open_sent_at, fin_at, fin_sent_at, peer_fin_at;
    unsigned rto, open_rto, fin_rto;
    uint32_t srtt_us, rttvar_us;
    uint8_t ack_pending, ack_now;
    uint8_t fin_sent, fin_acked, peer_fin, linger_done;
};

/* Use monotonic milliseconds. The output buffer is valid during the callback.
 * Copy it before returning if needed. Callbacks must not reenter the tunnel. */
void tun_open(Tunnel *t, uint64_t id, uint16_t port, uint64_t now_ms,
              TunOut out, void *user);
void tun_accept(Tunnel *t, uint64_t id, uint16_t port, uint64_t now_ms,
                TunOut out, void *user);
int tun_peek(const uint8_t *d, size_t n, uint64_t *id, int *kind, uint16_t *port);
void tun_input(Tunnel *t, const uint8_t *d, size_t n, uint64_t now_ms);
size_t tun_room(const Tunnel *t);
size_t tun_write(Tunnel *t, const void *data, size_t n, uint64_t now_ms);
size_t tun_read(Tunnel *t, void *to, size_t n);
void tun_finish(Tunnel *t, uint64_t now_ms);
void tun_abort(Tunnel *t);
void tun_tick(Tunnel *t, uint64_t now_ms);
int tun_state(const Tunnel *t);

#endif
