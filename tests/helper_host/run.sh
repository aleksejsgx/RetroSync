#!/bin/bash
# Builds payload/pair.c for Linux against stubs and checks the real helper's network protocol.
set -e
cd "$(dirname "$0")"
cc -Wall -O1 -o /tmp/pair-host ../../payload/pair.c stubs.c
cc -Wall -O1 -DWAIT_SECONDS=3 -o /tmp/pair-host-t ../../payload/pair.c stubs.c
python3 - <<'PY'
import socket, subprocess, time, json, os, re
data = open('/tmp/pair-host','rb').read()
tok = os.urandom(16).hex().encode()
i = data.index(b'RSYNC-TOKEN-SLOT:'); assert data.count(b'RSYNC-TOKEN-SLOT:') == 1
open('/tmp/pair-host-p','wb').write(data[:i+17] + tok + data[i+17+32:]); os.chmod('/tmp/pair-host-p', 0o755)
ok = True
def check(n, c, info=''):
    global ok; print(('PASS  ' if c else 'FAIL  ') + n, info); ok &= bool(c)
def talk(line):
    for _ in range(50):
        try: s = socket.create_connection(('127.0.0.1', 9303), 1); break
        except OSError: time.sleep(0.1)
    s.sendall(line); r = s.makefile().readline(); s.close(); return r
p = subprocess.Popen(['/tmp/pair-host-p'], stderr=subprocess.PIPE, text=True)
r1 = talk(b'RETROSYNC-PAIR 1 ' + b'0'*32 + b'\n')
check('helper(C): wrong token refused', json.loads(r1) == {'ok': False, 'error': 'auth'}, r1.strip())
r2 = json.loads(talk(b'RETROSYNC-PAIR 1 ' + tok + b'\n'))
check('helper(C): account id base64 LE + PIN', r2.get('ok') is True and r2['account_id'] == 'FYHpffQQIhE=' and r2['pin'] == '02468135' and r2['user_slot'] == 3 and r2['rp_enabled'] == 1, r2)
rc = p.wait(5); err = p.stderr.read()
check('helper(C): exits after the reply (rc 0)', rc == 0, rc)
check('helper(C): notifications shown', 'pairing in progress' in err and 'data sent' in err, err.replace('\n', ' / '))
# unpatched ELF -> 6-digit code shown, accepted
p = subprocess.Popen(['/tmp/pair-host'], stderr=subprocess.PIPE, text=True)
time.sleep(0.3)
line = ''
while 'pairing code' not in line and 'codice' not in line: line = p.stderr.readline()
code = re.search(r'(\d{6})', line).group(1)
r3 = json.loads(talk(b'RETROSYNC-PAIR 1 ' + code.encode() + b'\n'))
check('helper(C): hand-loaded ELF uses on-screen code', r3.get('ok') is True and p.wait(5) == 0, code)
# no user -> error JSON
env = dict(os.environ, STUB_NOUSER='1')
p = subprocess.Popen(['/tmp/pair-host-p'], stderr=subprocess.DEVNULL, env=env)
r4 = json.loads(talk(b'RETROSYNC-PAIR 1 ' + tok + b'\n')); p.wait(5)
check('helper(C): no signed-in user -> error', r4 == {'ok': False, 'error': 'no signed-in user', 'rp_enabled': 1}, r4)
t0=time.time(); rc=subprocess.run(['/tmp/pair-host-t'],stderr=subprocess.PIPE,text=True,timeout=20)
check('helper(C): exits on timeout without client (rc 1)', rc.returncode == 1 and 'timed out' in rc.stderr and time.time()-t0 < 6, round(time.time()-t0,1))
print('HELPER OK' if ok else 'HELPER FAILED'); exit(0 if ok else 1)
PY
# rest-mode helper
cc -Wall -O1 -DDELAY_SECONDS=0 -o /tmp/rest-host ../../payload/rest.c rest_stubs.c
python3 - <<'PY2'
import subprocess, os, time
ok=True
def check(n,c,info=""):
    global ok; print(("PASS  " if c else "FAIL  ")+n, info); ok &= bool(c)
r=subprocess.run(["/tmp/rest-host"],stderr=subprocess.PIPE,text=True,timeout=5)
check("rest(C): EnterStandby called after notify", r.returncode==0 and ("rest mode" in r.stderr or "modalit" in r.stderr) and "EnterStandby" in r.stderr, r.stderr.replace("\n"," / "))
env=dict(os.environ, STUB_FAIL="1")
r=subprocess.run(["/tmp/rest-host"],stderr=subprocess.PIPE,text=True,timeout=5,env=env)
check("rest(C): standby failure reported", r.returncode==1 and "refused" in r.stderr, r.stderr.replace("\n"," / "))
print("REST OK" if ok else "REST FAILED"); raise SystemExit(0 if ok else 1)
PY2
# keep-awake helper (fast timings: tick 1 s, accept 3 s, hard limit 6 s)
cc -Wall -O1 -DTICK_SECONDS=1 -DACCEPT_SECONDS=3 -DHARD_TIMEOUT_SECONDS=6 -o /tmp/awake-host ../../payload/awake.c awake_stubs.c
python3 - <<'PY3'
import socket, subprocess, os, time, json
ok=True
def check(n,c,info=""):
    global ok; print(("PASS  " if c else "FAIL  ")+n, info); ok &= bool(c)
def conn():
    for _ in range(50):
        try:
            s = socket.create_connection(("127.0.0.1", 9304), 1); s.settimeout(10); return s
        except OSError: time.sleep(0.1)
    raise Exception("no helper")
def start(env=None):
    return subprocess.Popen(["/tmp/awake-host"], stderr=subprocess.PIPE, stdout=subprocess.PIPE, text=True, env=dict(os.environ, **(env or {})))
# 1) hello, ticks while connected, STOP -> BYE, rc 0
p=start(); s=conn(); f=s.makefile("rw")
f.write("RETROSYNC-AWAKE 1\n"); f.flush(); hello=json.loads(f.readline())
check("awake(C): hello answered with the calls found", hello.get("ok") is True and len(hello["calls"])==3 and hello["timeout"]==6, hello)
time.sleep(2.2); f.write("PING\n"); f.flush(); pong=f.readline().strip()
check("awake(C): keeps ticking while connected", pong.startswith("PONG ") and int(pong.split()[1])>=2, pong)
f.write("STOP\n"); f.flush(); bye=f.readline().strip(); rc=p.wait(5); err=p.stderr.read()
check("awake(C): STOP -> BYE and exit 0", bye=="BYE" and rc==0, (bye, rc))
check("awake(C): all three calls made each tick", err.count("STUB: SignalUserInput")>=2 and err.count("STUB: ResetAutoPowerDownTimer")>=2 and err.count("STUB: PowerTick")>=2 and "NOTIFY: RetroSync: keeping" in err)
# 2) closing the connection ends it
p=start(); s=conn(); s.sendall(b"RETROSYNC-AWAKE 1\n"); s.recv(512); s.close()
check("awake(C): exits when RetroSync closes the connection", p.wait(5)==0)
# 3) nobody connects -> exits by itself (rc 1)
t0=time.time(); p=start(); rc=p.wait(10)
check("awake(C): exits when nobody connects", rc==1 and time.time()-t0<6, round(time.time()-t0,1))
# 4) hard limit even while connected
t0=time.time(); p=start(); s=conn(); f=s.makefile("rw"); f.write("RETROSYNC-AWAKE 1\n"); f.flush(); f.readline()
last=f.readline().strip(); rc=p.wait(10)
check("awake(C): hard time limit while connected", last=="TIMEOUT" and rc==0 and 5<=time.time()-t0<9, (last, round(time.time()-t0,1)))
# 5) missing function skipped
p=start({"STUB_MISSING":"sceSystemServicePowerTick"}); s=conn(); f=s.makefile("rw"); f.write("RETROSYNC-AWAKE 1\n"); f.flush(); h=json.loads(f.readline()); f.close(); s.close(); p.wait(5); err=p.stderr.read()
check("awake(C): missing function skipped", h["calls"]==["sceShellCoreUtilSignalUserInput","sceShellCoreUtilResetAutoPowerDownTimer"] and "PowerTick" not in err, h["calls"])
# 6) wrong hello refused
p=start(); s=conn(); s.sendall(b"HELLO\n"); r=s.makefile().readline(); s.close()
s=conn(); s.sendall(b"RETROSYNC-AWAKE 1\n"); r2=s.makefile().readline(); s.close(); p.wait(5)
check("awake(C): wrong hello refused, right one still accepted", json.loads(r)=={"ok":False,"error":"hello"} and json.loads(r2)["ok"] is True)
# 7) nothing available -> exits at once
r=subprocess.run(["/tmp/awake-host"],stderr=subprocess.PIPE,stdout=subprocess.PIPE,text=True,timeout=5,env=dict(os.environ,STUB_NONE="1"))
check("awake(C): no functions -> notice and exit 3", r.returncode==3 and "unavailable" in r.stderr)
print("AWAKE OK" if ok else "AWAKE FAILED"); raise SystemExit(0 if ok else 1)
PY3
# resident agent (fast timings)
cc -Wall -O1 -DTICK_SECONDS=1 -DHARD_CAP_SECONDS=8 -DREST_SETTLE_MS=100 -DREOPEN_DELAY_S=1 -o /tmp/agent-host ../../payload/agent.c agent_stubs.c
python3 - <<'PYA'
import socket, subprocess, os, time
ok=True
def check(n,c,info=""):
    global ok; print(("PASS  " if c else "FAIL  ")+n, info); ok &= bool(c)
def talk(lines, wait_hello=True):
    s=socket.create_connection(("127.0.0.1",9310),2); s.settimeout(5); f=s.makefile("rw")
    f.write("RETROSYNC-AGENT 1\n"); f.flush()
    hello=f.readline().strip()
    out=[hello]
    for line in lines:
        f.write(line+"\n"); f.flush(); out.append(f.readline().strip())
    s.close(); return out
p=subprocess.Popen(["/tmp/agent-host"], stderr=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
time.sleep(0.3)
r=talk(["PING","STATUS"])
check("agent(C): hello", r[0].startswith("OK retrosync-agent 1"), r[0])
check("agent(C): PING", r[1].startswith("PONG "), r[1])
check("agent(C): STATUS", r[2].startswith("STATUS ok") and "keepawake=0" in r[2], r[2])
r=talk(["KEEPAWAKE 5","STATUS"])
check("agent(C): KEEPAWAKE", r[1]=="OK keepawake 5", r[1])
check("agent(C): keepawake active", "keepawake=" in r[2] and "keepawake=0" not in r[2], r[2])
time.sleep(1.5)
# ticks while disconnected
err_so_far=""
r=talk(["STOP"])
check("agent(C): STOP", r[1]=="OK stopped", r[1])
# hard cap
r=talk(["KEEPAWAKE 9999"])
check("agent(C): hard cap", r[1]=="OK keepawake 8", r[1])
r=talk(["REST"])
check("agent(C): REST", r[1]=="OK rest", r[1])
# v1.2: the agent stays resident and re-opens its listener after REST
back=None
for i in range(30):
    time.sleep(0.2)
    try: back=talk(["PING"]); break
    except OSError: pass
check("agent(C): listener back after REST (stays resident)", back is not None and back[1].startswith("PONG "), back)
check("agent(C): process still alive after REST", p.poll() is None)
# wrong hello
s=socket.create_connection(("127.0.0.1",9310),2); s.settimeout(3)
s.sendall(b"HELLO\n"); bad=s.recv(64).decode(); s.close()
check("agent(C): wrong hello refused", bad.startswith("ERR hello"), bad.strip())
# second instance exits
p2=subprocess.run(["/tmp/agent-host"],stderr=subprocess.PIPE,stdout=subprocess.PIPE,text=True,timeout=3)
check("agent(C): second instance exits (port busy)", p2.returncode==2 and "busy" in p2.stdout, (p2.returncode, p2.stdout.strip()))
p.terminate(); p.wait(3)
print("AGENT OK" if ok else "AGENT FAILED"); raise SystemExit(0 if ok else 1)
PYA
