// PresetApply - pure logic for "Ap preset" (no WinForms, no MainV2) so tests can call it.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DHH.Planner
{
    public static class PresetApply
    {
        // One preset parameter as evaluated against the vehicle.
        public class Item
        {
            public string Name;            // name in the preset
            public string VehicleName;     // name on the vehicle (maybe an alias), null if not in its list
            public double PresetValue;
            public double? VehicleValue;
            public bool Ok;                // vehicle already has the preset value
        }

        public class Plan
        {
            public List<Item> Listed = new List<Item>();   // to write, by resolved vehicle name
            public List<Item> ByName = new List<Item>();   // not in the vehicle list: written by preset name, after Listed
        }

        public class Result
        {
            public int Ok;
            public int Fail;
            public List<string> NeedsReboot = new List<string>();   // by-name writes the vehicle did not confirm (not Ok, not Fail)
            public List<string> Denied = new List<string>();        // by-name: vehicle refuses to set (read-only)
            public List<string> NotAccepted = new List<string>();   // by-name: vehicle never took it (not on this firmware, needs enable/reboot, or no answer)
            public List<string> Mismatch = new List<string>();      // written but the vehicle holds another value than the preset
        }

        public static Plan Build(IEnumerable<Item> items)
        {
            var src = items.ToList();
            return new Plan
            {
                Listed = src.Where(r => !r.Ok && r.VehicleName != null).ToList(),
                // enables first, so what they switch on can be written after them
                ByName = src.Where(r => !r.Ok && r.VehicleName == null)
                            .OrderBy(r => !r.Name.EndsWith("_ENABLE", StringComparison.Ordinal)).ToList()
            };
        }

        // Answer of one batched by-name write (what ParamWriteByName.Run found out).
        public class ByNameResult
        {
            public Dictionary<string, double> Written = new Dictionary<string, double>(StringComparer.Ordinal);   // name -> value the vehicle answered with
            public List<string> Denied = new List<string>();    // the vehicle has it but refuses to set it (read-only)
            public List<string> NotAccepted = new List<string>();   // the vehicle never took it: not on this firmware, needs its feature enabled or a reboot, or the link dropped it (ParamWriteByName cannot tell these apart)
        }

        // Vehicle parameters are float32: a value read back after a float round trip (0.1 -> 0.100000001) is the same value.
        // Tolerance: ~1e-6 relative (float32 epsilon is 6e-8) with an absolute floor of 1e-7 for values below 1.
        private static bool SameValue(double a, double b)
        {
            return Math.Abs(a - b) <= Math.Max(1e-7, 1e-6 * Math.Max(Math.Abs(a), Math.Abs(b)));
        }

        // Listed go one by one through setListed (returns the value the vehicle holds after the write, null on failure)
        // and ByName go in ONE writeByName call (keys in plan.ByName order, enables first).
        // The value read back equal to the preset: Ok; different: Mismatch. Denied/NotAccepted: own lists; no answer at all: NeedsReboot.
        public static Result Execute(Plan plan, Func<bool> isArmed, Func<string, double, double?> setListed,
            Func<IReadOnlyDictionary<string, double>, ByNameResult> writeByName, Action<string, Exception> onError)
        {
            var res = new Result();
            foreach (var r in plan.Listed)
            {
                if (isArmed()) { res.Fail += 1; return res; }
                try
                {
                    var back = setListed(r.VehicleName, r.PresetValue);
                    if (!back.HasValue) res.Fail++;
                    else if (SameValue(r.PresetValue, back.Value)) res.Ok++;
                    else res.Mismatch.Add(r.VehicleName);
                }
                catch (Exception ex) { onError(r.VehicleName, ex); res.Fail++; }
            }
            if (plan.ByName.Count == 0) return res;
            if (isArmed()) { res.Fail += 1; return res; }
            var batch = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var r in plan.ByName) batch[r.Name] = r.PresetValue;
            try
            {
                var answer = writeByName(batch);
                foreach (var name in batch.Keys)
                {
                    double back;
                    if (answer.Written.TryGetValue(name, out back))
                    {
                        if (SameValue(batch[name], back)) res.Ok++;
                        else res.Mismatch.Add(name);
                    }
                    else if (answer.Denied.Contains(name, StringComparer.Ordinal)) res.Denied.Add(name);
                    else if (answer.NotAccepted.Contains(name, StringComparer.Ordinal)) res.NotAccepted.Add(name);
                    else res.NeedsReboot.Add(name);
                }
            }
            catch (Exception ex) { onError("ParamWriteByName", ex); res.Fail += batch.Count; }
            return res;
        }
    }
}