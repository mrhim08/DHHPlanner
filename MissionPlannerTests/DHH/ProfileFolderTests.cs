using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using DHH.Planner;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlannerTests.DHH
{
    [TestClass]
    public class ProfileFolderTests
    {
        private const string User = @"C:\User\dhh-aircraft";
        private const string Install = @"C:\Install\dhh-aircraft";

        private static Func<string, bool> Existing(params string[] folders)
        {
            return path => Array.IndexOf(folders, path) >= 0;
        }

        // SettingKey

        [TestMethod]
        public void SettingKey_UppercasesMachineName()
        {
            Assert.AreEqual("dhh_profile_folder_LAB_PC_1", ProfileFolder.SettingKey("lab-pc_1"));
        }

        [TestMethod]
        public void SettingKey_NoCharacterThatSettingsSaveRejects()
        {
            // Settings.Save skips keys containing these characters, so none may survive.
            var key = ProfileFolder.SettingKey("a/b c-d:e;f@g!h#i$j%k");
            foreach (var ch in "/ -:;@!#$%")
                Assert.AreEqual(-1, key.IndexOf(ch), "key still contains '" + ch + "': " + key);
            Assert.AreEqual("dhh_profile_folder_A_B_C_D_E_F_G_H_I_J_K", key);
        }

        [TestMethod]
        public void SettingKey_ReplacesCharactersOutsideAllowedSetWithUnderscore()
        {
            Assert.AreEqual("dhh_profile_folder_MY_PC__X", ProfileFolder.SettingKey("my pc.<x"));
        }

        [TestMethod]
        public void SettingKey_NullEmptyOrWhitespace_UsesUnknown()
        {
            Assert.AreEqual("dhh_profile_folder_UNKNOWN", ProfileFolder.SettingKey(null));
            Assert.AreEqual("dhh_profile_folder_UNKNOWN", ProfileFolder.SettingKey(""));
            Assert.AreEqual("dhh_profile_folder_UNKNOWN", ProfileFolder.SettingKey("   "));
        }

        [TestMethod]
        public void SettingKey_SameNameDifferentCase_SameKey()
        {
            Assert.AreEqual(ProfileFolder.SettingKey("Bench-PC"), ProfileFolder.SettingKey("bENCH-pc"));
        }

        [TestMethod]
        public void SettingKey_DifferentMachines_DifferentKeys()
        {
            Assert.AreNotEqual(ProfileFolder.SettingKey("PC-A"), ProfileFolder.SettingKey("PC-B"));
        }

        // Resolve, nothing configured

        [TestMethod]
        public void Resolve_NotConfigured_UserDefaultExists_UsesUserDefault()
        {
            var c = ProfileFolder.Resolve(null, User, Install, Existing(User, Install));
            Assert.AreEqual(User, c.Folder);
            Assert.IsFalse(c.Custom);
            Assert.IsFalse(c.Missing);
        }

        [TestMethod]
        public void Resolve_NotConfigured_OnlyInstallDefaultExists_UsesInstallDefault()
        {
            var c = ProfileFolder.Resolve("", User, Install, Existing(Install));
            Assert.AreEqual(Install, c.Folder);
            Assert.IsFalse(c.Custom);
            Assert.IsFalse(c.Missing);
        }

        [TestMethod]
        public void Resolve_NotConfigured_NoDefaultExists_ReportsUserDefaultMissing()
        {
            var c = ProfileFolder.Resolve("   ", User, Install, Existing());
            Assert.AreEqual(User, c.Folder);
            Assert.IsFalse(c.Custom);
            Assert.IsTrue(c.Missing);
        }

        // Resolve, configured

        [TestMethod]
        public void Resolve_Configured_Exists_IsCustom()
        {
            var c = ProfileFolder.Resolve(@"D:\Profiles", User, Install, Existing(@"D:\Profiles", User));
            Assert.AreEqual(@"D:\Profiles", c.Folder);
            Assert.IsTrue(c.Custom);
            Assert.IsFalse(c.Missing);
        }

        [TestMethod]
        public void Resolve_Configured_TrimsSurroundingWhitespace()
        {
            var c = ProfileFolder.Resolve("  D:\\Profiles \t", User, Install, Existing(@"D:\Profiles"));
            Assert.AreEqual(@"D:\Profiles", c.Folder);
            Assert.IsTrue(c.Custom);
            Assert.IsFalse(c.Missing);
        }

        [TestMethod]
        public void Resolve_Configured_Missing_NeverFallsBackToExistingDefaults()
        {
            var c = ProfileFolder.Resolve(@"D:\Gone", User, Install, Existing(User, Install));
            Assert.AreEqual(@"D:\Gone", c.Folder);
            Assert.IsTrue(c.Custom);
            Assert.IsTrue(c.Missing);
        }

        // SkipReason

        [TestMethod]
        public void SkipReason_NullEmptyOrWhitespace_MentionsMatchFirmware()
        {
            foreach (var fw in new string[] { null, "", "  " })
            {
                var reason = ProfileFolder.SkipReason(fw, 1);
                Assert.IsFalse(string.IsNullOrEmpty(reason));
                StringAssert.Contains(reason, "match.firmware");
            }
        }

        [TestMethod]
        public void SkipReason_NoFirmwareAndNoParams_FirmwareReasonComesFirst()
        {
            var reason = ProfileFolder.SkipReason(null, 0);
            StringAssert.Contains(reason, "match.firmware");
            Assert.AreEqual(-1, reason.IndexOf("match.requireParams", StringComparison.Ordinal));
        }

        [TestMethod]
        public void SkipReason_FirmwareButNoRequiredParams_MentionsMatchRequireParams()
        {
            foreach (var count in new[] { 0, -1 })
            {
                var reason = ProfileFolder.SkipReason("ArduPlane", count);
                Assert.IsFalse(string.IsNullOrEmpty(reason));
                StringAssert.Contains(reason, "match.requireParams");
            }
        }

        [TestMethod]
        public void SkipReason_FirmwareAndRequiredParams_ReturnsNull()
        {
            Assert.IsNull(ProfileFolder.SkipReason("ArduPlane", 1));
        }

        [TestMethod]
        public void ReadProfiles_WithoutRequireParams_IsLeftOutAndErrorNamesTheFolder()
        {
            var root = Path.Combine(Path.GetTempPath(), "ProfileFolderTests_" + Guid.NewGuid().ToString("N"));
            try
            {
                WriteProfile(root, "good-plane", "{ \"id\": \"good\", \"match\": { \"firmware\": \"ArduPlane\", \"requireParams\": { \"Q_ENABLE\": 1 } } }");
                WriteProfile(root, "no-params-plane", "{ \"id\": \"loose\", \"match\": { \"firmware\": \"ArduPlane\" } }");
                WriteProfile(root, "empty-params-plane", "{ \"id\": \"empty\", \"match\": { \"firmware\": \"ArduPlane\", \"requireParams\": {} } }");

                var method = typeof(DHHControl).GetMethod("ReadProfiles", BindingFlags.NonPublic | BindingFlags.Static);
                Assert.IsNotNull(method, "DHHControl.ReadProfiles not found");
                var result = method.Invoke(null, new object[] { root, root, root });
                var flags = BindingFlags.Public | BindingFlags.Instance;
                var list = (IList) result.GetType().GetField("List", flags).GetValue(result);
                var errors = (string) result.GetType().GetField("Errors", flags).GetValue(result);

                CollectionAssert.AreEqual(new[] { "good" }, list.Cast<object>().Select(p => p.ToString()).ToArray(), errors);
                StringAssert.Contains(errors, "no-params-plane");
                StringAssert.Contains(errors, "empty-params-plane");
                StringAssert.Contains(errors, "match.requireParams");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static void WriteProfile(string root, string folder, string json)
        {
            var dir = Path.Combine(root, folder);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "profile.json"), json, new UTF8Encoding(false));
        }

        // ArmedLatch

        [TestMethod]
        public void ArmedLatch_Armed_IsTrueRegardlessOfLiveOrLatch()
        {
            foreach (var latched in new[] { false, true })
                foreach (var live in new[] { false, true })
                    Assert.IsTrue(ProfileFolder.ArmedLatch(latched, live, true));
        }

        [TestMethod]
        public void ArmedLatch_LiveAndNotArmed_IsFalse()
        {
            Assert.IsFalse(ProfileFolder.ArmedLatch(true, true, false));
            Assert.IsFalse(ProfileFolder.ArmedLatch(false, true, false));
        }

        [TestMethod]
        public void ArmedLatch_NotLive_KeepsLatchedValue()
        {
            Assert.IsTrue(ProfileFolder.ArmedLatch(true, false, false));
            Assert.IsFalse(ProfileFolder.ArmedLatch(false, false, false));
        }

        [TestMethod]
        public void ArmedLatch_LinkLostWhileArmed_StaysLockedUntilLiveDisarmed()
        {
            var latch = ProfileFolder.ArmedLatch(false, true, true);
            Assert.IsTrue(latch);

            for (int i = 0; i < 3; i++)
            {
                latch = ProfileFolder.ArmedLatch(latch, false, false);
                Assert.IsTrue(latch);
                Assert.IsFalse(ProfileFolder.CanChange(latch, false));
            }

            latch = ProfileFolder.ArmedLatch(latch, true, false);
            Assert.IsFalse(latch);
            Assert.IsTrue(ProfileFolder.CanChange(latch, false));
        }

        // CanChange

        [TestMethod]
        public void CanChange_OnlyWhenNotArmedAndNotBusy()
        {
            Assert.IsTrue(ProfileFolder.CanChange(false, false));
            Assert.IsFalse(ProfileFolder.CanChange(true, false));
            Assert.IsFalse(ProfileFolder.CanChange(false, true));
            Assert.IsFalse(ProfileFolder.CanChange(true, true));
        }
    }
}
