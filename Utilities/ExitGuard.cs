#if !LIB
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml;
using log4net;
using Microsoft.Diagnostics.Runtime;

namespace MissionPlanner.Utilities
{
    /// <summary>
    /// Ends the process when its windows have closed and it goes on running: a hang on the way out would leave the
    /// app running unseen, holding its files and links. Windows only.
    /// </summary>
    public static class ExitGuard
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(ExitGuard));

        private const int LookEveryMs = 500;
        private const int Looks = 40;

        // more than the steps of End may take together
        private const int EndWithinMs = 35000;

        private static int started;

        /// <summary>Starts watching, once the main window has closed. Later calls do nothing.</summary>
        public static void Start()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || Type.GetType("Mono.Runtime") != null)
                return;
            if (Interlocked.Exchange(ref started, 1) != 0)
                return;

            var over = new ManualResetEvent(false);
            Background("Exit guard", () =>
            {
                Watch();
                over.Set();
                End();
            });
            // started now: a hang that holds Windows' loader lock keeps new threads, so the steps of End, from starting
            Background("Exit guard limit", () =>
            {
                over.WaitOne();
                Thread.Sleep(EndWithinMs);
                Kill();
            });
        }

        /// <summary>
        /// Over once so many looks in a row saw no window. It counts looks, not the clock, so a laptop asleep in
        /// between doesn't use the time up.
        /// </summary>
        internal sealed class Countdown
        {
            private readonly int looks;
            private int without;

            public Countdown(int looks)
            {
                this.looks = looks;
            }

            public bool Look(bool windowShown)
            {
                without = windowShown ? 0 : without + 1;
                return without >= looks;
            }
        }

        private static void Watch()
        {
            var countdown = new Countdown(Looks);
            do
            {
                Thread.Sleep(LookEveryMs);
            } while (!countdown.Look(WindowShown()));
        }

        // each step on a thread of its own with a limit, so one that hangs or fails doesn't keep the next from running
        private static void End()
        {
            Step("Logging", 2000, () => log.Warn("DHHPlanner has closed, but is still running after " +
                                                 Looks * LookEveryMs / 1000 + " seconds, ending it"));

            var stacks = new List<string>();
            Step("Reading the stacks", 5000, () => ReadStacks(stacks));
            Step("Logging the stacks", 2000, () =>
            {
                lock (stacks)
                    log.Warn("What its threads are doing:" + Environment.NewLine +
                             string.Join(Environment.NewLine, stacks));
            });

            Step("Finishing", 10000, Program.Finish);
            Step("Waiting for the settings file", 6000, WaitForSettings);
            Step("Flushing the log", 2000, () =>
            {
                log.Warn("Ending the process");
                LogManager.Flush(1000);
            });
            Kill();
        }

        private static void Step(string name, int limitMs, Action step)
        {
            try
            {
                Background("Exit guard: " + name, () =>
                {
                    try
                    {
                        step();
                    }
                    catch (Exception ex)
                    {
                        log.Warn(name + " failed", ex);
                    }
                }).Join(limitMs);
            }
            catch (Exception)
            {
                // no thread to be had: on to the next step
            }
        }

        private static Thread Background(string name, Action run)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    run();
                }
                catch (Exception)
                {
                    // nothing may leave the thread
                }
            }) {IsBackground = true, Name = name};
            thread.Start();
            return thread;
        }

        private static void Kill()
        {
            // not Environment.Exit, which can hang as the main thread did
            Process.GetCurrentProcess().Kill();
        }

        // the managed threads' stacks, a line per thread as each is read, so a hang halfway leaves those before it
        private static void ReadStacks(List<string> stacks)
        {
            using (var target = DataTarget.AttachToProcess(Process.GetCurrentProcess().Id, 5000, AttachFlag.Passive))
            {
                // its default is Microsoft's symbol servers; this app asks nobody
                target.SymbolLocator.SymbolPath = "";
                var clr = target.ClrVersions[0];
                // the debugging library beside the running CLR; without it ClrMD would ask a symbol server
                var dac = clr.LocalMatchingDac;
                if (string.IsNullOrEmpty(dac) || !File.Exists(dac))
                {
                    lock (stacks)
                        stacks.Add("not known, the CLR's debugging library is not on this computer");
                    return;
                }

                foreach (var thread in clr.CreateRuntime(dac).Threads.Where(a => a.IsAlive))
                {
                    string line;
                    try
                    {
                        line = string.Join(" < ", thread.StackTrace.Where(a => a.Method != null)
                            .Select(a => a.Method.Type?.Name + "." + a.Method.Name));
                    }
                    catch (Exception ex)
                    {
                        line = "not read: " + ex.Message;
                    }

                    if (line.Length == 0)
                        continue;

                    lock (stacks)
                        stacks.Add("thread " + thread.ManagedThreadId + ": " + line);
                }
            }
        }

        private static void WaitForSettings()
        {
            var name = Settings.CurrentConfigName;
            var path = Path.Combine(Settings.GetUserDataDirectory(),
                name == "Default" ? Settings.FileName : "config_" + name + ".xml");

            var waited = Stopwatch.StartNew();
            while (!WholeFile(path))
            {
                if (waited.ElapsedMilliseconds >= 5000)
                {
                    log.Warn("The settings file is not whole: " + path);
                    return;
                }

                Thread.Sleep(100);
            }
        }

        /// <summary>Whether the file reads to its end as XML, or isn't there: nobody is halfway through writing it.</summary>
        internal static bool WholeFile(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new XmlTextReader(stream))
                {
                    while (reader.Read())
                    {
                    }
                }

                return true;
            }
            catch (FileNotFoundException)
            {
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Whether a top-level window of this process is visible and has a size: minimized ones, those on another
        /// virtual desktop and message boxes too. True when the windows can't be listed.
        /// </summary>
        internal static bool WindowShown()
        {
            var own = (uint) Process.GetCurrentProcess().Id;
            var shown = false;
            var listed = EnumWindows((window, param) =>
            {
                uint pid;
                Rect rect;
                GetWindowThreadProcessId(window, out pid);
                if (pid == own && IsWindowVisible(window) && GetWindowRect(window, out rect) &&
                    rect.Right > rect.Left && rect.Bottom > rect.Top)
                    shown = true;
                return true;
            }, IntPtr.Zero);
            return shown || !listed;
        }

        private delegate bool EnumWindowsCallback(IntPtr window, IntPtr param);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr param);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    }
}
#endif
