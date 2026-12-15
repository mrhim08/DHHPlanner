using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    [TestClass]
    public class SettingsOldConfigTests
    {
        private const string Config = "config.xml";

        private string root;
        private string oldDir;
        private string newDir; // ends with a separator, as the user data directory does

        [TestInitialize]
        public void Setup()
        {
            root = Path.Combine(Path.GetTempPath(), "DHHOldConfig-" + Guid.NewGuid().ToString("N"));
            oldDir = Path.Combine(root, "install");
            newDir = Path.Combine(root, "data") + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(oldDir);
            Directory.CreateDirectory(newDir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (!Directory.Exists(root))
                return;

            // the Deny entries have to go first or the delete fails
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                Allow(file);
            foreach (var dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
                Allow(dir);
            Allow(root);

            Directory.Delete(root, true);
        }

        [TestMethod]
        public void TheConfigIsMovedWhenTheOldFolderCanBeWritten()
        {
            File.WriteAllText(Path.Combine(oldDir, Config), "old config");

            Settings.BringOldConfig(oldDir, newDir, Config);

            Assert.AreEqual("old config", File.ReadAllText(Path.Combine(newDir, Config)));
            Assert.IsFalse(File.Exists(Path.Combine(oldDir, Config)));
        }

        [TestMethod]
        public void TheOtherXmlFilesAreCopiedAndLeftInTheOldFolder()
        {
            File.WriteAllText(Path.Combine(oldDir, Config), "old config");
            File.WriteAllText(Path.Combine(oldDir, "other.xml"), "other");

            Settings.BringOldConfig(oldDir, newDir, Config);

            Assert.AreEqual("other", File.ReadAllText(Path.Combine(newDir, "other.xml")));
            Assert.IsTrue(File.Exists(Path.Combine(oldDir, "other.xml")));
        }

        [TestMethod]
        public void TheFilesThatAreNotXmlAreNotCopied()
        {
            File.WriteAllText(Path.Combine(oldDir, Config), "old config");
            File.WriteAllText(Path.Combine(oldDir, "notes.txt"), "text");

            Settings.BringOldConfig(oldDir, newDir, Config);

            Assert.IsFalse(File.Exists(Path.Combine(newDir, "notes.txt")));
        }

        [TestMethod]
        public void TheOtherXmlFilesAreCopiedWhenTheNewDirHasNoSeparatorAtTheEnd()
        {
            File.WriteAllText(Path.Combine(oldDir, Config), "old config");
            File.WriteAllText(Path.Combine(oldDir, "other.xml"), "other");
            var bare = newDir.TrimEnd(Path.DirectorySeparatorChar);

            Settings.BringOldConfig(oldDir, bare, Config);

            Assert.AreEqual("other", File.ReadAllText(Path.Combine(bare, "other.xml")));
        }

        [TestMethod]
        public void TheConfigIsCopiedWhenTheOldFolderCantBeWritten()
        {
            File.WriteAllText(Path.Combine(oldDir, Config), "old config");
            File.WriteAllText(Path.Combine(oldDir, "other.xml"), "other");
            Deny(oldDir);

            Settings.BringOldConfig(oldDir, newDir, Config);

            Assert.AreEqual("old config", File.ReadAllText(Path.Combine(newDir, Config)));
            Assert.AreEqual("other", File.ReadAllText(Path.Combine(newDir, "other.xml")));
            Assert.IsTrue(File.Exists(Path.Combine(oldDir, Config)), "the old config can't be moved, so it stays");
        }

        [TestMethod]
        public void AnExistingConfigInTheNewDirIsLeftAlone()
        {
            File.WriteAllText(Path.Combine(oldDir, Config), "old config");
            File.WriteAllText(Path.Combine(newDir, Config), "new config");

            Settings.BringOldConfig(oldDir, newDir, Config);

            Assert.AreEqual("new config", File.ReadAllText(Path.Combine(newDir, Config)));
            Assert.AreEqual("old config", File.ReadAllText(Path.Combine(oldDir, Config)));
        }

        [TestMethod]
        public void NothingHappensWhenTheOldFolderHasNoConfig()
        {
            File.WriteAllText(Path.Combine(oldDir, "other.xml"), "other");

            Settings.BringOldConfig(oldDir, newDir, Config);

            Assert.IsFalse(File.Exists(Path.Combine(newDir, Config)));
            Assert.IsFalse(File.Exists(Path.Combine(newDir, "other.xml")));
        }

        [TestMethod]
        public void NothingThrowsWhenTheOldFolderIsMissing()
        {
            Settings.BringOldConfig(Path.Combine(root, "missing"), newDir, Config);

            Assert.IsFalse(File.Exists(Path.Combine(newDir, Config)));
        }

        [TestMethod]
        public void NothingThrowsWhenAnotherXmlIsInTheNewDirAlready()
        {
            File.WriteAllText(Path.Combine(oldDir, Config), "old config");
            File.WriteAllText(Path.Combine(oldDir, "other.xml"), "other");
            File.WriteAllText(Path.Combine(newDir, "other.xml"), "already here");

            Settings.BringOldConfig(oldDir, newDir, Config);

            Assert.AreEqual("old config", File.ReadAllText(Path.Combine(newDir, Config)));
        }

        // a folder only admins can write: this user can't add, delete or move out files
        private static void Deny(string dir)
        {
            var user = WindowsIdentity.GetCurrent().User;

            foreach (var file in Directory.GetFiles(dir))
            {
                var fileSecurity = File.GetAccessControl(file);
                fileSecurity.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Delete,
                    AccessControlType.Deny));
                File.SetAccessControl(file, fileSecurity);
            }

            var security = Directory.GetAccessControl(dir);
            security.AddAccessRule(new FileSystemAccessRule(user,
                FileSystemRights.CreateFiles | FileSystemRights.Delete |
                FileSystemRights.DeleteSubdirectoriesAndFiles,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));
            Directory.SetAccessControl(dir, security);
        }

        private static void Allow(string path)
        {
            var user = WindowsIdentity.GetCurrent().User;
            var rights = FileSystemRights.CreateFiles | FileSystemRights.Delete |
                         FileSystemRights.DeleteSubdirectoriesAndFiles;

            if (Directory.Exists(path))
            {
                var security = Directory.GetAccessControl(path);
                security.RemoveAccessRuleSpecific(new FileSystemAccessRule(user, rights,
                    InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));
                Directory.SetAccessControl(path, security);
            }
            else
            {
                var security = File.GetAccessControl(path);
                security.RemoveAccessRuleSpecific(new FileSystemAccessRule(user, FileSystemRights.Delete,
                    AccessControlType.Deny));
                File.SetAccessControl(path, security);
            }
        }
    }
}
