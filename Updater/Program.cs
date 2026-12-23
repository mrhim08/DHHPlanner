using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using MissionPlanner.Utilities;

namespace Updater
{
    internal static class Program
    {
        private static bool MAC = false;

        // given to the copy of the updater started as admin, so it doesn't ask again
        private const string ElevatedArg = "--elevated";

        // the planner's file on the update (--result=<path>), which the copy started as admin adds "elevated" to, for the
        // planner's usage statistics as it next starts (AppRuns)
        private const string ResultArg = "--result=";

        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        private static void Main(string[] args)
        {
            bool elevated = args.Contains(ElevatedArg);

            OperatingSystem os = Environment.OSVersion;

            Console.WriteLine(os.VersionString.ToString());

            if (os.VersionString.ToString().ToUpper().Contains("UNIX"))
            {
                MAC = true;
            }

            string path = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

            // one Updater at a time in this folder
            var turn = UpdateSwap.Turn(path);
            if (turn == null)
            {
                Console.WriteLine("Another update of DHHPlanner is already running.");
                return;
            }

            if (elevated)
                NoteElevated(args);

            // the planner holds its files (open .pdb files can't be moved) until it has exited
            if (!WaitForPlannerExit(args, path))
            {
                // given back before the wait: a window left open must not keep a later update out
                turn.Dispose();
                Console.WriteLine("DHHPlanner is still running. Close it, then update again.");
                WaitForKey();
                return;
            }

            // give 1 second grace
            System.Threading.Thread.Sleep(1000);

            var swap = new UpdateSwap(path, Console.WriteLine);
            var outcome = swap.Run();

            // given back here, not after the waits for a key: a window left open must not keep a later update out, and
            // the copy started as admin below needs the turn
            turn.Dispose();

            // The updater runs as the user, which the install folder normally allows. Where it refuses, ask once
            // to do it as admin; everything is put back, so that copy does the whole update.
            if (outcome == UpdateSwap.Outcome.PutBack && swap.AccessDenied && !elevated && !MAC &&
                RestartElevated(args, path))
                return;

            if (outcome == UpdateSwap.Outcome.Damaged)
            {
                Console.WriteLine();
                Console.WriteLine("The update failed, and these files could not be put back:");
                foreach (var file in swap.NotPutBack)
                    Console.WriteLine("  " + file);
                Console.WriteLine("Run DHHPlanner-Installer.msi to install DHHPlanner again before you use it.");
                WaitForKey();
                return;
            }

            if (outcome == UpdateSwap.Outcome.PutBack)
            {
                Console.WriteLine();
                Console.WriteLine("The update failed, and the previous version is back. Update again later.");
                Console.WriteLine("If DHHPlanner doesn't open, run DHHPlanner-Installer.msi to install it again.");
            }

            OpenPlanner(path, elevated);

            if (outcome == UpdateSwap.Outcome.PutBack)
                WaitForKey();
        }

        private static void OpenPlanner(string path, bool elevated)
        {
            try
            {
                System.Diagnostics.Process P = new System.Diagnostics.Process();
                if (MAC)
                {
                    P.StartInfo.WorkingDirectory = path;
                    P.StartInfo.FileName = "mono";
                    P.StartInfo.Arguments =
                        " \"" + Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) +
                        Path.DirectorySeparatorChar + "MissionPlanner.exe\"";
                }
                else if (elevated || RunningAsAdmin())
                {
                    // Through Explorer, which starts it as the signed-in user rather than as admin. Also when this
                    // updater was started by a planner running as admin, so the planner doesn't stay that way.
                    P.StartInfo.WorkingDirectory = path;
                    // by full path: the shell looks in the app's folder first for a bare name
                    P.StartInfo.FileName = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    P.StartInfo.Arguments = "\"" + Path.Combine(path, "MissionPlanner.exe") + "\"";
                }
                else
                {
                    P.StartInfo.WorkingDirectory = path;
                    P.StartInfo.FileName = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) +
                                           Path.DirectorySeparatorChar + "MissionPlanner.exe";
                    P.StartInfo.Arguments = "";
                }

                Console.WriteLine("Opening DHHPlanner: " + P.StartInfo.FileName + " " + P.StartInfo.Arguments);
                P.Start();
            }
            catch (Exception ex)
            {
                // likely the file isn't there
                Console.WriteLine("DHHPlanner could not be opened: " + ex.Message);
            }
        }

        /// <summary>Keeps the window open until a key is pressed, so its text can be read; no console, no wait.</summary>
        private static void WaitForKey()
        {
            Console.WriteLine("Press any key to close this window.");
            try
            {
                // not one pressed while the update ran
                while (Console.KeyAvailable)
                    Console.ReadKey(true);
                Console.ReadKey(true);
            }
            catch (InvalidOperationException)
            {
            }
            catch (IOException)
            {
            }
        }

        /// <summary>Adds "elevated" to the planner's file on the update, where it gave one.</summary>
        private static void NoteElevated(string[] args)
        {
            var arg = args.FirstOrDefault(a => a.StartsWith(ResultArg));
            if (arg == null)
                return;

            try
            {
                File.AppendAllText(arg.Substring(ResultArg.Length), Environment.NewLine + "elevated" + Environment.NewLine);
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.Message);
            }
        }

        /// <summary>Whether this process has admin rights (with UAC on, only when elevated).</summary>
        private static bool RunningAsAdmin()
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
        /// Starts this updater again as admin (Windows asks), with the same arguments; false when that is declined or
        /// can't be done.
        /// </summary>
        private static bool RestartElevated(string[] args, string path)
        {
            try
            {
                var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    string.Join(" ", args.Select(a => "\"" + a + "\"")) + " " + ElevatedArg)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = path
                };
                Console.WriteLine("The install folder needs admin to update: asking for it");
                Process.Start(start);
                return true;
            }
            catch (Exception ex)
            {
                // declined at the prompt (Win32Exception 1223), or no way to ask
                Console.WriteLine(ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Waits up to a minute in all for the planners to exit: the one given by --pid= and every other
        /// MissionPlanner.exe running from this folder (each holds files), or just those where no pid is given.
        /// A copy started after the last look isn't waited for. False when one still runs after that minute.
        /// </summary>
        private static bool WaitForPlannerExit(string[] args, string path)
        {
            int? requested = null;
            var pidArg = args.FirstOrDefault(a => a.StartsWith("--pid="));
            int pid;
            if (pidArg != null && int.TryParse(pidArg.Substring("--pid=".Length), out pid))
                requested = pid;

            var clock = Stopwatch.StartNew(); // not the system clock, which can be set back
            var skipped = new HashSet<int>(); // ones that can't be waited for
            while (true)
            {
                // asked again each round: another copy may have started
                var running = new List<KeyValuePair<int, string>>();
                foreach (var process in Process.GetProcessesByName("MissionPlanner"))
                {
                    using (process)
                    {
                        string exe = null;
                        try
                        {
                            exe = process.MainModule.FileName;
                        }
                        catch
                        {
                        } // can't read its path
                        running.Add(new KeyValuePair<int, string>(process.Id, exe));
                    }
                }

                Process planner = null;
                foreach (var id in MissionPlanner.Utilities.PlannerInstances.PidsToWait(requested, running, path))
                {
                    if (skipped.Contains(id))
                        continue;
                    Process candidate = null;
                    try
                    {
                        candidate = Process.GetProcessById(id);
                        if (!candidate.HasExited)
                        {
                            planner = candidate;
                            candidate = null; // kept
                            break;
                        }

                        if (id == requested)
                            requested = null; // gone: Windows may give its pid to another program
                    }
                    catch (Exception ex)
                    {
                        // gone already (ArgumentException), or no access
                        if (ex is ArgumentException)
                        {
                            if (id == requested)
                                requested = null;
                        }
                        else
                        {
                            Console.WriteLine("Can't wait for " + id + ": " + ex.Message);
                            skipped.Add(id);
                        }
                    }
                    finally
                    {
                        if (candidate != null)
                            candidate.Dispose();
                    }
                }

                if (planner == null)
                    return true;

                using (planner)
                {
                    var left = (int) Math.Max(0, 60000 - clock.ElapsedMilliseconds);
                    if (left == 0)
                        return false;

                    Console.WriteLine("Waiting for MissionPlanner (" + planner.Id + ") to exit");
                    try
                    {
                        if (planner.WaitForExit(left) && planner.Id == requested)
                            requested = null; // gone: Windows may give its pid to another program
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Can't wait for " + planner.Id + ": " + ex.Message);
                        skipped.Add(planner.Id);
                    }
                }
            }
        }
    }
}