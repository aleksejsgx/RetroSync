using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// GitHub Releases auto-updater (RetroSync 3.0): checks aleksejsgx/RetroSync latest release,
// displays changelog in UpdateDialog, downloads matching asset with live progress, verifies SHA256SUMS.txt
// when present, and launches the installer or portable self-update script cleanly.
namespace RetroSync
{
    class UpdateAsset
    {
        public string Name = "", Url = "";
        public long Size;
    }

    class UpdateInfo
    {
        public string Tag = "", Name = "", Url = "", Notes = "";
        public bool Newer, IsDraft, IsPrerelease;
        public string Error;
        public UpdateAsset Asset;
        public string Sha256SumsUrl = "";
    }

    static class UpdateCheck
    {
        // --demo-update: a simulated release, never fetched from GitHub and never downloaded.
        public static UpdateInfo DemoRelease()
        {
            bool it = Lang.IsIt;
            var r = new UpdateInfo
            {
                Tag = "v3.1.0",
                Name = "RetroSync 3.1.0",
                Url = ReleasesPage,
                Newer = true,
                Notes = it
                    ? "RetroSync 3.1.0 (anteprima)\n\n" +
                      "Novità\n" +
                      "• Sincronizzazione più veloce dei salvataggi su connessioni Wi-Fi lente.\n" +
                      "• Nuovo filtro per cercare i giochi nella pagina Recomp.\n" +
                      "• Backup: riepilogo dei file copiati al termine del mirror PS5.\n\n" +
                      "Correzioni\n" +
                      "• Risolto un errore quando la cartella dei backup non è raggiungibile.\n" +
                      "• Migliorata la traduzione francese e spagnola di alcune etichette.\n\n" +
                      "Le impostazioni e la cronologia vengono mantenute durante l'aggiornamento."
                    : "RetroSync 3.1.0 (preview)\n\n" +
                      "What's new\n" +
                      "• Faster save sync on slow Wi-Fi connections.\n" +
                      "• New search filter for games on the Recomp page.\n" +
                      "• Backup: summary of copied files when the PS5 mirror finishes.\n\n" +
                      "Fixes\n" +
                      "• Fixed an error when the backup folder is not reachable.\n" +
                      "• Improved the French and Spanish translation of some labels.\n\n" +
                      "Your settings and history are kept when you update.",
                Asset = new UpdateAsset { Name = "RetroSync-3.1.0-win-x64-portable.zip", Url = "", Size = 1183744 },
                Sha256SumsUrl = "demo",
            };
            return r;
        }
        public const string Repo = "aleksejsgx/RetroSync";
        public static string ReleasesPage { get { return "https://github.com/" + Repo + "/releases"; } }
        static string Api { get { return "https://api.github.com/repos/" + Repo + "/releases/latest"; } }

        public static UpdateInfo Check(int timeoutMs = 8000)
        {
            var res = new UpdateInfo();
            try
            {
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
                var rq = (HttpWebRequest)WebRequest.Create(Api);
                rq.UserAgent = "RetroSync/" + Program.Version;
                rq.Accept = "application/vnd.github+json";
                rq.Timeout = timeoutMs; rq.ReadWriteTimeout = timeoutMs;
                string json;
                using (var rs = (HttpWebResponse)rq.GetResponse())
                using (var sr = new StreamReader(rs.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
                return ParseReleaseJson(json, Program.Version, Theme.IsWindows);
            }
            catch (WebException e)
            {
                var hr = e.Response as HttpWebResponse;
                if (hr != null && hr.StatusCode == HttpStatusCode.NotFound) res.Error = "no release published yet";
                else if (hr != null && ((int)hr.StatusCode == 403 || (int)hr.StatusCode == 429)) res.Error = "GitHub rate limit reached; try again later";
                else res.Error = e.Message;
            }
            catch (Exception e) { res.Error = e.Message; }
            return res;
        }

        public static UpdateInfo ParseReleaseJson(string json, string currentVersion, bool isWindows)
        {
            var res = new UpdateInfo();
            if (string.IsNullOrEmpty(json)) { res.Error = "empty response"; return res; }
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            if (d == null) { res.Error = "invalid response"; return res; }
            object v;
            if (d.TryGetValue("tag_name", out v) && v != null) res.Tag = v.ToString();
            if (d.TryGetValue("name", out v) && v != null) res.Name = v.ToString();
            if (d.TryGetValue("html_url", out v) && v != null) res.Url = v.ToString();
            if (d.TryGetValue("body", out v) && v != null) res.Notes = v.ToString();
            if (d.TryGetValue("draft", out v) && v is bool) res.IsDraft = (bool)v;
            if (d.TryGetValue("prerelease", out v) && v is bool) res.IsPrerelease = (bool)v;
            if (string.IsNullOrEmpty(res.Url)) res.Url = ReleasesPage;

            var assets = new List<UpdateAsset>();
            if (d.TryGetValue("assets", out v) && v is System.Collections.IEnumerable)
            {
                foreach (var item in (System.Collections.IEnumerable)v)
                {
                    var ad = item as Dictionary<string, object>;
                    if (ad == null) continue;
                    var a = new UpdateAsset();
                    object av;
                    if (ad.TryGetValue("name", out av) && av != null) a.Name = av.ToString();
                    if (ad.TryGetValue("browser_download_url", out av) && av != null) a.Url = av.ToString();
                    if (ad.TryGetValue("size", out av) && av != null) { long sz; if (long.TryParse(av.ToString(), out sz)) a.Size = sz; }
                    if (a.Name.Length == 0 || a.Url.Length == 0) continue;
                    if (string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                        res.Sha256SumsUrl = a.Url;
                    else
                        assets.Add(a);
                }
            }
            res.Asset = PickAsset(assets, isWindows);
            res.Newer = !res.IsDraft && !res.IsPrerelease && IsNewer(res.Tag, currentVersion);
            return res;
        }

        public static UpdateAsset PickAsset(List<UpdateAsset> assets, bool isWindows)
        {
            if (assets == null || assets.Count == 0) return null;
            if (isWindows)
            {
                foreach (var a in assets)
                {
                    var n = a.Name.ToLowerInvariant();
                    if (n.EndsWith(".exe") && (n.Contains("setup") || n.Contains("installer"))) return a;
                }
                foreach (var a in assets)
                {
                    var n = a.Name.ToLowerInvariant();
                    if (n.EndsWith(".zip") && !n.Contains("linux")) return a;
                }
                foreach (var a in assets)
                {
                    var n = a.Name.ToLowerInvariant();
                    if (n.EndsWith(".exe")) return a;
                }
                return null;
            }
            foreach (var a in assets)
            {
                var n = a.Name.ToLowerInvariant();
                if ((n.EndsWith(".tar.gz") || n.EndsWith(".tgz")) && n.Contains("linux")) return a;
            }
            foreach (var a in assets)
            {
                var n = a.Name.ToLowerInvariant();
                if (n.EndsWith(".zip") && n.Contains("linux")) return a;
            }
            return null;
        }

        public static string ParseSha256Sums(string text, string assetName)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(assetName)) return null;
            foreach (var raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var m = Regex.Match(line, @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
                if (!m.Success) continue;
                var hash = m.Groups[1].Value.ToLowerInvariant();
                var file = m.Groups[2].Value.Trim();
                var baseName = Path.GetFileName(file.Replace('\\', '/'));
                if (string.Equals(file, assetName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(baseName, assetName, StringComparison.OrdinalIgnoreCase))
                    return hash;
            }
            return null;
        }

        static int[] Parts(string v)
        {
            var m = Regex.Matches(v ?? "", @"\d+");
            var l = new List<int>();
            foreach (Match x in m) { int n; if (int.TryParse(x.Value, out n)) l.Add(n); if (l.Count == 4) break; }
            while (l.Count < 4) l.Add(0);
            return l.ToArray();
        }

        public static bool IsNewer(string tag, string current)
        {
            if (string.IsNullOrEmpty(tag)) return false;
            var a = Parts(tag); var b = Parts(current);
            for (int i = 0; i < 4; i++) { if (a[i] > b[i]) return true; if (a[i] < b[i]) return false; }
            return false;
        }
    }

    static class UpdateInstaller
    {
        public static string DownloadAndVerify(UpdateInfo info, Action<int, string> progress, Func<bool> cancelled)
        {
            if (info == null || info.Asset == null) throw new Exception("No downloadable asset found in this release.");
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
            string dir = Theme.IsWindows
                ? Path.Combine(Path.GetTempPath(), "RetroSync-Update")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, Path.GetFileName(info.Asset.Name));
            if (File.Exists(dest)) File.Delete(dest);

            var rq = (HttpWebRequest)WebRequest.Create(info.Asset.Url);
            rq.UserAgent = "RetroSync/" + Program.Version;
            rq.Timeout = 30000; rq.ReadWriteTimeout = 30000;
            using (var rs = (HttpWebResponse)rq.GetResponse())
            using (var src = rs.GetResponseStream())
            using (var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long total = rs.ContentLength > 0 ? rs.ContentLength : info.Asset.Size;
                var buf = new byte[32768];
                long got = 0; int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    dst.Write(buf, 0, n);
                    got += n;
                    int pct = total > 0 ? (int)Math.Min(100, got * 100L / total) : -1;
                    string status = total > 0
                        ? Lang.F("Downloading… {0} / {1}", Util.Size(got), Util.Size(total))
                        : Lang.F("Downloading… {0}", Util.Size(got));
                    if (progress != null) progress(pct, status);
                }
            }

            if (!string.IsNullOrEmpty(info.Sha256SumsUrl))
            {
                if (progress != null) progress(100, Lang.T("Verifying SHA-256 checksum…"));
                var srq = (HttpWebRequest)WebRequest.Create(info.Sha256SumsUrl);
                srq.UserAgent = "RetroSync/" + Program.Version;
                srq.Timeout = 15000;
                string sums;
                using (var srs = (HttpWebResponse)srq.GetResponse())
                using (var sr = new StreamReader(srs.GetResponseStream(), Encoding.UTF8)) sums = sr.ReadToEnd();
                string expected = UpdateCheck.ParseSha256Sums(sums, info.Asset.Name);
                if (!string.IsNullOrEmpty(expected))
                {
                    string actual;
                    using (var sha = SHA256.Create())
                    using (var fs = File.OpenRead(dest))
                        actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(dest); } catch { }
                        throw new Exception(Lang.T("SHA-256 verification failed: the downloaded file does not match SHA256SUMS.txt."));
                    }
                }
            }
            return dest;
        }

        public static void LaunchWindowsUpdate(string downloadedFile, int currentPid, string targetDir)
        {
            var name = Path.GetFileName(downloadedFile).ToLowerInvariant();
            if (name.EndsWith(".exe") && (name.Contains("setup") || name.Contains("installer")))
            {
                Process.Start(new ProcessStartInfo(downloadedFile) { UseShellExecute = true });
                return;
            }
            string workDir = Path.GetDirectoryName(downloadedFile);
            string stage = Path.Combine(workDir, "stage");
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            Directory.CreateDirectory(stage);
            if (name.EndsWith(".zip"))
            {
                ZipFile.ExtractToDirectory(downloadedFile, stage);
                var dirs = Directory.GetDirectories(stage);
                var files = Directory.GetFiles(stage);
                if (dirs.Length == 1 && files.Length == 0) stage = dirs[0];
            }
            else
            {
                File.Copy(downloadedFile, Path.Combine(stage, "RetroSync.exe"), true);
            }

            string script = Path.Combine(workDir, "apply-update.cmd");
            string exePath = Path.Combine(targetDir, "RetroSync.exe");
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("setlocal");
            sb.AppendLine("set PID=" + currentPid);
            sb.AppendLine("set /a TRIES=0");
            sb.AppendLine(":wait");
            sb.AppendLine("tasklist /FI \"PID eq %PID%\" 2>NUL | find /I \"%PID%\" >NUL");
            sb.AppendLine("if %ERRORLEVEL%==0 (");
            sb.AppendLine("  set /a TRIES+=1");
            sb.AppendLine("  if %TRIES% GEQ 30 goto copy");
            sb.AppendLine("  ping 127.0.0.1 -n 2 >NUL");
            sb.AppendLine("  goto wait");
            sb.AppendLine(")");
            sb.AppendLine(":copy");
            sb.AppendLine("xcopy /E /Y /Q \"" + stage + "\\*\" \"" + targetDir + "\\\" >NUL");
            sb.AppendLine("start \"\" \"" + exePath + "\"");
            sb.AppendLine("rd /S /Q \"" + workDir + "\" >NUL 2>&1");
            File.WriteAllText(script, sb.ToString(), Encoding.Default);

            Process.Start(new ProcessStartInfo("cmd.exe", "/C \"" + script + "\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
    }

    // Dark modal dialog showing changelog, download progress, and install/skip/later actions.
    class UpdateDialog : DarkForm
    {
        readonly UpdateInfo info;
        readonly DarkButton installBtn, laterBtn, skipBtn, webBtn;
        readonly DarkProgress bar;
        readonly Label statusLbl;
        bool busy, cancelReq;

        public bool SkipRequested { get; private set; }
        public bool ExitForInstall { get; private set; }

        public UpdateDialog(UpdateInfo info) : base("Update available", 620, 470)
        {
            this.info = info;
            string ver = (info.Tag ?? "").TrimStart('v', 'V');
            Ui.Label(this, Lang.F("RetroSync {0} is available (you have {1}).", ver, Program.Version), Theme.S15, Theme.Text, 20, 18, 580, 26);
            string sub = info.Asset != null
                ? Lang.F("Package: {0} ({1})", info.Asset.Name, Util.Size(info.Asset.Size)) + (string.IsNullOrEmpty(info.Sha256SumsUrl) ? "" : " · SHA-256")
                : Lang.T("Your settings and history are kept when you update.");
            Ui.Label(this, sub, Theme.F12, Theme.Muted, 20, 46, 580, 20);

            var notes = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                BackColor = Theme.Field, ForeColor = Theme.TextSoft, Font = Theme.F125, WordWrap = true,
                Location = new Point(20, 74), Size = new Size(580, 268),
                Text = string.IsNullOrWhiteSpace(info.Notes) ? Lang.T("No release notes provided.") : info.Notes.Replace("\r\n", "\n").Replace("\n", "\r\n")
            };
            notes.HandleCreated += (s, e) => Theme.DarkScrollbars(notes);
            Controls.Add(notes);

            statusLbl = Ui.Label(this, "", Theme.F12, Theme.Muted, 20, 352, 580, 20);
            bar = new DarkProgress { Location = new Point(20, 376), Size = new Size(580, 8), Visible = false };
            Controls.Add(bar);

            var footer = new Panel { Location = new Point(0, ClientSize.Height - 60), Size = new Size(ClientSize.Width, 60), BackColor = Theme.Content };
            Controls.Add(footer);

            webBtn = new DarkButton(Lang.T("Release page"), BtnKind.Ghost, Ico.Link, true) { BackColor = Theme.Content };
            webBtn.Location = new Point(16, 16);
            webBtn.Click += (s, e) => { if (Demo.UpdatePreview) { statusLbl.Text = Lang.T("Preview mode: the release page is not opened."); return; } try { Process.Start(info.Url); } catch { } };
            footer.Controls.Add(webBtn);

            laterBtn = new DarkButton(Lang.T("Later")) { BackColor = Theme.Content };
            laterBtn.Click += (s, e) => { if (busy) cancelReq = true; else { DialogResult = DialogResult.Cancel; Close(); } };

            skipBtn = new DarkButton(Lang.T("Skip this version")) { BackColor = Theme.Content };
            skipBtn.Click += (s, e) => { SkipRequested = true; DialogResult = DialogResult.No; Close(); };

            string primaryText = info.Asset == null ? Lang.T("Open download page")
                : (Theme.IsWindows || Demo.UpdatePreview) ? Lang.T("Download and install")
                : Lang.T("Download archive");
            installBtn = new DarkButton(primaryText, BtnKind.Primary, Ico.Download) { BackColor = Theme.Content };
            installBtn.Click += (s, e) => StartDownload();

            int rx = ClientSize.Width - 16;
            foreach (var b in new[] { installBtn, skipBtn, laterBtn })
            {
                b.Width = Math.Max(90, b.PreferredWidth);
                rx -= b.Width;
                b.Location = new Point(rx, 14);
                rx -= 8;
                footer.Controls.Add(b);
            }
        }

        // --demo-update: animated progress only; no network access and no file is created, replaced or launched.
        void SimulateDownload()
        {
            busy = true; cancelReq = false;
            installBtn.Enabled = false; skipBtn.Enabled = false;
            laterBtn.Text = Lang.T("Cancel"); laterBtn.Width = Math.Max(90, laterBtn.PreferredWidth);
            bar.Visible = true; bar.Value = 0;
            statusLbl.ForeColor = Theme.TextSoft;
            statusLbl.Text = Lang.T("Starting download…");
            long total = info.Asset != null && info.Asset.Size > 0 ? info.Asset.Size : 1183744;
            int pct = 0;
            var t = new Timer { Interval = 90 };
            t.Tick += (s, e) =>
            {
                if (cancelReq) { t.Stop(); t.Dispose(); busy = false; statusLbl.Text = Lang.T("Download cancelled."); installBtn.Enabled = true; skipBtn.Enabled = true; laterBtn.Text = Lang.T("Later"); laterBtn.Width = Math.Max(90, laterBtn.PreferredWidth); return; }
                pct = Math.Min(100, pct + 4);
                bar.Value = pct;
                statusLbl.Text = pct < 92
                    ? Lang.F("Preview: simulated download… {0} / {1}", Util.Size(total * pct / 100), Util.Size(total))
                    : Lang.T("Preview: verifying SHA-256 checksum…");
                if (pct >= 100)
                {
                    t.Stop(); t.Dispose(); busy = false;
                    bar.Value = 100;
                    statusLbl.ForeColor = Theme.Ok;
                    statusLbl.Text = Lang.T("Preview mode: download and installation simulated. No file was downloaded, changed or installed.");
                    installBtn.Enabled = true; skipBtn.Enabled = true;
                    laterBtn.Text = Lang.T("Close"); laterBtn.Width = Math.Max(90, laterBtn.PreferredWidth);
                }
            };
            t.Start();
        }

        void StartDownload()
        {
            if (busy) return;
            if (Demo.UpdatePreview) { SimulateDownload(); return; }
            if (info.Asset == null)
            {
                try { Process.Start(info.Url); } catch { }
                DialogResult = DialogResult.OK; Close();
                return;
            }
            busy = true; cancelReq = false;
            installBtn.Enabled = false; skipBtn.Enabled = false;
            laterBtn.Text = Lang.T("Cancel"); laterBtn.Width = Math.Max(90, laterBtn.PreferredWidth);
            bar.Visible = true; bar.Value = 0;
            statusLbl.ForeColor = Theme.TextSoft;
            statusLbl.Text = Lang.T("Starting download…");

            Task.Factory.StartNew(() => UpdateInstaller.DownloadAndVerify(
                info,
                (pct, msg) => BeginInvoke(new Action(() => { if (pct >= 0) bar.Value = pct; statusLbl.Text = msg; })),
                () => cancelReq
            )).ContinueWith(t =>
            {
                busy = false;
                if (t.IsFaulted)
                {
                    var ex = MainWindow.Root(t.Exception);
                    if (t.Exception.InnerException is OperationCanceledException)
                    {
                        statusLbl.Text = Lang.T("Download cancelled.");
                    }
                    else
                    {
                        statusLbl.ForeColor = Theme.Bad;
                        statusLbl.Text = ex;
                    }
                    installBtn.Enabled = true; skipBtn.Enabled = true;
                    laterBtn.Text = Lang.T("Later"); laterBtn.Width = Math.Max(90, laterBtn.PreferredWidth);
                    return;
                }
                string file = t.Result;
                if (Theme.IsWindows)
                {
                    try
                    {
                        statusLbl.Text = Lang.T("Launching update…");
                        UpdateInstaller.LaunchWindowsUpdate(file, Process.GetCurrentProcess().Id, SettingsStore.ExeDir);
                        ExitForInstall = true;
                        DialogResult = DialogResult.Yes;
                        Close();
                    }
                    catch (Exception ex)
                    {
                        statusLbl.ForeColor = Theme.Bad;
                        statusLbl.Text = ex.Message;
                        installBtn.Enabled = true; skipBtn.Enabled = true;
                    }
                }
                else
                {
                    statusLbl.ForeColor = Theme.Ok;
                    statusLbl.Text = Lang.F("Saved to {0}", file);
                    installBtn.Enabled = true;
                    laterBtn.Text = Lang.T("Close"); laterBtn.Width = Math.Max(90, laterBtn.PreferredWidth);
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}
