using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Web.WebView2.Core;
using MissionPlanner.Utilities.Tests;

namespace MissionPlannerTests.DHH
{
    /// <summary>
    /// The browser settings the app's web pages share and the clearing of the crash dumps the browsers keep. The class is
    /// looked up by name, so a missing class or member fails an assertion instead of stopping the build. The clearing
    /// works in a folder of its own under Temp; no test calls the clearing that takes no folder, as it works in the
    /// user's own folders.
    /// </summary>
    [TestClass]
    public class BrowsersTests
    {
        private const string TypeName = "DHH.Planner.Browsers";
        private const string ViewerTypeName = "DHH.Planner.LogViewerAssets";
        private const string UserDataVariable = "WEBVIEW2_USER_DATA_FOLDER";
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private string _folder;

        [TestInitialize]
        public void MakeFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), "BrowsersTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TestCleanup]
        public void RemoveFolder()
        {
            Directory.Delete(_folder, true);
        }

        private static Type Browsers()
        {
            var type = typeof(MissionPlanner.MainV2).Assembly.GetType(TypeName, false);
            Assert.IsNotNull(type, TypeName + " is not in MissionPlanner.exe");
            return type;
        }

        private static MethodInfo Method(string name, params Type[] parameters)
        {
            var method = Browsers().GetMethod(name, Static, null, parameters, null);
            Assert.IsNotNull(method, TypeName + "." + name + "(" + string.Join(", ", parameters.Select(a => a.Name)) +
                                     ") is not there");
            return method;
        }

        // the user data folder's crash dumps, cleared to the limit
        private static void ClearCrashDumps(string folder, long limit)
        {
            var method = Method("ClearCrashDumps", typeof(string), typeof(long));
            try
            {
                method.Invoke(null, new object[] {folder, limit});
            }
            catch (TargetInvocationException e)
            {
                Assert.Fail("ClearCrashDumps(" + (folder ?? "null") + ", " + limit + ") threw " + e.InnerException);
            }
        }

        private string Reports => Path.Combine(_folder, "EBWebView", "Crashpad", "reports");

        // a file of the given size, last written the given number of minutes ago, in the folder given or under _folder
        private string Make(string path, int size, int minutesOld = 0)
        {
            path = Path.Combine(_folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new byte[size]);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesOld));
            return path;
        }

        private string Dump(string name, int size, int minutesOld = 0)
        {
            return Make(Path.Combine("EBWebView", "Crashpad", "reports", name), size, minutesOld);
        }

        private string[] Left()
        {
            return Directory.GetFiles(_folder, "*", SearchOption.AllDirectories)
                .Select(a => a.Substring(_folder.Length + 1).Replace('\\', '/'))
                .OrderBy(a => a, StringComparer.Ordinal).ToArray();
        }

        private string[] LeftInReports()
        {
            return Directory.GetFiles(Reports).Select(Path.GetFileName).OrderBy(a => a, StringComparer.Ordinal)
                .ToArray();
        }

        // W1: the options every page's browser is made with

        [TestMethod]
        public void SharedOptions_KeepTheCrashReportsOnThisComputer()
        {
            var options = (CoreWebView2EnvironmentOptions) Method("SharedOptions").Invoke(null, null);

            Assert.IsNotNull(options, "SharedOptions() returned null");
            Assert.IsTrue(options.IsCustomCrashReportingEnabled, "IsCustomCrashReportingEnabled is false");
        }

        [TestMethod]
        public void SharedOptions_AddNoBrowserArgumentsOrOtherSettings()
        {
            var options = (CoreWebView2EnvironmentOptions) Method("SharedOptions").Invoke(null, null);
            var plain = new CoreWebView2EnvironmentOptions();

            Assert.IsNotNull(options, "SharedOptions() returned null");
            Assert.AreEqual(plain.AdditionalBrowserArguments, options.AdditionalBrowserArguments,
                "SharedOptions() adds browser arguments: the pages need the network");
            Assert.AreEqual(plain.Language, options.Language, "SharedOptions() sets a language");
            Assert.AreEqual(plain.TargetCompatibleBrowserVersion, options.TargetCompatibleBrowserVersion,
                "SharedOptions() sets a browser version");
        }

        [TestMethod]
        public void SharedEnvironment_IsMadeAnewAtEveryCallAndKeptNowhere()
        {
            var method = Method("SharedEnvironment");
            Assert.IsTrue(typeof(Task<CoreWebView2Environment>).IsAssignableFrom(method.ReturnType),
                "SharedEnvironment() returns " + method.ReturnType + ", not Task<CoreWebView2Environment>");

            var kept = Browsers().GetFields(Static).Where(a => !a.IsLiteral &&
                                                               (typeof(Task).IsAssignableFrom(a.FieldType) ||
                                                                a.FieldType == typeof(CoreWebView2Environment)))
                .Select(a => a.Name).ToList();
            Assert.AreEqual(0, kept.Count, "Browsers keeps an environment in a static field: " + string.Join(", ", kept));

            // it makes the environment itself, with the shared options
            var ops = IlOps.Of(method);
            int create = IlOps.First(ops, a => IlOps.Names(a, typeof(CoreWebView2Environment).FullName, "CreateAsync"));
            int options = IlOps.First(ops, a => IlOps.Names(a, TypeName, "SharedOptions"));
            Assert.AreNotEqual(-1, create, "SharedEnvironment() does not call CoreWebView2Environment.CreateAsync");
            Assert.AreNotEqual(-1, options, "SharedEnvironment() does not call Browsers.SharedOptions");
            Assert.IsTrue(options < create, "SharedEnvironment() reads SharedOptions() after CreateAsync");
        }

        // K1: the newest dumps stay while they fit, the rest go

        [TestMethod]
        public void TheDumpLimitIs30MB()
        {
            var field = Browsers().GetField("DumpLimit", Static);
            Assert.IsNotNull(field, TypeName + ".DumpLimit is not there");
            Assert.IsTrue(field.IsLiteral, "DumpLimit is not a const");
            Assert.AreEqual(30L * 1024 * 1024, field.GetRawConstantValue(), "DumpLimit");
        }

        [TestMethod]
        public void ClearCrashDumps_KeepsTheNewestWithinTheLimitAndDeletesFromTheFirstThatDoesNotFit()
        {
            // the names are not in the order of the age
            Dump("b.dmp", 400, 1);
            Dump("d.dmp", 400, 2);
            Dump("a.dmp", 400, 3);
            // small enough to fit, but older than one that goes
            Dump("c.dmp", 10, 4);

            ClearCrashDumps(_folder, 1000);

            CollectionAssert.AreEqual(new[] {"b.dmp", "d.dmp"}, LeftInReports());
        }

        [TestMethod]
        public void ClearCrashDumps_KeepsAllThatFitExactly()
        {
            Dump("a.dmp", 500, 1);
            Dump("b.dmp", 500, 2);

            ClearCrashDumps(_folder, 1000);

            CollectionAssert.AreEqual(new[] {"a.dmp", "b.dmp"}, LeftInReports());
        }

        // K2: nothing else is touched

        [TestMethod]
        public void ClearCrashDumps_TouchesOnlyTheDumpsInTheReportsFolder()
        {
            Dump("a.dmp", 100, 1);
            Dump("b.dmp", 100, 2);
            Dump("a.meta", 100, 1);
            Dump("note.txt", 100, 2);
            Dump(Path.Combine("sub", "inner.dmp"), 100, 3);
            Make(Path.Combine("EBWebView", "Crashpad", "metadata"), 100);
            Make(Path.Combine("EBWebView", "Crashpad", "settings.dat"), 100);
            Make(Path.Combine("EBWebView", "Crashpad", "attachments", "x.dmp"), 100);
            Make(Path.Combine("EBWebView", "Crashpad", "elsewhere.dmp"), 100);
            Make(Path.Combine("EBWebView", "other.dmp"), 100);
            Make("root.dmp", 100);

            // nothing fits, so every dump of the folder goes
            ClearCrashDumps(_folder, 0);

            CollectionAssert.AreEqual(new[]
            {
                "EBWebView/Crashpad/attachments/x.dmp", "EBWebView/Crashpad/elsewhere.dmp",
                "EBWebView/Crashpad/metadata", "EBWebView/Crashpad/reports/a.meta",
                "EBWebView/Crashpad/reports/note.txt", "EBWebView/Crashpad/reports/sub/inner.dmp",
                "EBWebView/Crashpad/settings.dat", "EBWebView/other.dmp", "root.dmp"
            }, Left());
        }

        // K7: a dump is a file whose extension is .dmp, whatever its case, and no longer one that only starts with it

        [TestMethod]
        public void ClearCrashDumps_FilesWithALongerExtensionAreNotDumpsAndAreNeitherCountedNorDeleted()
        {
            Dump("new.dmpbak", 400, 1);
            Dump("mid.dmpx", 400, 2);
            Dump("old.dmp", 10, 3);

            ClearCrashDumps(_folder, 300);

            CollectionAssert.AreEqual(new[] {"mid.dmpx", "new.dmpbak", "old.dmp"}, LeftInReports());
        }

        [TestMethod]
        public void ClearCrashDumps_AnUpperCaseExtensionIsStillADump()
        {
            Dump("keep.dmp", 100, 1);
            Dump("A.DMP", 400, 2);

            ClearCrashDumps(_folder, 300);

            CollectionAssert.AreEqual(new[] {"keep.dmp"}, LeftInReports());
        }

        // K8: whatever the folder is, the clearing throws nothing

        [TestMethod]
        public void ClearCrashDumps_APathWithACharacterThatIsNotAllowedThrowsNothing()
        {
            ClearCrashDumps(_folder + "\\a|b", 100);
            ClearCrashDumps(_folder + "\\<dir", 100);
            ClearCrashDumps("C:\\no*such?folder", 100);
        }

        [TestMethod]
        public void ClearCrashDumps_ReportsThatIsAFileThrowsNothingAndLeavesIt()
        {
            Make(Path.Combine("EBWebView", "Crashpad", "reports"), 10);

            ClearCrashDumps(_folder, 0);

            CollectionAssert.AreEqual(new[] {"EBWebView/Crashpad/reports"}, Left());
        }

        // K3: no folder, no trouble and nothing made

        [TestMethod]
        public void ClearCrashDumps_NoFolderOrAFolderThatIsNotThereIsNoTroubleAndMakesNothing()
        {
            var missing = Path.Combine(_folder, "missing");

            ClearCrashDumps(null, 1000);
            ClearCrashDumps("", 1000);
            ClearCrashDumps(missing, 1000);

            Assert.IsFalse(Directory.Exists(missing), "the clearing made the folder that was not there");
            Assert.AreEqual(0, Left().Length + Directory.GetDirectories(_folder).Length, "something was made in " + _folder);
        }

        [TestMethod]
        public void ClearCrashDumps_AFolderWithNoReportsIsNoTroubleAndMakesNothing()
        {
            Make(Path.Combine("EBWebView", "Crashpad", "metadata"), 100);
            Make("root.dmp", 100);

            ClearCrashDumps(_folder, 0);

            CollectionAssert.AreEqual(new[] {"EBWebView/Crashpad/metadata", "root.dmp"}, Left());
            Assert.IsFalse(Directory.Exists(Reports), "the clearing made the reports folder");
        }

        // K4: a dump another process holds stays, the rest still go

        [TestMethod]
        public void ClearCrashDumps_ADumpThatIsOpenStaysAndTheOthersAreStillCleared()
        {
            Dump("new1.dmp", 400, 1);
            Dump("new2.dmp", 400, 2);
            var held = Dump("held.dmp", 400, 3);
            Dump("old.dmp", 400, 4);

            using (File.Open(held, FileMode.Open, FileAccess.Write, FileShare.Read))
                ClearCrashDumps(_folder, 1000);

            CollectionAssert.AreEqual(new[] {"held.dmp", "new1.dmp", "new2.dmp"}, LeftInReports());
        }

        // K5: which folders, and that the app clears them once a launch, off the main thread

        private static string Name(string folder)
        {
            return Path.GetFileName(folder.TrimEnd('\\', '/'));
        }

        private static List<string> Folders()
        {
            var folders = Method("Folders").Invoke(null, null) as IEnumerable<string>;
            Assert.IsNotNull(folders, TypeName + ".Folders() returned no list of folders");
            return folders.ToList();
        }

        [TestMethod]
        public void Folders_AreTheOneTheVariableNamesAndTheViewers()
        {
            var original = Environment.GetEnvironmentVariable(UserDataVariable);
            var named = Path.Combine(_folder, "named");
            try
            {
                Environment.SetEnvironmentVariable(UserDataVariable, named);
                var folders = Folders();

                CollectionAssert.Contains(folders.Select(a => a.TrimEnd('\\', '/').ToLowerInvariant()).ToList(),
                    named.ToLowerInvariant(), "the folder of " + UserDataVariable + " is not in " +
                                              string.Join(" | ", folders));
                Assert.AreEqual(1, folders.Count(a => Name(a) == "WebView2Viewer"),
                    "folders named WebView2Viewer in " + string.Join(" | ", folders));
                Assert.AreEqual(2, folders.Count, "folders: " + string.Join(" | ", folders));
            }
            finally
            {
                Environment.SetEnvironmentVariable(UserDataVariable, original);
            }
        }

        [TestMethod]
        public void Folders_WithNoVariableAreTheViewersOnly()
        {
            var original = Environment.GetEnvironmentVariable(UserDataVariable);
            try
            {
                Environment.SetEnvironmentVariable(UserDataVariable, null);
                var folders = Folders();

                Assert.AreEqual(1, folders.Count, "folders: " + string.Join(" | ", folders));
                Assert.AreEqual("WebView2Viewer", Name(folders[0]), "the folder is " + folders[0]);
            }
            finally
            {
                Environment.SetEnvironmentVariable(UserDataVariable, original);
            }
        }

        [TestMethod]
        public void TheViewersFolderIsOpenToTheAssembly()
        {
            var viewer = typeof(MissionPlanner.MainV2).Assembly.GetType(ViewerTypeName, false);
            Assert.IsNotNull(viewer, ViewerTypeName + " is not in MissionPlanner.exe");
            var method = viewer.GetMethod("UserDataFolder", Static, null, Type.EmptyTypes, null);
            Assert.IsNotNull(method, ViewerTypeName + ".UserDataFolder() is not there");
            Assert.IsTrue(method.IsAssembly || method.IsPublic,
                ViewerTypeName + ".UserDataFolder() is private: Browsers cannot name the viewer's folder");
        }

        [TestMethod]
        public void ClearCrashDumpsOfAllFoldersNeverLetsAnErrorOut()
        {
            // the clearing that takes no folder works in the user's folders, so it is read here, not run
            var method = Method("ClearCrashDumps");
            Assert.AreEqual(typeof(void), method.ReturnType, "ClearCrashDumps() returns a value");
            Assert.IsTrue(method.GetMethodBody().ExceptionHandlingClauses.Any(a => a.Flags == ExceptionHandlingClauseOptions.Clause),
                "ClearCrashDumps() has no try with a catch: an error would reach the caller");
        }

        // where Program.Start calls the clearing: after DataCleanup.Start, and from a pool thread
        [TestMethod]
        public void TheAppClearsTheCrashDumpsOnceALaunchAfterDataCleanupOnAPoolThread()
        {
            var program = typeof(MissionPlanner.Program);
            var holders = new[] {program}.Concat(program.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));
            var all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
                      BindingFlags.DeclaredOnly;
            var bodies = new Dictionary<MethodBase, List<IlOps.Op>>();
            foreach (var type in holders)
                foreach (MethodBase method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
                    try
                    {
                        if (method.GetMethodBody() != null)
                            bodies[method] = IlOps.Of(method);
                    }
                    catch (Exception)
                    {
                    }

            Func<IlOps.Op, bool> clears = a => IlOps.Names(a, TypeName, "ClearCrashDumps") &&
                                                ((MethodBase) a.Member).GetParameters().Length == 0;
            Func<IlOps.Op, bool> cleanup = a => IlOps.Names(a, "MissionPlanner.Utilities.DataCleanup", "Start");

            var start = bodies.Where(a => a.Value.Any(cleanup)).Select(a => a.Key).FirstOrDefault();
            Assert.IsNotNull(start, "no method of Program calls DataCleanup.Start");
            var ops = bodies[start];
            Assert.IsFalse(ops.Any(clears), "Program." + start.Name + " calls Browsers.ClearCrashDumps() itself: " +
                                            "that is the main thread");

            // what the pool thread runs: a method (a lambda) that calls the clearing, or the clearing itself
            var targets = bodies.Where(a => a.Value.Any(clears)).Select(a => (MemberInfo) a.Key).ToList();
            int started = IlOps.First(ops, cleanup);
            int queued = ops.FindIndex(a => a.Code == OpCodes.Ldftn && a.Member != null &&
                                            (targets.Contains(a.Member) || clears(a)));
            Assert.AreNotEqual(-1, queued, "Program." + start.Name + " hands no call of Browsers.ClearCrashDumps() " +
                                           "to another thread");
            Assert.IsTrue(started < queued, "Program." + start.Name + " clears the crash dumps before it starts " +
                                            "DataCleanup");
            int pool = ops.FindIndex(queued, a => a.Member != null &&
                                                  (IlOps.Names(a, "System.Threading.Tasks.Task", "Run") ||
                                                   IlOps.Names(a, "System.Threading.Tasks.TaskFactory", "StartNew") ||
                                                   IlOps.Names(a, "System.Threading.ThreadPool", "QueueUserWorkItem") ||
                                                   IlOps.Names(a, "System.Threading.ThreadPool",
                                                       "UnsafeQueueUserWorkItem")));
            Assert.AreNotEqual(-1, pool, "the call of Browsers.ClearCrashDumps() is not queued on the thread pool");
        }
    }
}
