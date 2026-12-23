using System;
using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// Program.Finish does what the end of Program.Start did (ends the simulator processes) once, however often it is
    /// called. The processes are harmless children of the test (ping).
    /// </summary>
    [TestClass]
    public class ProgramFinishTests
    {
        private static Process Ping()
        {
            return Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            });
        }

        private static void End(Process process)
        {
            // only the one this test started
            try
            {
                if (!process.HasExited)
                    process.Kill();
                process.WaitForExit(3000);
            }
            catch (Exception)
            {
            }

            process.Dispose();
        }

        [TestMethod]
        public void FinishEndsTheSimulatorProcessesOnceAndALaterProcessSurvivesASecondCall()
        {
            Process first = null, second = null;
            try
            {
                first = Ping();
                GCSViews.SITL.simulator.Add(first);

                Program.Finish();

                Assert.IsTrue(first.WaitForExit(5000), "the first call did not end the simulator process");

                second = Ping();
                GCSViews.SITL.simulator.Add(second);

                Program.Finish();

                Assert.IsFalse(second.WaitForExit(1000), "the second call ended a process: Finish ran twice");
            }
            finally
            {
                if (first != null)
                {
                    GCSViews.SITL.simulator.Remove(first);
                    End(first);
                }

                if (second != null)
                {
                    GCSViews.SITL.simulator.Remove(second);
                    End(second);
                }
            }
        }
    }
}
