// Optional direct Gmail connection through Google's official sign-in (OAuth 2.0 for desktop apps).
// - You sign in on Google's own page in your browser; this app never sees your password.
// - Uses PKCE + a one-time loopback address (127.0.0.1) to receive the sign-in result.
// - Asks only for "gmail.metadata": sender + subject, never the message body.
// - The refresh token is encrypted with Windows DPAPI in %LOCALAPPDATA%\GlassReminders\google.dat.
// - Talks only to Google's servers (accounts.google.com, oauth2.googleapis.com, gmail.googleapis.com).
// - Needs a Google Cloud "Desktop app" OAuth client ID (RUBEN creates this once; see README).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Threading;

namespace GlassReminders
{
    public class GoogleSecrets
    {
        public string ClientId { get; set; }
        public string ClientSecret { get; set; }   // Google issues one for desktop apps; it is not truly secret
        public string RefreshToken { get; set; }
        public string Email { get; set; }
    }

    public class GmailConnector
    {
        const string Scope = "https://www.googleapis.com/auth/gmail.metadata";
        public GoogleSecrets S;
        public string Status = "Not connected";
        public event Action<FeedItem> Arrived;
        public event Action StatusChanged;
        readonly Dispatcher ui;
        readonly JavaScriptSerializer js = new JavaScriptSerializer();
        readonly HashSet<string> seen = new HashSet<string>();
        string accessToken; DateTime accessExpiry;
        DispatcherTimer timer; bool seeded, busy;

        public GmailConnector(Dispatcher ui)
        {
            this.ui = ui;
            S = Secure.Load<GoogleSecrets>("google");
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
            if (!string.IsNullOrEmpty(S.RefreshToken)) { Status = "Connected" + (S.Email != null ? " as " + S.Email : ""); StartPolling(); }
        }

        public bool Connected { get { return !string.IsNullOrEmpty(S.RefreshToken); } }

        void SetStatus(string s) { Status = s; ui.BeginInvoke(new Action(() => { if (StatusChanged != null) StatusChanged(); })); }

        public void Connect(string clientId, string clientSecret)
        {
            S.ClientId = (clientId ?? "").Trim(); S.ClientSecret = (clientSecret ?? "").Trim();
            if (S.ClientId.Length == 0) { SetStatus("Enter a Google OAuth client ID first."); return; }
            Secure.Save("google", S);
            new Thread(SignIn) { IsBackground = true }.Start();
        }

        public void Disconnect()
        {
            var token = S.RefreshToken;
            S.RefreshToken = null; S.Email = null; accessToken = null;
            Secure.Save("google", S);
            if (timer != null) timer.Stop();
            SetStatus("Not connected");
            if (!string.IsNullOrEmpty(token))
                ThreadPool.QueueUserWorkItem(_ => { try { Post("https://oauth2.googleapis.com/revoke", "token=" + Uri.EscapeDataString(token)); } catch { } });
        }

        void SignIn()
        {
            try
            {
                SetStatus("Waiting for you to sign in in your browser…");
                var verifier = B64(RandomBytes(32));
                var challenge = B64(SHA256.Create().ComputeHash(Encoding.ASCII.GetBytes(verifier)));
                var state = B64(RandomBytes(16));
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                string redirect = "http://127.0.0.1:" + port + "/";
                string url = "https://accounts.google.com/o/oauth2/v2/auth?response_type=code&access_type=offline&prompt=consent"
                    + "&client_id=" + Uri.EscapeDataString(S.ClientId) + "&redirect_uri=" + Uri.EscapeDataString(redirect)
                    + "&scope=" + Uri.EscapeDataString(Scope + " email") + "&code_challenge=" + challenge + "&code_challenge_method=S256&state=" + state;
                Process.Start(url);

                string code = null;
                var deadline = DateTime.Now.AddMinutes(5);
                while (code == null && DateTime.Now < deadline)
                {
                    if (!listener.Pending()) { Thread.Sleep(100); continue; }
                    using (var c = listener.AcceptTcpClient())
                    using (var ns = c.GetStream())
                    {
                        var reader = new StreamReader(ns);
                        var line = reader.ReadLine() ?? "";
                        var q = line.Split(' ').Skip(1).FirstOrDefault() ?? "";
                        var qs = Query(q);
                        bool ok = qs.ContainsKey("code") && qs.ContainsKey("state") && qs["state"] == state;
                        var html = ok ? "<h2 style='font-family:Segoe UI'>Connected. You can close this tab.</h2>" : "<h2 style='font-family:Segoe UI'>Sign-in was not completed.</h2>";
                        var resp = Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\n\r\n" + html);
                        ns.Write(resp, 0, resp.Length);
                        if (ok) code = qs["code"];
                        else if (qs.ContainsKey("error")) break;
                    }
                }
                listener.Stop();
                if (code == null) { SetStatus("Sign-in cancelled or timed out."); return; }

                var tok = js.Deserialize<Dictionary<string, object>>(Post("https://oauth2.googleapis.com/token",
                    "grant_type=authorization_code&code=" + Uri.EscapeDataString(code) + "&redirect_uri=" + Uri.EscapeDataString(redirect)
                    + "&client_id=" + Uri.EscapeDataString(S.ClientId) + (S.ClientSecret.Length > 0 ? "&client_secret=" + Uri.EscapeDataString(S.ClientSecret) : "")
                    + "&code_verifier=" + verifier));
                if (!tok.ContainsKey("refresh_token")) { SetStatus("Google didn't return a token."); return; }
                S.RefreshToken = (string)tok["refresh_token"];
                accessToken = (string)tok["access_token"];
                accessExpiry = DateTime.UtcNow.AddSeconds(Convert.ToDouble(tok["expires_in"]) - 60);
                try
                {
                    var prof = js.Deserialize<Dictionary<string, object>>(Get("https://gmail.googleapis.com/gmail/v1/users/me/profile"));
                    S.Email = prof["emailAddress"] as string;
                }
                catch { }
                Secure.Save("google", S);
                SetStatus("Connected" + (S.Email != null ? " as " + S.Email : ""));
                ui.BeginInvoke(new Action(StartPolling));
            }
            catch (Exception e) { SetStatus("Sign-in failed: " + e.Message); }
        }

        void StartPolling()
        {
            if (timer == null)
            {
                timer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(60) };
                timer.Tick += delegate { Poll(); };
            }
            timer.Start();
            Poll();
        }

        void Poll()
        {
            if (busy || !Connected) return;
            busy = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var fresh = new List<FeedItem>();
                try
                {
                    var list = js.Deserialize<Dictionary<string, object>>(Get("https://gmail.googleapis.com/gmail/v1/users/me/messages?labelIds=INBOX&labelIds=UNREAD&maxResults=10"));
                    object msgs;
                    if (list.TryGetValue("messages", out msgs))
                        foreach (Dictionary<string, object> m in (System.Collections.ArrayList)msgs)
                        {
                            var id = (string)m["id"];
                            if (seen.Contains(id)) continue;
                            seen.Add(id);
                            if (!seeded) continue;
                            var full = js.Deserialize<Dictionary<string, object>>(Get("https://gmail.googleapis.com/gmail/v1/users/me/messages/" + id + "?format=metadata&metadataHeaders=From&metadataHeaders=Subject"));
                            string from = "", subject = "";
                            foreach (Dictionary<string, object> h in (System.Collections.ArrayList)((Dictionary<string, object>)full["payload"])["headers"])
                            {
                                if ((string)h["name"] == "From") from = (string)h["value"];
                                if ((string)h["name"] == "Subject") subject = (string)h["value"];
                            }
                            int lt = from.IndexOf('<'); if (lt > 0) from = from.Substring(0, lt).Trim().Trim('"');
                            fresh.Add(new FeedItem { App = "Gmail", Title = from, Body = subject, Service = Feed.ServiceFor("Gmail") });
                        }
                    seeded = true;
                }
                catch (WebException e)
                {
                    var r = e.Response as HttpWebResponse;
                    if (r != null && (r.StatusCode == HttpStatusCode.Unauthorized || r.StatusCode == HttpStatusCode.BadRequest)) { accessToken = null; }
                }
                catch { }
                ui.BeginInvoke(new Action(() => { busy = false; foreach (var f in fresh) if (Arrived != null) Arrived(f); }));
            });
        }

        string Token()
        {
            if (accessToken != null && DateTime.UtcNow < accessExpiry) return accessToken;
            var tok = js.Deserialize<Dictionary<string, object>>(Post("https://oauth2.googleapis.com/token",
                "grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(S.RefreshToken) + "&client_id=" + Uri.EscapeDataString(S.ClientId)
                + (string.IsNullOrEmpty(S.ClientSecret) ? "" : "&client_secret=" + Uri.EscapeDataString(S.ClientSecret))));
            accessToken = (string)tok["access_token"];
            accessExpiry = DateTime.UtcNow.AddSeconds(Convert.ToDouble(tok["expires_in"]) - 60);
            return accessToken;
        }

        string Get(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Headers["Authorization"] = "Bearer " + Token();
            req.Timeout = 15000;
            using (var r = req.GetResponse()) using (var sr = new StreamReader(r.GetResponseStream())) return sr.ReadToEnd();
        }

        static string Post(string url, string form)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST"; req.ContentType = "application/x-www-form-urlencoded"; req.Timeout = 15000;
            var b = Encoding.ASCII.GetBytes(form);
            using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
            using (var r = req.GetResponse()) using (var sr = new StreamReader(r.GetResponseStream())) return sr.ReadToEnd();
        }

        static Dictionary<string, string> Query(string pathAndQuery)
        {
            var d = new Dictionary<string, string>();
            int i = pathAndQuery.IndexOf('?');
            if (i < 0) return d;
            foreach (var kv in pathAndQuery.Substring(i + 1).Split('&'))
            {
                var p = kv.Split(new[] { '=' }, 2);
                if (p.Length == 2) d[Uri.UnescapeDataString(p[0])] = Uri.UnescapeDataString(p[1].Replace('+', ' '));
            }
            return d;
        }

        static byte[] RandomBytes(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }
        static string B64(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
    }
}
