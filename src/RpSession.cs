// RetroSync - Wake & sign in: open a Remote Play control session so the console leaves the
// user-select screen after a network wake. No video stream is built.
//
// Protocol reimplemented from playactor (ISC, dhleong/playactor: session.ts, codec.ts, crypto/modern.ts,
// packets, login proc). Behaviour cross-checked against chiaki-ng (AGPL, read only) and against the
// public description of the flow used by other tools (GPL, behaviour only — no code copied). The
// PS5 AUTH_NONCE / AUTH_SEED tables in RpKeys are data taken from playactor (ISC); see
// THIRD_PARTY_NOTICES.txt. See docs/RESEARCH_wake.md.
//
// Stages:
//   1. GET /sie/ps5/rp/sess/init  (TCP 9295) with RP-RegistKey → RP-Nonce
//   2. GET /sie/ps5/rp/sess/ctrl with RP-Auth / RP-Did / RP-OSType / … encrypted AES-128-CFB
//      from RP-Key + nonce; then keep the socket, answer heartbeats, wait for LOGIN / SESSION_ID.
// Take the nonce ONCE; if the console is still booting, retry only the ctrl connection.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace RetroSync
{
    public class RpSessionResult
    {
        public bool Ok;
        public string Detail = "";
        public bool PasscodeRequired;
        public bool Experimental;   // keys accepted but the console never declared the session live
    }

    static class RpSession
    {
        public const int Port = 9295;
        public const string Version = "1.0";
#pragma warning disable 649
        public static int PortOverride;          // tests only
#pragma warning restore 649
        public static int HoldSeconds = 30;      // how long to wait for LOGIN / SESSION_ID
        public static int GraceAfterLoginMs = 3000;
        public static int BudgetSeconds = 90;    // overall wake-then-sign-in budget for retries

        const ushort MsgPasscode = 0x0004;
        const ushort MsgLogin = 0x0005;
        const ushort MsgSessionId = 0x0033;
        const ushort MsgHeartbeatReq = 0x00fe;
        const ushort MsgHeartbeatRep = 0x01fe;
        const ushort CmdLogin = 0x0005;

        // ---- key derivation (playactor ModernCryptoStrategy, PS5 branch) ----
        public static byte[] AuthSeed(byte[] rpKey, byte[] serverNonce)
        {
            if (rpKey == null || rpKey.Length != 16 || serverNonce == null || serverNonce.Length != 16)
                throw new ArgumentException("RP-Key and nonce must be 16 bytes.");
            int off = (serverNonce[7] >> 3) * 0x70;
            var seed = new byte[16];
            for (int i = 0; i < 16; i++)
            {
                int v = (rpKey[i] + 0x18 + i) & 0xFF;
                seed[i] = (byte)(v ^ serverNonce[i] ^ RpKeys.AuthSeedPs5[off + i]);
            }
            return seed;
        }

        public static byte[] AuthNonce(byte[] serverNonce)
        {
            if (serverNonce == null || serverNonce.Length != 16) throw new ArgumentException("nonce");
            int off = (serverNonce[0] >> 3) * 0x70;
            var n = new byte[16];
            for (int i = 0; i < 16; i++)
            {
                int v = (serverNonce[i] - 0x2d - i) & 0xFF;
                n[i] = (byte)(v ^ RpKeys.AuthNoncePs5[off + i]);
            }
            return n;
        }

        // AES-128-CFB encrypt/decrypt of one field (fresh cipher per counter, same as registration).
        public static byte[] AuthCfb(byte[] seed, byte[] ambassador, ulong counter, byte[] data, bool encrypt)
        {
            return RemotePlay.Cfb(seed, RemotePlay.Iv(ambassador, counter), data, encrypt);
        }

        public static string B64(byte[] b) { return Convert.ToBase64String(b); }

        // Stable 32-byte device id: fixed prefix/suffix (playactor) around a digest of the RegistKey
        // so the console always sees the same client after a wake (a fresh random id can be refused
        // as "already in use" while the wake reservation is held).
        public static byte[] DeviceId(byte[] registKeyBytes)
        {
            var did = new byte[32];
            byte[] pre = { 0x00, 0x18, 0x00, 0x00, 0x00, 0x07, 0x00, 0x40, 0x00, 0x80 };
            Buffer.BlockCopy(pre, 0, did, 0, 10);
            using (var sha = SHA256.Create())
            {
                var d = sha.ComputeHash(registKeyBytes ?? new byte[0]);
                Buffer.BlockCopy(d, 0, did, 10, 16);
            }
            return did;
        }

        public static byte[] RegistKeyBytes(string registKeyHex)
        {
            var b = RemotePlay.Hex(registKeyHex);
            if (b == null || b.Length == 0) throw new FormatException("PS5-RegistKey missing or not hex.");
            if (b.Length > 16) throw new FormatException("PS5-RegistKey too long.");
            if (b.Length == 16) return b;
            var p = new byte[16]; Buffer.BlockCopy(b, 0, p, 0, b.Length); return p;
        }

        public static byte[] RpKeyBytes(string rpKeyHex)
        {
            var b = RemotePlay.Hex(rpKeyHex);
            if (b == null || b.Length != 16) throw new FormatException("RP-Key must be 16 bytes (32 hex chars).");
            return b;
        }

        // Header value for session-init: hex of the significant (non-NUL) bytes, as playactor sends.
        public static string RegistKeyHeader(byte[] registKeyBytes)
        {
            int end = Array.IndexOf(registKeyBytes, (byte)0); if (end < 0) end = registKeyBytes.Length;
            var sb = new StringBuilder(end * 2);
            for (int i = 0; i < end; i++) sb.Append(registKeyBytes[i].ToString("x2"));
            return sb.ToString();
        }

        public static bool CanSignIn(WakeSettings w)
        {
            if (w == null) return false;
            try { RegistKeyBytes(w.RegistKey); RpKeyBytes(w.RpKey); return true; }
            catch { return false; }
        }

        // ---- HTTP helpers (plain, no System.Net.Http — same style as RemotePlay.Register) ----
        static IPAddress Resolve(string host)
        {
            IPAddress ip;
            if (IPAddress.TryParse(host.Trim(), out ip)) return ip;
            return Dns.GetHostAddresses(host.Trim()).First(a => a.AddressFamily == AddressFamily.InterNetwork);
        }

        static Dictionary<string, string> ParseHeaders(string headText)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in headText.Split(new[] { "\r\n" }, StringSplitOptions.None).Skip(1))
            {
                int i = h.IndexOf(':'); if (i > 0) d[h.Substring(0, i).Trim()] = h.Substring(i + 1).Trim();
            }
            return d;
        }

        static void SplitHttp(byte[] raw, out int code, out Dictionary<string, string> headers, out byte[] body)
        {
            int split = -1;
            for (int i = 0; i + 3 < raw.Length; i++)
                if (raw[i] == 13 && raw[i + 1] == 10 && raw[i + 2] == 13 && raw[i + 3] == 10) { split = i; break; }
            if (split < 0) throw new Exception("Invalid HTTP reply from the PS5.");
            var head = Encoding.ASCII.GetString(raw, 0, split);
            var st = head.Split(new[] { "\r\n" }, StringSplitOptions.None)[0].Split(' ');
            code = 0; if (st.Length > 1) int.TryParse(st[1], out code);
            headers = ParseHeaders(head);
            body = raw.Skip(split + 4).ToArray();
        }

        static byte[] HttpExchange(string host, int port, string request, bool keepAlive, int timeoutMs, out NetworkStream keepStream, out TcpClient keepTcp)
        {
            keepStream = null; keepTcp = null;
            var ip = Resolve(host);
            var tcp = new TcpClient();
            var ar = tcp.BeginConnect(ip, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) { tcp.Close(); throw new Exception("Connection timed out to " + ip + ":" + port); }
            tcp.EndConnect(ar);
            tcp.ReceiveTimeout = Math.Max(timeoutMs, 15000);
            tcp.SendTimeout = 10000;
            var s = tcp.GetStream();
            var req = Encoding.ASCII.GetBytes(request);
            s.Write(req, 0, req.Length); s.Flush();
            if (!keepAlive) try { tcp.Client.Shutdown(SocketShutdown.Send); } catch { }

            using (var ms = new MemoryStream())
            {
                var buf = new byte[8192];
                var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (DateTime.UtcNow < until)
                {
                    if (!s.DataAvailable && ms.Length > 0)
                    {
                        var sofar = ms.ToArray();
                        for (int i = 0; i + 3 < sofar.Length; i++)
                            if (sofar[i] == 13 && sofar[i + 1] == 10 && sofar[i + 2] == 13 && sofar[i + 3] == 10)
                            { if (keepAlive) { keepStream = s; keepTcp = tcp; return sofar; } }
                        if (!keepAlive) break;
                    }
                    int left = (int)(until - DateTime.UtcNow).TotalMilliseconds;
                    if (left <= 0) break;
                    tcp.ReceiveTimeout = Math.Max(1, left);
                    try
                    {
                        int n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        ms.Write(buf, 0, n);
                        var sofar = ms.ToArray();
                        for (int i = 0; i + 3 < sofar.Length; i++)
                            if (sofar[i] == 13 && sofar[i + 1] == 10 && sofar[i + 2] == 13 && sofar[i + 3] == 10)
                            {
                                if (keepAlive) { keepStream = s; keepTcp = tcp; return sofar; }
                                // for Connection: close, keep reading until Content-Length or close
                                var head = Encoding.ASCII.GetString(sofar, 0, i);
                                int cl = -1;
                                foreach (var h in head.Split(new[] { "\r\n" }, StringSplitOptions.None))
                                {
                                    int c = h.IndexOf(':');
                                    if (c > 0 && h.Substring(0, c).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                                        int.TryParse(h.Substring(c + 1).Trim(), out cl);
                                }
                                if (cl >= 0 && sofar.Length - (i + 4) >= cl) return sofar;
                            }
                    }
                    catch (IOException) { break; }
                }
                if (ms.Length == 0) { tcp.Close(); throw new Exception("The PS5 sent no reply."); }
                if (keepAlive) { keepStream = s; keepTcp = tcp; }
                else tcp.Close();
                return ms.ToArray();
            }
        }

        public static byte[] SessionInit(string host, byte[] registKeyBytes, Action<string> log)
        {
            if (log == null) log = _ => { };
            int port = PortOverride > 0 ? PortOverride : Port;
            string rk = RegistKeyHeader(registKeyBytes);
            string req =
                "GET /sie/ps5/rp/sess/init HTTP/1.1\r\n" +
                "Host: " + host.Trim() + ":" + port + "\r\n" +
                "User-Agent: remoteplay Windows\r\n" +
                "Connection: close\r\n" +
                "Content-Length: 0\r\n" +
                "RP-RegistKey: " + rk + "\r\n" +
                "RP-Version: " + Version + "\r\n\r\n";
            log("Remote Play session-init on " + host + ":" + port + "\u2026");
            NetworkStream ks; TcpClient kt;
            var raw = HttpExchange(host, port, req, false, 10000, out ks, out kt);
            int code; Dictionary<string, string> headers; byte[] body;
            SplitHttp(raw, out code, out headers, out body);
            if (code != 200)
            {
                string reason; headers.TryGetValue("RP-Application-Reason", out reason);
                throw new Exception("Session init refused (HTTP " + code + ")" + (reason != null ? ": " + reason : ""));
            }
            string nonceB64; if (!headers.TryGetValue("RP-Nonce", out nonceB64) || string.IsNullOrEmpty(nonceB64))
                throw new Exception("Session init reply had no RP-Nonce.");
            byte[] nonce;
            try { nonce = Convert.FromBase64String(nonceB64.Trim()); } catch { throw new Exception("RP-Nonce was not base64."); }
            if (nonce.Length != 16) throw new Exception("RP-Nonce was " + nonce.Length + " bytes, expected 16.");
            return nonce;
        }

        public static void BuildCtrlHeaders(byte[] registKeyBytes, byte[] rpKey, byte[] nonce, out string auth, out string did, out string ostype, out string bitrate, out string streamType)
        {
            var seed = AuthSeed(rpKey, nonce);
            var amb = AuthNonce(nonce);
            ulong c = 0;
            Func<byte[], string> next = data => { var e = AuthCfb(seed, amb, c++, data, true); return B64(e); };
            auth = next(registKeyBytes);
            did = next(DeviceId(registKeyBytes));
            ostype = next(Encoding.UTF8.GetBytes("Win10.0.0"));   // playactor: no trailing NUL
            bitrate = next(new byte[4]);
            var st = BitConverter.GetBytes(1); if (!BitConverter.IsLittleEndian) Array.Reverse(st);
            streamType = next(st);
        }

        // Holds the ctrl connection, answers heartbeats, waits for LOGIN (state 0) or SESSION_ID.
        static RpSessionResult Hold(NetworkStream stream, TcpClient tcp, byte[] initial, byte[] seed, byte[] amb, Action<string> log)
        {
            var r = new RpSessionResult();
            var buf = new List<byte>(initial ?? new byte[0]);
            var tmp = new byte[2048];
            // Console's send counter starts at 1 for the first payload-bearing ctrl message after the
            // HTTP exchange (RP-Server-Type used counter 0). Verified against playactor / chiaki.
            ulong remoteCounter = 1;
            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(5, HoldSeconds));
            DateTime? confirmed = null;
            tcp.ReceiveTimeout = 500;

            Action sendHeartbeat = () =>
            {
                var hdr = new byte[8];
                hdr[4] = (byte)(MsgHeartbeatRep >> 8); hdr[5] = (byte)(MsgHeartbeatRep & 0xFF);
                stream.Write(hdr, 0, 8); stream.Flush();
            };
            Action sendLogin = () =>
            {
                var hdr = new byte[8];
                hdr[4] = (byte)(CmdLogin >> 8); hdr[5] = (byte)(CmdLogin & 0xFF);
                stream.Write(hdr, 0, 8); stream.Flush();
            };
            sendLogin();

            while (true)
            {
                while (buf.Count >= 8)
                {
                    int size = (buf[0] << 24) | (buf[1] << 16) | (buf[2] << 8) | buf[3];
                    if (size < 0 || size > 8192) { r.Detail = "control stream desynced (implausible message size " + size + ")"; return r; }
                    if (buf.Count < 8 + size) break;
                    ushort type = (ushort)((buf[4] << 8) | buf[5]);
                    byte[] payload = new byte[0];
                    if (size > 0)
                    {
                        var enc = buf.Skip(8).Take(size).ToArray();
                        payload = AuthCfb(seed, amb, remoteCounter++, enc, false);
                    }
                    if (type == MsgPasscode)
                    {
                        r.PasscodeRequired = true;
                        r.Detail = "the account has a login passcode on the PS5; remove it (Settings \u203A Users and Accounts \u203A Login Settings) or sign in cannot finish from here";
                        return r;
                    }
                    if (type == MsgLogin)
                    {
                        if (payload.Length > 0 && payload[0] == 0) confirmed = confirmed ?? DateTime.UtcNow;
                        else { r.Detail = "the console rejected the sign-in (login state " + (payload.Length > 0 ? payload[0].ToString() : "?") + ")"; return r; }
                    }
                    else if (type == MsgSessionId) confirmed = confirmed ?? DateTime.UtcNow;
                    else if (type == MsgHeartbeatReq) try { sendHeartbeat(); } catch (Exception e) { r.Detail = "answering a heartbeat: " + e.Message; return r; }
                    buf.RemoveRange(0, 8 + size);
                }
                if (confirmed.HasValue && (DateTime.UtcNow - confirmed.Value).TotalMilliseconds >= GraceAfterLoginMs)
                {
                    r.Ok = true; r.Detail = "signed in"; return r;
                }
                if (DateTime.UtcNow >= deadline)
                {
                    r.Experimental = true;
                    r.Detail = "the console accepted the control session (keys are right) but never declared it live — no SESSION_ID / LOGIN within " + HoldSeconds + " s";
                    return r;
                }
                try
                {
                    int n = stream.Read(tmp, 0, tmp.Length);
                    if (n <= 0) { r.Detail = "the console closed the control session before sign-in settled"; return r; }
                    for (int i = 0; i < n; i++) buf.Add(tmp[i]);
                }
                catch (IOException)
                {
                    // quiet gap between heartbeats
                }
            }
        }

        public static RpSessionResult CtrlConnect(string host, byte[] registKeyBytes, byte[] rpKey, byte[] nonce, Action<string> log)
        {
            if (log == null) log = _ => { };
            int port = PortOverride > 0 ? PortOverride : Port;
            string auth, did, ostype, bitrate, streamType;
            BuildCtrlHeaders(registKeyBytes, rpKey, nonce, out auth, out did, out ostype, out bitrate, out streamType);
            string req =
                "GET /sie/ps5/rp/sess/ctrl HTTP/1.1\r\n" +
                "Host: " + host.Trim() + ":" + port + "\r\n" +
                "User-Agent: remoteplay Windows\r\n" +
                "Connection: keep-alive\r\n" +
                "Content-Length: 0\r\n" +
                "RP-Auth: " + auth + "\r\n" +
                "RP-Version: " + Version + "\r\n" +
                "RP-Did: " + did + "\r\n" +
                "RP-ControllerType: 3\r\n" +
                "RP-ClientType: 11\r\n" +
                "RP-OSType: " + ostype + "\r\n" +
                "RP-ConPath: 1\r\n" +
                "RP-StartBitrate: " + bitrate + "\r\n" +
                "RP-StreamingType: " + streamType + "\r\n\r\n";
            log("Opening Remote Play control session\u2026");
            NetworkStream stream; TcpClient tcp;
            byte[] raw;
            try { raw = HttpExchange(host, port, req, true, 15000, out stream, out tcp); }
            catch (Exception e) { return new RpSessionResult { Detail = "connecting for ctrl: " + e.Message }; }
            try
            {
                int code; Dictionary<string, string> headers; byte[] body;
                SplitHttp(raw, out code, out headers, out body);
                if (code != 200)
                {
                    string reason; headers.TryGetValue("RP-Application-Reason", out reason);
                    return new RpSessionResult { Detail = "the console refused the control session (HTTP " + code + ")" + (reason != null ? ": " + reason : "") };
                }
                var seed = AuthSeed(rpKey, nonce);
                var amb = AuthNonce(nonce);
                // Drop encrypted RP-Server-Type from consideration; Hold starts remote counter at 1.
                var result = Hold(stream, tcp, body, seed, amb, log);
                return result;
            }
            finally
            {
                try { tcp.Client.Shutdown(SocketShutdown.Both); } catch { }
                try { tcp.Close(); } catch { }
            }
        }

        static bool Transient(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            msg = msg.ToLowerInvariant();
            return msg.Contains("connecting") || msg.Contains("connection refused") || msg.Contains("timed out")
                || msg.Contains("sent no reply") || msg.Contains("80108b10") || msg.Contains("80108bff")
                || msg.Contains("connection reset") || msg.Contains("forcibly closed");
        }

        // After a wake (or when the console is already up): open a control session so the user is signed in.
        public static RpSessionResult SignIn(string host, WakeSettings w, Action<string> log, Func<bool> cancelled)
        {
            if (log == null) log = _ => { };
            var rk = RegistKeyBytes(w.RegistKey);
            var morning = RpKeyBytes(w.RpKey);
            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(15, BudgetSeconds));
            byte[] nonce = null;
            string last = null;
            while (DateTime.UtcNow < deadline)
            {
                if (cancelled != null && cancelled()) return new RpSessionResult { Detail = "cancelled" };
                try
                {
                    if (nonce == null)
                    {
                        nonce = SessionInit(host, rk, log);
                        continue;
                    }
                    var r = CtrlConnect(host, rk, morning, nonce, log);
                    if (r.Ok || r.PasscodeRequired || (!Transient(r.Detail) && !r.Detail.Contains("80108b10") && !r.Detail.Contains("80108bff")))
                        return r;
                    last = r.Detail;
                }
                catch (Exception e)
                {
                    last = e.Message;
                    if (!Transient(last)) return new RpSessionResult { Detail = last };
                    // A console that answers session-init while still in standby can then refuse a
                    // second init as IN_USE; keep the nonce and only retry ctrl.
                    if (nonce == null) { /* stay */ }
                }
                Thread.Sleep(2000);
            }
            if (last != null && last.Contains("80108b10"))
                return new RpSessionResult { Detail = "the console reserved its Remote Play session for the wake and has not released it — wait a moment, or put it back into rest and wake again" };
            return new RpSessionResult { Detail = last ?? "sign-in timed out" };
        }

        public static string FallbackNotice
        {
            get { return "The PS5 will return to rest about 5 minutes after a network wake if nobody signs in."; }
        }
    }
}
