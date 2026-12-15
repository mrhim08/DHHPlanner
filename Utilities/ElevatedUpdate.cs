using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Xml;

namespace MissionPlanner.Utilities
{
    /// <summary>
    /// The update when the install folder can only be written by admins: the app runs itself again as admin with
    /// /update (or /updatebeta) and its pid, which the new process waits on, and quits. The release comes from the
    /// locations in the install folder's config, never from an argument.
    /// </summary>
    public static class ElevatedUpdate
    {
        private const int ErrorCancelled = 1223;
        private const string PidPrefix = "--pid=";

        public static bool Needed(bool writable, bool admin, bool mono)
        {
            return !writable && !admin && !mono;
        }

        public static ProcessStartInfo StartInfo(string exe, bool beta, int pid)
        {
            return new ProcessStartInfo(exe, (beta ? "/updatebeta" : "/update") + " " + PidPrefix + pid)
            {
                Verb = "runas",
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exe)
            };
        }

        /// <summary>False when the user said No to the Windows prompt.</summary>
        public static bool TryStart(ProcessStartInfo info, Func<ProcessStartInfo, Process> start)
        {
            try
            {
                start(info);
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return false;
            }
        }

        /// <summary>The pid of the app that asked for the update, from --pid=.</summary>
        public static int? PlannerPid(string[] args)
        {
            foreach (var arg in args)
            {
                if (arg.StartsWith(PidPrefix, StringComparison.Ordinal) &&
                    int.TryParse(arg.Substring(PidPrefix.Length), out var pid))
                    return pid;
            }

            return null;
        }

        /// <summary>
        /// Opens the app again as the signed-in user, through Explorer, as the Updater does; for an admin run of the
        /// update that ended before the Updater started.
        /// </summary>
        public static void RestartAsUser(string exe)
        {
            try
            {
                // by full path: the shell looks in the app's folder first for a bare name
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, "\"" + exe + "\"")
                {
                    WorkingDirectory = Path.GetDirectoryName(exe)
                });
            }
            catch
            {
                // nothing more to try; the user starts it
            }
        }

        /// <summary>
        /// A log file the older Updater's admin run left that this user can't write (log4net would never log again):
        /// renamed, its text kept, to a name the roll-over doesn't use. Null when there was nothing to do, it is in
        /// use, or it can't be renamed; never throws.
        /// </summary>
        public static string FreeLog(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                try
                {
                    using (new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                        return null;
                }
                catch (UnauthorizedAccessException)
                {
                }

                var name = Path.GetFileNameWithoutExtension(path);
                var extension = Path.GetExtension(path);
                for (var i = 0; i < 100; i++)
                {
                    var moved = Path.Combine(Path.GetDirectoryName(path),
                        name + "-old" + (i == 0 ? "" : "-" + i) + extension);
                    if (File.Exists(moved))
                        continue;
                    File.Move(path, moved);
                    return moved;
                }
            }
            catch
            {
                // in use by another process, or not ours to rename: log4net copes
            }

            return null;
        }

        /// <summary>
        /// A copy of the log4net config whose file appenders write to this file; the original is left as it is.
        /// </summary>
        public static XmlElement UpdateLogConfig(XmlElement log4net, string file)
        {
            var copy = (XmlElement) log4net.CloneNode(true);
            foreach (XmlElement node in copy.SelectNodes(".//appender/file"))
                node.SetAttribute("value", file);
            return copy;
        }

        public static bool IsAdmin()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Waits for the app with this pid to exit; true when it has, or when it isn't this app any more (the pid was
        /// used again by another program).
        /// </summary>
        public static bool WaitForExit(int pid, TimeSpan timeout)
        {
            try
            {
                using (var planner = Process.GetProcessById(pid))
                using (var self = Process.GetCurrentProcess())
                {
                    if (!string.Equals(planner.ProcessName, self.ProcessName, StringComparison.OrdinalIgnoreCase))
                        return true;

                    return planner.WaitForExit((int) timeout.TotalMilliseconds);
                }
            }
            catch
            {
                // no such process: it has exited
                return true;
            }
        }
    }
}
