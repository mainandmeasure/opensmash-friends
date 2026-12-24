/* The game's own friends list and Friends' Arenas (route\friends.c), without a game: the companion's text, and an answer of the
 * server cut down to the friends' arenas.   tests\test_route.cmd <OpenSmash> test_friends.c */
#include "../route/friends.c"
static int bad;
static void Check(int ok, const char *what) { printf("%s %s\n", ok ? "PASS" : "FAIL", what); bad += !ok; }
static unsigned char in[4096], to[4096]; static size_t n;
static void bytes(const void *p, size_t k) { memcpy(in + n, p, k); n += k; }
static void u32(uint32_t v) { bytes(&v, 4); }
static void session(uint32_t gathering, int based) {   /* (an empty base), the gathering, the session */
    if (based) { bytes("", 1); u32(0); }
    bytes("", 1); u32(12); u32(gathering); u32(7); u32(8); bytes("\3", 1); u32(5); bytes("abcde", 5);
}
int main(void) {
    static Known k[FRIENDS]; int kept;
    char text[] = "f 00000000000000aa 2 Al \xc3\x89\na 00000000000000aa 65536\nf 00000000000000bb 1 Bo\nf 00000000000000cc 9 No\nx\na 00000000000000dd 5\nf 00000000000000ee 0 A name that is far too long for the game to keep it\n";
    int c = read_text(text, 0, k);
    Check(c == 3 && k[0].id == 0xaa && k[0].status == 2 && k[0].arena == 65536 && !strcmp(k[0].name, "Al \xc3\x89") && k[1].id == 0xbb && !k[1].arena && strlen(k[2].name) == 32, "the companion's text");
    c = read_text(text, 1, k); Check(c == 3 && !k[0].status && !k[0].arena, "an old text: everybody is offline, no arena");
    Check(read_text((char[]){0}, 0, k) == 0, "an empty text: no friends");
    read_text(text, 0, k);
    u32(3); session(65535, 0); size_t from = n; session(65536, 1); size_t until = n; session(65537, 0);
    size_t got = cut_answer(in, n, k, 1, to, sizeof to, &kept); uint32_t whole; memcpy(&whole, to + 5, 4);
    Check(kept == 1 && to[0] == 1 && whole == 8 + until - from && got == 9 + whole && !memcmp(to + 17, in + from, until - from) && to[9] == 0xaa, "only the friend's arena is left, whole, with the friend's number");
    int broken = 0;
    for (size_t i = 0; i < n; i++) broken += cut_answer(in, i, k, 1, to, sizeof to, &kept) != 0;
    Check(!broken, "an answer that ends too early is not used");
    Check(!cut_answer(in, n, k, 1, to, 20, &kept), "no room: not used");
    n = 0; u32(0); Check(cut_answer(in, n, k, 1, to, sizeof to, &kept) == 4 && !kept, "no arena is open");
    Check(sizeof(List) == 65536 && offsetof(List, text) == 20, "OSL1 shared layout");
    printf(bad ? "%d FAILED\n" : "ALL PASS\n", bad); return bad;
}
