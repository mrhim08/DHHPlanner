using System;
using System.IO;
using System.Reflection;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// One Updater at a time in a folder: UpdateSwap.Turn gives the turn to the first caller until it is disposed, and
    /// null to every other (this thread or another) however the folder is written (letter case, trailing backslash).
    /// Another folder is independent, and a very long folder name still gets a turn. UpdateSwap is reached by
    /// reflection, as in UpdateSwapTests. Turns held by another process, and a mutex that can't be opened (made by a
    /// copy running as admin), are not tested here.
    /// </summary>
    [TestClass]
    public class UpdateSwapTurnTests
    {
        private static IDisposable Turn(string folder)
        {
            var type = typeof(MainV2).Assembly.GetType("MissionPlanner.Utilities.UpdateSwap", false);
            Assert.IsNotNull(type, "MissionPlanner.Utilities.UpdateSwap is not in the app");
            var method = type.GetMethod("Turn", BindingFlags.Public | BindingFlags.Static, null, new[] {typeof(string)},
                null);
            Assert.IsNotNull(method, "UpdateSwap.Turn(string) is not there");
            Assert.AreEqual(typeof(IDisposable), method.ReturnType, "UpdateSwap.Turn does not return IDisposable");
            try
            {
                return (IDisposable) method.Invoke(null, new object[] {folder});
            }
            catch (TargetInvocationException e)
            {
                throw new AssertFailedException("UpdateSwap.Turn threw " + e.InnerException, e.InnerException);
            }
        }

        // a folder of its own for each test: a turn left behind by one can't reach another
        private static string NewFolder()
        {
            return Path.Combine(Path.GetTempPath(), "UpdateSwapTurnTests_" + Guid.NewGuid().ToString("N"));
        }

        [TestMethod]
        public void TheFirstCallForAFolderGetsTheTurn()
        {
            using (var turn = Turn(NewFolder()))
                Assert.IsNotNull(turn);
        }

        [TestMethod]
        public void AnotherCallOnTheSameThreadWhileTheTurnIsHeldGetsNull()
        {
            var folder = NewFolder();
            using (Turn(folder))
                Assert.IsNull(Turn(folder));
        }

        [TestMethod]
        public void AnotherCallOnAnotherThreadWhileTheTurnIsHeldGetsNull()
        {
            var folder = NewFolder();
            using (Turn(folder))
            {
                IDisposable other = null;
                Exception failed = null;
                var thread = new Thread(() =>
                {
                    try
                    {
                        other = Turn(folder);
                    }
                    catch (Exception e)
                    {
                        failed = e;
                    }
                });
                thread.Start();
                Assert.IsTrue(thread.Join(10000), "the other thread did not end");
                other?.Dispose();

                Assert.IsNull(failed, "the other thread: " + failed);
                Assert.IsNull(other, "the other thread got a turn");
            }
        }

        [TestMethod]
        public void TheSameFolderInOtherLetterCaseGetsNull()
        {
            var folder = NewFolder();
            using (Turn(folder))
            {
                Assert.IsNull(Turn(folder.ToUpperInvariant()), "in capitals");
                Assert.IsNull(Turn(folder.ToLowerInvariant()), "in lower case");
            }
        }

        [TestMethod]
        public void TheSameFolderWithATrailingBackslashGetsNull()
        {
            var folder = NewFolder();
            using (Turn(folder))
                Assert.IsNull(Turn(folder + "\\"));
        }

        [TestMethod]
        public void TheSameFolderTakenWithATrailingBackslashFirstIsHeldForTheOneWithout()
        {
            var folder = NewFolder();
            using (Turn(folder + "\\"))
                Assert.IsNull(Turn(folder));
        }

        [TestMethod]
        public void AnotherFolderGetsATurnWhileTheFirstIsHeld()
        {
            using (Turn(NewFolder()))
            using (var other = Turn(NewFolder()))
                Assert.IsNotNull(other);
        }

        [TestMethod]
        public void AfterTheTurnIsDisposedTheFolderGetsATurnAgain()
        {
            var folder = NewFolder();
            Turn(folder).Dispose();

            using (var again = Turn(folder))
                Assert.IsNotNull(again);
        }

        [TestMethod]
        public void AFolderNameOf300CharactersGetsATurnAndNoException()
        {
            var folder = Path.Combine(Path.GetTempPath(), new string('a', 300));

            using (var turn = Turn(folder))
                Assert.IsNotNull(turn);
        }

        [TestMethod]
        public void AFolderPathOf240CharactersIsHeldLikeAnyOther()
        {
            // a path Windows takes (under 260), long enough that its name as a mutex's would be over the limit;
            // not a turn given anyway for want of a mutex that could be made
            var folder = Path.Combine(Path.GetTempPath(), "UpdateSwapTurnTests_");
            folder += new string('b', 240 - folder.Length);
            Assert.AreEqual(240, Path.GetFullPath(folder).Length);
            using (Turn(folder))
                Assert.IsNull(Turn(folder));
        }
    }
}
