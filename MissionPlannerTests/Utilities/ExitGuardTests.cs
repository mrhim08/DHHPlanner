using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// The parts of ExitGuard that decide, each on its own: Countdown (looks in a row with no window), WindowShown
    /// (a top-level window of this process that is visible and has a size) and WholeFile (the settings file reads to
    /// its end as XML). ReadStacks is run on the test process itself (a line names a method of the test, none is a
    /// thread with no frame) and read from its IL (the symbol path is emptied after attaching, before the CLR
    /// versions are used). The tests of a window that does not count assume this process has no other visible window.
    /// ExitGuard.Start is never called here: it ends the process.
    /// </summary>
    [TestClass]
    public class ExitGuardTests
    {
        // ---- Countdown: looks, not time ----

        [TestMethod]
        public void TheCountdownIsOverAfterTheLastOfItsLooksWithNoWindow()
        {
            var countdown = new ExitGuard.Countdown(3);

            Assert.IsFalse(countdown.Look(false), "after 1 look");
            Assert.IsFalse(countdown.Look(false), "after 2 looks");
            Assert.IsTrue(countdown.Look(false), "after 3 looks");
        }

        [TestMethod]
        public void TheGuardsOwnCountdownOfFortyLooksIsOverOnTheFortieth()
        {
            var countdown = new ExitGuard.Countdown(40);

            for (int look = 1; look < 40; look++)
                Assert.IsFalse(countdown.Look(false), "after " + look + " looks");
            Assert.IsTrue(countdown.Look(false), "after 40 looks");
        }

        [TestMethod]
        public void AWindowSeenStartsTheCountAgain()
        {
            var countdown = new ExitGuard.Countdown(3);

            Assert.IsFalse(countdown.Look(false));
            Assert.IsFalse(countdown.Look(false));
            Assert.IsFalse(countdown.Look(true), "a window on the third look");
            Assert.IsFalse(countdown.Look(false), "1 look since");
            Assert.IsFalse(countdown.Look(false), "2 looks since");
            Assert.IsTrue(countdown.Look(false), "3 looks since");
        }

        [TestMethod]
        public void ALongSeriesOfLooksWithAWindowNeverEndsIt()
        {
            var countdown = new ExitGuard.Countdown(3);

            for (int look = 0; look < 200; look++)
                Assert.IsFalse(countdown.Look(true), "look " + look);
        }

        [TestMethod]
        public void TheCountdownCountsLooksNotTheClock()
        {
            var countdown = new ExitGuard.Countdown(3);

            Assert.IsFalse(countdown.Look(false));
            // a laptop asleep between two looks: the time does not use the count up
            Thread.Sleep(700);
            Assert.IsFalse(countdown.Look(false), "after 2 looks and a long wait");
            Assert.IsTrue(countdown.Look(false), "the third look comes at once");
        }

        // ---- WindowShown ----

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(int exStyle, string className, string title, uint style, int x,
            int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr window);

        private const uint WsPopup = 0x80000000;
        private const uint WsVisible = 0x10000000;
        private const int WsExToolWindow = 0x80;
        private const int WsExNoActivate = 0x08000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        private static Form Unseen(Action<Form> set = null)
        {
            // a real window, but not to be seen
            var form = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                Opacity = 0,
                StartPosition = FormStartPosition.Manual,
                Bounds = new System.Drawing.Rectangle(-20000, -20000, 50, 50)
            };
            set?.Invoke(form);
            return form;
        }

        [TestMethod]
        public void NoWindowIsShownWhenThereIsNone()
        {
            Assert.IsFalse(ExitGuard.WindowShown());
        }

        [TestMethod]
        public void AShownFormCounts()
        {
            using (new FormHost(() => Unseen()))
                Assert.IsTrue(ExitGuard.WindowShown());
        }

        [TestMethod]
        public void AMinimizedFormCounts()
        {
            using (var host = new FormHost(() => Unseen(a => a.WindowState = FormWindowState.Minimized)))
            {
                Assert.IsTrue(IsIconic(host.Form.Handle), "the form is not minimized");
                Assert.IsTrue(ExitGuard.WindowShown());
            }
        }

        [TestMethod]
        public void AFormOwnedByAnotherCountsEvenWhenTheOwnerIsHidden()
        {
            using (var host = new FormHost(() => Unseen(), false))
            {
                var owner = host.Form;
                Assert.IsFalse(IsWindowVisible(owner.Handle), "the owner is not hidden");
                Form owned = null;
                owner.Invoke(new Action(() =>
                {
                    owned = Unseen();
                    owned.Show(owner);
                }));
                Assert.IsTrue(IsWindowVisible(owned.Handle), "the owned form is not shown");
                Assert.AreSame(owner, owned.Owner);

                Assert.IsTrue(ExitGuard.WindowShown());
            }
        }

        [TestMethod]
        public void AHiddenFormDoesNotCount()
        {
            using (var host = new FormHost(() => Unseen(), false))
            {
                Assert.IsFalse(IsWindowVisible(host.Form.Handle), "the form is not hidden");

                Assert.IsFalse(ExitGuard.WindowShown());
            }
        }

        [TestMethod]
        public void AWindowOfZeroSizeDoesNotCount()
        {
            // a form can't be made smaller than Windows allows a window with a frame, so the window is a raw one
            var window = CreateWindowEx(WsExToolWindow | WsExNoActivate, "Static", "", WsPopup | WsVisible, -20000,
                -20000, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            try
            {
                Rect rect;
                Assert.AreNotEqual(IntPtr.Zero, window, "no window was made");
                Assert.IsTrue(IsWindowVisible(window), "the window is not shown");
                Assert.IsTrue(GetWindowRect(window, out rect));
                Assert.IsTrue(rect.Right - rect.Left <= 0 || rect.Bottom - rect.Top <= 0,
                    "the window has a size: " + (rect.Right - rect.Left) + " x " + (rect.Bottom - rect.Top));

                Assert.IsFalse(ExitGuard.WindowShown());
            }
            finally
            {
                if (window != IntPtr.Zero)
                    DestroyWindow(window);
            }
        }

        // ---- ReadStacks: run on this very process ----

        private static List<string> StacksOfThisProcess()
        {
            var method = typeof(ExitGuard).GetMethod("ReadStacks", BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] {typeof(List<string>)}, null);
            Assert.IsNotNull(method, "ExitGuard.ReadStacks(List<string>) is not there");
            var stacks = new List<string>();
            try
            {
                method.Invoke(null, new object[] {stacks});
            }
            catch (TargetInvocationException e)
            {
                throw new AssertFailedException("ReadStacks threw " + e.InnerException, e.InnerException);
            }

            if (stacks.Count == 1 && stacks[0].StartsWith("not known"))
                Assert.Inconclusive("this computer has no debugging library beside the CLR: " + stacks[0]);
            return stacks;
        }

        [TestMethod]
        public void AStackReadOnThisProcessNamesAMethodOfTheTest()
        {
            var stacks = StacksOfThisProcess();

            Assert.IsTrue(stacks.Any(a => a.Contains("ExitGuardTests") || a.Contains("TestPlatform")),
                "no line names a method of the test or of its host:\n" + string.Join("\n", stacks));
        }

        [TestMethod]
        public void NoStackLineIsAThreadWithNothingAfterIt()
        {
            var stacks = StacksOfThisProcess();

            var empty = stacks.Where(a => Regex.IsMatch(a, @"^thread \d+:\s*$")).ToList();
            Assert.AreEqual(0, empty.Count, "lines with no frame: " + string.Join(" | ", empty));
        }

        [TestMethod]
        public void ReadStacksEmptiesTheSymbolPathAfterAttachingAndBeforeItUsesTheClrVersions()
        {
            var method = typeof(ExitGuard).GetMethod("ReadStacks", BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] {typeof(List<string>)}, null);
            Assert.IsNotNull(method, "ExitGuard.ReadStacks(List<string>) is not there");
            var ops = IlOps.Of(method);

            int attach = IlOps.First(ops, a => a.Member != null && a.Member.Name == "AttachToProcess");
            int set = IlOps.First(ops, a => a.Member != null && a.Member.Name == "set_SymbolPath");
            int versions = IlOps.First(ops, a => a.Member != null && a.Member.Name == "get_ClrVersions");

            Assert.AreNotEqual(-1, attach, "ReadStacks doesn't attach to the process");
            Assert.AreNotEqual(-1, versions, "ReadStacks doesn't use ClrVersions");
            Assert.AreNotEqual(-1, set, "ReadStacks doesn't set SymbolLocator.SymbolPath");
            Assert.IsTrue(attach < set, "SymbolPath is set before the attach");
            Assert.IsTrue(set < versions, "SymbolPath is set after ClrVersions is first used");
            Assert.AreEqual("", ops[set - 1].Text, "SymbolPath is not set to the empty string");
        }

        // ---- WholeFile ----

        private const string Whole = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Config><Item>1</Item></Config>";

        private string _folder;

        [TestInitialize]
        public void Setup()
        {
            _folder = Path.Combine(Path.GetTempPath(), "ExitGuardTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TestCleanup]
        public void Cleanup()
        {
            try
            {
                Directory.Delete(_folder, true);
            }
            catch (Exception)
            {
            }
        }

        private string WriteConfig(string text)
        {
            var path = Path.Combine(_folder, "config.xml");
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        [TestMethod]
        public void AFileThatReadsToItsEndAsXmlIsWhole()
        {
            Assert.IsTrue(ExitGuard.WholeFile(WriteConfig(Whole)));
        }

        [TestMethod]
        public void AFileHalfWrittenIsNotWhole()
        {
            Assert.IsFalse(ExitGuard.WholeFile(WriteConfig(Whole.Substring(0, Whole.Length - 20))));
        }

        [TestMethod]
        public void AnEmptyFileIsNotWhole()
        {
            Assert.IsFalse(ExitGuard.WholeFile(WriteConfig("")));
        }

        [TestMethod]
        public void AFileThatIsNotThereIsWhole()
        {
            Assert.IsTrue(ExitGuard.WholeFile(Path.Combine(_folder, "config.xml")));
        }

        [TestMethod]
        public void AFolderThatIsNotThereIsWhole()
        {
            Assert.IsTrue(ExitGuard.WholeFile(Path.Combine(_folder, "no such folder", "config.xml")));
        }

        [TestMethod]
        public void AFileBeingWrittenByAHandleThatSharesIsReadAsItIs()
        {
            var path = Path.Combine(_folder, "config.xml");
            using (var writer = new FileStream(path, FileMode.Create, FileAccess.Write,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                var half = Encoding.UTF8.GetBytes(Whole.Substring(0, Whole.Length - 20));
                writer.Write(half, 0, half.Length);
                writer.Flush();
                Assert.IsFalse(ExitGuard.WholeFile(path), "half written");

                var rest = Encoding.UTF8.GetBytes(Whole.Substring(Whole.Length - 20));
                writer.Write(rest, 0, rest.Length);
                writer.Flush();
                Assert.IsTrue(ExitGuard.WholeFile(path), "written to its end, handle still open");
            }
        }

        [TestMethod]
        public void AFileHeldWithNoSharingIsNotWhole()
        {
            var path = WriteConfig(Whole);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.IsFalse(ExitGuard.WholeFile(path));
        }
    }
}
