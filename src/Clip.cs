// Clipboard history + on-device letter formatting.
// History is kept in %LOCALAPPDATA%\GlassReminders\clipboard.dat, encrypted with Windows DPAPI.
// Text copied from password managers (which mark it "do not record") is never saved.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;

namespace GlassReminders
{
    public class ClipItem
    {
        public string Id { get; set; }
        public string Text { get; set; }
        public string At { get; set; }      // ISO time
        public bool Pinned { get; set; }
    }

    public class ClipStore
    {
        public List<ClipItem> Items { get; set; }
        public ClipStore() { Items = new List<ClipItem>(); }
    }

    public class ClipWatcher
    {
        public const int MaxItems = 60, MaxChars = 20000;
        public ClipStore Store;
        public bool Paused;
        public event Action Changed;
        string lastSelfCopy;

        public ClipWatcher() { Store = Secure.Load<ClipStore>("clipboard"); if (Store.Items == null) Store.Items = new List<ClipItem>(); }

        public void Attach(IntPtr hwnd)
        {
            AddClipboardFormatListener(hwnd);
            HwndSource.FromHwnd(hwnd).AddHook(Hook);
        }

        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x031D /*WM_CLIPBOARDUPDATE*/) OnClipboard();
            return IntPtr.Zero;
        }

        void OnClipboard()
        {
            if (Paused) return;
            try
            {
                var d = System.Windows.Clipboard.GetDataObject();
                if (d == null || !d.GetDataPresent(DataFormats.UnicodeText)) return;
                // Respect "don't record me" markers used by password managers and Windows itself.
                if (d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || d.GetDataPresent("Clipboard Viewer Ignore")) return;
                if (d.GetDataPresent("CanIncludeInClipboardHistory"))
                {
                    var o = d.GetData("CanIncludeInClipboardHistory") as System.IO.MemoryStream;
                    if (o != null && o.Length >= 4 && BitConverter.ToInt32(o.ToArray(), 0) == 0) return;
                }
                var text = d.GetData(DataFormats.UnicodeText) as string;
                if (string.IsNullOrWhiteSpace(text)) return;
                if (text.Length > MaxChars) text = text.Substring(0, MaxChars);
                if (text == lastSelfCopy) { lastSelfCopy = null; return; }
                Add(text);
            }
            catch { /* clipboard busy: skip */ }
        }

        public void Add(string text)
        {
            Store.Items.RemoveAll(i => i.Text == text && !i.Pinned);
            if (Store.Items.Any(i => i.Text == text)) return;
            Store.Items.Insert(0, new ClipItem { Id = Guid.NewGuid().ToString("N"), Text = text, At = DateTime.Now.ToString("s") });
            var extra = Store.Items.Where(i => !i.Pinned).Skip(MaxItems).ToList();
            foreach (var e in extra) Store.Items.Remove(e);
            Save();
        }

        public void CopyBack(string text)
        {
            lastSelfCopy = text;
            for (int i = 0; i < 5; i++) { try { System.Windows.Clipboard.SetText(text); return; } catch { System.Threading.Thread.Sleep(40); } }
        }

        public void Remove(ClipItem i) { Store.Items.Remove(i); Save(); }
        public void Clear() { Store.Items.RemoveAll(i => !i.Pinned); Save(); }
        public void Save() { Secure.Save("clipboard", Store); if (Changed != null) Changed(); }

        [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    }

    // ------------------------------------------------------------------ formatter (runs on this PC only)
    public static class LetterFormatter
    {
        static readonly Regex Greeting = new Regex(@"^\s*(dear|hi|hello|hey|good (morning|afternoon|evening)|greetings)\b[^\n]{0,40}?[,!:.-]?\s*$", RegexOptions.IgnoreCase);
        static readonly Regex SignOff = new Regex(@"^\s*(thanks|thank you|many thanks|regards|best|best regards|kind regards|warm regards|cheers|sincerely|yours sincerely|yours faithfully|yours truly|talk soon|love)\b[^\n]{0,20}[,!.]?\s*$", RegexOptions.IgnoreCase);

        // kind: "email" | "letter" | "note"
        public static string Format(string raw, string kind, string recipient, string sender)
        {
            recipient = (recipient ?? "").Trim();
            sender = (sender ?? "").Trim();
            var paras = Paragraphs(raw);

            // Drop the text's own greeting / sign-off, we write fresh ones.
            if (paras.Count > 0 && Greeting.IsMatch(paras[0].Split('\n')[0]) && paras[0].Length < 60) paras.RemoveAt(0);
            for (int i = paras.Count - 1; i >= 0 && i >= paras.Count - 3; i--)
                if (SignOff.IsMatch(paras[i]) && paras.Skip(i + 1).All(x => x.Length < 40)) { paras.RemoveRange(i, paras.Count - i); break; }
            if (paras.Count > 1 && sender.Length > 0 && paras[paras.Count - 1].Length < 25 && paras[paras.Count - 1].IndexOf(sender, StringComparison.OrdinalIgnoreCase) >= 0) paras.RemoveAt(paras.Count - 1);
            paras = paras.Select(CleanSentence).Where(p => p.Length > 0).ToList();
            if (paras.Count == 0) paras.Add("");
            var body = new StringBuilder();
            for (int i = 0; i < paras.Count; i++)
                body.Append(i == 0 ? "" : paras[i].StartsWith("• ") ? "\n" : "\n\n").Append(paras[i]);   // keep lists under their lead-in line
            var bodyText = body.ToString();
            var sb = new StringBuilder();
            string who = sender.Length > 0 ? sender : "[Your name]";

            if (kind == "email")
            {
                sb.Append("Subject: ").Append(Subject(paras[0])).Append("\n\n");
                sb.Append(recipient.Length > 0 ? "Dear " + recipient + "," : "Dear Sir or Madam,").Append("\n\n");
                sb.Append("I hope this message finds you well.\n\n");
                sb.Append(bodyText).Append("\n\n");
                sb.Append("Please let me know if you have any questions.\n\n");
                sb.Append("Kind regards,\n").Append(who);
            }
            else if (kind == "letter")
            {
                sb.Append(DateTime.Today.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)).Append("\n\n");
                sb.Append(recipient.Length > 0 ? "Dear " + recipient + "," : "Dear Sir or Madam,").Append("\n\n");
                sb.Append(bodyText).Append("\n\n");
                sb.Append(recipient.Length > 0 ? "Yours sincerely,\n" : "Yours faithfully,\n").Append(who);
            }
            else
            {
                if (recipient.Length > 0) sb.Append("Hi ").Append(recipient).Append(",\n\n");
                sb.Append(bodyText).Append("\n\n");
                sb.Append("Thanks,\n").Append(sender.Length > 0 ? sender : "[Your name]");
            }
            return sb.ToString();
        }

        // Re-flow hard-wrapped lines into paragraphs; keep bullet lists as lines.
        static List<string> Paragraphs(string raw)
        {
            var text = (raw ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ');
            var blocks = Regex.Split(text.Trim(), @"\n\s*\n");
            var outp = new List<string>();
            foreach (var b in blocks)
            {
                var lines = b.Split('\n').Select(l => Regex.Replace(l, @"[  ]{2,}", " ").Trim()).Where(l => l.Length > 0).ToList();
                var prose = new List<string>();
                var bullets = new List<string>();
                Action flushProse = () => { if (prose.Count > 0) { outp.Add(string.Join(" ", prose)); prose.Clear(); } };
                Action flushBullets = () => { if (bullets.Count > 0) { outp.Add(string.Join("\n", bullets)); bullets.Clear(); } };
                foreach (var l in lines)
                {
                    if (Regex.IsMatch(l, @"^([-*•·]|\d+[.)])\s")) { flushProse(); bullets.Add("• " + Regex.Replace(l, @"^([-*•·]|\d+[.)])\s+", "")); continue; }
                    flushBullets();
                    // greeting / sign-off lines stand alone so they can be replaced
                    if (Greeting.IsMatch(l) || SignOff.IsMatch(l)) { flushProse(); outp.Add(l); continue; }
                    prose.Add(l);
                }
                flushProse(); flushBullets();
            }
            return outp;
        }

        static string CleanSentence(string p)
        {
            if (p.StartsWith("• ")) return p;
            p = Regex.Replace(p, @"\s+([,.!?;:])", "$1");
            p = Regex.Replace(p, @"([,.!?;:])(?=[A-Za-z])", "$1 ");
            p = Regex.Replace(p, @"\bi\b", "I");
            p = Regex.Replace(p, @"\b(i)('m|'ll|'ve|'d)\b", m => "I" + m.Groups[2].Value, RegexOptions.IgnoreCase);
            p = Regex.Replace(p, @"(^|[.!?]\s+)([a-z])", m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant());
            p = Regex.Replace(p, @"!{2,}", "!");
            p = Regex.Replace(p, @"\?{2,}", "?");
            p = Regex.Replace(p, @"\bu\b", "you");
            p = Regex.Replace(p, @"\b(pls|plz)\b", "please", RegexOptions.IgnoreCase);
            p = Regex.Replace(p, @"\bthx\b", "thanks", RegexOptions.IgnoreCase);
            p = p.Trim();
            if (p.Length > 0 && !".!?:)\"'".Contains(p[p.Length - 1])) p += ".";
            return p;
        }

        static string Subject(string first)
        {
            var s = Regex.Replace(first, @"^• ", "");
            var cut = Regex.Match(s, @"^[^.!?:\n]{1,80}");
            s = cut.Success ? cut.Value : s;
            var words = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Take(8).ToList();
            if (words.Count == 0) return "[Subject]";
            s = string.Join(" ", words).TrimEnd(',', ';', ':');
            return char.ToUpperInvariant(s[0]) + s.Substring(1);
        }
    }
}
