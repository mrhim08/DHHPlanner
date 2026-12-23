using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Utilities.Tests;
using LogViewerAssets = global::DHH.Planner.LogViewerAssets;

namespace MissionPlannerTests.DHH
{
    /// <summary>
    /// The log viewer's browser starts without its old browser-wide state: LogViewerAssets.DropLocalState deletes
    /// EBWebView\Local State of the user data folder and nothing else, and Prepare calls it before the browser is
    /// created.
    /// </summary>
    [TestClass]
    public class DropLocalStateTests
    {
        private string _root;

        [TestInitialize]
        public void Setup()
        {
            _root = Path.Combine(Path.GetTempPath(), "DropLocalStateTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TestCleanup]
        public void Cleanup()
        {
            try
            {
                foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(_root, true);
            }
            catch (Exception)
            {
            }
        }

        private string Write(string relative, string text)
        {
            var path = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
            return path;
        }

        // the page's own data, and files named like the one to go but not it
        private void WriteNeighbors()
        {
            Write(@"EBWebView\Default\Preferences", "prefs");
            Write(@"EBWebView\Default\Local State", "not the browser-wide one");
            Write(@"EBWebView\Local State.bak", "backup");
            Write(@"EBWebView\Default\Local Storage\leveldb\000003.log", "page data");
            Write(@"Local State", "outside EBWebView");
            Write(@"EBWebView2\Local State", "another folder");
        }

        private Dictionary<string, string> Snapshot()
        {
            using (var sha = SHA256.Create())
                return Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(
                    a => a.Substring(_root.Length),
                    a => BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(a))));
        }

        private string LocalState => Path.Combine(_root, "EBWebView", "Local State");

        [TestMethod]
        public void OnlyEBWebViewLocalStateIsDeletedAndEverythingElseStaysByteForByte()
        {
            WriteNeighbors();
            Write(@"EBWebView\Local State", "browser-wide state");
            var before = Snapshot();
            before.Remove(@"\EBWebView\Local State");

            LogViewerAssets.DropLocalState(_root);

            Assert.IsFalse(File.Exists(LocalState), "EBWebView\\Local State is still there");
            CollectionAssert.AreEquivalent(before.ToList(), Snapshot().ToList());
        }

        [TestMethod]
        public void WithNoFileNothingHappens()
        {
            WriteNeighbors();
            var before = Snapshot();

            LogViewerAssets.DropLocalState(_root);

            CollectionAssert.AreEquivalent(before.ToList(), Snapshot().ToList());
        }

        [TestMethod]
        public void WithNoFolderNothingHappensAndNothingIsMade()
        {
            var missing = Path.Combine(_root, "never made");

            LogViewerAssets.DropLocalState(missing);

            Assert.IsFalse(Directory.Exists(missing), "the user data folder was made");
            Assert.AreEqual(0, Directory.GetFileSystemEntries(_root).Length);
        }

        [TestMethod]
        public void AReadOnlyLocalStateIsDeletedToo()
        {
            WriteNeighbors();
            Write(@"EBWebView\Local State", "browser-wide state");
            File.SetAttributes(LocalState, FileAttributes.ReadOnly);

            LogViewerAssets.DropLocalState(_root);

            Assert.IsFalse(File.Exists(LocalState), "the read-only file is still there");
        }

        [TestMethod]
        public void ALocalStateHeldOpenByAnotherHandleStaysAndNothingIsThrown()
        {
            WriteNeighbors();
            Write(@"EBWebView\Local State", "browser-wide state");
            var before = Snapshot();

            using (new FileStream(LocalState, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                LogViewerAssets.DropLocalState(_root);

            Assert.IsTrue(File.Exists(LocalState), "the file in use was deleted");
            CollectionAssert.AreEquivalent(before.ToList(), Snapshot().ToList());
        }

        private static bool IsCreateAsync(System.Reflection.MemberInfo a)
        {
            return a.Name == "CreateAsync" &&
                   a.DeclaringType?.FullName == "Microsoft.Web.WebView2.Core.CoreWebView2Environment";
        }

        [TestMethod]
        public void PrepareDropsTheLocalStateBeforeTheEnvironmentIsCreated()
        {
            var prepare = IlReader.Find(typeof(LogViewerAssets), "Prepare");
            Assert.IsNotNull(prepare, "LogViewerAssets.Prepare is not there");
            var touched = IlReader.Touched(prepare);

            int drop = IlReader.First(touched, a => IlReader.Is(a, "DHH.Planner.LogViewerAssets", "DropLocalState"));
            int create = IlReader.First(touched, IsCreateAsync);

            Assert.AreNotEqual(-1, drop, "Prepare doesn't call DropLocalState");
            Assert.AreNotEqual(-1, create, "Prepare doesn't call CoreWebView2Environment.CreateAsync");
            Assert.IsTrue(drop < create, "Prepare calls DropLocalState after CreateAsync");
        }
    }
}
