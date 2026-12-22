using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// DHHPlanner's statistics are off (<see cref="Tracking.OptOut"/> is always true), so the app keeps no run files
    /// either: <see cref="UsageStats"/> writes nothing under the user data folder's "runs". The folder is the test's own
    /// (<see cref="Settings.CustomUserDataDirectory"/>), and <see cref="UsageStats.Start"/> is what Program.cs calls.
    /// </summary>
    [TestClass]
    public class UsageStatsOptOutTests
    {
        string _folder, _savedCustom;

        [TestInitialize]
        public void MakeFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), "UsageStatsOptOutTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            _savedCustom = Settings.CustomUserDataDirectory;
            Settings.CustomUserDataDirectory = _folder;
            SetRuns(null);
        }

        [TestCleanup]
        public void RemoveFolder()
        {
            SetRuns(null);
            Settings.CustomUserDataDirectory = _savedCustom;
            try
            {
                Directory.Delete(_folder, true);
            }
            catch
            {
            }
        }

        // UsageStats keeps this run's AppRuns between calls: each test starts without one
        static void SetRuns(AppRuns value)
        {
            typeof(UsageStats).GetField("runs", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, value);
        }

        string[] Written()
        {
            return Directory.GetFileSystemEntries(_folder, "*", SearchOption.AllDirectories);
        }

        [TestMethod]
        public void TheStatisticsAreOff()
        {
            Tracking.OptOut = false;

            Assert.IsTrue(Tracking.OptOut, "Tracking.OptOut is false: the tests below would not be about the opt-out");
        }

        [TestMethod]
        public void StartingWritesNoRunFile()
        {
            UsageStats.Start();

            CollectionAssert.AreEqual(new string[0], Written(), "Start wrote under the user data folder");
        }

        [TestMethod]
        public void StartingCreatesNoRunsFolder()
        {
            UsageStats.Start();

            Assert.IsFalse(Directory.Exists(Path.Combine(Settings.GetUserDataDirectory(), "runs")),
                "Start made the runs folder");
        }

        [TestMethod]
        public void AnUpdateHandedToTheUpdaterWritesNoFile()
        {
            UsageStats.Start();

            var path = UsageStats.UpdateStarting();

            Assert.IsNull(path, "UpdateStarting gave the Updater a file to add to");
            CollectionAssert.AreEqual(new string[0], Written(), "UpdateStarting wrote under the user data folder");
        }

        [TestMethod]
        public void ClosingLeavesNoFile()
        {
            UsageStats.Start();

            UsageStats.Closed();

            CollectionAssert.AreEqual(new string[0], Written(), "Closed left files under the user data folder");
        }

        [TestMethod]
        public void TheOptOutIsStillTrueAfterStarting()
        {
            UsageStats.Start();

            Assert.IsTrue(Tracking.OptOut);
            Assert.AreEqual("DHHPlanner", Settings.AppConfigName);
        }
    }
}
