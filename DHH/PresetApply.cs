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

        // Setter for Execute: names in the vehicle list go to setListed, others to writeByName (returns the names the vehicle
        // confirmed); true when name is among them. Ordinal compare, as ParamWriteByName does.
        public static Func<string, double, bool> RouteSetter(Func<string, bool> isListed, Func<string, double, bool> setListed,
            Func<string, double, IEnumerable<string>> writeByName)
        {
            return (name, value) =>
            {
                if (isListed(name)) return setListed(name, value);
                return writeByName(name, value).Contains(name, StringComparer.Ordinal);
            };
        }
        // setter(name, value) returns true on success. Listed first, then ByName (by preset name). Stops with one failure when isArmed() becomes true.
        // A ByName write the setter answers false for goes to NeedsReboot (the vehicle may only take it after a reboot or once its enable is on).
        public static Result Execute(Plan plan, Func<bool> isArmed, Func<string, double, bool> setter, Action<string, Exception> onError)
        {
            var res = new Result();
            foreach (var r in plan.Listed.Concat(plan.ByName))
            {
                if (isArmed()) { res.Fail += 1; break; }
                bool byName = r.VehicleName == null;
                var name = byName ? r.Name : r.VehicleName;
                try
                {
                    if (setter(name, r.PresetValue)) res.Ok++;
                    else if (byName) res.NeedsReboot.Add(name);
                    else res.Fail++;
                }
                catch (Exception ex) { onError(name, ex); res.Fail++; }
            }
            return res;
        }
    }
}