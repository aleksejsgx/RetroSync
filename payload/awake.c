/* RetroSync keep-awake helper (MIT licence, see LICENSE in the repository).
 *
 * Small homebrew payload for the user's own PS5, sent by RetroSync to the ELF loader on 9021 at the
 * start of a sync or backup. While it runs it tells the system every TICK_SECONDS that the console is
 * in use, so the automatic rest timer does not put it to sleep in the middle of a transfer:
 *     sceShellCoreUtilSignalUserInput, sceShellCoreUtilResetAutoPowerDownTimer, sceSystemServicePowerTick
 * Each function is looked up at run time (dlsym) and simply skipped when the firmware does not have it.
 *
 * Lifetime (it never stays resident):
 *   - RetroSync connects to TCP 9304 within ACCEPT_SECONDS and sends "RETROSYNC-AWAKE 1\n";
 *     the helper answers one JSON line and keeps ticking while that connection stays open;
 *   - it exits when RetroSync sends "STOP\n" (answer "BYE\n") or closes the connection,
 *     when nobody connects within ACCEPT_SECONDS, or after HARD_TIMEOUT_SECONDS in any case (15 min).
 *   "PING\n" is answered with "PONG <ticks>\n".
 * Nothing is written anywhere; there is no rest, reboot or power-off code in this helper.
 *
 * Written from scratch for RetroSync. The Sony function names are public facts (exported by
 * libSceSystemService); no code was taken from other projects. */
#include <stdio.h>
#include <string.h>
#include <unistd.h>
#include <stdlib.h>
#include <signal.h>
#include <dlfcn.h>
#include <time.h>
#include <errno.h>
#include <sys/socket.h>
#include <sys/select.h>
#include <netinet/in.h>

#define AWAKE_PORT 9304
#ifndef TICK_SECONDS
#define TICK_SECONDS 15
#endif
#ifndef ACCEPT_SECONDS
#define ACCEPT_SECONDS 60
#endif
#ifndef HARD_TIMEOUT_SECONDS
#define HARD_TIMEOUT_SECONDS (15 * 60)
#endif
#define MAX_BAD_HELLO 5
#define HELLO "RETROSYNC-AWAKE 1"

typedef struct { char pad[45]; char message[3075]; } notify_request_t;
int sceKernelSendNotificationRequest(int dev, notify_request_t *req, size_t size, int blocking);
int sceSystemServiceGetStatus(void *status);   /* referenced only so libSceSystemService is linked */

typedef int (*sys_fn)(void);
static const char *NAMES[3] = {
    "sceShellCoreUtilSignalUserInput",
    "sceShellCoreUtilResetAutoPowerDownTimer",
    "sceSystemServicePowerTick",
};
static sys_fn FNS[3];
static int LAST_RC[3];
static long TICKS;

static void notify(const char *msg)
{
    notify_request_t req;
    memset(&req, 0, sizeof(req));
    snprintf(req.message, sizeof(req.message), "%s", msg);
    sceKernelSendNotificationRequest(0, &req, sizeof(req), 0);
    printf("[retrosync-awake] %s\n", msg);
}

static void resolve(void)
{
    void *lib = dlopen("libSceSystemService.sprx", RTLD_NOW | RTLD_GLOBAL);
    for (int i = 0; i < 3; i++) {
        FNS[i] = lib ? (sys_fn)dlsym(lib, NAMES[i]) : NULL;
        if (!FNS[i]) FNS[i] = (sys_fn)dlsym(RTLD_DEFAULT, NAMES[i]);
        LAST_RC[i] = 0;
    }
}

static void tick(void)
{
    for (int i = 0; i < 3; i++) if (FNS[i]) LAST_RC[i] = FNS[i]();
    TICKS++;
    if (TICKS == 1 || TICKS % 20 == 0)
        printf("[retrosync-awake] tick %ld rc %08X %08X %08X\n", TICKS, (unsigned)LAST_RC[0], (unsigned)LAST_RC[1], (unsigned)LAST_RC[2]);
}

static void say(int fd, const char *s) { if (fd >= 0) send(fd, s, strlen(s), 0); }

static void reply_hello(int fd)
{
    char buf[512];
    int n = snprintf(buf, sizeof(buf), "{\"ok\":true,\"helper\":\"retrosync-awake\",\"version\":1,\"tick\":%d,\"timeout\":%d,\"calls\":[", TICK_SECONDS, HARD_TIMEOUT_SECONDS);
    int first = 1;
    for (int i = 0; i < 3 && n < (int)sizeof(buf) - 80; i++) {
        if (!FNS[i]) continue;
        n += snprintf(buf + n, sizeof(buf) - n, "%s\"%s\"", first ? "" : ",", NAMES[i]);
        first = 0;
    }
    n += snprintf(buf + n, sizeof(buf) - n, "],\"rc\":[%d,%d,%d]}\n", LAST_RC[0], LAST_RC[1], LAST_RC[2]);
    say(fd, buf);
}

/* Reads what is available on fd into line[]; returns -1 when the peer closed, 1 when a full line is in line[], 0 otherwise. */
static int read_line(int fd, char *line, size_t cap, size_t *len)
{
    char c;
    for (;;) {
        ssize_t r = recv(fd, &c, 1, 0);
        if (r == 0) return -1;
        if (r < 0) return (errno == EAGAIN || errno == EWOULDBLOCK || errno == EINTR) ? 0 : -1;
        if (c == '\r') continue;
        if (c == '\n') { line[*len < cap ? *len : cap - 1] = 0; return 1; }
        if (*len + 1 < cap) line[(*len)++] = c;
        /* one byte per select round is enough for these tiny commands */
        return 0;
    }
}

int main(void)
{
    volatile void *keep = (void *)sceSystemServiceGetStatus; (void)keep;
    signal(SIGPIPE, SIG_IGN);
    resolve();
    if (!FNS[0] && !FNS[1] && !FNS[2]) { notify("RetroSync: keep-awake unavailable on this firmware"); return 3; }

    int ls = socket(AF_INET, SOCK_STREAM, 0);
    int one = 1;
    if (ls >= 0) setsockopt(ls, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
    struct sockaddr_in a; memset(&a, 0, sizeof(a));
    a.sin_family = AF_INET; a.sin_port = htons(AWAKE_PORT); a.sin_addr.s_addr = htonl(INADDR_ANY);
    if (ls < 0 || bind(ls, (struct sockaddr *)&a, sizeof(a)) != 0 || listen(ls, 2) != 0) {
        /* most likely an earlier helper still owns the port: it keeps the console awake already */
        printf("[retrosync-awake] port %d busy, exiting\n", AWAKE_PORT);
        return 2;
    }
    notify("RetroSync: keeping the PS5 awake during the sync");

    time_t start = time(NULL), next_tick = start;
    int client = -1, bad = 0, rc = 1;
    char line[64]; size_t len = 0;
    for (;;) {
        time_t now = time(NULL);
        if (now - start >= HARD_TIMEOUT_SECONDS) { say(client, "TIMEOUT\n"); printf("[retrosync-awake] time limit reached\n"); rc = 0; break; }
        if (client < 0 && now - start >= ACCEPT_SECONDS) { printf("[retrosync-awake] nobody connected, exiting\n"); rc = 1; break; }
        if (now >= next_tick) { tick(); next_tick = now + TICK_SECONDS; }

        fd_set rs; FD_ZERO(&rs);
        int fd = client >= 0 ? client : ls;
        FD_SET(fd, &rs);
        struct timeval tv = { 1, 0 };
        int s = select(fd + 1, &rs, NULL, NULL, &tv);
        if (s <= 0) continue;
        if (client < 0) {
            int c = accept(ls, NULL, NULL);
            if (c < 0) continue;
            /* first line must be the hello, within a few seconds */
            char hello[64]; size_t hl = 0; int got = 0;
            time_t until = time(NULL) + 5;
            while (!got && time(NULL) < until) {
                fd_set r2; FD_ZERO(&r2); FD_SET(c, &r2);
                struct timeval t2 = { 1, 0 };
                if (select(c + 1, &r2, NULL, NULL, &t2) <= 0) continue;
                int k = read_line(c, hello, sizeof(hello), &hl);
                if (k < 0) break;
                if (k > 0) got = 1;
            }
            if (got && strcmp(hello, HELLO) == 0) {
                client = c; len = 0;
                reply_hello(client);
                printf("[retrosync-awake] RetroSync connected\n");
            } else {
                say(c, "{\"ok\":false,\"error\":\"hello\"}\n");
                close(c);
                if (++bad >= MAX_BAD_HELLO) { rc = 1; break; }
            }
            continue;
        }
        int k = read_line(client, line, sizeof(line), &len);
        if (k < 0) { printf("[retrosync-awake] RetroSync disconnected\n"); rc = 0; break; }
        if (k > 0) {
            len = 0;
            if (strcmp(line, "STOP") == 0) { say(client, "BYE\n"); rc = 0; break; }
            if (strcmp(line, "PING") == 0) { char p[48]; snprintf(p, sizeof(p), "PONG %ld\n", TICKS); say(client, p); }
        }
    }
    if (client >= 0) close(client);
    close(ls);
    return rc;
}
