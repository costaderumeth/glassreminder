// Task-done hook. Other programs (a build script, Claude Code, a terminal) tell the running app
// "this finished" by calling the exe again:
//     "Glass Reminders.exe" --done "Build finished"
//     "Glass Reminders.exe" --notify "Title" "Body"
//     "Glass Reminders.exe" --watch <process id or name> ["Label"]   (wiggle when that process exits)
// The second copy passes the command to the running one over a Windows named pipe and exits.
// The pipe is locked to the current Windows user: no network port, nothing reachable from other
// machines or other accounts on this PC.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace GlassReminders
{
    public static class Ipc
    {
        static string PipeName
        {
            get { return "GlassReminders-" + WindowsIdentity.GetCurrent().User.Value; }
        }

        // ---------------------------------------------------------------- client (second instance)
        public static bool Send(string[] args)
        {
            try
            {
                using (var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    c.Connect(1500);
                    var b = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(args));
                    c.Write(b, 0, b.Length);
                    c.Flush();
                }
                return true;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- server (running app)
        public static void Listen(Action<string[]> onCommand)
        {
            var t = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        var sec = new PipeSecurity();
                        sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
                        using (var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None, 4096, 4096, sec))
                        {
                            s.WaitForConnection();
                            var ms = new MemoryStream();
                            var buf = new byte[4096];
                            int n;
                            while ((n = s.Read(buf, 0, buf.Length)) > 0 && ms.Length < 64 * 1024) ms.Write(buf, 0, n);
                            var args = new JavaScriptSerializer().Deserialize<string[]>(Encoding.UTF8.GetString(ms.ToArray()));
                            if (args != null) onCommand(args);
                        }
                    }
                    catch { Thread.Sleep(500); }
                }
            }) { IsBackground = true, Name = "GlassReminders pipe" };
            t.Start();
        }

        // ---------------------------------------------------------------- process watcher
        // Calls onExit(label) when the process ends. Accepts a PID or a process name ("node", "msbuild.exe").
        public static string Watch(string target, string label, Action<string> onExit)
        {
            Process p = null;
            int pid;
            try
            {
                if (int.TryParse(target, out pid)) p = Process.GetProcessById(pid);
                else
                {
                    string name = Path.GetFileNameWithoutExtension(target);
                    p = Process.GetProcessesByName(name).OrderByDescending(x => { try { return x.StartTime; } catch { return DateTime.MinValue; } }).FirstOrDefault();
                }
            }
            catch { }
            if (p == null) return null;
            string lbl = string.IsNullOrEmpty(label) ? (SafeName(p) + " finished") : label;
            var t = new Thread(() => { try { p.WaitForExit(); } catch { } onExit(lbl); }) { IsBackground = true };
            t.Start();
            return SafeName(p);
        }

        static string SafeName(Process p) { try { return p.ProcessName; } catch { return "Task"; } }
    }
}
