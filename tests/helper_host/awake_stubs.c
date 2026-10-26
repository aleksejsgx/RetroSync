/* Host (Linux) stubs of the Sony calls used by payload/awake.c, to test its protocol on the box. */
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
typedef struct { char pad[45]; char message[3075]; } notify_request_t;
int sceKernelSendNotificationRequest(int d, notify_request_t *r, size_t s, int b) { (void)d; (void)s; (void)b; fprintf(stderr, "NOTIFY: %s\n", r->message); return 0; }
int sceSystemServiceGetStatus(void *p) { (void)p; return 0; }
static int stub_signal(void) { fprintf(stderr, "STUB: SignalUserInput\n"); return 0; }
static int stub_reset(void) { fprintf(stderr, "STUB: ResetAutoPowerDownTimer\n"); return 0; }
static int stub_tick(void) { fprintf(stderr, "STUB: PowerTick\n"); return 0; }
void *dlopen(const char *f, int m) { (void)f; (void)m; return (void *)1; }
void *dlsym(void *h, const char *n)
{
    (void)h;
    if (getenv("STUB_NONE")) return NULL;
    const char *miss = getenv("STUB_MISSING");
    if (miss && strcmp(miss, n) == 0) return NULL;
    if (!strcmp(n, "sceShellCoreUtilSignalUserInput")) return (void *)stub_signal;
    if (!strcmp(n, "sceShellCoreUtilResetAutoPowerDownTimer")) return (void *)stub_reset;
    if (!strcmp(n, "sceSystemServicePowerTick")) return (void *)stub_tick;
    return NULL;
}
