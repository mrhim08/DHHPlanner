using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// Which running copies of the app an update has to wait for or refuse on. Written before the code: it calls
    /// MissionPlanner.Utilities.PlannerInstances by reflection so the rest of the test project still builds;
    /// once the class exists the engineer may call it directly.
    ///
    /// Expected (public static class PlannerInstances, file Utilities/PlannerInstances.cs, no dependency besides
    /// System, also linked into Updater.csproj like FolderLinks.cs):
    ///   int[]  PidsToWait(int? requestedPid, IEnumerable&lt;KeyValuePair&lt;int,string&gt;&gt; running, string folder)
    ///   int[]  OtherInstances(int ownPid, IEnumerable&lt;KeyValuePair&lt;int,string&gt;&gt; running, string folder)
    ///   string CloseOthersMessage(int count)
    /// running is (pid, full path of the exe; null or empty when unreadable).
    /// </summary>
    [TestClass]
    public class PlannerInstancesTests
    {
        private const string Folder = @"C:\Program Files\DHHPlanner";
        private const string Exe = Folder + @"\MissionPlanner.exe";

        private static KeyValuePair<int, string> P(int pid, string exe)
        {
            return new KeyValuePair<int, string>(pid, exe);
        }

        private static object Call(string method, params object[] args)
        {
            var type = typeof(ElevatedUpdate).Assembly.GetType("MissionPlanner.Utilities.PlannerInstances");
            Assert.IsNotNull(type, "MissionPlanner.Utilities.PlannerInstances does not exist yet");
            var m = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(m, "PlannerInstances." + method + " does not exist yet");
            return m.Invoke(null, args);
        }

        private static int[] Wait(int? pid, KeyValuePair<int, string>[] running, string folder = Folder)
        {
            return ((int[]) Call("PidsToWait", pid, running, folder)).OrderBy(x => x).ToArray();
        }

        private static int[] Others(int own, KeyValuePair<int, string>[] running, string folder = Folder)
        {
            return ((int[]) Call("OtherInstances", own, running, folder)).OrderBy(x => x).ToArray();
        }

        [TestMethod]
        public void TheUpdaterWaitsForThePidAndForAnotherAppRunningFromTheSameFolder()
        {
            CollectionAssert.AreEqual(new[] {10, 20}, Wait(10, new[] {P(10, Exe), P(20, Exe)}));
        }

        [TestMethod]
        public void TheUpdaterIgnoresAppsFromOtherFoldersAndOtherPrograms()
        {
            var running = new[]
            {
                P(10, Exe),
                P(20, @"D:\Other\MissionPlanner.exe"),
                P(30, Folder + @"\Updater.exe"),
                P(40, Folder + @"\Sub\MissionPlanner.exe"),
                P(50, @"C:\Program Files\DHHPlanner2\MissionPlanner.exe")
            };
            CollectionAssert.AreEqual(new[] {10}, Wait(10, running));
        }

        [TestMethod]
        public void TheFolderIsComparedWithoutCaseOrATrailingSlash()
        {
            var running = new[] {P(10, Exe), P(20, Folder.ToUpperInvariant() + @"\MISSIONPLANNER.EXE")};
            CollectionAssert.AreEqual(new[] {10, 20}, Wait(10, running, Folder + @"\"));
        }

        [TestMethod]
        public void ThePidIsKeptOnceEvenWhenItIsNotInTheRunningList()
        {
            CollectionAssert.AreEqual(new[] {10, 20}, Wait(10, new[] {P(20, Exe)}));
            CollectionAssert.AreEqual(new[] {10}, Wait(10, new[] {P(10, Exe), P(10, Exe)}));
        }

        [TestMethod]
        public void WithoutAPidTheUpdaterWaitsForEveryAppInTheFolder()
        {
            CollectionAssert.AreEqual(new[] {10, 20}, Wait(null, new[] {P(10, Exe), P(20, Exe), P(30, @"D:\x\MissionPlanner.exe")}));
        }

        [TestMethod]
        public void AnExePathThatCouldNotBeReadIsSkipped()
        {
            CollectionAssert.AreEqual(new[] {10}, Wait(10, new[] {P(10, Exe), P(20, null), P(30, "")}));
        }

        [TestMethod]
        public void NobodyElseIsRunningWhenOnlyThisAppIsInTheFolder()
        {
            Assert.AreEqual(0, Others(10, new[] {P(10, Exe), P(20, @"D:\Other\MissionPlanner.exe")}).Length);
        }

        [TestMethod]
        public void AnotherAppFromTheSameFolderIsFoundButThisOneIsNot()
        {
            CollectionAssert.AreEqual(new[] {20, 30}, Others(10, new[] {P(10, Exe), P(20, Exe), P(30, Exe)}));
        }

        [TestMethod]
        public void TheCloseOthersMessageIsShortEnglishAndSaysToClose()
        {
            var text = (string) Call("CloseOthersMessage", 1);
            Assert.IsFalse(string.IsNullOrWhiteSpace(text));
            StringAssert.Contains(text.ToLowerInvariant(), "close");
            Assert.IsTrue(text.Length <= 160, "too long: " + text.Length);
        }
    }
}
