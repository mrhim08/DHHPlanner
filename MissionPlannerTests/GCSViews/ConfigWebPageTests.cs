using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MissionPlanner.GCSViews.ConfigurationView.Tests
{
    /// <summary>
    /// ConfigWebPage asks <c>BrowserEnvironment()</c> once, on the first Activate, before BeforeFirstLoad, and every load
    /// starts its browser from that answer: a failed environment is never replaced by the app's shared browser.
    /// A subclass stands in for a page; the browser's profile folder is a temporary one (WEBVIEW2_USER_DATA_FOLDER).
    /// </summary>
    [TestClass]
    public class ConfigWebPageTests
    {
        private const string ProfileVariable = "WEBVIEW2_USER_DATA_FOLDER";
        private string profile;
        private string profileBefore;

        [TestInitialize]
        public void UseATemporaryProfile()
        {
            profileBefore = Environment.GetEnvironmentVariable(ProfileVariable);
            profile = Path.Combine(Path.GetTempPath(), "ConfigWebPageTests_" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable(ProfileVariable, profile);
        }

        [TestCleanup]
        public void GiveTheProfileBack()
        {
            Environment.SetEnvironmentVariable(ProfileVariable, profileBefore);
            Remove(profile);
            foreach (var own in ownFolders)
                Remove(own);
        }

        // a browser of the folder may still be ending
        private static void Remove(string folder)
        {
            for (var i = 0; i < 20 && Directory.Exists(folder); i++)
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (IOException)
                {
                    Thread.Sleep(250);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(250);
                }
            }
        }

        private readonly List<string> ownFolders = new List<string>();

        private sealed class ProbePage : ConfigWebPage
        {
            public readonly List<string> Calls = new List<string>();
            public Func<Task<CoreWebView2Environment>> Environment =
                () => Task.FromResult<CoreWebView2Environment>(null);

            protected override string Url => "about:blank";

            public void ReloadNow() => Reload();

            protected override Task<CoreWebView2Environment> BrowserEnvironment()
            {
                Calls.Add("environment");
                return Environment();
            }

            protected override void BeforeFirstLoad()
            {
                Calls.Add("before");
            }
        }

        private static readonly FieldInfo WebViewField = typeof(ConfigWebPage).GetField("webView",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo LoadingField = typeof(ConfigWebPage).GetField("loading",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private static void OnAnStaThread(Action body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    body();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.IsTrue(thread.Join(120000), "the test did not finish within 120 seconds");
            if (failure != null)
                Assert.Fail(failure.ToString());
        }

        // the message loop of a form-less test: Activate's awaits come back through it
        private static void Pump(int milliseconds, Func<bool> until = null)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds && !(until != null && until()))
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        private static CoreWebView2 CoreOf(ConfigWebPage page)
        {
            Assert.IsNotNull(WebViewField, "ConfigWebPage.webView is not there");
            return ((WebView2) WebViewField.GetValue(page)).CoreWebView2;
        }

        private static void ActivateTwiceWithAFailedEnvironment(Func<Task<CoreWebView2Environment>> environment)
        {
            OnAnStaThread(() =>
            {
                using (var page = new ProbePage())
                {
                    page.Environment = environment;

                    page.Activate();
                    Pump(2000, () => CoreOf(page) != null);
                    Assert.IsNull(CoreOf(page), "the page started a browser although its environment failed");

                    page.Activate();
                    Pump(2000, () => CoreOf(page) != null);
                    Assert.IsNull(CoreOf(page), "the second Activate started a browser although the environment failed");

                    Assert.AreEqual(1, page.Calls.FindAll(a => a == "environment").Count,
                        "BrowserEnvironment() was not called exactly once: " + string.Join(",", page.Calls));
                }
            });
        }

        [TestMethod]
        public void AnEnvironmentThatThrowsStartsNoBrowserAndIsAskedForOnce()
        {
            ActivateTwiceWithAFailedEnvironment(() => throw new InvalidOperationException("no environment"));
        }

        [TestMethod]
        public void AnEnvironmentTaskThatFailsStartsNoBrowserAndIsAskedForOnce()
        {
            ActivateTwiceWithAFailedEnvironment(() =>
                Task.FromException<CoreWebView2Environment>(new InvalidOperationException("no environment")));
        }

        [TestMethod]
        public void AnEnvironmentOfItsOwnIsWhatTheBrowserRunsOnAtTheFirstLoadAndAfterReload()
        {
            var own = Path.Combine(Path.GetTempPath(), "ConfigWebPageOwn_" + Guid.NewGuid().ToString("N"));
            ownFolders.Add(own);
            OnAnStaThread(() =>
            {
                // made with the variable away, as it wins over the folder given; it points elsewhere at Activate
                Task<CoreWebView2Environment> made;
                Environment.SetEnvironmentVariable(ProfileVariable, null);
                try
                {
                    made = CoreWebView2Environment.CreateAsync(null, own, null);
                }
                finally
                {
                    Environment.SetEnvironmentVariable(ProfileVariable, profile);
                }

                Pump(20000, () => made.IsCompleted);
                Assert.IsTrue(made.IsCompleted && !made.IsFaulted,
                    "setup: the environment was not made: " + (made.Exception?.GetBaseException().Message ?? "timeout"));

                using (var page = new ProbePage())
                {
                    page.Environment = () => made;

                    page.Activate();
                    Pump(60000, () => !(bool) LoadingField.GetValue(page) && CoreOf(page) != null);
                    Assert.IsNotNull(CoreOf(page), "the page started no browser");
                    Pump(10000, () => CoreOf(page).Source == "about:blank");
                    Assert.AreEqual("about:blank", CoreOf(page).Source, "about:blank did not load");
                    AssertFolder(own, CoreOf(page), "at the first load");

                    page.ReloadNow();
                    Pump(60000, () => !(bool) LoadingField.GetValue(page));
                    Assert.IsFalse((bool) LoadingField.GetValue(page), "the reload did not end within 60 seconds");
                    AssertFolder(own, CoreOf(page), "after Reload()");
                }
            });
        }

        private static void AssertFolder(string expected, CoreWebView2 core, string when)
        {
            Assert.AreEqual(Path.GetFullPath(expected).TrimEnd('\\').ToLowerInvariant(),
                Path.GetFullPath(core.Environment.UserDataFolder).TrimEnd('\\').ToLowerInvariant(),
                "the browser's user data folder " + when + " is not the page's own environment's");
        }

        // a page that keeps BrowserEnvironment() as ConfigWebPage has it
        private sealed class DefaultPage : ConfigWebPage
        {
            protected override string Url => "about:blank";
        }

        // the command line of one process, read from Windows by its id
        private static string CommandLineOf(int processId)
        {
            var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var start = new ProcessStartInfo(shell, "-NoProfile -NonInteractive -Command \"" +
                                                    "(Get-CimInstance Win32_Process -Filter 'ProcessId=" + processId +
                                                    "').CommandLine\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            using (var shellProcess = Process.Start(start))
            {
                // read on another thread, so that the 30 seconds are real; a shell that outlives them is ended here
                var output = shellProcess.StandardOutput.ReadToEndAsync();
                if (!output.Wait(30000) || !shellProcess.WaitForExit(10000))
                {
                    try
                    {
                        shellProcess.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                        // it ended meanwhile
                    }

                    Assert.Fail("setup: reading the command line of process " + processId + " took over 30 seconds");
                }

                return output.Result;
            }
        }

        // The word at offset 8 of the browser's Crashpad settings.dat: 0x1000 with IsCustomCrashReportingEnabled, 0x1001
        // without it (measured); bit 0 is 1 when the reports are sent. The browser writes it as it starts.
        private static uint? CrashpadSettings(string userDataFolder)
        {
            var path = Path.Combine(userDataFolder, "EBWebView", "Crashpad", "settings.dat");
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    var bytes = new byte[file.Length];
                    int read = file.Read(bytes, 0, bytes.Length);
                    return read >= 12 ? BitConverter.ToUInt32(bytes, 8) : (uint?) null;
                }
            }
            catch (IOException)
            {
                return null;
            }
        }

        private static void WaitForAboutBlank(ConfigWebPage page)
        {
            page.Activate();
            Pump(60000, () => !(bool) LoadingField.GetValue(page) && CoreOf(page) != null);
            Assert.IsNotNull(CoreOf(page), "the page started no browser");
            Pump(10000, () => CoreOf(page).Source == "about:blank");
            Assert.AreEqual("about:blank", CoreOf(page).Source, "about:blank did not load");
        }

        [TestMethod]
        public void AnOrdinaryPageRunsItsBrowserInTheFolderOfTheVariableWithTheCrashReportsKept()
        {
            OnAnStaThread(() =>
            {
                using (var page = new DefaultPage())
                {
                    WaitForAboutBlank(page);
                    var core = CoreOf(page);

                    Assert.AreEqual(Path.GetFullPath(profile).TrimEnd('\\').ToLowerInvariant(),
                        Path.GetFullPath(core.Environment.UserDataFolder).TrimEnd('\\').ToLowerInvariant(),
                        "the browser's user data folder is not the one " + ProfileVariable + " names");

                    // For a diagnosis only (Crashpad's own format is not the app's to assert): the settings word, 0x1000
                    // with IsCustomCrashReportingEnabled and 0x1001 without it as measured, read until it reads the same
                    // twice, as the browser may still be writing the file.
                    uint? settings = null;
                    uint? before = null;
                    Pump(5000, () =>
                    {
                        settings = CrashpadSettings(profile);
                        bool same = settings != null && settings == before;
                        before = settings;
                        if (!same)
                            Pump(250);
                        return same;
                    });
                    var word = settings == null ? "not written" : "0x" + settings.Value.ToString("X");

                    // with IsCustomCrashReportingEnabled the browser process has this switch from its start
                    var line = CommandLineOf((int) core.BrowserProcessId);
                    Assert.IsTrue(line.IndexOf("msedgewebview2", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                  line.IndexOf(Path.GetFileName(profile), StringComparison.OrdinalIgnoreCase) >= 0,
                        "setup: the command line of process " + core.BrowserProcessId + " is not the browser's of " +
                        "this profile: " + line);
                    Assert.IsTrue(line.IndexOf("--edge-webview-disable-crash-reporting",
                            StringComparison.OrdinalIgnoreCase) >= 0,
                        "the browser's command line has no --edge-webview-disable-crash-reporting, so " +
                        "IsCustomCrashReportingEnabled is off (Crashpad settings word: " + word + "): " + line);
                }
            });
        }

        // a guard: two of them, one folder, one set of options
        [TestMethod]
        public void TwoOrdinaryPagesOpenAtOnceInOneFolderBothLoad()
        {
            OnAnStaThread(() =>
            {
                using (var first = new DefaultPage())
                using (var second = new DefaultPage())
                {
                    first.Activate();
                    second.Activate();
                    Pump(60000, () => !(bool) LoadingField.GetValue(first) && !(bool) LoadingField.GetValue(second) &&
                                      CoreOf(first) != null && CoreOf(second) != null);

                    Assert.IsNotNull(CoreOf(first), "the first page started no browser");
                    Assert.IsNotNull(CoreOf(second), "the second page started no browser");
                    Pump(10000, () => CoreOf(first).Source == "about:blank" && CoreOf(second).Source == "about:blank");
                    Assert.AreEqual("about:blank", CoreOf(first).Source, "the first page did not load");
                    Assert.AreEqual("about:blank", CoreOf(second).Source, "the second page did not load");

                    // one browser, in the folder of the variable
                    var expected = Path.GetFullPath(profile).TrimEnd('\\').ToLowerInvariant();
                    foreach (var core in new[] {CoreOf(first), CoreOf(second)})
                        Assert.AreEqual(expected,
                            Path.GetFullPath(core.Environment.UserDataFolder).TrimEnd('\\').ToLowerInvariant(),
                            "a page's user data folder is not the one " + ProfileVariable + " names");
                    Assert.AreEqual(CoreOf(first).BrowserProcessId, CoreOf(second).BrowserProcessId,
                        "the two pages run in different browser processes");
                }
            });
        }

        [TestMethod]
        public void AnOrdinaryPageAsksForItsEnvironmentOnceAndBeforeTheFirstLoad()
        {
            OnAnStaThread(() =>
            {
                using (var page = new ProbePage())
                {
                    page.Activate();
                    CollectionAssert.AreEqual(new[] {"environment", "before"}, page.Calls,
                        "BrowserEnvironment() is not called first, once, before BeforeFirstLoad()");

                    // the load ends (the browser starts, or fails to) before the second Activate looks at it
                    Assert.IsNotNull(LoadingField, "ConfigWebPage.loading is not there");
                    Pump(60000, () => !(bool) LoadingField.GetValue(page));
                    Assert.IsFalse((bool) LoadingField.GetValue(page), "the first load did not end within 60 seconds");

                    page.Activate();
                    Pump(2000);
                    CollectionAssert.AreEqual(new[] {"environment", "before"}, page.Calls,
                        "the second Activate asked again: " + string.Join(",", page.Calls));
                }
            });
        }
    }
}
