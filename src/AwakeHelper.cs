// RetroSync - keep-awake during sync/backup.
// Prefers the resident console agent (KEEPAWAKE on TCP 9310). Falls back to sending
// retrosync-awake.elf to the ELF loader on 9021 when the agent is not running.
using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace RetroSync
{
    sealed class AwakeHelper : IDisposable
    {
        public const string ResourceName = "retrosync-awake.elf";
        public const int HelperPort = 9304;
        public const int DefaultSeconds = 900;   // 15 min, matches agent hard-cap window for a long job
#pragma warning disable 649
        public static Func<byte[]> ElfOverride;   // tests only
#pragma warning restore 649
        public static int ConnectWaitMs = 20000;

        enum Mode { None, Agent, Elf }
        Mode mode;
        TcpClient tcp;
        NetworkStream stream;
        Thread pinger;
        volatile bool stop;
        AppSettings settings;
        public string LastHello = "";
        public bool Connected { get { return mode == Mode.Agent || (tcp != null && tcp.Connected); } }

        public static byte[] LoadElf()
        {
            if (ElfOverride != null) return ElfOverride();
            using (var st = typeof(AwakeHelper).Assembly.GetManifestResourceStream(ResourceName))
                if (st != null) { var ms = new MemoryStream(); st.CopyTo(ms); return ms.ToArray(); }
            string side = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ResourceName);
            if (File.Exists(side)) return File.ReadAllBytes(side);
            throw new Exception("The keep-awake payload (" + ResourceName + ") is not included in this RetroSync.exe.");
        }

        public static AwakeHelper TryStart(AppSettings s, Action<string> log)
        {
            if (log == null) log = _ => { };
            string host = (s.FtpHost ?? "").Trim();
            if (host.Length == 0) return null;

            // 1) resident agent
            string detail;
            if (AgentClient.TryKeepAwake(s, DefaultSeconds, log, out detail))
            {
                var h = new AwakeHelper { mode = Mode.Agent, settings = s, LastHello = detail };
                return h;
            }
            log("Console agent keep-awake unavailable (" + detail + "); trying ELF loader on port " + PairHelper.LoaderPort + "\u2026");

            // 2) one-shot ELF on 9021
            try
            {
                var elf = LoadElf();
                log("Sending keep-awake helper to " + host + ":" + PairHelper.LoaderPort + " (" + elf.Length / 1024 + " KB)\u2026");
                PairHelper.SendElf(host, elf);
                var h = new AwakeHelper { mode = Mode.Elf, settings = s };
                h.ConnectElf(host, log);
                return h;
            }
            catch (Exception e)
            {
                log("Keep-awake not started: " + e.Message + " \u2014 " + AgentClient.MissingHint);
                return null;
            }
        }

        void ConnectElf(string host, Action<string> log)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ConnectWaitMs);
            Exception last = null;
            while (DateTime.UtcNow < end)
            {
                try
                {
                    var c = new TcpClient();
                    var ar = c.BeginConnect(host, HelperPort, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(2000)) { c.Close(); throw new TimeoutException(); }
                    c.EndConnect(ar);
                    c.ReceiveTimeout = 10000; c.SendTimeout = 5000;
                    var s = c.GetStream();
                    var hello = Encoding.ASCII.GetBytes("RETROSYNC-AWAKE 1\n");
                    s.Write(hello, 0, hello.Length); s.Flush();
                    var ms = new MemoryStream(); int b;
                    while (ms.Length < 1024 && (b = s.ReadByte()) >= 0 && b != '\n') ms.WriteByte((byte)b);
                    LastHello = Encoding.UTF8.GetString(ms.ToArray());
                    if (LastHello.IndexOf("\"ok\":true", StringComparison.Ordinal) < 0 && LastHello.IndexOf("\"ok\": true", StringComparison.Ordinal) < 0)
                        throw new Exception("helper refused the hello: " + LastHello);
                    tcp = c; stream = s;
                    log("Keep-awake helper running on port " + HelperPort + ".");
                    pinger = new Thread(PingLoop) { IsBackground = true, Name = "RetroSync-awake" };
                    pinger.Start();
                    return;
                }
                catch (Exception e) { last = e; Thread.Sleep(400); }
            }
            throw new Exception("keep-awake helper not answering on port " + HelperPort + " (" + (last != null ? last.Message : "timeout") + ")");
        }

        void PingLoop()
        {
            while (!stop)
            {
                try
                {
                    Thread.Sleep(30000);
                    if (stop || stream == null) break;
                    var p = Encoding.ASCII.GetBytes("PING\n");
                    stream.Write(p, 0, p.Length); stream.Flush();
                }
                catch { break; }
            }
        }

        public void Dispose()
        {
            stop = true;
            if (mode == Mode.Agent && settings != null)
            {
                try { AgentClient.TryStopKeepAwake(settings, _ => { }); } catch { }
                mode = Mode.None; return;
            }
            try
            {
                if (stream != null)
                {
                    var stopMsg = Encoding.ASCII.GetBytes("STOP\n");
                    stream.Write(stopMsg, 0, stopMsg.Length); stream.Flush();
                    try { stream.ReadTimeout = 1000; stream.ReadByte(); } catch { }
                }
            }
            catch { }
            try { if (tcp != null) tcp.Close(); } catch { }
            tcp = null; stream = null; mode = Mode.None;
        }
    }

    // Rotating session log next to the settings (DataDir): RetroSync-YYYYMMDD-HHmmss.log, keep the last Keep files.
    static class FileLog
    {
        public const int Keep = 5;
        static readonly object Gate = new object();
        static StreamWriter writer;
        static string currentPath;

        public static string Dir
        {
            get
            {
                string d = Path.Combine(SettingsStore.DataDir, "logs");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        public static void EnsureOpen()
        {
            lock (Gate)
            {
                if (writer != null) return;
                try
                {
                    currentPath = Path.Combine(Dir, "RetroSync-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                    writer = new StreamWriter(currentPath, false, new UTF8Encoding(false)) { AutoFlush = true };
                    Rotate();
                }
                catch { writer = null; }
            }
        }

        public static void Write(string line)
        {
            lock (Gate)
            {
                try
                {
                    EnsureOpen();
                    if (writer != null) writer.WriteLine(line);
                }
                catch { }
            }
        }

        static void Rotate()
        {
            try
            {
                var files = new DirectoryInfo(Dir).GetFiles("RetroSync-*.log");
                Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                for (int i = Keep; i < files.Length; i++)
                    try { files[i].Delete(); } catch { }
            }
            catch { }
        }
    }
}
