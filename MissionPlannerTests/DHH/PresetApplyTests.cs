using System;
using System.Collections.Generic;
using DHH.Planner;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlannerTests.DHH
{
    [TestClass]
    public class PresetApplyTests
    {
        private static PresetApply.Item Listed(string name, double want, double have)
        {
            return new PresetApply.Item { Name = name, VehicleName = name, PresetValue = want, VehicleValue = have, Ok = false };
        }

        private static PresetApply.Item Hidden(string name, double want)
        {
            return new PresetApply.Item { Name = name, VehicleName = null, PresetValue = want, Ok = false };
        }

        [TestMethod]
        public void Apply_WritesHiddenParamsByPresetName()
        {
            var items = new[]
            {
                Listed("FAKE_LISTED", 5, 1),
                Hidden("BATT_FS_LOW_ACT", 2),
                Hidden("BATT_FS_CRT_ACT", 1)
            };
            var written = new List<string>();
            var plan = PresetApply.Build(items);
            var res = PresetApply.Execute(plan, () => false, (n, v) => { written.Add(n); return true; }, (n, e) => { });

            CollectionAssert.Contains(written, "BATT_FS_LOW_ACT", "hidden param must be written by name; written: " + string.Join(",", written));
            CollectionAssert.Contains(written, "BATT_FS_CRT_ACT", "hidden param must be written by name; written: " + string.Join(",", written));
            Assert.AreEqual(3, res.Ok);
        }

        [TestMethod]
        public void Apply_DoesNotWriteParamsAlreadyOk()
        {
            var items = new[]
            {
                new PresetApply.Item { Name = "FAKE_SAME", VehicleName = "FAKE_SAME", PresetValue = 3, VehicleValue = 3, Ok = true },
                Listed("FAKE_DIFF", 5, 1)
            };
            var written = new List<string>();
            var res = PresetApply.Execute(PresetApply.Build(items), () => false, (n, v) => { written.Add(n); return true; }, (n, e) => { });

            CollectionAssert.AreEqual(new[] { "FAKE_DIFF" }, written);
            Assert.AreEqual(1, res.Ok);
            Assert.AreEqual(0, res.Fail);
        }

        [TestMethod]
        public void Apply_ByNameNotConfirmed_GoesToNeedsReboot_NotOkNotFail()
        {
            var plan = PresetApply.Build(new[] { Hidden("FAKE_HID", 2) });
            var res = PresetApply.Execute(plan, () => false, (n, v) => false, (n, e) => { });

            CollectionAssert.AreEqual(new[] { "FAKE_HID" }, res.NeedsReboot);
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(0, res.Fail);
        }

        [TestMethod]
        public void Apply_ListedRejected_CountsFail_NotNeedsReboot()
        {
            var plan = PresetApply.Build(new[] { Listed("FAKE_LISTED", 5, 1) });
            var res = PresetApply.Execute(plan, () => false, (n, v) => false, (n, e) => { });

            Assert.AreEqual(1, res.Fail);
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(0, res.NeedsReboot.Count);
        }

        [TestMethod]
        public void Apply_Order_ListedThenEnableThenOtherByName()
        {
            var items = new[]
            {
                Hidden("FAKE_HID_A", 1),
                Hidden("FAKE_FEAT_ENABLE", 1),
                Listed("FAKE_L1", 1, 0),
                Hidden("FAKE_HID_B", 1),
                Listed("FAKE_L2", 1, 0)
            };
            var written = new List<string>();
            PresetApply.Execute(PresetApply.Build(items), () => false, (n, v) => { written.Add(n); return true; }, (n, e) => { });

            CollectionAssert.AreEqual(new[] { "FAKE_L1", "FAKE_L2", "FAKE_FEAT_ENABLE", "FAKE_HID_A", "FAKE_HID_B" }, written);
        }

        [TestMethod]
        public void Apply_ByNameSetterThrows_CountsFail_AndCallsOnError()
        {
            var plan = PresetApply.Build(new[] { Hidden("FAKE_HID", 2) });
            var errors = new List<string>();
            var res = PresetApply.Execute(plan, () => false, (n, v) => { throw new InvalidOperationException("boom"); }, (n, e) => errors.Add(n));

            Assert.AreEqual(1, res.Fail);
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(0, res.NeedsReboot.Count);
            CollectionAssert.AreEqual(new[] { "FAKE_HID" }, errors);
        }

        // ---- RouteSetter
        private static bool Route(bool listed, bool setListedResult, string[] byNameReturns, string name, out List<string> calls)
        {
            var log = new List<string>();
            var f = PresetApply.RouteSetter(
                n => listed,
                (n, v) => { log.Add("listed:" + n); return setListedResult; },
                (n, v) => { log.Add("byname:" + n); return byNameReturns; });
            var r = f(name, 1);
            calls = log;
            return r;
        }

        [TestMethod]
        public void Route_ListedName_OnlySetListedCalled()
        {
            List<string> calls;
            Assert.IsTrue(Route(true, true, new string[0], "FAKE_P", out calls));
            CollectionAssert.AreEqual(new[] { "listed:FAKE_P" }, calls);
        }

        [TestMethod]
        public void Route_ListedName_SetListedFalse_ReturnsFalse()
        {
            List<string> calls;
            Assert.IsFalse(Route(true, false, new[] { "FAKE_P" }, "FAKE_P", out calls));
            CollectionAssert.AreEqual(new[] { "listed:FAKE_P" }, calls);
        }

        [TestMethod]
        public void Route_UnlistedName_OnlyWriteByNameCalled_TrueWhenConfirmed()
        {
            List<string> calls;
            Assert.IsTrue(Route(false, false, new[] { "FAKE_P" }, "FAKE_P", out calls));
            CollectionAssert.AreEqual(new[] { "byname:FAKE_P" }, calls);
        }

        [TestMethod]
        public void Route_UnlistedName_NotConfirmed_ReturnsFalse()
        {
            List<string> calls;
            Assert.IsFalse(Route(false, true, new[] { "FAKE_OTHER" }, "FAKE_P", out calls), "other name");
            Assert.IsFalse(Route(false, true, new[] { "fake_p" }, "FAKE_P", out calls), "different case");
            Assert.IsFalse(Route(false, true, new string[0], "FAKE_P", out calls), "empty");
        }

        [TestMethod]
        public void RouteAndExecute_ByNameNotConfirmed_GoesToNeedsReboot()
        {
            var items = new[] { Listed("FAKE_L", 5, 1), Hidden("FAKE_HID", 2) };
            var setter = PresetApply.RouteSetter(n => n == "FAKE_L", (n, v) => true, (n, v) => new string[0]);
            var res = PresetApply.Execute(PresetApply.Build(items), () => false, setter, (n, e) => { });

            Assert.AreEqual(1, res.Ok);
            Assert.AreEqual(0, res.Fail);
            CollectionAssert.AreEqual(new[] { "FAKE_HID" }, res.NeedsReboot);
        }

        [TestMethod]
        public void Apply_StopsAndCountsFailWhenArmed()
        {
            var items = new[] { Listed("FAKE_A", 1, 0), Listed("FAKE_B", 1, 0) };
            var written = new List<string>();
            var res = PresetApply.Execute(PresetApply.Build(items), () => true, (n, v) => { written.Add(n); return true; }, (n, e) => { });

            Assert.AreEqual(0, written.Count);
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(1, res.Fail);
        }
    }
}
