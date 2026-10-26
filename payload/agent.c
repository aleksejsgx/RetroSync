/* RetroSync agent (MIT licence, see LICENSE in the repository).
 *
 * Resident helper for the user's own PS5, meant to be loaded by Payload Manager
 * autoload (local/retrosync-agent). It listens on TCP AGENT_PORT (default 9310)
 * for a small fixed command set from RetroSync on the LAN:
 *
 *   client -> "RETROSYNC-AGENT 1\n"
 *   server -> "OK retrosync-agent 1 <uptime_sec>\n"
 *   then one-line commands:
 *     PING                         -> PONG <uptime>
 *     STATUS                       -> STATUS ok version=1 uptime=N keepawake=N
 *     KEEPAWAKE <seconds>          -> OK keepawake <capped>   (0 clears; hard cap 1800)
 *     STOP                         -> OK stopped              (clears keep-awake)
 *     REST                         -> OK rest                 then clean EnterStandby
 *     QUIT                         -> closes this connection
 *
 * Keep-awake is server-side: after KEEPAWAKE the client may disconnect; the agent
 * keeps calling SignalUserInput / ResetAutoPowerDownTimer / PowerTick every
 * TICK_SECONDS until the deadline, STOP, or the hard cap. No arbitrary code
 * execution — only the commands above. Single instance: if the port is busy, exit.
 * On listen/accept failures the listen socket is recreated (best-effort across a
 * soft suspend; a full rest ends the process and Payload Manager should reload it).
 *
 * REST path (v1.1): stop keep-awake, reply OK, close the client and the listening
 * socket, wait REST_SETTLE_MS, then call sceSystemStateMgrEnterStandby. Calling
 * EnterStandby while sockets/select are still active has been observed to crash
 * jailbroken consoles; one-shot rest.c and other helpers ACK/settle first.
 *
 * v1.2: the process never exits after REST. Once EnterStandby has been requested it
 * waits REOPEN_DELAY_S (the console is still in MAIN_ON_STANDBY for ~15 s) and then
 * re-creates the listener, retrying every 2 s until bind succeeds. The main loop also
 * detects a resume (wall clock jumped while we were frozen) and rebuilds the listener.
 *
 * Written from scratch for RetroSync. No start-up notification (keeps the UI quiet). */
#include <stdio.h>
#include <string.h>
#include <unistd.h>
#include <stdlib.h>
#include <signal.h>
#include <errno.h>
#include <dlfcn.h>
#include <time.h>
#include <fcntl.h>
#include <sys/socket.h>
#include <sys/select.h>
#include <netinet/in.h>

#ifndef AGENT_PORT
#define AGENT_PORT 9310
#endif
#ifndef TICK_SECONDS
#define TICK_SECONDS 15
#endif
#ifndef HARD_CAP_SECONDS
#define HARD_CAP_SECONDS (30 * 60)
#endif
/* Settle time after closing sockets before EnterStandby (ms). rest.c uses 3 s;
 * other helpers ACK then defer ~400 ms. Prefer the safer longer settle. */
#ifndef REST_SETTLE_MS
#define REST_SETTLE_MS 2500
#endif
#ifndef REOPEN_DELAY_S
#define REOPEN_DELAY_S 20
#endif
#ifndef RESUME_JUMP_S
#define RESUME_JUMP_S 20
#endif
#define PROTO_HELLO "RETROSYNC-AGENT 1"
#define VERSION_STR "1.2"

typedef int (*sys_fn)(void);
static const char *TICK_NAMES[3] = {
    "sceShellCoreUtilSignalUserInput",
    "sceShellCoreUtilResetAutoPowerDownTimer",
    "sceSystemServicePowerTick",
};
static sys_fn TICK_FNS[3];
static int (*enter_standby)(void);

int sceSystemServiceGetStatus(void *status);   /* pull in libSceSystemService */

static time_t started;
static time_t keep_until;   /* 0 = inactive */
static long ticks_done;
static volatile int pending_rest;  /* set by REST; main loop exits cleanly then stands by */

static void resolve(void)
{
    void *lib = dlopen("libSceSystemService.sprx", RTLD_NOW | RTLD_GLOBAL);
    for (int i = 0; i < 3; i++) {
        TICK_FNS[i] = lib ? (sys_fn)dlsym(lib, TICK_NAMES[i]) : NULL;
        if (!TICK_FNS[i]) TICK_FNS[i] = (sys_fn)dlsym(RTLD_DEFAULT, TICK_NAMES[i]);
    }
    enter_standby = lib ? (int (*)(void))dlsym(lib, "sceSystemStateMgrEnterStandby") : NULL;
    if (!enter_standby) enter_standby = (int (*)(void))dlsym(RTLD_DEFAULT, "sceSystemStateMgrEnterStandby");
}

static void do_tick(void)
{
    for (int i = 0; i < 3; i++) if (TICK_FNS[i]) TICK_FNS[i]();
    ticks_done++;
}

static void say(int fd, const char *s)
{
    if (fd < 0 || !s) return;
    size_t n = strlen(s);
    (void)send(fd, s, n, 0);
}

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
        return 0;
    }
}

static int open_listen(void)
{
    int ls = socket(AF_INET, SOCK_STREAM, 0);
    if (ls < 0) return -1;
    int one = 1;
    setsockopt(ls, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
    struct sockaddr_in a; memset(&a, 0, sizeof(a));
    a.sin_family = AF_INET;
    a.sin_port = htons(AGENT_PORT);
    a.sin_addr.s_addr = htonl(INADDR_ANY);
    if (bind(ls, (struct sockaddr *)&a, sizeof(a)) != 0 || listen(ls, 4) != 0) {
        close(ls);
        return -1;
    }
    return ls;
}

/* Returns 1 if the connection should end (QUIT or REST queued). */
static int handle_cmd(int fd, char *line)
{
    char out[256];
    time_t now = time(NULL);
    long up = (long)(now - started);
    if (strcmp(line, "PING") == 0) {
        snprintf(out, sizeof(out), "PONG %ld\n", up); say(fd, out); return 0;
    }
    if (strcmp(line, "STATUS") == 0) {
        long left = keep_until > now ? (long)(keep_until - now) : 0;
        snprintf(out, sizeof(out), "STATUS ok version=%s uptime=%ld keepawake=%ld ticks=%ld port=%d\n",
                 VERSION_STR, up, left, ticks_done, AGENT_PORT);
        say(fd, out); return 0;
    }
    if (strcmp(line, "STOP") == 0) {
        keep_until = 0;
        say(fd, "OK stopped\n"); return 0;
    }
    if (strncmp(line, "KEEPAWAKE", 9) == 0) {
        const char *p = line + 9;
        while (*p == ' ' || *p == '\t') p++;
        long sec = 0;
        if (*p) sec = strtol(p, NULL, 10);
        if (sec < 0) sec = 0;
        if (sec > HARD_CAP_SECONDS) sec = HARD_CAP_SECONDS;
        if (sec == 0) keep_until = 0;
        else {
            keep_until = now + sec;
            do_tick();   /* immediate first tick */
        }
        snprintf(out, sizeof(out), "OK keepawake %ld\n", sec);
        say(fd, out); return 0;
    }
    if (strcmp(line, "REST") == 0) {
        if (!enter_standby) { say(fd, "ERR rest unavailable\n"); return 0; }
        /* Stop keep-awake first so no PowerTick/SignalUserInput races suspend. */
        keep_until = 0;
        say(fd, "OK rest\n");
        /* Do NOT call EnterStandby here — sockets still open. Main loop will
         * close everything, settle, then request standby. */
        pending_rest = 1;
        return 1;
    }
    if (strcmp(line, "QUIT") == 0) { say(fd, "BYE\n"); return 1; }
    say(fd, "ERR unknown\n");
    return 0;
}

static int do_rest_clean(int *ls)
{
    if (ls && *ls >= 0) { close(*ls); *ls = -1; }
    keep_until = 0;
    /* Give the OK reply and TCP teardown time to leave the stack; avoid
     * EnterStandby while select()/accept() FDs are still live. */
    usleep((useconds_t)REST_SETTLE_MS * 1000u);
    if (!enter_standby) {
        printf("[retrosync-agent] rest unavailable\n");
        return -1;
    }
    /* Best-effort filesystem flush so jailbreak loggers (neo-enabler on /data)
     * are less likely to take getblk during suspend. sync is advisory. */
    sync();
    usleep(200 * 1000);
    printf("[retrosync-agent] entering standby\n");
    int rc = enter_standby();
    if (rc != 0)
        printf("[retrosync-agent] EnterStandby returned 0x%08X\n", (unsigned)rc);
    return rc;
}

/* Retry until the listener is back (never gives up: the agent must stay resident). */
static int reopen_listen_forever(void)
{
    int tries = 0;
    for (;;) {
        int ls = open_listen();
        if (ls >= 0) {
            printf("[retrosync-agent] listener back on %d after %d tries\n", AGENT_PORT, tries);
            return ls;
        }
        tries++;
        sleep(2);
    }
}

int main(void)
{
    volatile void *keep = (void *)sceSystemServiceGetStatus; (void)keep;
    signal(SIGPIPE, SIG_IGN);
    resolve();
    started = time(NULL);
    keep_until = 0;
    ticks_done = 0;
    pending_rest = 0;

    int ls = open_listen();
    if (ls < 0) {
        printf("[retrosync-agent] port %d busy, exiting\n", AGENT_PORT);
        return 2;
    }
    printf("[retrosync-agent] listening on %d\n", AGENT_PORT);

    time_t next_tick = started;
    time_t last_loop = started;
    int accept_fails = 0;

    for (;;) {
        if (pending_rest) {
            int rrc = do_rest_clean(&ls);
            pending_rest = 0;
            if (rrc == 0) sleep(REOPEN_DELAY_S);   /* rest accepted: frozen here during suspend, continues on resume */
            ls = reopen_listen_forever();
            last_loop = time(NULL);
            accept_fails = 0;
            continue;
        }

        time_t now = time(NULL);
        if (now - last_loop > RESUME_JUMP_S) {
            /* we were frozen (rest/resume): the old listen socket may be dead */
            printf("[retrosync-agent] resume detected (+%lds), rebuilding listener\n", (long)(now - last_loop));
            if (ls >= 0) close(ls);
            sleep(1);
            ls = reopen_listen_forever();
            accept_fails = 0;
        }
        last_loop = now;
        if (keep_until > 0) {
            if (now >= keep_until) {
                keep_until = 0;
                printf("[retrosync-agent] keep-awake expired\n");
            } else if (now >= next_tick) {
                do_tick();
                next_tick = now + TICK_SECONDS;
            }
        } else {
            next_tick = now + TICK_SECONDS;
        }

        fd_set rs; FD_ZERO(&rs); FD_SET(ls, &rs);
        struct timeval tv = { 1, 0 };
        int s = select(ls + 1, &rs, NULL, NULL, &tv);
        if (s < 0) {
            if (errno == EINTR) continue;
            printf("[retrosync-agent] select failed (%d), rebinding\n", errno);
            close(ls);
            sleep(1);
            ls = reopen_listen_forever();
            accept_fails = 0;
            continue;
        }
        if (s == 0 || !FD_ISSET(ls, &rs)) continue;

        int c = accept(ls, NULL, NULL);
        if (c < 0) {
            accept_fails++;
            if (accept_fails >= 5) {
                printf("[retrosync-agent] accept failing, recreating listen socket\n");
                close(ls);
                sleep(1);
                ls = reopen_listen_forever();
                accept_fails = 0;
            }
            continue;
        }
        accept_fails = 0;

        /* short hello window */
        char line[128]; size_t len = 0; int got = 0;
        time_t until = time(NULL) + 5;
        while (!got && time(NULL) < until) {
            fd_set r2; FD_ZERO(&r2); FD_SET(c, &r2);
            struct timeval t2 = { 1, 0 };
            if (select(c + 1, &r2, NULL, NULL, &t2) <= 0) continue;
            int k = read_line(c, line, sizeof(line), &len);
            if (k < 0) break;
            if (k > 0) got = 1;
        }
        if (!got || strcmp(line, PROTO_HELLO) != 0) {
            say(c, "ERR hello\n");
            close(c);
            continue;
        }
        {
            char hi[80];
            snprintf(hi, sizeof(hi), "OK retrosync-agent %s %ld\n", VERSION_STR, (long)(time(NULL) - started));
            say(c, hi);
        }

        /* serve commands on this connection until QUIT / REST / close / idle */
        len = 0;
        time_t idle_deadline = time(NULL) + 120;
        for (;;) {
            if (pending_rest) break;
            now = time(NULL);
            if (keep_until > 0 && now >= keep_until) keep_until = 0;
            if (keep_until > 0 && now >= next_tick) { do_tick(); next_tick = now + TICK_SECONDS; }
            if (now >= idle_deadline) break;

            fd_set r2; FD_ZERO(&r2); FD_SET(c, &r2);
            struct timeval t2 = { 1, 0 };
            int ss = select(c + 1, &r2, NULL, NULL, &t2);
            if (ss < 0) break;
            if (ss == 0) continue;
            int k = read_line(c, line, sizeof(line), &len);
            if (k < 0) break;
            if (k == 0) continue;
            len = 0;
            idle_deadline = time(NULL) + 120;
            if (handle_cmd(c, line)) break;
        }
        close(c);
        last_loop = time(NULL);   /* a long client session is not a resume */
    }
}
