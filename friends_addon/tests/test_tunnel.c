#include "../route/tunnel.h"

#include <stdio.h>
#include <string.h>

enum {
    STEP = 10, BUCKETS = 32, PER_BUCKET = 256, BULK = 300 * 1024,
    OPEN = 1, DATA = 3, ACK = 4, PROBE = 5, FIN = 6, FIN_ACK = 7, ABORT = 8
};

static const uint64_t session_id = UINT64_C(0x8cd294f0b1a6335e);
static const uint16_t service_port = 4242;

typedef struct {
    size_t n;
    unsigned from;
    uint8_t d[TUN_MAX];
} Packet;

typedef struct {
    unsigned count;
    Packet packet[PER_BUCKET];
} Bucket;

typedef struct {
    Tunnel t[2];
    Bucket queue[BUCKETS];
    Packet last[2];
    uint64_t now;
    uint32_t rng;
    unsigned loss, max_delay, accepted, error, silent;
    unsigned drop_open, dropped_open, early_data;
    unsigned drop_ack, dropped_ack, drop_fin_ack[2], dropped_fin_ack;
    unsigned probes, fins[2], aborts;
} Sim;

static Sim sim;
static Tunnel saved[2], attacked[2];
static uint8_t source[2][BULK];
static unsigned side[2] = {0, 1};

static uint32_t random32(uint32_t *state)
{
    uint32_t x = *state;

    x ^= x << 13;
    x ^= x >> 17;
    x ^= x << 5;
    *state = x;
    return x;
}

static void random_bytes(uint32_t *rng, uint8_t *data, size_t n)
{
    while (n >= sizeof(uint32_t)) {
        uint32_t v = random32(rng);

        memcpy(data, &v, sizeof v);
        data += sizeof v;
        n -= sizeof v;
    }
    if (n) {
        uint32_t v = random32(rng);

        memcpy(data, &v, n);
    }
}

static void enqueue(const Packet *p)
{
    unsigned delay = 1 + random32(&sim.rng) % sim.max_delay;
    Bucket *b = &sim.queue[(sim.now / STEP + delay) % BUCKETS];

    if (b->count == PER_BUCKET) {
        sim.error = 1;
        return;
    }
    b->packet[b->count++] = *p;
}

static void link_out(void *user, const uint8_t *d, size_t n)
{
    unsigned from = *(const unsigned *)user;
    Packet *p = &sim.last[from];
    unsigned type = d[12];

    p->from = from;
    p->n = n;
    memcpy(p->d, d, n);

    if (type == OPEN && sim.drop_open) {
        --sim.drop_open;
        ++sim.dropped_open;
        return;
    }
    if (type == ACK && from == 1 && sim.drop_ack) {
        --sim.drop_ack;
        ++sim.dropped_ack;
        return;
    }
    if (type == FIN_ACK && sim.drop_fin_ack[from]) {
        --sim.drop_fin_ack[from];
        ++sim.dropped_fin_ack;
        return;
    }
    if (type == PROBE)
        ++sim.probes;
    if (type == FIN)
        ++sim.fins[from];
    if (type == ABORT)
        ++sim.aborts;

    if (sim.silent || random32(&sim.rng) % 100 < sim.loss)
        return;

    enqueue(p);
    if (random32(&sim.rng) % 100 < 8)
        enqueue(p);
}

static void start(unsigned loss, unsigned max_delay, unsigned drop_open)
{
    memset(&sim, 0, sizeof sim);
    sim.rng = UINT32_C(0x151baa01) + loss + drop_open;
    sim.loss = loss;
    sim.max_delay = max_delay;
    sim.drop_open = drop_open;
    tun_open(&sim.t[0], session_id, service_port, sim.now, link_out, &side[0]);
}

static void step(void)
{
    Bucket *b;

    sim.now += STEP;
    b = &sim.queue[(sim.now / STEP) % BUCKETS];
    for (unsigned i = 0; i < b->count; ++i) {
        const Packet *p = &b->packet[i];
        unsigned to = p->from ^ 1u;

        if (to == 1 && !sim.accepted) {
            uint64_t id;
            int kind;
            uint16_t port;

            if (tun_peek(p->d, p->n, &id, &kind, &port) && kind == 1) {
                if (id != session_id || port != service_port)
                    sim.error = 1;
                sim.accepted = 1;
                tun_accept(&sim.t[1], id, port, sim.now, link_out, &side[1]);
            } else if (p->d[12] == DATA) {
                ++sim.early_data;
            }
        } else {
            tun_input(&sim.t[to], p->d, p->n, sim.now);
        }
    }
    b->count = 0;
    tun_tick(&sim.t[0], sim.now);
    if (sim.accepted)
        tun_tick(&sim.t[1], sim.now);
}

static int establish(void)
{
    while (!sim.error && sim.now < 8000 &&
           (!sim.accepted || tun_state(&sim.t[0]) == TUN_OPENING))
        step();
    return !sim.error && sim.accepted && tun_state(&sim.t[0]) == TUN_OPEN &&
           tun_state(&sim.t[1]) == TUN_OPEN;
}

static void read_check(unsigned to, size_t *have, size_t limit)
{
    uint8_t got[8192];
    size_t n;

    if (to == 1 && !sim.accepted)
        return;
    while ((n = tun_read(&sim.t[to], got, sizeof got)) != 0) {
        if (n > limit - *have || memcmp(got, source[to ^ 1u] + *have, n)) {
            sim.error = 1;
            return;
        }
        *have += n;
    }
}

static void write_more(unsigned from, size_t *sent, size_t limit, size_t quantum)
{
    size_t n = limit - *sent;

    if (n > quantum)
        n = quantum;
    *sent += tun_write(&sim.t[from], source[from] + *sent, n, sim.now);
}

static int transfer(size_t limit, size_t quantum)
{
    size_t sent[2] = {0, 0}, have[2] = {0, 0};
    uint64_t deadline = sim.now + 90000;

    while (!sim.error && sim.now < deadline) {
        write_more(0, &sent[0], limit, quantum);
        if (sim.accepted)
            write_more(1, &sent[1], limit, quantum);
        step();
        read_check(0, &have[0], limit);
        read_check(1, &have[1], limit);
        if (have[0] == limit && have[1] == limit)
            return !sim.error;
    }
    return 0;
}

static int bulk(unsigned loss)
{
    start(loss, 15, 0);
    return transfer(BULK, BULK);
}

static int stalled_reader(void)
{
    size_t sent = 0, have = 0, before;
    uint8_t got[4096];
    uint64_t deadline;

    start(0, 3, 0);
    while (!sim.error && sim.now < 3000) {
        write_more(0, &sent, BULK, BULK);
        step();
    }
    if (sim.error || !sim.accepted || sent != BULK || !sim.probes ||
        sim.t[0].peer_edge != sim.t[0].tx_next ||
        sim.t[1].rx_used <= TUN_BUFFER - TUN_DATA)
        return 0;

    sim.drop_ack = 1;
    have = tun_read(&sim.t[1], got, sizeof got);
    if (have != sizeof got || memcmp(got, source[0], have))
        return 0;

    before = sim.t[1].rx_used;
    deadline = sim.now + 3000;
    while (!sim.error && sim.now < deadline && sim.t[1].rx_used == before)
        step();
    if (sim.error || !sim.dropped_ack || sim.t[1].rx_used <= before)
        return 0;

    deadline = sim.now + 10000;
    while (!sim.error && sim.now < deadline && have != BULK) {
        step();
        read_check(1, &have, BULK);
    }
    return !sim.error && have == BULK;
}

static int finish(void)
{
    const size_t n = 200 * 1024;
    size_t sent[2] = {0, 0}, have[2] = {0, 0};
    uint64_t deadline;

    start(0, 8, 0);
    if (!establish())
        return 0;
    write_more(0, &sent[0], n, n);
    write_more(1, &sent[1], n, n);
    if (sent[0] != n || sent[1] != n)
        return 0;

    sim.drop_fin_ack[0] = sim.drop_fin_ack[1] = 1;
    tun_finish(&sim.t[0], sim.now);
    if (tun_room(&sim.t[0]) || tun_write(&sim.t[0], source[0], 1, sim.now))
        return 0;

    deadline = sim.now + 12000;
    while (!sim.error && sim.now < deadline &&
           (!sim.t[0].linger_done || !sim.t[1].linger_done))
        step();

    if (sim.error || !sim.t[0].linger_done || !sim.t[1].linger_done ||
        sim.dropped_fin_ack != 2 || sim.fins[0] < 2 || sim.fins[1] < 2 ||
        tun_state(&sim.t[0]) != TUN_OPEN || tun_state(&sim.t[1]) != TUN_OPEN ||
        tun_room(&sim.t[1]))
        return 0;

    read_check(0, &have[0], n);
    read_check(1, &have[1], n);
    return !sim.error && have[0] == n && have[1] == n &&
           tun_state(&sim.t[0]) == TUN_CLOSED && tun_state(&sim.t[1]) == TUN_CLOSED;
}

static int abort_peer(void)
{
    uint64_t deadline;
    Packet old_open;

    start(0, 5, 0);
    old_open = sim.last[0];
    if (!establish())
        return 0;

    tun_abort(&sim.t[0]);
    tun_abort(&sim.t[0]);
    deadline = sim.now + 300;
    while (!sim.error && sim.now < deadline && tun_state(&sim.t[1]) != TUN_CLOSED)
        step();

    tun_input(&sim.t[1], old_open.d, old_open.n, sim.now);
    return !sim.error && sim.aborts == 1 &&
           tun_state(&sim.t[0]) == TUN_CLOSED && tun_state(&sim.t[1]) == TUN_CLOSED;
}

static int silence(void)
{
    uint64_t deadline;

    start(0, 1, 0);
    if (!establish())
        return 0;
    sim.silent = 1;
    deadline = sim.now + 19000;
    while (!sim.error && sim.now < deadline)
        step();
    if (sim.error || !sim.probes || tun_state(&sim.t[0]) != TUN_OPEN ||
        tun_state(&sim.t[1]) != TUN_OPEN)
        return 0;

    deadline += 2000;
    while (!sim.error && sim.now < deadline)
        step();
    return !sim.error && tun_state(&sim.t[0]) == TUN_CLOSED &&
           tun_state(&sim.t[1]) == TUN_CLOSED;
}

static int opening_loss(void)
{
    size_t sent = 0, have = 0;
    const size_t n = 12 * 1024;

    start(0, 10, 4);
    write_more(0, &sent, n, n);
    if (sent != n || !establish())
        return 0;

    while (!sim.error && sim.now < 15000 && have < n) {
        step();
        read_check(1, &have, n);
    }
    return !sim.error && sim.dropped_open == 4 && sim.early_data > 0 && have == n;
}

static int opening_timeout(void)
{
    start(0, 1, 100);
    while (!sim.error && sim.now < 8000)
        step();
    return !sim.error && !sim.accepted && tun_state(&sim.t[0]) == TUN_CLOSED;
}

static int wrap(void)
{
    const uint32_t start_seq = UINT32_C(0xfffff9);

    start(20, 10, 0);
    if (!establish())
        return 0;
    for (unsigned i = 0; i < 2; ++i) {
        Tunnel *t = &sim.t[i];

        t->tx_base = t->tx_next = t->rx_next = start_seq;
        t->peer_edge = (start_seq + TUN_WINDOW) & UINT32_C(0xffffff);
    }
    return transfer(65 * 1024, BULK) &&
           sim.t[0].rx_next < 100 && sim.t[1].rx_next < 100;
}

static size_t fuzz_packet(uint8_t *d, uint32_t *rng, const Packet *seed,
                          unsigned i, int known_id)
{
    const size_t capacity = TUN_MAX + 17;
    size_t n;
    uint64_t id = known_id ? session_id : session_id ^ UINT64_C(0x100);

    if (i % 4 == 0 || !seed->n) {
        n = random32(rng) % (capacity + 1);
        random_bytes(rng, d, n);
    } else {
        n = seed->n;
        memcpy(d, seed->d, n);
        if (i % 11 == 0) {
            size_t short_n = random32(rng) % (n + 1);

            n = short_n;
        } else if (i % 7 == 0) {
            n = capacity;
            random_bytes(rng, d + seed->n, n - seed->n);
        } else {
            for (unsigned j = 0; j < 3; ++j) {
                size_t offset = 12 + random32(rng) % (n - 12);

                d[offset] ^= (uint8_t)random32(rng);
            }
        }
    }

    if (n >= 12) {
        for (unsigned j = 0; j < 8; ++j)
            d[4 + j] = (uint8_t)(id >> (56 - 8 * j));
    }
    return n;
}

static int fuzz_wrong_id(void)
{
    size_t sent[2] = {0, 0}, have[2] = {0, 0};
    uint32_t rng = UINT32_C(0x38ab5161);
    uint8_t d[TUN_MAX + 17];
    unsigned injected = 0;
    uint64_t deadline;

    start(5, 10, 0);
    if (!establish())
        return 0;

    deadline = sim.now + 60000;
    while (!sim.error && sim.now < deadline) {
        for (unsigned from = 0; from < 2; ++from)
            write_more(from, &sent[from], BULK, 512);

        for (unsigned batch = 0; batch < 500 && injected < 200000;
             ++batch, ++injected) {
            unsigned to = injected & 1u;
            size_t n = fuzz_packet(d, &rng, &sim.last[to ^ 1u], injected, 0);

            tun_input(&sim.t[to], d, n, sim.now);
        }

        step();
        read_check(0, &have[0], BULK);
        read_check(1, &have[1], BULK);
        if (injected == 200000 && have[0] == BULK && have[1] == BULK)
            return !sim.error && tun_state(&sim.t[0]) == TUN_OPEN &&
                   tun_state(&sim.t[1]) == TUN_OPEN;
    }
    return 0;
}

static void discard(void *user, const uint8_t *d, size_t n)
{
    unsigned *sent = user;

    if (tun_peek(d, n, NULL, NULL, NULL))
        ++*sent;
    else
        sim.error = 1;
}

static int fuzz_known_id(void)
{
    uint32_t rng = UINT32_C(0x74d1283e);
    uint8_t d[TUN_MAX + 17];
    unsigned emitted = 0;
    uint64_t now;

    start(0, 5, 0);
    if (!establish())
        return 0;

    now = sim.now;
    for (unsigned i = 0; i < 2; ++i) {
        if (tun_write(&sim.t[i], source[i], 48000, now) != 48000)
            return 0;
        saved[i] = sim.t[i];
        saved[i].out = discard;
        saved[i].user = &emitted;
    }

    for (unsigned i = 0; i < 200000; ++i) {
        unsigned to = i & 1u;
        const Packet *seed = &sim.last[to ^ 1u];
        size_t n = fuzz_packet(d, &rng, seed, i, 1);

        /* Exercise live protocol state even after a valid forged abort. */
        if (i < 2 || tun_state(&attacked[to]) == TUN_CLOSED || i % 64 < 2)
            attacked[to] = saved[to];
        tun_input(&attacked[to], d, n, now + i % 64);
    }

    return !sim.error && emitted != 0;
}

static unsigned check(const char *name, int passed)
{
    printf("%s %s\n", passed ? "PASS" : "FAIL", name);
    return !passed;
}

int main(void)
{
    uint32_t rng = UINT32_C(0x71ee4243);
    unsigned failed = 0;

    random_bytes(&rng, source[0], sizeof source[0]);
    random_bytes(&rng, source[1], sizeof source[1]);

    failed += check("300 KiB each way at 0% loss", bulk(0));
    failed += check("300 KiB each way at 5% loss", bulk(5));
    failed += check("300 KiB each way at 20% loss", bulk(20));
    failed += check("reader stalls for 3 s and window update is lost", stalled_reader());
    failed += check("finish drains both streams and retries lost close ACKs", finish());
    failed += check("abort closes the peer and a late opening is ignored", abort_peer());
    failed += check("keep-alive and 20 s silence timeout", silence());
    failed += check("four lost openings and early data recover", opening_loss());
    failed += check("opening gives up at 8 s", opening_timeout());
    failed += check("sequence numbers wrap under loss", wrap());
    failed += check("200000 wrong-ID datagrams leave a live stream intact", fuzz_wrong_id());
    failed += check("200000 matching-ID datagrams exercise live parsing", fuzz_known_id());

    return failed ? 1 : 0;
}
