using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml;
using log4net;
using log4net.Config;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    [TestClass]
    public class ElevatedUpdateTests
    {
        private const string Exe = @"C:\Program Files\DHHPlanner\MissionPlanner.exe";

        [TestMethod]
        public void ARunAsAdminIsNeededWhenTheFolderCantBeWrittenAndThisIsntAdminOrMono()
        {
            Assert.IsTrue(ElevatedUpdate.Needed(writable: false, admin: false, mono: false));
        }

        [TestMethod]
        public void ARunAsAdminIsNotNeededWhenTheFolderCanBeWritten()
        {
            Assert.IsFalse(ElevatedUpdate.Needed(writable: true, admin: false, mono: false));
        }

        [TestMethod]
        public void ARunAsAdminIsNotNeededWhenThisIsAdminAlready()
        {
            Assert.IsFalse(ElevatedUpdate.Needed(writable: false, admin: true, mono: false));
        }

        [TestMethod]
        public void ARunAsAdminIsNotNeededOnMono()
        {
            Assert.IsFalse(ElevatedUpdate.Needed(writable: false, admin: false, mono: true));
        }

        [TestMethod]
        public void ARunAsAdminIsNotNeededWhenNothingIsWrong()
        {
            Assert.IsFalse(ElevatedUpdate.Needed(writable: true, admin: true, mono: true));
        }

        [TestMethod]
        public void TheStartInfoRunsTheExeAsAdminThroughTheShell()
        {
            var info = ElevatedUpdate.StartInfo(Exe, false, 1234);

            Assert.AreEqual(Exe, info.FileName);
            Assert.IsTrue(info.UseShellExecute);
            Assert.AreEqual("runas", info.Verb);
        }

        [TestMethod]
        public void TheStartInfoStartsInTheFolderOfTheExe()
        {
            var info = ElevatedUpdate.StartInfo(Exe, false, 1234);

            Assert.AreEqual(@"C:\Program Files\DHHPlanner", info.WorkingDirectory.TrimEnd('\\'));
        }

        [TestMethod]
        public void TheStartInfoAsksForTheUpdateAndGivesThePid()
        {
            var info = ElevatedUpdate.StartInfo(Exe, false, 1234);

            Assert.AreEqual("/update --pid=1234", info.Arguments);
        }

        [TestMethod]
        public void TheStartInfoAsksForTheBetaUpdateAndGivesThePid()
        {
            var info = ElevatedUpdate.StartInfo(Exe, true, 987);

            Assert.AreEqual("/updatebeta --pid=987", info.Arguments);
        }

        [TestMethod]
        public void TheStartIsTrueOnceTheProcessIsStarted()
        {
            var info = ElevatedUpdate.StartInfo(Exe, false, 1);
            ProcessStartInfo given = null;

            using (var current = Process.GetCurrentProcess())
            {
                var started = ElevatedUpdate.TryStart(info, i =>
                {
                    given = i;
                    return current;
                });

                Assert.IsTrue(started);
            }

            Assert.AreSame(info, given);
        }

        [TestMethod]
        public void TheStartIsFalseWhenTheUserDeclinedTheWindowsPrompt()
        {
            var info = ElevatedUpdate.StartInfo(Exe, false, 1);

            var started = ElevatedUpdate.TryStart(info, i => throw new Win32Exception(1223));

            Assert.IsFalse(started);
        }

        [TestMethod]
        public void TheStartPassesOnAnyOtherWin32Error()
        {
            var info = ElevatedUpdate.StartInfo(Exe, false, 1);

            var ex = Assert.ThrowsException<Win32Exception>(() =>
                ElevatedUpdate.TryStart(info, i => throw new Win32Exception(2)));

            Assert.AreEqual(2, ex.NativeErrorCode);
        }

        [TestMethod]
        public void TheStartPassesOnAnyOtherException()
        {
            var info = ElevatedUpdate.StartInfo(Exe, false, 1);

            Assert.ThrowsException<InvalidOperationException>(() =>
                ElevatedUpdate.TryStart(info, i => throw new InvalidOperationException("no")));
        }

        [TestMethod]
        public void ThePidIsTheNumberGivenByPid()
        {
            Assert.AreEqual(4321, ElevatedUpdate.PlannerPid(new[] {"/update", "--pid=4321"}));
        }

        [TestMethod]
        public void ThePidIsFoundAmongOtherArguments()
        {
            Assert.AreEqual(77, ElevatedUpdate.PlannerPid(new[] {"/updatebeta", "--other=1", "--pid=77", "x"}));
        }

        [TestMethod]
        public void ThePidIsNullWithoutAPidArgument()
        {
            Assert.IsNull(ElevatedUpdate.PlannerPid(new[] {"/update"}));
            Assert.IsNull(ElevatedUpdate.PlannerPid(new string[0]));
        }

        [TestMethod]
        public void ThePidIsNullWhenItIsNotANumber()
        {
            Assert.IsNull(ElevatedUpdate.PlannerPid(new[] {"/update", "--pid=abc"}));
            Assert.IsNull(ElevatedUpdate.PlannerPid(new[] {"/update", "--pid="}));
        }

        // ---- FreeLog, WaitForExit and the log file names ----

        private string root;

        [TestInitialize]
        public void Setup()
        {
            root = Path.Combine(Path.GetTempPath(), "DHHElevated-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (!Directory.Exists(root))
                return;

            // a file with its own ACL may not hand out its rights to the delete: give them back first
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var security = File.GetAccessControl(file);
                    security.SetAccessRuleProtection(false, false);
                    File.SetAccessControl(file, security);
                }
                catch
                {
                    // the delete below says what is wrong
                }
            }

            Directory.Delete(root, true);
        }

        [TestMethod]
        public void ALogThisUserCantWriteIsRenamedToOldAndItsTextIsKept()
        {
            var log = Path.Combine(root, "MissionPlanner.log");
            File.WriteAllText(log, "from the admin run");
            ReadOnlyByAcl(log);

            var moved = ElevatedUpdate.FreeLog(log);

            Assert.AreEqual(Path.Combine(root, "MissionPlanner-old.log"), moved);
            Assert.IsFalse(File.Exists(log));
            Assert.AreEqual("from the admin run", File.ReadAllText(moved));
        }

        [TestMethod]
        public void ALogThisUserCantWriteGetsTheNextOldNameWhenOldExists()
        {
            var log = Path.Combine(root, "MissionPlanner.log");
            File.WriteAllText(log, "newest");
            File.WriteAllText(Path.Combine(root, "MissionPlanner-old.log"), "older");
            ReadOnlyByAcl(log);

            var moved = ElevatedUpdate.FreeLog(log);

            Assert.AreEqual(Path.Combine(root, "MissionPlanner-old-1.log"), moved);
            Assert.AreEqual("newest", File.ReadAllText(moved));
            Assert.AreEqual("older", File.ReadAllText(Path.Combine(root, "MissionPlanner-old.log")));
        }

        [TestMethod]
        public void ALogThisUserCanWriteIsLeftAlone()
        {
            var log = Path.Combine(root, "MissionPlanner.log");
            File.WriteAllText(log, "mine");

            Assert.IsNull(ElevatedUpdate.FreeLog(log));

            Assert.AreEqual("mine", File.ReadAllText(log));
            Assert.IsFalse(File.Exists(Path.Combine(root, "MissionPlanner-old.log")));
        }

        [TestMethod]
        public void ALogAnotherProcessHasOpenForExclusiveUseIsLeftAlone()
        {
            var log = Path.Combine(root, "MissionPlanner.log");
            File.WriteAllText(log, "in use");

            using (new FileStream(log, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.IsNull(ElevatedUpdate.FreeLog(log));
            }

            Assert.AreEqual("in use", File.ReadAllText(log));
            Assert.IsFalse(File.Exists(Path.Combine(root, "MissionPlanner-old.log")));
        }

        [TestMethod]
        public void NothingHappensWhenThereIsNoLog()
        {
            var log = Path.Combine(root, "MissionPlanner.log");

            Assert.IsNull(ElevatedUpdate.FreeLog(log));

            Assert.AreEqual(0, Directory.GetFileSystemEntries(root).Length);
        }

        [TestMethod]
        public void NothingThrowsWhenTheLogFolderIsMissing()
        {
            Assert.IsNull(ElevatedUpdate.FreeLog(Path.Combine(root, "missing", "MissionPlanner.log")));
        }

        [TestMethod]
        public void TheWaitIsTrueForAPidNoProcessHas()
        {
            var used = new System.Collections.Generic.HashSet<int>();
            foreach (var p in Process.GetProcesses())
            {
                used.Add(p.Id);
                p.Dispose();
            }

            var pid = 4000000;
            while (used.Contains(pid))
                pid += 4;

            Assert.IsTrue(ElevatedUpdate.WaitForExit(pid, TimeSpan.FromSeconds(30)));
        }

        [TestMethod]
        public void TheWaitIsTrueAtOnceForARunningProgramWithAnotherName()
        {
            var info = new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using (var other = Process.Start(info))
            {
                try
                {
                    var watch = Stopwatch.StartNew();
                    var result = ElevatedUpdate.WaitForExit(other.Id, TimeSpan.FromSeconds(25));
                    watch.Stop();

                    Assert.IsTrue(result);
                    Assert.IsFalse(other.HasExited, "the other program must still be running");
                    Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(10), "took " + watch.Elapsed);
                }
                finally
                {
                    if (!other.HasExited)
                        other.Kill();
                }
            }
        }

        [TestMethod]
        public void TheWaitIsTrueForAProgramThatHasExited()
        {
            var info = new ProcessStartInfo("cmd.exe", "/c exit 0")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };

            int pid;
            using (var other = Process.Start(info))
            {
                pid = other.Id;
                other.WaitForExit();
            }

            Assert.IsTrue(ElevatedUpdate.WaitForExit(pid, TimeSpan.FromSeconds(30)));
        }

        [TestMethod]
        public void TheWaitIsFalseWhenTheSameProgramIsStillRunningAtTheTimeout()
        {
            // this test run is the "same program" for itself and does not exit during the wait
            Assert.IsFalse(ElevatedUpdate.WaitForExit(Process.GetCurrentProcess().Id,
                TimeSpan.FromMilliseconds(300)));
        }

        [TestMethod]
        public void TheLogIsMissionPlannerLogInTheDataFolderOfARunWithTheConfigAsItIs()
        {
            var data = Path.Combine(root, "DHHPlanner");

            RunLogWith(false, null);

            CollectionAssert.AreEqual(new[] {"MissionPlanner.log"}, Names(data));
        }

        [TestMethod]
        public void TheLogOfTheChangedConfigIsTheGivenFileAndNothingIsMadeInTheDataFolder()
        {
            var install = Path.Combine(root, "install");
            Directory.CreateDirectory(install);

            RunLogWith(true, Path.Combine(install, "MissionPlanner-update.log"));

            CollectionAssert.AreEqual(new[] {"MissionPlanner-update.log"}, Names(install));
            Assert.IsFalse(Directory.Exists(Path.Combine(root, "DHHPlanner")));
        }

        [TestMethod]
        public void TheChangedConfigLeavesTheOriginalAsItWas()
        {
            var doc = new XmlDocument();
            doc.LoadXml("<log4net><appender name=\"a\"><file value=\"x.log\"/></appender></log4net>");

            var changed = ElevatedUpdate.UpdateLogConfig(doc.DocumentElement, "y.log");

            Assert.AreEqual("y.log", changed.SelectSingleNode(".//appender/file").Attributes["value"].Value);
            Assert.AreEqual("x.log", doc.SelectSingleNode("//appender/file").Attributes["value"].Value);
        }

        private static string[] Names(string dir)
        {
            return Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        }

        // the real app.config's RollingFile appender, run by log4net with ALLUSERSPROFILE pointing to the temp folder;
        // changed: as the admin run of an update has it, writing to the file given
        private void RunLogWith(bool changed, string file)
        {
            var dir = AppDomain.CurrentDomain.BaseDirectory;
            while (dir != null && !(File.Exists(Path.Combine(dir, "app.config")) &&
                                    File.Exists(Path.Combine(dir, "MissionPlanner.csproj"))))
                dir = Path.GetDirectoryName(dir);
            if (dir == null)
                Assert.Inconclusive("app.config of the repository not found above " +
                                    AppDomain.CurrentDomain.BaseDirectory);

            var config = new XmlDocument();
            config.Load(Path.Combine(dir, "app.config"));
            var appender = config.SelectSingleNode("//log4net/appender[@name='RollingFile']");
            Assert.IsNotNull(appender, "no RollingFile appender in app.config");

            var doc = new XmlDocument();
            var top = (XmlElement) doc.AppendChild(doc.CreateElement("log4net"));
            top.AppendChild(doc.ImportNode(appender, true));
            var rootNode = top.AppendChild(doc.CreateElement("root"));
            var level = rootNode.AppendChild(doc.CreateElement("level"));
            ((XmlElement) level).SetAttribute("value", "DEBUG");
            var appenderRef = rootNode.AppendChild(doc.CreateElement("appender-ref"));
            ((XmlElement) appenderRef).SetAttribute("ref", "RollingFile");
            if (changed)
                top = ElevatedUpdate.UpdateLogConfig(top, file);

            var oldProfile = Environment.GetEnvironmentVariable("ALLUSERSPROFILE");
            var name = "ElevatedUpdateTests-" + Guid.NewGuid().ToString("N");
            try
            {
                Environment.SetEnvironmentVariable("ALLUSERSPROFILE", root);

                var repository = LogManager.CreateRepository(name);
                XmlConfigurator.Configure(repository, top);
                LogManager.GetLogger(name, "test").Info("a line");
                repository.Shutdown();
            }
            finally
            {
                Environment.SetEnvironmentVariable("ALLUSERSPROFILE", oldProfile);
            }
        }
        // the file only this user can read, as the older Updater's admin run leaves it: its own ACL, nothing inherited
        private static void ReadOnlyByAcl(string file)
        {
            var user = WindowsIdentity.GetCurrent().User;
            var security = File.GetAccessControl(file);
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(user,
                FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, AccessControlType.Allow));
            File.SetAccessControl(file, security);

            try
            {
                using (new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    Assert.Inconclusive("this account can still write the file after the ACL change");
            }
            catch (UnauthorizedAccessException)
            {
                // as meant
            }
        }
    }
}
