/* SPDX-License-Identifier: GPL-3.0-or-later
 * Compile with tunnel.c and the route/nex C sources. No game, network traffic or account file. */
#include "../route/lobby.c"
#include <assert.h>

static int passed, malformed;
static int WSAAPI passthrough(SOCKET s, const struct sockaddr *to, int len) {
    (void)s; (void)to; (void)len;
    ++passed;
    return 42;
}
static void sample_id(Ctx *c) {
    *(u64 *)(uintptr_t)c->x[0] = 123;
    c->x[0] = 0;
}
static void sample_token(Ctx *c) {
    char *text = (char *)(uintptr_t)c->x[1];
    * (u64 *)(uintptr_t)c->x[0] = snprintf(text, (size_t)c->x[2], "ssbu-port.%u.%016llx.test", malformed ? 2 : 1, 123ull);
    c->x[0] = 0;
}
int main(void) {
    WSADATA w;
    assert(!WSAStartup(MAKEWORD(2,2), &w));
    char endpoint[64];
    struct in_addr loop = {0};
    loop.s_addr = htonl(INADDR_LOOPBACK);
    assert(inet_ntop(AF_INET, &loop, endpoint, sizeof endpoint));
    strcat(endpoint, ":39520");
    assert(!relay_endpoint("bad:2", &relay_target) && !relay_endpoint(NULL, &relay_target));
    assert(relay_endpoint(endpoint, &relay_target));
    SOCKET tcp = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP), udp = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    connect_real = passthrough;
    struct sockaddr_in to = relay_target;
    struct sockaddr *at = (struct sockaddr *)&to;
    assert(connect_ours(udp, at, sizeof to) == 42);
    ++to.sin_port;
    assert(connect_ours(tcp, at, sizeof to) == 42);
    to = relay_target;
    ++to.sin_addr.s_addr;
    assert(connect_ours(tcp, at, sizeof to) == 42);
    to.sin_family = AF_INET6;
    assert(connect_ours(tcp, at, sizeof to) == 42);
    to = relay_target;
    for (int i = 0; i < 7; ++i) {
        installed = i & 1;
        id_orig = i & 2 ? sample_id : NULL;
        token_orig = i & 4 ? sample_token : NULL;
        assert(connect_ours(tcp, at, sizeof to) == SOCKET_ERROR && WSAGetLastError() == WSAEACCES);
    }
    assert(passed == 4);
    installed = 1;
    char buf[160] = {0};
    u64 id = 0, size = 0;
    Ctx c = {0};
    c.x[0] = (uintptr_t)&id;
    account_id(&c, NULL);
    assert(!c.x[0] && id && id != 123);
    for (malformed = 0; malformed < 2; ++malformed) {
        c.x[0] = (uintptr_t)&size; c.x[1] = (uintptr_t)buf; c.x[2] = sizeof buf;
        account_token(&c, NULL);
        if (!malformed) assert(!c.x[0] && size == strlen(buf) && _strtoui64(buf+12,NULL,16) == id);
        else assert(c.x[0] && !size && !memcmp(buf, (char[160]){0}, sizeof buf));
    }
    closesocket(tcp); closesocket(udp); WSACleanup();
    puts("PASS relay isolation, incomplete initialization, ID/token agreement, rejection cleanup");
    return 0;
}
