using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Utilities.Tests;

namespace MissionPlannerTests.DHH
{
    /// <summary>
    /// Unpacking the packaged log viewer into the user's folder. The class is looked up by name, so a missing class
    /// fails an assertion instead of stopping the build. Each test works in its own temp folder.
    /// </summary>
    [TestClass]
    public class LogViewerAssetsTests
    {
        private const string TypeName = "DHH.Planner.LogViewerAssets";

        private string _temp;
        private string _root;
        private string _realAppName;
        private string _ownAppName;

        [TestInitialize]
        public void Setup()
        {
            _temp = Path.Combine(Path.GetTempPath(), "LogViewerAssetsTests_" + Guid.NewGuid().ToString("N"));
            _root = Path.Combine(_temp, "root");
            Directory.CreateDirectory(_root);

            // Prepare and Apply work under %LOCALAPPDATA%\<AppConfigName>: a name of this test's own keeps the user's
            // real LogViewerLog and WebView2Viewer folders out of reach
            _realAppName = MissionPlanner.Utilities.Settings.AppConfigName;
            _ownAppName = "LogViewerAssetsTests_" + Guid.NewGuid().ToString("N");
            MissionPlanner.Utilities.Settings.AppConfigName = _ownAppName;
        }

        [TestCleanup]
        public void Cleanup()
        {
            MissionPlanner.Utilities.Settings.AppConfigName = _realAppName;
            foreach (var folder in new[]
                     {
                         _temp,
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                             _ownAppName)
                     })
                Remove(folder);
        }

        // a browser of the folder may still be ending: tried again for up to 10 seconds
        private static void Remove(string folder)
        {
            for (var i = 0; i < 40 && Directory.Exists(folder); i++)
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (IOException)
                {
                    System.Threading.Thread.Sleep(250);
                }
                catch (UnauthorizedAccessException)
                {
                    System.Threading.Thread.Sleep(250);
                }
            }
        }

        private static Type Assets()
        {
            var type = typeof(MissionPlanner.MainV2).Assembly.GetType(TypeName, false);
            Assert.IsNotNull(type, TypeName + " is not in MissionPlanner.exe");
            return type;
        }

        private static string Extract(string zipPath, string root)
        {
            var method = Assets().GetMethod("Extract", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(string), typeof(string)}, null);
            Assert.IsNotNull(method, TypeName + ".Extract(string, string) is not there");
            try
            {
                return (string) method.Invoke(null, new object[] {zipPath, root});
            }
            catch (TargetInvocationException e)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        private string MakeZip(string name, params string[] entries)
        {
            // entry text is its own name unless "name=text"; a name ending in / is a folder
            var path = Path.Combine(_temp, name);
            using (var stream = File.Create(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var entry in entries)
                {
                    var parts = entry.Split(new[] {'='}, 2);
                    var item = zip.CreateEntry(parts[0]);
                    if (parts[0].EndsWith("/"))
                        continue;
                    using (var writer = new StreamWriter(item.Open(), new UTF8Encoding(false)))
                        writer.Write(parts.Length > 1 ? parts[1] : parts[0]);
                }
            }

            return path;
        }

        private static string Hash8(string zipPath)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(File.ReadAllBytes(zipPath)).Take(4).Select(b => b.ToString("x2")));
        }

        private static void AssertInvalid(Action action, string what)
        {
            try
            {
                action();
            }
            catch (InvalidDataException)
            {
                return;
            }

            Assert.Fail(what + " did not throw InvalidDataException");
        }

        // Extract

        [TestMethod]
        public void Extract_UnpacksIntoAFolderNamedByTheHashOfTheZip()
        {
            var zip = MakeZip("viewer.zip", "index.html=<html/>", "assets/app.js=var a;");

            var folder = Extract(zip, _root);

            Assert.AreEqual(Path.Combine(_root, Hash8(zip)), folder.TrimEnd('\\', '/'));
            Assert.AreEqual("<html/>", File.ReadAllText(Path.Combine(folder, "index.html")));
            Assert.AreEqual("var a;", File.ReadAllText(Path.Combine(folder, "assets", "app.js")));
            Assert.IsTrue(File.Exists(Path.Combine(folder, ".complete")), ".complete is not there");
        }

        [TestMethod]
        public void Extract_FolderEntriesAndNestedFolders_AreCreated()
        {
            var zip = MakeZip("viewer.zip", "empty/", "a/b/c/", "a/b/c/deep.txt=deep");

            var folder = Extract(zip, _root);

            Assert.IsTrue(Directory.Exists(Path.Combine(folder, "empty")), "empty folder is not there");
            Assert.AreEqual("deep", File.ReadAllText(Path.Combine(folder, "a", "b", "c", "deep.txt")));
        }

        [TestMethod]
        public void Extract_AlreadyComplete_IsNotUnpackedAgain()
        {
            var zip = MakeZip("viewer.zip", "index.html=original");
            var folder = Extract(zip, _root);
            File.WriteAllText(Path.Combine(folder, "index.html"), "edited");

            var again = Extract(zip, _root);

            Assert.AreEqual(folder.TrimEnd('\\', '/'), again.TrimEnd('\\', '/'));
            Assert.AreEqual("edited", File.ReadAllText(Path.Combine(again, "index.html")));
        }

        [TestMethod]
        public void Extract_HalfUnpackedFolder_IsRedoneClean()
        {
            var zip = MakeZip("viewer.zip", "index.html=fresh");
            var half = Path.Combine(_root, Hash8(zip));
            Directory.CreateDirectory(half);
            File.WriteAllText(Path.Combine(half, "index.html"), "torn");
            File.WriteAllText(Path.Combine(half, "leftover.txt"), "old");

            var folder = Extract(zip, _root);

            Assert.AreEqual("fresh", File.ReadAllText(Path.Combine(folder, "index.html")));
            Assert.IsFalse(File.Exists(Path.Combine(folder, "leftover.txt")), "leftover of the torn unpack is still there");
            Assert.IsTrue(File.Exists(Path.Combine(folder, ".complete")), ".complete is not there");
        }

        [TestMethod]
        public void Extract_OlderHashFolders_AreRemoved()
        {
            var old = Path.Combine(_root, "deadbeef");
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, "index.html"), "old viewer");
            var zip = MakeZip("viewer.zip", "index.html=new");

            var folder = Extract(zip, _root);

            Assert.IsFalse(Directory.Exists(old), "the old viewer folder is still there");
            Assert.IsTrue(Directory.Exists(folder), "the new viewer folder is not there");
        }

        [TestMethod]
        public void Extract_ChangedZip_GetsAnotherFolder()
        {
            var first = Extract(MakeZip("one.zip", "index.html=one"), _root);
            var second = Extract(MakeZip("two.zip", "index.html=two"), _root);

            Assert.AreNotEqual(first.TrimEnd('\\', '/'), second.TrimEnd('\\', '/'));
            Assert.AreEqual("two", File.ReadAllText(Path.Combine(second, "index.html")));
            Assert.IsFalse(Directory.Exists(first), "the first viewer folder is still there");
        }

        [TestMethod]
        public void Extract_MissingZip_ThrowsFileNotFound()
        {
            var missing = Path.Combine(_temp, "nope.zip");
            try
            {
                Extract(missing, _root);
            }
            catch (FileNotFoundException)
            {
                return;
            }

            Assert.Fail("a missing zip did not throw FileNotFoundException");
        }

        // zip slip

        private void AssertEscapeRefused(string entry)
        {
            var zip = MakeZip("evil.zip", "index.html=ok", entry + "=pwned");

            AssertInvalid(() => Extract(zip, _root), "entry '" + entry + "'");

            Assert.IsFalse(File.Exists(Path.Combine(_temp, "evil.txt")), "evil.txt was written next to the root");
            Assert.IsFalse(File.Exists(Path.GetFullPath(Path.Combine(_root, "..", "..", "evil.txt"))),
                "evil.txt was written two folders above the root");
            Assert.IsFalse(File.Exists(Path.Combine(_root, "evil.txt")), "evil.txt was written in the root");
            foreach (var folder in Directory.GetDirectories(_root))
                Assert.IsFalse(File.Exists(Path.Combine(folder, ".complete")),
                    "'" + folder + "' is marked complete after a refused zip");
        }

        [TestMethod]
        public void Extract_BackslashParentEntry_Refused()
        {
            AssertEscapeRefused(@"..\evil.txt");
        }

        [TestMethod]
        public void Extract_SlashParentEntry_Refused()
        {
            AssertEscapeRefused("../../evil.txt");
        }

        [TestMethod]
        public void Extract_ParentInTheMiddle_Refused()
        {
            AssertEscapeRefused("assets/../../evil.txt");
        }

        [TestMethod]
        public void Extract_DriveRootedEntry_Refused()
        {
            var target = Path.Combine(_temp, "evil.txt");
            var zip = MakeZip("evil.zip", "index.html=ok", target + "=pwned");

            AssertInvalid(() => Extract(zip, _root), "entry '" + target + "'");

            Assert.IsFalse(File.Exists(target), "the absolute-path entry was written");
        }

        [TestMethod]
        public void Extract_SlashRootedEntry_Refused()
        {
            AssertEscapeRefused("/evil.txt");
        }

        // edge cases

        [TestMethod]
        public void Extract_RootFolderNotThereYet_IsCreated()
        {
            var root = Path.Combine(_temp, "not", "yet");
            var zip = MakeZip("viewer.zip", "index.html=x");

            var folder = Extract(zip, root);

            Assert.IsTrue(File.Exists(Path.Combine(folder, "index.html")), "index.html is not there");
        }

        [TestMethod]
        public void Extract_StreamNamedEntry_Refused()
        {
            var zip = MakeZip("evil.zip", "index.html=ok", "index.html:evil=pwned");

            AssertInvalid(() => Extract(zip, _root), "entry 'index.html:evil'");
        }

        [TestMethod]
        public void Extract_DotEntries_StayInsideTheFolder()
        {
            var zip = MakeZip("viewer.zip", "./", "./a.txt=a", "b/./c.txt=c", "d/../e.txt=e");

            var folder = Extract(zip, _root);

            Assert.AreEqual("a", File.ReadAllText(Path.Combine(folder, "a.txt")));
            Assert.AreEqual("c", File.ReadAllText(Path.Combine(folder, "b", "c.txt")));
            Assert.AreEqual("e", File.ReadAllText(Path.Combine(folder, "e.txt")));
        }

        [TestMethod]
        public void Extract_NamesDifferingOnlyInCase_DoNotThrowOrEscape()
        {
            var zip = MakeZip("viewer.zip", "A.txt=upper", "a.txt=lower");

            var folder = Extract(zip, _root);

            Assert.IsTrue(File.Exists(Path.Combine(folder, "a.txt")), "a.txt is not there");
            Assert.IsTrue(File.Exists(Path.Combine(folder, ".complete")), ".complete is not there");
            Assert.AreEqual(1, Directory.GetFiles(folder).Count(a => Path.GetFileName(a) != ".complete"),
                "case-insensitive names must land in one file");
        }

        [TestMethod]
        public void Extract_BackslashFolderEntry_IsAFolder()
        {
            var zip = MakeZip("viewer.zip", @"win\", @"win\inner.txt=inner");

            var folder = Extract(zip, _root);

            Assert.AreEqual("inner", File.ReadAllText(Path.Combine(folder, "win", "inner.txt")));
        }

        [TestMethod]
        public void Extract_EmptyZip_IsCompleteAndEmpty()
        {
            var zip = MakeZip("empty.zip");

            var folder = Extract(zip, _root);

            Assert.IsTrue(File.Exists(Path.Combine(folder, ".complete")), ".complete is not there");
        }

        [TestMethod]
        public void Extract_NotAZip_ThrowsInvalidDataAndLeavesNothingComplete()
        {
            var bad = Path.Combine(_temp, "bad.zip");
            File.WriteAllText(bad, "this is not a zip");

            AssertInvalid(() => Extract(bad, _root), "a file that is not a zip");

            foreach (var folder in Directory.GetDirectories(_root))
                Assert.IsFalse(File.Exists(Path.Combine(folder, ".complete")), folder + " is marked complete");
        }

        [TestMethod]
        public void Extract_RefusedZip_KeepsTheViewerAlreadyThere()
        {
            var good = Extract(MakeZip("good.zip", "index.html=good"), _root);
            var evil = MakeZip("evil.zip", "index.html=ok", @"..\evil.txt=pwned");

            AssertInvalid(() => Extract(evil, _root), "the evil zip");

            Assert.AreEqual("good", File.ReadAllText(Path.Combine(good, "index.html")));
        }

        [TestMethod]
        public void Extract_OnlyOldHashFoldersAreRemoved_OtherFoldersStay()
        {
            // only 8 lowercase hex digit names are the viewer's own; anything else in the root is not ours to delete
            var keep = new[] {"notes", "ABCDEF12"};
            foreach (var name in keep)
            {
                Directory.CreateDirectory(Path.Combine(_root, name));
                File.WriteAllText(Path.Combine(_root, name, "mine.txt"), name);
            }

            var old = Path.Combine(_root, "0123abcd");
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, "index.html"), "old");

            Extract(MakeZip("viewer.zip", "index.html=x"), _root);

            Assert.IsFalse(Directory.Exists(old), "the old hash folder is still there");
            foreach (var name in keep)
                Assert.AreEqual(name, File.ReadAllText(Path.Combine(_root, name, "mine.txt")),
                    "'" + name + "' or its file is gone");
        }

        // LogFolder: a folder holding the one log the viewer may read

        private static string LogFolder(string logPath, string root)
        {
            var method = Assets().GetMethod("LogFolder", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(string), typeof(string)}, null);
            Assert.IsNotNull(method, TypeName + ".LogFolder(string, string) is not there");
            try
            {
                return (string) method.Invoke(null, new object[] {logPath, root});
            }
            catch (TargetInvocationException e)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        private string MakeLog(string name, string text = "log data")
        {
            var folder = Path.Combine(_temp, "logs");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name), text);
            File.WriteAllText(Path.Combine(folder, "secret.txt"), "not for the viewer");
            return Path.Combine(folder, name);
        }

        [TestMethod]
        public void LogFolder_OneArgument_IsThere()
        {
            var method = Assets().GetMethod("LogFolder", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(string)}, null);

            Assert.IsNotNull(method, TypeName + ".LogFolder(string) is not there");
            Assert.AreEqual(typeof(string), method.ReturnType);
        }

        [TestMethod]
        public void LogFolder_HoldsExactlyTheLogUnderARandomHexName()
        {
            var log = MakeLog("flight.bin", "payload");

            var folder = Extract_Trim(LogFolder(log, _root));

            Assert.AreEqual(_root, Path.GetDirectoryName(folder));
            StringAssert.Matches(Path.GetFileName(folder), new System.Text.RegularExpressions.Regex("^[0-9a-f]{8}$"));
            var files = Directory.GetFileSystemEntries(folder);
            Assert.AreEqual(1, files.Length, "the folder holds: " + string.Join(", ", files));
            Assert.AreEqual("flight.bin", Path.GetFileName(files[0]));
            Assert.AreEqual("payload", File.ReadAllText(files[0]));
        }

        private static string Extract_Trim(string path)
        {
            return path.TrimEnd('\\', '/');
        }

        [TestMethod]
        public void LogFolder_NamesWithSpacesAndUnicode_AreKept()
        {
            var log = MakeLog("chuyến bay 飞行 01.bin", "x");

            var folder = LogFolder(log, _root);

            Assert.AreEqual("x", File.ReadAllText(Path.Combine(folder, "chuyến bay 飞行 01.bin")));
        }

        [TestMethod]
        public void LogFolder_TwoCalls_TwoFoldersAndTheFirstGoes()
        {
            var log = MakeLog("flight.bin");

            var first = Extract_Trim(LogFolder(log, _root));
            var second = Extract_Trim(LogFolder(log, _root));

            Assert.AreNotEqual(first, second);
            Assert.IsFalse(Directory.Exists(first), "the first folder is still there");
            Assert.IsTrue(File.Exists(Path.Combine(second, "flight.bin")), "the second folder has no log");
        }

        [TestMethod]
        public void LogFolder_RemovingTheOldFolder_LeavesTheOriginalLog()
        {
            var log = MakeLog("flight.bin", "original");

            LogFolder(log, _root);
            LogFolder(log, _root);

            Assert.IsTrue(File.Exists(log), "the original log is gone");
            Assert.AreEqual("original", File.ReadAllText(log));
            Assert.IsTrue(File.Exists(Path.Combine(Path.GetDirectoryName(log), "secret.txt")));
        }

        [TestMethod]
        public void LogFolder_OtherFoldersInTheRoot_Stay()
        {
            var log = MakeLog("flight.bin");
            var keep = Path.Combine(_root, "notes");
            Directory.CreateDirectory(keep);
            File.WriteAllText(Path.Combine(keep, "mine.txt"), "mine");

            LogFolder(log, _root);

            Assert.AreEqual("mine", File.ReadAllText(Path.Combine(keep, "mine.txt")));
        }

        [TestMethod]
        public void LogFolder_OldFolderLocked_IsSkippedWithoutThrowing()
        {
            var log = MakeLog("flight.bin");
            var first = LogFolder(log, _root);

            using (new FileStream(Path.Combine(first, "flight.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var second = LogFolder(log, _root);
                Assert.IsTrue(File.Exists(Path.Combine(second, "flight.bin")), "the new folder has no log");
            }
        }

        [TestMethod]
        public void LogFolder_MissingLog_ThrowsFileNotFoundAndLeavesNoFolder()
        {
            var missing = Path.Combine(_temp, "logs", "nope.bin");
            try
            {
                LogFolder(missing, _root);
            }
            catch (FileNotFoundException)
            {
                Assert.AreEqual(0, Directory.GetDirectories(_root).Length, "an empty folder was left behind");
                return;
            }

            Assert.Fail("a missing log did not throw FileNotFoundException");
        }

        [TestMethod]
        public void LogFolder_RootNotThereYet_IsCreated()
        {
            var log = MakeLog("flight.bin");
            var root = Path.Combine(_temp, "no", "root");

            var folder = LogFolder(log, root);

            Assert.IsTrue(File.Exists(Path.Combine(folder, "flight.bin")), "the log is not in the new folder");
        }

        // Extract: an old version still in use

        [TestMethod]
        public void Extract_OldFolderHasALockedFile_DoesNotThrowAndReturnsTheNewFolder()
        {
            // a viewer of an earlier version still open in another window keeps its files locked
            var old = Path.Combine(_root, "deadbeef");
            Directory.CreateDirectory(old);
            var locked = Path.Combine(old, "index.html");
            File.WriteAllText(locked, "old viewer");
            var zip = MakeZip("viewer.zip", "index.html=new");

            string folder;
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                folder = Extract(zip, _root);

            Assert.AreEqual(Path.Combine(_root, Hash8(zip)), folder.TrimEnd('\\', '/'));
            Assert.AreEqual("new", File.ReadAllText(Path.Combine(folder, "index.html")));
            Assert.IsTrue(File.Exists(Path.Combine(folder, ".complete")), ".complete is not there");
        }

        // ClearLogFolders: the log folders of earlier runs

        private static void ClearLogFolders(string root)
        {
            var method = Assets().GetMethod("ClearLogFolders", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(string)}, null);
            Assert.IsNotNull(method, TypeName + ".ClearLogFolders(string) is not there");
            try
            {
                method.Invoke(null, new object[] {root});
            }
            catch (TargetInvocationException e)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        [TestMethod]
        public void ClearLogFolders_RemovesFoldersNamedWithEightLowercaseHexDigits()
        {
            foreach (var name in new[] {"0123abcd", "ffffffff"})
            {
                Directory.CreateDirectory(Path.Combine(_root, name));
                File.WriteAllText(Path.Combine(_root, name, "flight.bin"), "x");
            }

            ClearLogFolders(_root);

            Assert.AreEqual(0, Directory.GetDirectories(_root).Length,
                "left: " + string.Join(", ", Directory.GetDirectories(_root)));
        }

        [TestMethod]
        public void ClearLogFolders_OtherFolders_Stay()
        {
            var keep = new[] {"notes", "ABCDEF12", "0123abc", "0123abcde", "0123abcg"};
            foreach (var name in keep)
            {
                Directory.CreateDirectory(Path.Combine(_root, name));
                File.WriteAllText(Path.Combine(_root, name, "mine.txt"), name);
            }

            ClearLogFolders(_root);

            foreach (var name in keep)
                Assert.AreEqual(name, File.ReadAllText(Path.Combine(_root, name, "mine.txt")),
                    "'" + name + "' or its file is gone");
        }

        [TestMethod]
        public void ClearLogFolders_RootNotThere_DoesNotThrow()
        {
            ClearLogFolders(Path.Combine(_temp, "no", "such", "root"));
        }

        [TestMethod]
        public void ClearLogFolders_ALockedFile_DoesNotThrowAndTheOthersGo()
        {
            var busy = Path.Combine(_root, "0123abcd");
            var free = Path.Combine(_root, "89abcdef");
            Directory.CreateDirectory(busy);
            Directory.CreateDirectory(free);
            File.WriteAllText(Path.Combine(busy, "flight.bin"), "x");
            File.WriteAllText(Path.Combine(free, "flight.bin"), "y");

            using (new FileStream(Path.Combine(busy, "flight.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
                ClearLogFolders(_root);

            Assert.IsFalse(Directory.Exists(free), "the folder that was not locked is still there");
        }

        [TestMethod]
        public void ClearLogFolders_LeavesTheOriginalLogItWasLinkedTo()
        {
            var log = MakeLog("flight.bin", "original");
            var folder = LogFolder(log, _root);
            Assert.IsTrue(File.Exists(Path.Combine(folder, "flight.bin")), "the log folder has no log");

            ClearLogFolders(_root);

            Assert.IsFalse(Directory.Exists(folder), "the log folder is still there");
            Assert.AreEqual("original", File.ReadAllText(log));
        }

        // BrowserArguments: the browser itself may not reach the network

        private static string BrowserArguments()
        {
            var property = Assets().GetProperty("BrowserArguments", BindingFlags.Public | BindingFlags.Static);
            var field = Assets().GetField("BrowserArguments", BindingFlags.Public | BindingFlags.Static);
            Assert.IsTrue(property != null || field != null, TypeName + ".BrowserArguments is not there");
            var value = property != null ? property.GetValue(null) : field.GetValue(null);
            Assert.IsInstanceOfType(value, typeof(string), "BrowserArguments is not a string");
            return (string) value;
        }

        [TestMethod]
        public void BrowserArguments_SetNoProxyServer()
        {
            // measured: not needed, and a dead loopback port may be taken by another process
            StringAssert.DoesNotMatch(BrowserArguments(), new System.Text.RegularExpressions.Regex("--proxy-server"));
        }

        [TestMethod]
        public void BrowserArguments_ResolveNoHostName()
        {
            StringAssert.Contains(BrowserArguments(), "--host-resolver-rules=");
            StringAssert.Contains(BrowserArguments(), "MAP * ~NOTFOUND");
        }

        [TestMethod]
        public void BrowserArguments_KeepWebRtcOffTheNetwork()
        {
            // measured: the --force- flag does nothing on WebView2 159; "webrtc-ip-handling-policy" is inside it, so
            // the whole "--webrtc-" prefix is matched
            StringAssert.Contains(BrowserArguments(), "--webrtc-ip-handling-policy=disable_non_proxied_udp");
            StringAssert.DoesNotMatch(BrowserArguments(),
                new System.Text.RegularExpressions.Regex("--force-webrtc-ip-handling-policy"));
        }

        // Prepare: the browser's own folder and arguments, before it exists

        private static Type WebView2Type()
        {
            var forms = typeof(MissionPlanner.MainV2).Assembly.GetReferencedAssemblies()
                .Where(a => a.Name == "Microsoft.Web.WebView2.WinForms").Select(Assembly.Load).FirstOrDefault();
            Assert.IsNotNull(forms, "MissionPlanner.exe doesn't reference Microsoft.Web.WebView2.WinForms");
            return forms.GetType("Microsoft.Web.WebView2.WinForms.WebView2", true);
        }

        private static object Prepare(System.Windows.Forms.Control page)
        {
            var method = Assets().GetMethod("Prepare", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(System.Windows.Forms.Control)}, null);
            Assert.IsNotNull(method, TypeName + ".Prepare(Control) is not there");
            try
            {
                return method.Invoke(null, new object[] {page});
            }
            catch (TargetInvocationException e)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        private static Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions BrowserOptions()
        {
            var method = Assets().GetMethod("BrowserOptions", BindingFlags.Public | BindingFlags.NonPublic |
                                                              BindingFlags.Static, null, Type.EmptyTypes, null);
            Assert.IsNotNull(method, TypeName + ".BrowserOptions() is not there");
            return (Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions) method.Invoke(null, null);
        }

        [TestMethod]
        public void BrowserOptions_PassTheBrowserArguments()
        {
            Assert.AreEqual(BrowserArguments(), BrowserOptions().AdditionalBrowserArguments);
        }

        [TestMethod]
        public void BrowserOptions_TurnOnCustomCrashReporting()
        {
            // off (the default) the browser's crashes go to Microsoft through Windows' error reporting
            Assert.IsTrue(BrowserOptions().IsCustomCrashReportingEnabled, "IsCustomCrashReportingEnabled is false");
        }

        private static MethodBase PrepareMethod()
        {
            var prepare = IlReader.Find(Assets(), "Prepare");
            Assert.IsNotNull(prepare, TypeName + ".Prepare is not there");
            return prepare;
        }

        private static bool IsCreateAsync(IlOps.Op op)
        {
            return op.Member != null && op.Member.Name == "CreateAsync" &&
                   op.Member.DeclaringType?.FullName == "Microsoft.Web.WebView2.Core.CoreWebView2Environment";
        }

        [TestMethod]
        public void Prepare_CreatesTheEnvironmentWithItsOwnFolderAndTheBrowserOptions()
        {
            var ops = IlOps.Of(PrepareMethod());

            int create = ops.FindIndex(a => IsCreateAsync(a));

            Assert.AreNotEqual(-1, create, "Prepare doesn't call CoreWebView2Environment.CreateAsync");
            Assert.IsTrue(create >= 3 && IlOps.Names(ops[create - 1], TypeName, "BrowserOptions"),
                "the options CreateAsync gets are not the result of BrowserOptions(), loaded right before the call");
            Assert.IsTrue(IlOps.Names(ops[create - 2], TypeName, "UserDataFolder"),
                "the folder CreateAsync gets is not the result of UserDataFolder()");
            Assert.AreEqual(OpCodes.Ldnull, ops[create - 3].Code,
                "CreateAsync is not given the shared browser's folder");
        }

        [TestMethod]
        public void Prepare_NoLongerStartsTheBrowserItselfOrSetsCreationProperties()
        {
            var touched = IlReader.Touched(PrepareMethod());

            Assert.IsFalse(touched.Any(a => a.Name == "EnsureCoreWebView2Async"),
                "Prepare still calls EnsureCoreWebView2Async: the page does that, with the environment");
            Assert.IsFalse(touched.Any(a => a.Name == "set_CreationProperties"),
                "Prepare still sets CreationProperties, which has no crash reporting option");
        }

        [TestMethod]
        public void Prepare_CreatesTheEnvironmentWhileTheSharedFolderVariableIsAway()
        {
            var ops = IlOps.Of(PrepareMethod());

            int create = ops.FindIndex(a => IsCreateAsync(a));
            int away = ops.FindIndex(a => a.Member != null && a.Member.Name == "SetEnvironmentVariable");
            int back = ops.FindLastIndex(a => a.Member != null && a.Member.Name == "SetEnvironmentVariable");

            Assert.AreNotEqual(-1, create, "Prepare doesn't call CoreWebView2Environment.CreateAsync");
            Assert.IsTrue(away != -1 && away < create, "the variable is not set away before CreateAsync");
            Assert.IsTrue(back > create, "the variable is not given back after CreateAsync");
        }

        [TestMethod]
        public void Prepare_WithTheSharedFolderVariableSet_CreatesTheEnvironmentInTheViewersOwnFolder()
        {
            // behavior, on a real browser environment (STA thread, message pump)
            var original = Environment.GetEnvironmentVariable(UserDataVariable);
            Environment.SetEnvironmentVariable(UserDataVariable, Path.Combine(_temp, "shared"));
            string folder = null;
            string failure = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    // nested: the page holds the browser in a panel, as ConfigWebPage's layout may
                    using (var page = new System.Windows.Forms.UserControl())
                    using (var panel = new System.Windows.Forms.Panel())
                    using (var view = (System.Windows.Forms.Control) Activator.CreateInstance(WebView2Type()))
                    {
                        panel.Controls.Add(view);
                        page.Controls.Add(panel);

                        var result = Prepare(page);

                        var task = result as
                            System.Threading.Tasks.Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment>;
                        if (task == null)
                        {
                            failure = "Prepare returned " + (result == null ? "nothing" : result.GetType().Name) +
                                      ", not a Task<CoreWebView2Environment>";
                            return;
                        }

                        var end = DateTime.UtcNow.AddSeconds(20);
                        while (!task.IsCompleted && DateTime.UtcNow < end)
                        {
                            System.Windows.Forms.Application.DoEvents();
                            System.Threading.Thread.Sleep(10);
                        }

                        if (!task.IsCompleted || task.IsFaulted)
                            failure = "the environment was not created: " +
                                      (task.Exception?.GetBaseException().Message ?? "timeout after 20 seconds");
                        else
                            folder = task.Result.UserDataFolder;
                    }
                }
                catch (Exception e)
                {
                    failure = e.ToString();
                }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            try
            {
                thread.Start();
                Assert.IsTrue(thread.Join(60000), "the thread did not end within 60 seconds");
            }
            finally
            {
                Environment.SetEnvironmentVariable(UserDataVariable, original);
            }

            Assert.IsNull(failure, failure);
            Assert.AreEqual("WebView2Viewer", Path.GetFileName(folder.TrimEnd('\\', '/')));
            StringAssert.Contains(folder, _ownAppName, "the folder is not under the app's own folder");
        }

        [TestMethod]
        public void Prepare_NoWebView2InThePage_ThrowsInvalidOperation()
        {
            // fail closed: without the arguments the viewer must not open in the shared browser environment
            using (var page = new System.Windows.Forms.UserControl())
            using (var panel = new System.Windows.Forms.Panel())
            {
                page.Controls.Add(panel);
                try
                {
                    Prepare(page);
                }
                catch (InvalidOperationException)
                {
                    return;
                }

                Assert.Fail("a page without a WebView2 did not throw InvalidOperationException");
            }
        }

        // Prepare and the shared-folder variable

        private const string UserDataVariable = "WEBVIEW2_USER_DATA_FOLDER";

        private static void PrepareKeepsTheVariable(string before)
        {
            var original = Environment.GetEnvironmentVariable(UserDataVariable);
            Environment.SetEnvironmentVariable(UserDataVariable, before);
            try
            {
                using (var page = new System.Windows.Forms.UserControl())
                using (var view = (System.Windows.Forms.Control) Activator.CreateInstance(WebView2Type()))
                {
                    page.Controls.Add(view);

                    Prepare(page);

                    Assert.AreEqual(before, Environment.GetEnvironmentVariable(UserDataVariable),
                        "Prepare left " + UserDataVariable + " changed");
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(UserDataVariable, original);
            }
        }

        [TestMethod]
        public void Prepare_GivesBackTheVariableThatWasSet()
        {
            PrepareKeepsTheVariable(Path.Combine(_temp, "shared"));
        }

        [TestMethod]
        public void Prepare_LeavesTheVariableUnsetWhenItWasNotSet()
        {
            PrepareKeepsTheVariable(null);
        }

        [TestMethod]
        public void Prepare_NoWebView2_LeavesTheVariableAsItWas()
        {
            var original = Environment.GetEnvironmentVariable(UserDataVariable);
            var shared = Path.Combine(_temp, "shared");
            Environment.SetEnvironmentVariable(UserDataVariable, shared);
            try
            {
                using (var page = new System.Windows.Forms.UserControl())
                {
                    try
                    {
                        Prepare(page);
                        Assert.Fail("a page without a WebView2 did not throw");
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }

                Assert.AreEqual(shared, Environment.GetEnvironmentVariable(UserDataVariable),
                    "the variable changed although Prepare threw");
            }
            finally
            {
                Environment.SetEnvironmentVariable(UserDataVariable, original);
            }
        }

        // Apply: only a browser in the viewer's own folder

        [TestMethod]
        public void Apply_BrowserOutsideTheViewersFolder_ThrowsInvalidOperationAndMapsNothing()
        {
            // behavior, on a real CoreWebView2 started in a folder that is not WebView2Viewer (STA thread, message pump)
            var apply = Assets().GetMethod("Apply", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(Microsoft.Web.WebView2.Core.CoreWebView2), typeof(string)}, null);
            Assert.IsNotNull(apply, TypeName + ".Apply(CoreWebView2, string) is not there");
            var original = Environment.GetEnvironmentVariable(UserDataVariable);
            Environment.SetEnvironmentVariable(UserDataVariable, null);
            Exception thrown = null;
            string failure = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    using (var form = new System.Windows.Forms.Form())
                    using (var view = new Microsoft.Web.WebView2.WinForms.WebView2())
                    {
                        view.CreationProperties = new Microsoft.Web.WebView2.WinForms.CoreWebView2CreationProperties
                        {
                            UserDataFolder = Path.Combine(_temp, "other-browser")
                        };
                        form.Controls.Add(view);
                        form.Show();
                        var ready = view.EnsureCoreWebView2Async(null);
                        var end = DateTime.UtcNow.AddSeconds(60);
                        while (!ready.IsCompleted && DateTime.UtcNow < end)
                        {
                            System.Windows.Forms.Application.DoEvents();
                            System.Threading.Thread.Sleep(10);
                        }

                        if (!ready.IsCompleted || ready.IsFaulted)
                        {
                            failure = "WebView2 did not start: " + (ready.Exception?.GetBaseException().Message ?? "timeout");
                            return;
                        }

                        try
                        {
                            apply.Invoke(null, new object[] {view.CoreWebView2, null});
                        }
                        catch (TargetInvocationException e)
                        {
                            thrown = e.InnerException;
                        }
                    }
                }
                catch (Exception e)
                {
                    failure = e.ToString();
                }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            try
            {
                thread.Start();
                Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(90)), "the browser thread did not end");
            }
            finally
            {
                Environment.SetEnvironmentVariable(UserDataVariable, original);
            }

            Assert.IsNull(failure, failure);
            Assert.IsInstanceOfType(thrown, typeof(InvalidOperationException), "Apply did not refuse the browser");
            Assert.IsFalse(
                Directory.Exists(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), _ownAppName,
                    "LogViewer")), "the viewer was unpacked for a refused browser");
        }

        // Apply

        [TestMethod]
        public void Apply_IsThereWithTheContractedSignature()
        {
            var core = typeof(MissionPlanner.MainV2).Assembly.GetReferencedAssemblies()
                .Where(a => a.Name == "Microsoft.Web.WebView2.Core").Select(Assembly.Load).FirstOrDefault();
            Assert.IsNotNull(core, "MissionPlanner.exe doesn't reference Microsoft.Web.WebView2.Core");
            var coreType = core.GetType("Microsoft.Web.WebView2.Core.CoreWebView2", true);

            var apply = Assets().GetMethod("Apply", BindingFlags.Public | BindingFlags.Static, null,
                new[] {coreType, typeof(string)}, null);

            Assert.IsNotNull(apply, TypeName + ".Apply(CoreWebView2, string) is not there");
            Assert.AreEqual(typeof(void), apply.ReturnType);
        }

        [TestMethod]
        public void ViewerUrl_IsTheViewerHostsIndex()
        {
            var field = Assets().GetField("ViewerUrl", BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(field, TypeName + ".ViewerUrl is not there");
            Assert.AreEqual("https://viewer.dhhplanner.example/index.html", field.GetRawConstantValue());
        }
    }
}
