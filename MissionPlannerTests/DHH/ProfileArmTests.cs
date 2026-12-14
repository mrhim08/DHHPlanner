using System;
using System.IO;
using System.Linq;
using System.Text;
using DHH.Planner;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlannerTests.DHH
{
    [TestClass]
    public class ProfileArmTests
    {
        private string dir;

        [TestInitialize]
        public void MakeDir()
        {
            dir = Path.Combine(Path.GetTempPath(), "ProfileArmTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
        }

        [TestCleanup]
        public void RemoveDir()
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // Writes profile.json (+ checklist.json when items are given) and loads it.
        private Profile Load(string extraProfileJson, string checklistItemsJson)
        {
            var json = "{ \"id\": \"t\"" + (extraProfileJson == null ? "" : ", " + extraProfileJson)
                + (checklistItemsJson == null ? "" : ", \"checklist\": \"checklist.json\"") + " }";
            File.WriteAllText(Path.Combine(dir, "profile.json"), json, new UTF8Encoding(false));
            if (checklistItemsJson != null)
                File.WriteAllText(Path.Combine(dir, "checklist.json"), "{ \"items\": " + checklistItemsJson + " }", new UTF8Encoding(false));
            return Profile.Load(Path.Combine(dir, "profile.json"));
        }

        // ---- (A) implicit profileMatch item

        [TestMethod]
        public void Load_AddsImplicitProfileMatch_WhenChecklistLacksIt()
        {
            var p = Load(null, "[ { \"id\": \"a\", \"type\": \"auto\", \"check\": \"prearm\", \"text\": \"x\" } ]");
            var it = p.Items.SingleOrDefault(i => i.Id == "implicit-profileMatch");
            Assert.IsNotNull(it, "no implicit-profileMatch item");
            Assert.AreEqual("auto", it.Type);
            Assert.AreEqual("profileMatch", it.Check);
            Assert.IsTrue(it.Implicit);
        }

        [TestMethod]
        public void Load_AddsImplicitProfileMatch_WhenThereIsNoChecklist()
        {
            var p = Load(null, null);
            Assert.AreEqual(1, p.Items.Count(i => i.Id == "implicit-profileMatch"));
        }

        [TestMethod]
        public void Load_DoesNotDuplicateProfileMatch_WhenChecklistHasAutoOne()
        {
            var p = Load(null, "[ { \"id\": \"pm\", \"type\": \"auto\", \"check\": \"profileMatch\", \"text\": \"x\" } ]");
            Assert.AreEqual(1, p.Items.Count(i => i.Check == "profileMatch"));
            Assert.IsFalse(p.Items.Any(i => i.Id == "implicit-profileMatch"));
        }

        [TestMethod]
        public void Load_AddsImplicitProfileMatch_WhenOnlyAManualItemHasThatCheck()
        {
            var p = Load(null, "[ { \"id\": \"pm\", \"type\": \"manual\", \"check\": \"profileMatch\", \"text\": \"x\" } ]");
            Assert.IsTrue(p.Items.Any(i => i.Id == "implicit-profileMatch" && i.IsAuto));
        }

        // ---- (A) HardChecksOk

        private static Snapshot AllGood()
        {
            return new Snapshot
            {
                Connected = true, Fresh = true, PrearmOk = true, PrearmSeen = true,
                GpsFix = 3, Sats = 12, Hdop = 1.0, EkfSeen = true, EkfStatus = 0, ProfileMatch = true
            };
        }

        [TestMethod]
        public void HardChecksOk_True_WhenEverythingPasses()
        {
            Assert.IsTrue(DHHControl.HardChecksOk(AllGood(), new Profile()));
        }

        [TestMethod]
        public void HardChecksOk_False_WhenOnlyProfileMatchFails()
        {
            var s = AllGood();
            s.ProfileMatch = false;
            Assert.IsFalse(DHHControl.HardChecksOk(s, new Profile()));
        }

        [TestMethod]
        public void HardChecksOk_False_WhenOnlyPrearmFails()
        {
            var s = AllGood();
            s.PrearmOk = false;
            Assert.IsFalse(DHHControl.HardChecksOk(s, new Profile()));
        }

        [TestMethod]
        public void HardChecksOk_False_WhenOnlyGpsFails()
        {
            var s = AllGood();
            s.GpsFix = 2;
            Assert.IsFalse(DHHControl.HardChecksOk(s, new Profile()));
        }

        [TestMethod]
        public void HardChecksOk_False_WhenOnlyEkfFails()
        {
            var s = AllGood();
            s.EkfStatus = 1;
            Assert.IsFalse(DHHControl.HardChecksOk(s, new Profile()));
        }

        // ---- (B) flightStatus display

        [TestMethod]
        public void FlightStatus_DefaultsToEmpty()
        {
            Assert.AreEqual("", Load(null, null).FlightStatus);
        }

        [TestMethod]
        public void FlightStatus_IsReadFromProfileJson()
        {
            Assert.AreEqual("Bench only", Load("\"flightStatus\": \"Bench only\"", null).FlightStatus);
        }

        [TestMethod]
        public void StatusText_ShowsFlightStatusThenStatus_OnSeparateLines()
        {
            var p = Load("\"flightStatus\": \"F\", \"status\": \"S\"", null);
            Assert.AreEqual("F\r\nS", p.StatusText);
        }

        [TestMethod]
        public void StatusText_SkipsEmptyParts()
        {
            Assert.AreEqual("S", Load("\"status\": \"S\"", null).StatusText);
            Assert.AreEqual("F", Load("\"flightStatus\": \"F\"", null).StatusText);
        }

        [TestMethod]
        public void StatusText_IsEmpty_WhenNeitherIsSet()
        {
            Assert.AreEqual("", Load(null, null).StatusText);
        }

        [TestMethod]
        public void IsDraft_True_WhenFlightStatusHasDraft()
        {
            Assert.IsTrue(Load("\"flightStatus\": \"DRAFT v2\", \"status\": \"OK\"", null).IsDraft);
        }

        [TestMethod]
        public void IsDraft_True_WhenStatusHasDraft()
        {
            Assert.IsTrue(Load("\"status\": \"DRAFT\"", null).IsDraft);
        }

        [TestMethod]
        public void IsDraft_IgnoresCase()
        {
            Assert.IsTrue(Load("\"status\": \"a draft profile\"", null).IsDraft);
        }

        [TestMethod]
        public void IsDraft_False_WhenNeitherMentionsDraft()
        {
            Assert.IsFalse(Load("\"flightStatus\": \"Flown\", \"status\": \"CONFIRMED\"", null).IsDraft);
        }

        [TestMethod]
        public void IsDraft_False_WhenNothingIsSet()
        {
            Assert.IsFalse(Load(null, null).IsDraft);
        }

        // "Not flown yet" as the real profiles write it, with diacritics.
        private const string NotFlownNfc = "CHƯA BAY THỬ";

        [TestMethod]
        public void IsDraft_True_ForNotYetFlownText()
        {
            Assert.IsTrue(Load("\"flightStatus\": \"" + NotFlownNfc + "\", \"status\": \"CONFIRMED\"", null).IsDraft);
        }

        [TestMethod]
        public void IsDraft_True_ForNotYetFlownTextDecomposed()
        {
            var nfd = NotFlownNfc.Normalize(NormalizationForm.FormD);
            Assert.AreNotEqual(NotFlownNfc, nfd, "test setup: NFD form should differ from NFC");
            Assert.IsTrue(Load("\"flightStatus\": \"" + nfd + "\", \"status\": \"CONFIRMED\"", null).IsDraft);
        }

        [TestMethod]
        public void IsDraft_False_ForFlownText()
        {
            // "Da bay thu" with diacritics
            Assert.IsFalse(Load("\"flightStatus\": \"Đã bay thử\", \"status\": \"CONFIRMED\"", null).IsDraft);
        }
    }
}
