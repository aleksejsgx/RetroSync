/* Host stubs for payload/agent.c */
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
int sceSystemServiceGetStatus(void *p) { (void)p; return 0; }
static int stub_signal(void) { fprintf(stderr, "STUB: SignalUserInput\n"); return 0; }
static int stub_reset(void) { fprintf(stderr, "STUB: ResetAutoPowerDownTimer\n"); return 0; }
static int stub_tick(void) { fprintf(stderr, "STUB: PowerTick\n"); return 0; }
static int stub_standby(void) { fprintf(stderr, "STUB: EnterStandby\n"); return getenv("STUB_FAIL") ? 0x80100001 : 0; }
void *dlopen(const char *f, int m) { (void)f; (void)m; return (void *)1; }
void *dlsym(void *h, const char *n)
{
    (void)h;
    if (!strcmp(n, "sceShellCoreUtilSignalUserInput")) return (void *)stub_signal;
    if (!strcmp(n, "sceShellCoreUtilResetAutoPowerDownTimer")) return (void *)stub_reset;
    if (!strcmp(n, "sceSystemServicePowerTick")) return (void *)stub_tick;
    if (!strcmp(n, "sceSystemStateMgrEnterStandby")) return (void *)stub_standby;
    return NULL;
}
