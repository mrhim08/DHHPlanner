using System;
using System.ComponentModel;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// Quitting for an update closes the main window the way the user does: Update.QuitForUpdate(Form,
    /// IProgressReporterDialogue) has the form close itself, so its OnClosing runs (Application.Exit skips it) and its
    /// loop ends.
    /// </summary>
    [TestClass]
    public class QuitForUpdateTests
    {
        private sealed class WatchedForm : Form
        {
            public int Closings;

            public WatchedForm()
            {
                // on screen as a window, but not to be seen
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                Opacity = 0;
                StartPosition = FormStartPosition.Manual;
                Location = new System.Drawing.Point(-20000, -20000);
                Size = new System.Drawing.Size(50, 50);
            }

            protected override void OnClosing(CancelEventArgs e)
            {
                Interlocked.Increment(ref Closings);
                base.OnClosing(e);
            }
        }

        [TestMethod]
        public void TheMainFormClosesItselfSoItsOnClosingRunsAndItsLoopEnds()
        {
            using (var host = new FormHost(() => new WatchedForm()))
            {
                var form = (WatchedForm) host.Form;

                Update.QuitForUpdate(form, null);

                Assert.IsTrue(host.Ended(5000), "the form's loop did not end");
                Assert.AreEqual(1, form.Closings, "OnClosing runs");
            }
        }

        [TestMethod]
        public void TheSameHoldsWhenItIsCalledOnTheFormsOwnThread()
        {
            using (var host = new FormHost(() => new WatchedForm()))
            {
                var form = (WatchedForm) host.Form;

                form.Invoke(new Action(() => Update.QuitForUpdate(form, null)));

                Assert.IsTrue(host.Ended(5000), "the form's loop did not end");
                Assert.AreEqual(1, form.Closings, "OnClosing runs");
            }
        }

        [TestMethod]
        public void ANullFormDoesNotThrow()
        {
            Update.QuitForUpdate(null, null);
        }

        [TestMethod]
        public void AFormWithNoHandleYetOrAlreadyDisposedDoesNotThrow()
        {
            var fresh = new Form();
            try
            {
                Update.QuitForUpdate(fresh, null);
            }
            finally
            {
                fresh.Dispose();
            }

            Update.QuitForUpdate(fresh, null);
        }
    }
}
