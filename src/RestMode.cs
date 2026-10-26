// RetroSync - "Rest mode": puts the user's own PS5 into rest mode.
// Prefers the resident console agent (retrosync-agent.elf on TCP 9310); falls back to sending the
// one-shot helper retrosync-rest.elf to the ELF loader on 9021. The helper / agent calls the
// system's enter-standby function. RetroSync then watches Remote Play discovery (UDP 9302:
// "620 Server Standby") and the FTP port to confirm. No reboot / power-off code anywhere.
using System;
using System.IO;
using System.Threading;

namespace RetroSync
{
    static class RestMode
    {
        public const string ResourceName = "retrosync-rest.elf";
#pragma warning disable 649
        public static Func<byte[]> ElfOverride;   // tests only
#pragma warning restore 649
        public static int ConfirmSeconds = 60;
        public static int PollMs = 1500;

        public static byte[] LoadElf()
        {
            if (ElfOverride != null) return ElfOverride();
            using (var st = typeof(RestMode).Assembly.GetManifestResourceStream(ResourceName))
                if (st != null) { var ms = new MemoryStream(); st.CopyTo(ms); return ms.ToArray(); }
            string side = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ResourceName);
            if (File.Exists(side)) return File.ReadAllBytes(side);
            throw new Exception("The rest-mode payload (" + ResourceName + ") is not included in this RetroSync.exe.");
        }

        // true = rest mode confirmed (DDP 620, or FTP gone and DDP silent); false = not confirmed in time.
        public static bool Enter(AppSettings s, Action<string> log)
        {
            if (log == null) log = x => { };
            string host = (s.FtpHost ?? "").Trim();
            if (host.Length == 0) throw new Exception("Enter the PS5 IP address in Settings.");

            string agentDetail;
            bool viaAgent = AgentClient.TryRest(s, log, out agentDetail);
            if (!viaAgent)
            {
                log("Console agent unavailable (" + agentDetail + "); trying ELF loader on port " + PairHelper.LoaderPort + "\u2026");
                try
                {
                    var elf = LoadElf();
                    log("Sending the rest-mode command to " + host + ":" + PairHelper.LoaderPort + "\u2026");
                    PairHelper.SendElf(host, elf);
                    log("Command sent: waiting for the PS5 to enter rest mode\u2026");
                }
                catch (Exception e)
                {
                    // neither the agent nor the loader: one clear message (no probe connection to 9021,
                    // the loader treats every connection as a payload)
                    throw new Exception(AgentClient.NeitherReachable(host, AgentClient.PortOf(s)) + " [" + e.Message + "]");
                }
            }
            else log("Waiting for the PS5 to enter rest mode\u2026");

            var end = DateTime.UtcNow.AddSeconds(ConfirmSeconds);
            bool ftpGone = false;
            while (DateTime.UtcNow < end)
            {
                Thread.Sleep(PollMs);
                DdpStatus d = s.Wake.UseDiscovery ? Ddp.Probe(host, 1000, 1) : null;
                if (d != null && d.Standby) { log("PS5 is in rest mode."); return true; }
                int ms;
                bool ftp = Ps5Probe.FtpAnswers(host, s.FtpPort, 1500, out ms);
                if (!ftp && (!s.Wake.UseDiscovery || d == null))
                {
                    if (ftpGone && !s.Wake.UseDiscovery) { log("The PS5 no longer answers (FTP down): rest mode is likely."); return true; }
                    ftpGone = true;
                }
            }
            return false;
        }
    }
}
