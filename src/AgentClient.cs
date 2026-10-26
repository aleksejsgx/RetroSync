// RetroSync console agent client (TCP 9310). Prefers the resident retrosync-agent.elf
// (Payload Manager autoload) for keep-awake / rest / status; falls back to 9021 one-shots.
using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace RetroSync
{
    public class AgentStatus
    {
        public bool Reachable;
        public string Version = "";
        public long UptimeSec;
        public long KeepAwakeLeft;
        public long Ticks;
        public int Port = AgentClient.DefaultPort;
        public string Raw = "";
        public string Error = "";
    }

    static class AgentClient
    {
        public const int DefaultPort = 9310;
        public const string Hello = "RETROSYNC-AGENT 1";
#pragma warning disable 649
        public static int PortOverride;   // tests
#pragma warning restore 649
        public static int ConnectTimeoutMs = 1500;
        // Set when a wake finished; right after a resume the agent needs a few seconds to rebuild its listener.
        public static DateTime LastWakeUtc = DateTime.MinValue;
        public static int RestRetrySeconds = 8;            // normal case
        public static int RestRetryAfterWakeSeconds = 30;  // within 3 minutes of a wake

        public static int PortOf(AppSettings s)
        {
            if (PortOverride > 0) return PortOverride;
            int p = s != null && s.Wake != null ? s.Wake.AgentPort : 0;
            return p > 0 ? p : DefaultPort;
        }

        static TcpClient Connect(string host, int port, int timeoutMs)
        {
            var tcp = new TcpClient();
            try
            {
                var ar = tcp.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) throw new TimeoutException("connect timed out");
                tcp.EndConnect(ar);
                tcp.ReceiveTimeout = Math.Max(3000, timeoutMs);
                tcp.SendTimeout = 3000;
                return tcp;
            }
            catch { try { tcp.Close(); } catch { } throw; }
        }

        static string ReadLine(NetworkStream s)
        {
            var ms = new MemoryStream(); int b;
            while (ms.Length < 512 && (b = s.ReadByte()) >= 0 && b != '\n')
                if (b != '\r') ms.WriteByte((byte)b);
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        static void WriteLine(NetworkStream s, string line)
        {
            var b = Encoding.ASCII.GetBytes(line + "\n");
            s.Write(b, 0, b.Length); s.Flush();
        }

        // Opens a session (hello + OK). Caller must dispose the client.
        static TcpClient Open(string host, int port, out string helloReply)
        {
            var tcp = Connect(host, port, ConnectTimeoutMs);
            var s = tcp.GetStream();
            WriteLine(s, Hello);
            helloReply = ReadLine(s);
            if (helloReply == null || !helloReply.StartsWith("OK retrosync-agent", StringComparison.Ordinal))
            {
                tcp.Close();
                throw new Exception("agent refused hello: " + helloReply);
            }
            return tcp;
        }

        static string Cmd(string host, int port, string command, out string hello)
        {
            using (var tcp = Open(host, port, out hello))
            {
                var s = tcp.GetStream();
                WriteLine(s, command);
                return ReadLine(s);
            }
        }

        public static bool TryProbe(AppSettings s, out AgentStatus st)
        {
            st = new AgentStatus { Port = PortOf(s) };
            string host = (s.FtpHost ?? "").Trim();
            if (host.Length == 0) { st.Error = "no host"; return false; }
            try
            {
                string hello, reply = Cmd(host, st.Port, "STATUS", out hello);
                st.Raw = reply;
                st.Reachable = true;
                // OK retrosync-agent 1 <uptime>
                var hp = hello.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (hp.Length >= 3) st.Version = hp[2];
                // STATUS ok version=1 uptime=N keepawake=N ticks=N port=N
                foreach (var part in (reply ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = part.IndexOf('='); if (eq <= 0) continue;
                    string k = part.Substring(0, eq), v = part.Substring(eq + 1);
                    long n; long.TryParse(v, out n);
                    if (k == "version") st.Version = v;
                    else if (k == "uptime") st.UptimeSec = n;
                    else if (k == "keepawake") st.KeepAwakeLeft = n;
                    else if (k == "ticks") st.Ticks = n;
                    else if (k == "port") st.Port = (int)n;
                }
                return reply != null && reply.StartsWith("STATUS ok", StringComparison.Ordinal);
            }
            catch (Exception e) { st.Error = e.Message; return false; }
        }

        public static bool TryKeepAwake(AppSettings s, int seconds, Action<string> log, out string detail)
        {
            detail = "";
            if (log == null) log = _ => { };
            string host = (s.FtpHost ?? "").Trim();
            int port = PortOf(s);
            try
            {
                string hello, reply = Cmd(host, port, "KEEPAWAKE " + Math.Max(0, seconds), out hello);
                detail = reply;
                if (reply != null && reply.StartsWith("OK keepawake", StringComparison.Ordinal))
                {
                    log("Console agent keep-awake " + reply.Substring(3).Trim() + " (port " + port + ").");
                    return true;
                }
                detail = reply ?? "empty reply";
                return false;
            }
            catch (Exception e) { detail = e.Message; return false; }
        }

        public static bool TryStopKeepAwake(AppSettings s, Action<string> log)
        {
            if (log == null) log = _ => { };
            try
            {
                string hello, reply = Cmd((s.FtpHost ?? "").Trim(), PortOf(s), "STOP", out hello);
                if (reply != null && reply.StartsWith("OK", StringComparison.Ordinal))
                { log("Console agent keep-awake stopped."); return true; }
            }
            catch { }
            return false;
        }

        public static bool TryRest(AppSettings s, Action<string> log, out string detail)
        {
            detail = "";
            if (log == null) log = _ => { };
            string host = (s.FtpHost ?? "").Trim();
            int port = PortOf(s);
            try
            {
                log("Asking the console agent (port " + port + ") to enter rest mode\u2026");
                bool freshWake = (DateTime.UtcNow - LastWakeUtc).TotalMinutes < 3;
                var until = DateTime.UtcNow.AddSeconds(freshWake ? RestRetryAfterWakeSeconds : RestRetrySeconds);
                int attempt = 0;
                for (;;)
                {
                    try
                    {
                        string h0; var tcp = Open(host, port, out h0); tcp.Close();
                        break;   // reachable
                    }
                    catch (Exception ce)
                    {
                        attempt++;
                        if (DateTime.UtcNow >= until) throw;
                        if (attempt == 1)
                            log("Console agent not answering yet (" + ce.Message + ")" + (freshWake ? " \u2014 the PS5 was just woken, retrying for up to " + RestRetryAfterWakeSeconds + " s\u2026" : ", retrying\u2026"));
                        Thread.Sleep(1500);
                    }
                }
                string hello, reply = Cmd(host, port, "REST", out hello);
                detail = reply;
                if (reply != null && reply.StartsWith("OK rest", StringComparison.Ordinal))
                {
                    log("Console agent accepted REST.");
                    return true;
                }
                detail = reply ?? "empty reply";
                return false;
            }
            catch (Exception e) { detail = e.Message; return false; }
        }

        // Clear message when neither the agent nor the ELF loader answers.
        public static string NeitherReachable(string host, int port)
        {
            return "Rest mode not sent: the console agent on " + host + ":" + port + " did not answer (retried), and the ELF loader on port " +
                PairHelper.LoaderPort + " is closed. If the agent is installed, it may not have restarted after the last wake: reload Payload Manager " +
                "(or re-run the jailbreak), check that local/retrosync-agent is in autoload.txt, then try again. Use PS button \u203A Power \u203A Rest Mode meanwhile.";
        }

        public static bool PortOpen(string host, int port, int timeoutMs)
        {
            try { using (Connect(host, port, timeoutMs)) return true; } catch { return false; }
        }

        public static string MissingHint
        {
            get
            {
                return "Console agent not reachable on port " + DefaultPort +
                    ". Add retrosync-agent to Payload Manager autoload (local/retrosync-agent), or start the ELF loader on port " +
                    PairHelper.LoaderPort + " for the one-shot helpers.";
            }
        }
    }
}
