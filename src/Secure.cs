// Private, on-device storage helpers.
// Everything sensitive (clipboard history, connector tokens, app settings for new features) lives in
// %LOCALAPPDATA%\GlassReminders — a per-user folder that OneDrive does not sync — and is encrypted
// with Windows DPAPI, so only this Windows account on this PC can read it.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace GlassReminders
{
    public static class Secure
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RUBEN.GlassReminders.v1");

        public static string Dir
        {
            get
            {
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassReminders");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static byte[] Protect(string text)
        {
            return ProtectedData.Protect(Encoding.UTF8.GetBytes(text ?? ""), Entropy, DataProtectionScope.CurrentUser);
        }

        public static string Unprotect(byte[] blob)
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, Entropy, DataProtectionScope.CurrentUser));
        }

        // Encrypted JSON file: <name>.dat
        public static T Load<T>(string name) where T : class, new()
        {
            try
            {
                var f = Path.Combine(Dir, name + ".dat");
                if (File.Exists(f))
                {
                    var o = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<T>(Unprotect(File.ReadAllBytes(f)));
                    if (o != null) return o;
                }
            }
            catch { }
            return new T();
        }

        public static void Save(string name, object value)
        {
            try
            {
                var f = Path.Combine(Dir, name + ".dat");
                var tmp = f + ".tmp";
                File.WriteAllBytes(tmp, Protect(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(value)));
                if (File.Exists(f)) File.Replace(tmp, f, null); else File.Move(tmp, f);
            }
            catch { }
        }

        public static void Delete(string name)
        {
            try { File.Delete(Path.Combine(Dir, name + ".dat")); } catch { }
        }
    }
}
