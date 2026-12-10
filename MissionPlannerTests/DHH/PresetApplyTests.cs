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

        private static PresetApply.Result Run(PresetApply.Item[] items, Func<string, double, double?> setListed,
            Func<IReadOnlyDictionary<string, double>, PresetApply.ByNameResult> writeByName)
        {
            return PresetApply.Execute(PresetApply.Build(items), () => false, setListed, writeByName, (n, e) => { });
        }

        // Every name in the batch answered with the value asked for.
        private static PresetApply.ByNameResult AllWritten(IReadOnlyDictionary<string, double> batch)
        {
            var a = new PresetApply.ByNameResult();
            foreach (var kv in batch) a.Written[kv.Key] = kv.Value;
            return a;
        }

        private static PresetApply.ByNameResult Answer(Dictionary<string, double> written, string[] denied, string[] notAccepted)
        {
            var a = new PresetApply.ByNameResult();
            foreach (var kv in written) a.Written[kv.Key] = kv.Value;
            a.Denied.AddRange(denied);
            a.NotAccepted.AddRange(notAccepted);
            return a;
        }

        // ---- Moved from the old setter(bool) API to the batched overload
        [TestMethod]
        public void Apply_WritesHiddenParamsByPresetName()
        {
            var items = new[] { Listed("FAKE_LISTED", 5, 1), Hidden("BATT_FS_LOW_ACT", 2), Hidden("BATT_FS_CRT_ACT", 1) };
            var batchKeys = new List<string>();
            var res = Run(items, (n, v) => v, b => { batchKeys.AddRange(b.Keys); return AllWritten(b); });

            CollectionAssert.Contains(batchKeys, "BATT_FS_LOW_ACT");
            CollectionAssert.Contains(batchKeys, "BATT_FS_CRT_ACT");
            Assert.AreEqual(3, res.Ok);
        }

        [TestMethod]
        public void Apply_DoesNotWriteParamsAlreadyOk()
        {
            var items = new[]
            {
                new PresetApply.Item { Name = "FAKE_SAME", VehicleName = "FAKE_SAME", PresetValue = 3, VehicleValue = 3, Ok = true },
                new PresetApply.Item { Name = "FAKE_SAME_HID", VehicleName = null, PresetValue = 3, Ok = true },
                Listed("FAKE_DIFF", 5, 1)
            };
            var written = new List<string>();
            var batchCalls = 0;
            var res = Run(items, (n, v) => { written.Add(n); return v; }, b => { batchCalls++; return AllWritten(b); });

            CollectionAssert.AreEqual(new[] { "FAKE_DIFF" }, written);
            Assert.AreEqual(0, batchCalls, "no by-name item left to write, so no batch call");
            Assert.AreEqual(1, res.Ok);
            Assert.AreEqual(0, res.Fail);
        }

        [TestMethod]
        public void Apply_ListedRejected_CountsFail_NotNeedsReboot()
        {
            var res = Run(new[] { Listed("FAKE_LISTED", 5, 1) }, (n, v) => null, b => new PresetApply.ByNameResult());

            Assert.AreEqual(1, res.Fail);
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(0, res.NeedsReboot.Count);
            Assert.AreEqual(0, res.Mismatch.Count);
        }

        [TestMethod]
        public void Apply_Order_ListedThenByName_EnableFirst()
        {
            var items = new[]
            {
                Hidden("FAKE_HID_A", 1),
                Hidden("FAKE_FEAT_ENABLE", 1),
                Listed("FAKE_L1", 1, 0),
                Hidden("FAKE_HID_B", 1),
                Listed("FAKE_L2", 1, 0)
            };
            var log = new List<string>();
            Run(items, (n, v) => { log.Add(n); return v; }, b => { log.AddRange(b.Keys); return AllWritten(b); });

            CollectionAssert.AreEqual(new[] { "FAKE_L1", "FAKE_L2", "FAKE_FEAT_ENABLE", "FAKE_HID_A", "FAKE_HID_B" }, log);
        }

        [TestMethod]
        public void Apply_WriteByNameThrows_CountsFailPerName_AndCallsOnError()
        {
            var plan = PresetApply.Build(new[] { Hidden("FAKE_HID_A", 2), Hidden("FAKE_HID_B", 2) });
            var errors = new List<string>();
            var res = PresetApply.Execute(plan, () => false, (n, v) => v,
                b => { throw new InvalidOperationException("boom"); }, (n, e) => errors.Add(n));

            Assert.AreEqual(2, res.Fail);
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(0, res.NeedsReboot.Count);
            Assert.AreEqual(1, errors.Count, "onError once for the batch");
        }

        [TestMethod]
        public void Apply_SetListedThrows_CountsFail_AndCallsOnErrorWithName()
        {
            var plan = PresetApply.Build(new[] { Listed("FAKE_L", 2, 1) });
            var errors = new List<string>();
            var res = PresetApply.Execute(plan, () => false, (n, v) => { throw new InvalidOperationException("boom"); },
                b => new PresetApply.ByNameResult(), (n, e) => errors.Add(n));

            Assert.AreEqual(1, res.Fail);
            CollectionAssert.AreEqual(new[] { "FAKE_L" }, errors);
        }

        [TestMethod]
        public void Apply_StopsAndCountsFailWhenArmed()
        {
            var items = new[] { Listed("FAKE_A", 1, 0), Listed("FAKE_B", 1, 0), Hidden("FAKE_H", 1) };
            var written = new List<string>();
            var batchCalls = 0;
            var res = PresetApply.Execute(PresetApply.Build(items), () => true, (n, v) => { written.Add(n); return v; },
                b => { batchCalls++; return AllWritten(b); }, (n, e) => { });

            Assert.AreEqual(0, written.Count);
            Assert.AreEqual(0, batchCalls);
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(1, res.Fail);
        }

        [TestMethod]
        public void Apply_ArmedBeforeByName_DoesNotCallWriteByName()
        {
            var armed = false;
            var batchCalls = 0;
            var res = PresetApply.Execute(PresetApply.Build(new[] { Listed("FAKE_A", 1, 0), Hidden("FAKE_H", 1) }),
                () => armed, (n, v) => { armed = true; return v; },
                b => { batchCalls++; return AllWritten(b); }, (n, e) => { });

            Assert.AreEqual(0, batchCalls);
            Assert.AreEqual(1, res.Ok);
            Assert.AreEqual(1, res.Fail);
        }

        // ---- Denied, NotAccepted, Mismatch
        [TestMethod]
        public void Batch_Denied_GoesToDenied_NotNeedsRebootNotOk()
        {
            var res = Run(new[] { Hidden("FAKE_RO", 2) }, (n, v) => v,
                b => Answer(new Dictionary<string, double>(), new[] { "FAKE_RO" }, new string[0]));

            CollectionAssert.AreEqual(new[] { "FAKE_RO" }, res.Denied);
            Assert.AreEqual(0, res.NeedsReboot.Count, "denied must not be NeedsReboot");
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(0, res.Fail);
        }

        [TestMethod]
        public void Batch_NotAccepted_GoesToNotAccepted_NotNeedsRebootNotOk()
        {
            var res = Run(new[] { Hidden("FAKE_GONE", 2) }, (n, v) => v,
                b => Answer(new Dictionary<string, double>(), new string[0], new[] { "FAKE_GONE" }));

            CollectionAssert.AreEqual(new[] { "FAKE_GONE" }, res.NotAccepted);
            Assert.AreEqual(0, res.NeedsReboot.Count, "not accepted must not be NeedsReboot");
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(0, res.Fail);
        }

        [TestMethod]
        public void Batch_NameInNoList_GoesToNeedsReboot_Only()
        {
            var res = Run(new[] { Hidden("FAKE_SILENT", 2) }, (n, v) => v,
                b => Answer(new Dictionary<string, double>(), new string[0], new string[0]));

            CollectionAssert.AreEqual(new[] { "FAKE_SILENT" }, res.NeedsReboot);
            Assert.AreEqual(0, res.Denied.Count);
            Assert.AreEqual(0, res.NotAccepted.Count);
            Assert.AreEqual(0, res.Ok);
        }

        [TestMethod]
        public void Batch_MixedAnswers_EachNameInItsOwnBucket()
        {
            var items = new[] { Hidden("FAKE_OK", 1), Hidden("FAKE_RO", 1), Hidden("FAKE_GONE", 1), Hidden("FAKE_SILENT", 1) };
            var res = Run(items, (n, v) => v,
                b => Answer(new Dictionary<string, double> { { "FAKE_OK", 1 } }, new[] { "FAKE_RO" }, new[] { "FAKE_GONE" }));

            Assert.AreEqual(1, res.Ok);
            CollectionAssert.AreEqual(new[] { "FAKE_RO" }, res.Denied);
            CollectionAssert.AreEqual(new[] { "FAKE_GONE" }, res.NotAccepted);
            CollectionAssert.AreEqual(new[] { "FAKE_SILENT" }, res.NeedsReboot);
        }

        [TestMethod]
        public void Batch_ListedReadBackDiffers_GoesToMismatch_NotOkNotFail()
        {
            var res = Run(new[] { Listed("FAKE_L", 5, 1) }, (n, v) => 3.0, b => new PresetApply.ByNameResult());

            CollectionAssert.AreEqual(new[] { "FAKE_L" }, res.Mismatch);
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(0, res.Fail);
        }

        [TestMethod]
        public void Batch_ListedReadBackEqual_CountsOk_NoMismatch()
        {
            var res = Run(new[] { Listed("FAKE_L", 5, 1) }, (n, v) => 5.0, b => new PresetApply.ByNameResult());

            Assert.AreEqual(1, res.Ok);
            Assert.AreEqual(0, res.Mismatch.Count);
        }

        [TestMethod]
        public void Batch_ListedFloatRoundTrip_TreatedAsEqual()
        {
            double back = (double)0.1f;   // 0.100000001490116...
            var res = Run(new[] { Listed("FAKE_L", 0.1, 0) }, (n, v) => back, b => new PresetApply.ByNameResult());

            Assert.AreEqual(1, res.Ok, "float round trip must count as equal");
            Assert.AreEqual(0, res.Mismatch.Count);
        }

        [TestMethod]
        public void Batch_WrittenValueDiffers_GoesToMismatch_NotOk()
        {
            var res = Run(new[] { Hidden("FAKE_HID", 2) }, (n, v) => v,
                b => Answer(new Dictionary<string, double> { { "FAKE_HID", 7 } }, new string[0], new string[0]));

            CollectionAssert.AreEqual(new[] { "FAKE_HID" }, res.Mismatch);
            Assert.AreEqual(0, res.Ok);
            Assert.AreEqual(0, res.Fail);
            Assert.AreEqual(0, res.NeedsReboot.Count);
        }

        [TestMethod]
        public void Batch_WrittenFloatRoundTrip_TreatedAsEqual()
        {
            var res = Run(new[] { Hidden("FAKE_HID", 0.1) }, (n, v) => v,
                b => Answer(new Dictionary<string, double> { { "FAKE_HID", (double)0.1f } }, new string[0], new string[0]));

            Assert.AreEqual(1, res.Ok, "float round trip must count as equal");
            Assert.AreEqual(0, res.Mismatch.Count);
        }

        [TestMethod]
        public void Batch_WriteByNameCalledOnce_WithAllNames_EnableFirst()
        {
            var items = new[] { Hidden("FAKE_HID_A", 1), Hidden("FAKE_FEAT_ENABLE", 1), Hidden("FAKE_HID_B", 1) };
            var calls = new List<List<string>>();
            Run(items, (n, v) => v, b =>
            {
                calls.Add(new List<string>(b.Keys));
                return new PresetApply.ByNameResult();
            });

            Assert.AreEqual(1, calls.Count, "writeByName must be called exactly once");
            CollectionAssert.AreEqual(new[] { "FAKE_FEAT_ENABLE", "FAKE_HID_A", "FAKE_HID_B" }, calls[0]);
        }

        // ---- Values near zero (absolute floor 1e-7)
        [TestMethod]
        public void Batch_NearZero_5e7VersusZero_IsMismatch()
        {
            var res = Run(new[] { Listed("FAKE_L", 0, 1) }, (n, v) => 5e-7, b => new PresetApply.ByNameResult());

            CollectionAssert.AreEqual(new[] { "FAKE_L" }, res.Mismatch);
            Assert.AreEqual(0, res.Ok);
        }

        [TestMethod]
        public void Batch_NearZero_1e8VersusZero_IsEqual()
        {
            var res = Run(new[] { Listed("FAKE_L", 0, 1) }, (n, v) => 1e-8, b => new PresetApply.ByNameResult());

            Assert.AreEqual(1, res.Ok);
            Assert.AreEqual(0, res.Mismatch.Count);
        }

        [TestMethod]
        public void Batch_NearZero_Written5e7VersusZero_IsMismatch()
        {
            var res = Run(new[] { Hidden("FAKE_HID", 0) }, (n, v) => v,
                b => Answer(new Dictionary<string, double> { { "FAKE_HID", 5e-7 } }, new string[0], new string[0]));

            CollectionAssert.AreEqual(new[] { "FAKE_HID" }, res.Mismatch);
            Assert.AreEqual(0, res.Ok);
        }
    }
}
