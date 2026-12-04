using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// In-app update check, new in 2.6: reads the latest release of the public GitHub repository and
// recommends the download page when it is newer. Nothing is downloaded or installed automatically.
namespace RetroSync
{
    class UpdateInfo
    {
        public string Tag = "", Name = "", Url = "", Notes = "";
        public bool Newer;
        public string Error;
    }

    static class UpdateCheck
    {
        public const string Repo = "aleksejsgx/RetroSync";
        public static string ReleasesPage { get { return "https://github.com/" + Repo + "/releases"; } }
        static string Api { get { return "https://api.github.com/repos/" + Repo + "/releases/latest"; } }

        public static UpdateInfo Check(int timeoutMs = 8000)
        {
            var res = new UpdateInfo();
            try
            {
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }   // TLS 1.2 on .NET 4.x
                var rq = (HttpWebRequest)WebRequest.Create(Api);
                rq.UserAgent = "RetroSync/" + Program.Version;
                rq.Accept = "application/vnd.github+json";
                rq.Timeout = timeoutMs; rq.ReadWriteTimeout = timeoutMs;
                string json;
                using (var rs = (HttpWebResponse)rq.GetResponse())
                using (var sr = new StreamReader(rs.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                object v;
                if (d.TryGetValue("tag_name", out v) && v != null) res.Tag = v.ToString();
                if (d.TryGetValue("name", out v) && v != null) res.Name = v.ToString();
                if (d.TryGetValue("html_url", out v) && v != null) res.Url = v.ToString();
                if (d.TryGetValue("body", out v) && v != null) res.Notes = v.ToString();
                if (string.IsNullOrEmpty(res.Url)) res.Url = ReleasesPage;
                res.Newer = IsNewer(res.Tag, Program.Version);
            }
            catch (WebException e)
            {
                var hr = e.Response as HttpWebResponse;
                res.Error = hr != null && hr.StatusCode == HttpStatusCode.NotFound ? "no release published yet" : e.Message;
            }
            catch (Exception e) { res.Error = e.Message; }
            return res;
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
}
