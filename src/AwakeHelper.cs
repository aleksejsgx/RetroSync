// RetroSync - keep-awake helper: sends retrosync-awake.elf to the ELF loader and holds a TCP
// session on 9304 so the helper keeps resetting the PS5 auto-rest timer during a long sync/backup.
// Source: payload/awake.c (MIT). Nothing is left resident after the job ends.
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
#pragma warning disable 649
        public static Func<byte[]> ElfOverride;   // tests only
#pragma warning restore 649
        public static int ConnectWaitMs = 20000;

        TcpClient tcp;
        NetworkStream stream;
        Thread pinger;
        volatile bool stop;
        public string LastHello = "";
        public bool Connected { get { return tcp != null && tcp.Connected; } }

        public static byte[] LoadElf()
        {
            if (ElfOverride != null) return ElfOverride();
            using (var st = typeof(AwakeHelper).Assembly.GetManifestResourceStream(ResourceName))
                if (st != null) { var ms = new MemoryStream(); st.CopyTo(ms); return ms.ToArray(); }
            string side = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ResourceName);
            if (File.Exists(side)) return File.ReadAllBytes(side);
            throw new Exception("The keep-awake payload (" + ResourceName + ") is not included in this RetroSync.exe.");
        }

        // Fire-and-forget start: send ELF, connect, send hello. Returns null if it could not start (caller logs and continues).
        public static AwakeHelper TryStart(AppSettings s, Action<string> log)
        {
            if (log == null) log = _ => { };
            string host = (s.FtpHost ?? "").Trim();
            if (host.Length == 0) return null;
            try
            {
                var elf = LoadElf();
                log("Sending keep-awake helper to " + host + ":" + PairHelper.LoaderPort + " (" + elf.Length / 1024 + " KB)\u2026");
                PairHelper.SendElf(host, elf);
                var h = new AwakeHelper();
                h.Connect(host, log);
                return h;
            }
            catch (Exception e)
            {
                log("Keep-awake helper not started: " + e.Message + " (sync continues without it)");
                return null;
            }
        }

        void Connect(string host, Action<string> log)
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
            tcp = null; stream = null;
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
