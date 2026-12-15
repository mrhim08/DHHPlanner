using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    [TestClass]
    public class UpdateFilesUnderTests
    {
        private string root;
        private string tree;
        private string outside;
        private string junction;

        [TestInitialize]
        public void Setup()
        {
            root = Path.Combine(Path.GetTempPath(), "DHHFilesUnder-" + Guid.NewGuid().ToString("N"));
            tree = Path.Combine(root, "install");
            outside = Path.Combine(root, "elsewhere");
            junction = Path.Combine(tree, "link");
            Directory.CreateDirectory(Path.Combine(tree, "plugins", "deep", "deeper"));
            Directory.CreateDirectory(outside);
        }

        [TestCleanup]
        public void Cleanup()
        {
            // the junction goes first, as itself: a recursive delete must not reach what it points to
            if (Directory.Exists(junction))
                Directory.Delete(junction, false);
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        [TestMethod]
        public void TheFilesOfTheWholeTreeAreFound()
        {
            File.WriteAllText(Path.Combine(tree, "a.dll"), "");
            File.WriteAllText(Path.Combine(tree, "plugins", "b.dll"), "");
            File.WriteAllText(Path.Combine(tree, "plugins", "deep", "deeper", "c.dll"), "");
            File.WriteAllText(Path.Combine(tree, "plugins", "d.exe"), "");

            var found = Update.FilesUnder(tree, "*.dll").OrderBy(f => f).ToArray();

            CollectionAssert.AreEqual(new[]
            {
                Path.Combine(tree, "a.dll"),
                Path.Combine(tree, "plugins", "b.dll"),
                Path.Combine(tree, "plugins", "deep", "deeper", "c.dll")
            }, found);
        }

        [TestMethod]
        public void TheFilesBehindAJunctionAreNotFound()
        {
            File.WriteAllText(Path.Combine(tree, "a.dll"), "");
            File.WriteAllText(Path.Combine(outside, "target.dll"), "");
            Directory.CreateDirectory(Path.Combine(outside, "sub"));
            File.WriteAllText(Path.Combine(outside, "sub", "target2.dll"), "");
            MakeJunction(junction, outside);

            var found = Update.FilesUnder(tree, "*.dll");

            CollectionAssert.AreEqual(new[] {Path.Combine(tree, "a.dll")}, found);
        }

        [TestMethod]
        public void TheFilesNextToAJunctionAndInDeepFoldersAreStillFound()
        {
            var deep = Path.Combine(tree, "plugins", "deep", "deeper", "c.exe");
            File.WriteAllText(deep, "");
            File.WriteAllText(Path.Combine(tree, "a.exe"), "");
            File.WriteAllText(Path.Combine(outside, "target.exe"), "");
            MakeJunction(junction, outside);

            var found = Update.FilesUnder(tree, "*.exe").OrderBy(f => f).ToArray();

            CollectionAssert.AreEqual(new[] {Path.Combine(tree, "a.exe"), deep}, found);
        }

        [TestMethod]
        public void AJunctionInADeepFolderIsNotFollowedEither()
        {
            var deepLink = Path.Combine(tree, "plugins", "deep", "deeper", "link");
            File.WriteAllText(Path.Combine(outside, "target.dll"), "");
            MakeJunction(deepLink, outside);
            try
            {
                var found = Update.FilesUnder(tree, "*.dll");

                Assert.AreEqual(0, found.Length, string.Join(", ", found));
            }
            finally
            {
                Directory.Delete(deepLink, false);
            }
        }

        [TestMethod]
        public void TheJunctionAndSymlinkTagsAreLinks()
        {
            Assert.IsTrue(FolderLinks.IsLinkTag(0xA0000003), "mount point (junction)");
            Assert.IsTrue(FolderLinks.IsLinkTag(0xA000000C), "symlink");
        }

        [TestMethod]
        public void NoTagTheCloudTagsAndOtherTagsAreNotLinks()
        {
            Assert.IsFalse(FolderLinks.IsLinkTag(0), "no tag");
            Assert.IsFalse(FolderLinks.IsLinkTag(0x9000001A), "cloud");
            Assert.IsFalse(FolderLinks.IsLinkTag(0x9000101A), "cloud");
            Assert.IsFalse(FolderLinks.IsLinkTag(0x9000F01A), "cloud");
            Assert.IsFalse(FolderLinks.IsLinkTag(0x80000013), "dedup");
        }

        [TestMethod]
        public void AJunctionIsALink()
        {
            MakeJunction(junction, outside);

            Assert.IsTrue(FolderLinks.IsLink(junction));
        }

        [TestMethod]
        public void AJunctionWhoseTargetIsGoneIsStillALink()
        {
            MakeJunction(junction, outside);
            Directory.Delete(outside, true);

            Assert.IsTrue(FolderLinks.IsLink(junction));
        }

        [TestMethod]
        public void AJunctionWithASeparatorAtTheEndIsALinkAsWithout()
        {
            MakeJunction(junction, outside);

            Assert.IsTrue(FolderLinks.IsLink(junction + Path.DirectorySeparatorChar));
        }

        [TestMethod]
        public void AnOrdinaryFolderIsNotALinkWithOrWithoutASeparatorAtTheEnd()
        {
            Assert.IsFalse(FolderLinks.IsLink(outside));
            Assert.IsFalse(FolderLinks.IsLink(outside + Path.DirectorySeparatorChar));
        }

        [TestMethod]
        public void AFolderThatIsNotThereIsNotALink()
        {
            Assert.IsFalse(FolderLinks.IsLink(Path.Combine(root, "missing")));
            Assert.IsFalse(FolderLinks.IsLink(Path.Combine(root, "missing") + Path.DirectorySeparatorChar));
        }

        private static void MakeJunction(string link, string target)
        {
            var info = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using (var process = Process.Start(info))
            {
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0 || !Directory.Exists(link))
                    Assert.Inconclusive("mklink /J failed: " + output);
            }
        }
    }
}
