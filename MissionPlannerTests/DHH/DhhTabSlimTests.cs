using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DHH.Planner;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlannerTests.DHH
{
    /// <summary>
    /// The DHH tab keeps only the aircraft profile section and the preflight checklist; it shows pass/fail and sends
    /// nothing to the vehicle. Structure by reflection, the checks through the real evaluation.
    /// </summary>
    [TestClass]
    public class DhhTabSlimTests
    {
        private const BindingFlags AllMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;

        // ---- removed structure

        [TestMethod]
        public void NoPresetApplyTypeInTheAssembly()
        {
            var type = typeof(DHHControl).Assembly.GetType("DHH.Planner.PresetApply");
            Assert.IsNull(type, "type DHH.Planner.PresetApply must be removed: the DHH tab no longer applies a preset");
        }

        [TestMethod]
        public void TheTabHasNoControlsForVtolStateModesParamCheckOrArm()
        {
            var removed = new[] {"btnArm", "btnDisarm", "btnApply", "lvParams", "modePanel", "lblVtol", "modeButtons"};
            var found = typeof(DHHControl).GetFields(AllMembers).Select(f => f.Name).Intersect(removed).ToList();
            Assert.AreEqual(0, found.Count,
                "DHHControl must not have the removed controls (VTOL status, mode buttons, parameter check, ARM/DISARM), found: "
                + string.Join(",", found));
        }

        // ---- the tab sends nothing to the vehicle

        private static readonly string[] SendingCalls =
            {"setMode", "doARM", "setParam", "setParamList", "doCommand", "doCommandInt", "sendPacket"};

        // The methods DHHControl (its lambdas and nested types too) calls, by a scan of the IL for call/callvirt tokens.
        private static List<string> CalledMethods(Type type)
        {
            var result = new List<string>();
            var methods = type.GetMethods(AllMembers).Cast<MethodBase>().Concat(type.GetConstructors(AllMembers));
            foreach (var method in methods)
            {
                var body = method.GetMethodBody();
                if (body == null) continue;
                var il = body.GetILAsByteArray();
                for (int i = 0; i + 4 < il.Length; i++)
                {
                    if (il[i] != 0x28 && il[i] != 0x6F) continue;
                    var token = BitConverter.ToInt32(il, i + 1);
                    var table = token >> 24;
                    if (table != 0x0A && table != 0x06 && table != 0x2B) continue;
                    try
                    {
                        var target = type.Module.ResolveMethod(token);
                        if (target != null)
                            result.Add(target.DeclaringType?.Name + "." + target.Name + " (in " + type.Name + "." + method.Name + ")");
                    }
                    catch (Exception)
                    {
                        // not a method token after all (the scan is by bytes)
                    }
                }
            }
            foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
                result.AddRange(CalledMethods(nested));
            return result;
        }

        [TestMethod]
        public void TheTabCallsNoMethodThatSendsACommandToTheVehicle()
        {
            // every type of the DHH.Planner namespace (the control, the plugin, ProfileFolder, nested and compiler-generated types)
            var types = typeof(DHHControl).Assembly.GetTypes()
                .Where(t => t.Namespace == "DHH.Planner" && !t.IsNested).ToList();
            Assert.IsTrue(types.Any(t => t.Name == "DHHPanelPlugin") && types.Any(t => t.Name == "ProfileFolder"),
                "the scan must cover DHHPanelPlugin and ProfileFolder, scanned: " + string.Join(",", types.Select(t => t.Name)));
            var sent = types.SelectMany(CalledMethods)
                .Where(c => SendingCalls.Any(n => c.Contains("." + n + " ("))).Distinct().ToList();
            Assert.AreEqual(0, sent.Count,
                "the DHH tab must send no command to the vehicle (mode, arm, parameter write, MAV command), found: "
                + string.Join("; ", sent));
        }

        // ---- the checklist

        private static Snapshot AllGood()
        {
            return new Snapshot
            {
                Connected = true, Fresh = true, PrearmOk = true, PrearmSeen = true,
                GpsFix = 3, Sats = 12, Hdop = 1.0, EkfSeen = true, EkfStatus = 0, ProfileMatch = true,
                BattV = 16.0, VibeSeen = true, VibeMax = 5, ParamCount = 100
            };
        }

        private static bool Eval(string check, Snapshot s, out string detail)
        {
            var method = typeof(DHHControl).GetMethod("Eval", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method, "DHHControl.Eval(check, snapshot, profile, out detail) not found");
            var args = new object[] {check, s, new Profile {CellCount = 4}, null};
            var ok = (bool) method.Invoke(null, args);
            detail = (string) args[3];
            return ok;
        }

        // ---- the pass decision (pure seam: DHHControl.ChecklistPass(Snapshot, Profile, bool allManualTicked, int nowTick))

        private static Profile OneAutoProfile()
        {
            var p = new Profile {CellCount = 4};
            p.Items.Add(new CheckItem {Id = "a", Type = "auto", Check = "connected", Text = "Connected"});
            return p;
        }

        private static Snapshot PassingFor(Profile p, int tick)
        {
            var s = AllGood();
            s.Profile = p;
            s.HardOk = true;
            s.AutoOk = new[] {true};
            SetTick(s, tick);
            return s;
        }

        // for the running-control tests: those must fail on the label, not on a missing Snapshot.Tick
        private static void TrySetTick(Snapshot s, int tick)
        {
            var field = typeof(Snapshot).GetField("Tick", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null) field.SetValue(s, tick);
        }

        private static void SetTick(Snapshot s, int tick)
        {
            var field = typeof(Snapshot).GetField("Tick", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(field, "Snapshot.Tick (int, Environment.TickCount at build time) not found");
            Assert.AreEqual(typeof(int), field.FieldType, "Snapshot.Tick must be an int");
            field.SetValue(s, tick);
        }

        private static bool Pass(Snapshot s, Profile current, bool allManualTicked, int nowTick)
        {
            var method = typeof(DHHControl).GetMethod("ChecklistPass", BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] {typeof(Snapshot), typeof(Profile), typeof(bool), typeof(int)}, null);
            Assert.IsNotNull(method,
                "static DHHControl.ChecklistPass(Snapshot s, Profile current, bool allManualTicked, int nowTick) not found (internal static bool)");
            Assert.AreEqual(typeof(bool), method.ReturnType, "ChecklistPass must return bool");
            return (bool) method.Invoke(null, new object[] {s, current, allManualTicked, nowTick});
        }

        private const int Now = 100000;

        [TestMethod]
        public void ChecklistPassIsTrueWhenEverythingIsGood()
        {
            var p = OneAutoProfile();
            Assert.IsTrue(Pass(PassingFor(p, Now - 10), p, true, Now), "a connected, fresh, hard-ok, all-auto-ok, all-ticked snapshot must pass");
        }

        [TestMethod]
        public void ChecklistPassIsFalseWithoutSnapshot()
        {
            var p = OneAutoProfile();
            Assert.IsFalse(Pass(null, p, true, Now), "a null snapshot must not pass");
        }

        [TestMethod]
        public void ChecklistPassIsFalseForAnotherProfile()
        {
            var p = OneAutoProfile();
            Assert.IsFalse(Pass(PassingFor(OneAutoProfile(), Now), p, true, Now), "a snapshot of another profile must not pass");
        }

        [TestMethod]
        public void ChecklistPassIsFalseWhenNotConnected()
        {
            var p = OneAutoProfile();
            var s = PassingFor(p, Now);
            s.Connected = false;
            Assert.IsFalse(Pass(s, p, true, Now), "a not-connected snapshot must not pass");
        }

        [TestMethod]
        public void ChecklistPassIsFalseWhenSnapshotNotFresh()
        {
            var p = OneAutoProfile();
            var s = PassingFor(p, Now);
            s.Fresh = false;
            Assert.IsFalse(Pass(s, p, true, Now), "a snapshot with Fresh=false must not pass");
        }

        [TestMethod]
        public void ChecklistPassIsFalseWhenProfileHasNoItems()
        {
            var p = new Profile {CellCount = 4};
            Assert.IsFalse(Pass(PassingFor(p, Now), p, true, Now), "a profile with no items must not pass");
        }

        [TestMethod]
        public void ChecklistPassIsFalseWhenHardChecksFail()
        {
            var p = OneAutoProfile();
            var s = PassingFor(p, Now);
            s.HardOk = false;
            Assert.IsFalse(Pass(s, p, true, Now), "HardOk=false must not pass");
        }

        [TestMethod]
        public void ChecklistPassIsFalseWhenAnAutoItemIsNotOk()
        {
            var p = OneAutoProfile();
            var s = PassingFor(p, Now);
            s.AutoOk = new[] {false};
            Assert.IsFalse(Pass(s, p, true, Now), "an auto item that is not OK must not pass");
        }

        [TestMethod]
        public void ChecklistPassIsFalseWhenAManualBoxIsNotTicked()
        {
            var p = OneAutoProfile();
            Assert.IsFalse(Pass(PassingFor(p, Now), p, false, Now), "allManualTicked=false must not pass");
        }

        [TestMethod]
        public void ChecklistPassUsesTheSnapshotBuildTimeAt2999Ms()
        {
            var p = OneAutoProfile();
            Assert.IsTrue(Pass(PassingFor(p, Now - 2999), p, true, Now), "a snapshot built 2999 ms ago is still fresh");
        }

        [TestMethod]
        public void ChecklistPassUsesTheSnapshotBuildTimeAt3001Ms()
        {
            var p = OneAutoProfile();
            Assert.IsFalse(Pass(PassingFor(p, Now - 3001), p, true, Now),
                "a snapshot built 3001 ms ago must not pass, however recently the UI applied it");
        }

        [TestMethod]
        public void ChecklistPassIsTrueForASnapshotBuiltExactlyNow()
        {
            var p = OneAutoProfile();
            Assert.IsTrue(Pass(PassingFor(p, Now), p, true, Now), "age 0 must pass");
        }

        [TestMethod]
        public void ChecklistPassIsFalseForASnapshotFromTheFuture()
        {
            var p = OneAutoProfile();
            Assert.IsFalse(Pass(PassingFor(p, 1001), p, true, 1000),
                "a negative age (Tick 1001 > now 1000, e.g. a snapshot older than ~24.9 days wrapped around) must not pass");
        }

        [TestMethod]
        public void ChecklistPassIsTrueAcrossTheInt32TickBoundary()
        {
            var p = OneAutoProfile();
            // age is 500 ms although nowTick wrapped past int.MaxValue
            Assert.IsTrue(Pass(PassingFor(p, int.MaxValue - 100), p, true, unchecked(int.MaxValue + 400)),
                "a snapshot built 500 ms ago must pass even when TickCount wrapped between build and now");
        }

        // ---- the summary label of a running control (STA thread)

        private const string PassText = "Checklist: ĐẠT";
        private const string FailText = "Checklist: CHƯA ĐẠT";

        private static Profile ProfileWithManual()
        {
            var p = OneAutoProfile();
            p.Items.Add(new CheckItem {Id = "m", Type = "manual", Text = "Props clear"});
            return p;
        }

        private static T Field<T>(object o, string name)
        {
            var f = typeof(DHHControl).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(f, "DHHControl." + name + " not found");
            return (T) f.GetValue(o);
        }

        private static void SetField(object o, string name, object value)
        {
            var f = typeof(DHHControl).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(f, "DHHControl." + name + " not found");
            f.SetValue(o, value);
        }

        private static object Call(object o, string name, params object[] args)
        {
            var m = typeof(DHHControl).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(m, "DHHControl." + name + " not found");
            try { return m.Invoke(o, args); }
            catch (TargetInvocationException ex) { throw ex.InnerException; }
        }

        private class Harness
        {
            public DHHControl Control;
            public Profile P;
            public Snapshot S;
            public System.Windows.Forms.Label Label { get { return Field<System.Windows.Forms.Label>(Control, "lblChecklist"); } }
            public System.Windows.Forms.CheckBox Box
            {
                get
                {
                    var items = Field<Dictionary<CheckItem, System.Windows.Forms.Control>>(Control, "itemControls");
                    return (System.Windows.Forms.CheckBox) items[P.Items[1]];
                }
            }
        }

        // Builds the control, selects a profile, ticks the manual box and applies a passing snapshot: the label reads "ĐẠT".
        private static Harness PassingControl()
        {
            var h = new Harness {Control = new DHHControl(), P = ProfileWithManual()};
            Call(h.Control, "ApplyProfile", h.P);
            h.Box.Checked = true;
            h.S = AllGood();
            h.S.Profile = h.P;
            h.S.HardOk = true;
            h.S.AutoOk = new[] {true};
            TrySetTick(h.S, Environment.TickCount);
            Call(h.Control, "UpdateUi", h.S);
            Assert.AreEqual(PassText, h.Label.Text, "precondition: a good snapshot with the manual box ticked must read ĐẠT");
            return h;
        }

        private static void OnSta(Action action)
        {
            Exception error = null;
            var thread = new System.Threading.Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { error = ex; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        [TestMethod]
        public void LabelFallsToNotPassedWhenSnapshotsStopArriving()
        {
            OnSta(() =>
            {
                var h = PassingControl();
                // the loop stalls: the last snapshot was built and applied 10 s ago, nothing newer arrived
                TrySetTick(h.S, Environment.TickCount - 10000);
                SetField(h.Control, "lastApplyTick", Environment.TickCount - 10000);
                var timer = Field<System.Windows.Forms.Timer>(h.Control, "staleTimer");
                var onTick = typeof(System.Windows.Forms.Timer).GetMethod("OnTick", BindingFlags.NonPublic | BindingFlags.Instance);
                onTick.Invoke(timer, new object[] {EventArgs.Empty});
                Assert.AreEqual(FailText, h.Label.Text, "after the stale timer ticks with a 10 s old snapshot the label must read CHƯA ĐẠT");
            });
        }

        [TestMethod]
        public void LabelFallsToNotPassedWhenASnapshotBuiltEarlierIsAppliedLate()
        {
            OnSta(() =>
            {
                var h = PassingControl();
                // built 10 s ago, but the UI applied it just now: freshness counts from the build time
                TrySetTick(h.S, Environment.TickCount - 10000);
                SetField(h.Control, "lastApplyTick", Environment.TickCount);
                var timer = Field<System.Windows.Forms.Timer>(h.Control, "staleTimer");
                var onTick = typeof(System.Windows.Forms.Timer).GetMethod("OnTick", BindingFlags.NonPublic | BindingFlags.Instance);
                onTick.Invoke(timer, new object[] {EventArgs.Empty});
                Assert.AreEqual(FailText, h.Label.Text, "a snapshot built 10 s ago must read CHƯA ĐẠT even though it was applied just now");
            });
        }

        [TestMethod]
        public void LabelFallsToNotPassedWhenALateSnapshotOfAnotherProfileIsApplied()
        {
            OnSta(() =>
            {
                var h = PassingControl();
                // a live snapshot with no AutoProfile built for a profile that is not the current one: UpdateUi returns at "s.Profile != current"
                var late = AllGood();
                late.Profile = OneAutoProfile();
                late.HardOk = true;
                late.AutoOk = new[] {true};
                TrySetTick(late, Environment.TickCount);
                Call(h.Control, "UpdateUi", late);
                Assert.AreEqual(FailText, h.Label.Text, "UpdateUi with a snapshot of another profile must refresh the label to CHƯA ĐẠT at once");
            });
        }

        [TestMethod]
        public void LabelFallsToNotPassedWhenAStaleSnapshotIsAppliedDirectly()
        {
            OnSta(() =>
            {
                var h = PassingControl();
                // UpdateUi called directly (no timer) with a snapshot built 10 s ago for the current profile
                TrySetTick(h.S, Environment.TickCount - 10000);
                Call(h.Control, "UpdateUi", h.S);
                Assert.AreEqual(FailText, h.Label.Text, "UpdateUi with a snapshot older than 3 s must read CHƯA ĐẠT on return");
            });
        }

        [TestMethod]
        public void LabelFallsToNotPassedWhenUpdateUiThrowsAfterStoringTheSnapshot()
        {
            OnSta(() =>
            {
                var h = PassingControl();
                // Make the checklist loop throw: the manual item's control is not a CheckBox, so "(CheckBox) c" throws
                // InvalidCastException after "last = s" was assigned and before RefreshChecklist is reached.
                // The snapshot is for the current profile (no early return) and is 10 s old, so it does not pass.
                var items = Field<Dictionary<CheckItem, System.Windows.Forms.Control>>(h.Control, "itemControls");
                items[h.P.Items[1]] = new System.Windows.Forms.Label();
                var stale = AllGood();
                stale.Profile = h.P;
                stale.HardOk = true;
                stale.AutoOk = new[] {true};
                TrySetTick(stale, Environment.TickCount - 10000);
                Call(h.Control, "UpdateUi", stale); // the catch logs; it must not leave the old "ĐẠT" on screen
                Assert.AreSame(stale, Field<Snapshot>(h.Control, "last"), "precondition: last = s was assigned before the throw");
                Assert.AreEqual(FailText, h.Label.Text, "when UpdateUi hits its catch, the label must follow ChecklistPass(last, ...) = CHƯA ĐẠT, not stay ĐẠT");
            });
        }

        [TestMethod]
        public void LabelFallsToNotPassedWhenAnotherProfileIsApplied()
        {
            OnSta(() =>
            {
                var h = PassingControl();
                Call(h.Control, "ApplyProfile", OneAutoProfile());
                Assert.AreEqual(FailText, h.Label.Text, "ApplyProfile(other profile) must refresh the label to CHƯA ĐẠT at once");
            });
        }

        [TestMethod]
        public void LabelFallsToNotPassedWhenNoProfileIsApplied()
        {
            OnSta(() =>
            {
                var h = PassingControl();
                Call(h.Control, "ApplyProfile", new object[] {null});
                Assert.AreEqual(FailText, h.Label.Text, "ApplyProfile(null) must refresh the label to CHƯA ĐẠT at once");
            });
        }

        [TestMethod]
        public void LabelFallsToNotPassedOnResetManual()
        {
            OnSta(() =>
            {
                var h = PassingControl();
                Call(h.Control, "ResetManual");
                Assert.AreEqual(FailText, h.Label.Text, "ResetManual (Đặt lại) must refresh the label to CHƯA ĐẠT at once");
            });
        }

        [TestMethod]
        public void LabelFallsToNotPassedWhenAManualBoxIsUnticked()
        {
            OnSta(() =>
            {
                var h = PassingControl();
                h.Box.Checked = false;
                Assert.AreEqual(FailText, h.Label.Text, "un-ticking a manual box must refresh the label to CHƯA ĐẠT at once");
            });
        }

        [TestMethod]
        public void TheControlHasOnePrivateRefreshChecklistMethod()
        {
            var found = typeof(DHHControl).GetMethods(AllMembers).Where(m => m.Name == "RefreshChecklist").ToList();
            Assert.AreEqual(1, found.Count, "DHHControl must have exactly one method named RefreshChecklist, found " + found.Count);
            Assert.IsTrue(found[0].IsPrivate && !found[0].IsStatic, "RefreshChecklist must be a private instance method");
        }

        [TestMethod]
        public void TheParamsMatchPresetCheckIsNoLongerSupported()
        {
            // every parameter matches, and still the check does not pass: it is "chưa hỗ trợ" (fail closed)
            string d;
            var ok = Eval("paramsMatchPreset", AllGood(), out d);
            Assert.IsFalse(ok, "paramsMatchPreset must not pass: the parameter check is removed from the tab");
            Assert.AreEqual("chưa hỗ trợ", d, "paramsMatchPreset must be reported as unsupported");
        }

        [TestMethod]
        public void EachReadOnlyAutoCheckPassesOnGoodTelemetry()
        {
            foreach (var check in new[] {"gps", "ekf", "prearm", "profileMatch", "battery", "vibe", "connected"})
            {
                string d;
                Assert.IsTrue(Eval(check, AllGood(), out d), check + " should pass on good telemetry, detail: " + d);
            }
        }

        [TestMethod]
        public void EachReadOnlyAutoCheckFailsWhenItsTelemetryIsBad()
        {
            var bad = new Dictionary<string, Action<Snapshot>>
            {
                {"gps", s => s.GpsFix = 2},
                {"ekf", s => s.EkfStatus = 1},
                {"prearm", s => s.PrearmOk = false},
                {"profileMatch", s => s.ProfileMatch = false},
                {"battery", s => s.BattV = 12.0},
                {"vibe", s => s.VibeMax = 60},
                {"connected", s => s.Fresh = false}
            };
            foreach (var pair in bad)
            {
                var s = AllGood();
                pair.Value(s);
                string d;
                Assert.IsFalse(Eval(pair.Key, s, out d), pair.Key + " should fail on bad telemetry");
                Assert.IsFalse(string.IsNullOrEmpty(d), pair.Key + " should say why it fails");
            }
        }
    }
}
