using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Utilities.Tests;
using LogViewerAssets = global::DHH.Planner.LogViewerAssets;

namespace MissionPlannerTests.DHH
{
    /// <summary>
    /// LogViewerAssets.WaitForBrowser waits at most 3 seconds for the last browser to exit and never throws, and it
    /// does not end the browser. Prepare, read from its IL, calls it with the static field lastBrowser before it drops
    /// the local state and creates the new browser, and subscribes first to the browser being up, whose handler
    /// stores the browser into that field. The browsers are harmless children of the test (ping, cmd).
    /// </summary>
    [TestClass]
    public class WaitForBrowserTests
    {
        private static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(500);

        // ping -n N sends N echoes a second apart, so it ends about N - 1 seconds after it starts
        private static Process Start(string file, string arguments)
        {
            return Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            });
        }

        private static Process Ping(int echoes)
        {
            return Start("ping", "-n " + echoes + " 127.0.0.1");
        }

        private static Process Exited()
        {
            var process = Start("cmd", "/c exit");
            if (!process.WaitForExit(5000))
            {
                End(process);
                Assert.Fail("the stand-in did not exit");
            }

            return process;
        }

        private static TimeSpan Timed(Process browser)
        {
            var watch = Stopwatch.StartNew();
            LogViewerAssets.WaitForBrowser(browser);
            return watch.Elapsed;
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
        public void NoBrowserReturnsAtOnce()
        {
            var took = Timed(null);

            Assert.IsTrue(took < Quick, "WaitForBrowser took " + took);
        }

        [TestMethod]
        public void ABrowserThatHasExitedReturnsAtOnce()
        {
            var browser = Exited();
            try
            {
                var took = Timed(browser);

                Assert.IsTrue(took < Quick, "WaitForBrowser took " + took);
            }
            finally
            {
                End(browser);
            }
        }

        [TestMethod]
        public void ABrowserThatEndsAfterAboutASecondIsWaitedFor()
        {
            var browser = Ping(2);
            try
            {
                var took = Timed(browser);

                Assert.IsTrue(browser.HasExited, "the browser is still running when WaitForBrowser returns");
                Assert.IsTrue(took < TimeSpan.FromSeconds(3), "WaitForBrowser took " + took);
            }
            finally
            {
                End(browser);
            }
        }

        [TestMethod]
        public void ABrowserThatKeepsRunningIsGivenUpAfterAboutThreeSecondsAndNotEnded()
        {
            var browser = Ping(30);
            try
            {
                var took = Timed(browser);

                Assert.IsFalse(browser.HasExited, "WaitForBrowser ended the browser");
                Assert.IsTrue(took >= TimeSpan.FromSeconds(2.5) && took <= TimeSpan.FromSeconds(5),
                    "WaitForBrowser took " + took + ", not about 3 seconds");
            }
            finally
            {
                End(browser);
            }
        }

        [TestMethod]
        public void ADisposedProcessObjectDoesNotThrow()
        {
            var browser = Exited();
            browser.Dispose();

            var took = Timed(browser);

            Assert.IsTrue(took < Quick, "WaitForBrowser took " + took);
        }

        private static bool IsCreateAsync(System.Reflection.MemberInfo a)
        {
            return a.Name == "CreateAsync" &&
                   a.DeclaringType?.FullName == "Microsoft.Web.WebView2.Core.CoreWebView2Environment";
        }

        [TestMethod]
        public void PrepareWaitsForTheLastBrowserThenDropsTheLocalStateThenCreatesTheEnvironment()
        {
            var prepare = IlReader.Find(typeof(LogViewerAssets), "Prepare");
            Assert.IsNotNull(prepare, "LogViewerAssets.Prepare is not there");
            var touched = IlReader.Touched(prepare);

            int wait = IlReader.First(touched, a => IlReader.Is(a, "DHH.Planner.LogViewerAssets", "WaitForBrowser"));
            int drop = IlReader.First(touched, a => IlReader.Is(a, "DHH.Planner.LogViewerAssets", "DropLocalState"));
            int create = IlReader.First(touched, IsCreateAsync);

            Assert.AreNotEqual(-1, wait, "Prepare doesn't call WaitForBrowser");
            Assert.AreNotEqual(-1, drop, "Prepare doesn't call DropLocalState");
            Assert.AreNotEqual(-1, create, "Prepare doesn't call CoreWebView2Environment.CreateAsync");
            Assert.IsTrue(wait < drop, "Prepare calls WaitForBrowser after DropLocalState");
            Assert.IsTrue(drop < create, "Prepare calls DropLocalState after CreateAsync");
        }

        private const string Assets = "DHH.Planner.LogViewerAssets";

        private static MethodBase Prepare()
        {
            var prepare = IlReader.Find(typeof(LogViewerAssets), "Prepare");
            Assert.IsNotNull(prepare, "LogViewerAssets.Prepare is not there");
            return prepare;
        }

        [TestMethod]
        public void PrepareWaitsForTheBrowserKeptInTheLastBrowserField()
        {
            var ops = IlOps.Of(Prepare());

            int wait = IlOps.First(ops, a => IlOps.Names(a, Assets, "WaitForBrowser"));

            Assert.AreNotEqual(-1, wait, "Prepare doesn't call WaitForBrowser");
            var loaded = ops[wait - 1];
            Assert.IsTrue(loaded.Code == OpCodes.Ldsfld && IlOps.Names(loaded, Assets, "lastBrowser"),
                "what WaitForBrowser gets is not the static field lastBrowser, loaded right before the call: " +
                loaded.Code + " " + loaded.Member);
        }

        [TestMethod]
        public void PrepareSubscribesToTheBrowserBeingUpBeforeItCreatesTheEnvironment()
        {
            var touched = IlReader.Touched(Prepare());

            int subscribe = IlReader.First(touched, a => a.Name == "add_CoreWebView2InitializationCompleted");
            int create = IlReader.First(touched, IsCreateAsync);

            Assert.AreNotEqual(-1, subscribe, "Prepare doesn't subscribe to CoreWebView2InitializationCompleted");
            Assert.AreNotEqual(-1, create, "Prepare doesn't call CoreWebView2Environment.CreateAsync");
            Assert.IsTrue(subscribe < create, "Prepare subscribes after CreateAsync");
        }

        [TestMethod]
        public void TheHandlerOfTheBrowserBeingUpLeadsToKeepBrowserWhichStoresIntoTheLastBrowserField()
        {
            var ops = IlOps.Of(Prepare());
            int subscribe = IlOps.First(ops, a => a.Member != null && a.Member.Name == "add_CoreWebView2InitializationCompleted");
            Assert.AreNotEqual(-1, subscribe, "Prepare doesn't subscribe to CoreWebView2InitializationCompleted");

            // the handler is the last method Prepare takes the address of before it subscribes
            var handler = ops.Take(subscribe).LastOrDefault(a => a.Code == OpCodes.Ldftn)?.Member as MethodBase;
            Assert.IsNotNull(handler, "the subscription is not to a method of the app");

            var reached = Reached(handler);
            var keep = reached.FirstOrDefault(a => a.Name == "KeepBrowser" && a.DeclaringType == typeof(LogViewerAssets));
            Assert.IsNotNull(keep, "the handler does not lead to KeepBrowser; it reaches: " +
                                   string.Join(", ", reached.Select(a => a.Name)));
            Assert.IsTrue(IlOps.Of(keep).Any(a => a.Code == OpCodes.Stsfld && IlOps.Names(a, Assets, "lastBrowser")),
                "KeepBrowser does not store into lastBrowser");
        }

        // the method and every method of LogViewerAssets (and its closures) it calls, however deep
        private static List<MethodBase> Reached(MethodBase start)
        {
            var found = new List<MethodBase> {start};
            for (int next = 0; next < found.Count; next++)
                foreach (var call in IlReader.Touched(found[next]).OfType<MethodBase>())
                    if (!found.Contains(call) && call.GetMethodBody() != null && (call.DeclaringType == typeof(LogViewerAssets) ||
                                                                                   call.DeclaringType?.DeclaringType == typeof(LogViewerAssets)))
                        found.Add(call);
            return found;
        }
    }
}
