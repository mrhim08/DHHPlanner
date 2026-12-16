using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// The FLY screen's DHH tab is the first under the HUD at first; a saved order is kept as it is.
    /// </summary>
    [TestClass]
    public class DhhTabDefaultsTests
    {
        private static string[] FlightDataDefaults(string field)
        {
            var value = typeof(GCSViews.FlightData)
                .GetField(field, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as string[];
            Assert.IsNotNull(value, "FlightData." + field + " not found");
            return value;
        }

        [TestMethod]
        public void TheHudDefaultsStartWithTheDhhTab()
        {
            Assert.AreEqual("tabDHH", FlightDataDefaults("HudTabDefaults")[0]);
        }

        [TestMethod]
        public void AtFirstTheDhhTabIsFirstUnderTheHud()
        {
            var hud = FlightDataDefaults("HudTabDefaults");
            var map = FlightDataDefaults("MapTabDefaults");
            var removed = FlightDataDefaults("RemovedTabDefaults");
            // the screen's order, the DHH tab last among them
            var tabs = hud.Where(a => a != "tabDHH").Concat(map).Concat(removed).Concat(new[] {"tabDHH"}).ToList();

            var sides = TabArrangement.Arrange(tabs, hud, map, removed, null, null, null);

            Assert.AreEqual("tabDHH", sides.Hud.FirstOrDefault(), "HUD tabs: " + string.Join(",", sides.Hud));
        }

        [TestMethod]
        public void ASavedOrderWithTheDhhTabInTheMiddleIsKept()
        {
            var hud = FlightDataDefaults("HudTabDefaults");
            var map = FlightDataDefaults("MapTabDefaults");
            var removed = FlightDataDefaults("RemovedTabDefaults");
            var tabs = new[] {"tabQuick", "tabDHH", "tabActions", "tab3DMap"};

            var sides = TabArrangement.Arrange(tabs, hud, map, removed, "tabQuick;tabDHH;tabActions;", "tab3DMap;", "");

            CollectionAssert.AreEqual(new List<string> {"tabQuick", "tabDHH", "tabActions"}, sides.Hud);
        }

        [TestMethod]
        public void AUserWhoRemovedTheDhhTabDoesNotGetItBack()
        {
            var hud = FlightDataDefaults("HudTabDefaults");
            var map = FlightDataDefaults("MapTabDefaults");
            var removed = FlightDataDefaults("RemovedTabDefaults");
            var tabs = new[] {"tabQuick", "tabDHH", "tabActions", "tab3DMap"};

            var sides = TabArrangement.Arrange(tabs, hud, map, removed, "tabQuick;tabActions;", "tab3DMap;", "tabDHH;");

            CollectionAssert.AreEqual(new List<string> {"tabQuick", "tabActions"}, sides.Hud);
            CollectionAssert.DoesNotContain(sides.Map, "tabDHH");
        }
    }
}
