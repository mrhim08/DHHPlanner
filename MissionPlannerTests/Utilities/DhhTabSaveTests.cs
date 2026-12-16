using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// A plugin asking the FLY screen to save its tabs (saveTabControlActions) before the DHH tab is added must not
    /// fix the order: at a first launch the DHH tab still comes first under the HUD, and a saved order is kept.
    /// The real FlightData method on an object not constructed, with its two tab strips and tab list set by reflection.
    /// </summary>
    [TestClass]
    public class DhhTabSaveTests
    {
        private static readonly string[] Keys =
            {"tabcontrolactions", "FlightData_HudTabs", "FlightData_MapTabs", "FlightData_RemovedTabs"};

        private string root;
        private string savedUserData;
        private readonly Dictionary<string, string> saved = new Dictionary<string, string>();

        [TestInitialize]
        public void Setup()
        {
            savedUserData = Settings.CustomUserDataDirectory;
            root = Path.Combine(Path.GetTempPath(), "DHHTabSave-" + Guid.NewGuid().ToString("N"));
            Settings.CustomUserDataDirectory = root;
            Directory.CreateDirectory(Settings.GetUserDataDirectory());
            foreach (var key in Keys)
            {
                string value;
                if (Settings.config.TryGetValue(key, out value))
                    saved[key] = value;
                Settings.config.Remove(key);
            }
        }

        [TestCleanup]
        public void Cleanup()
        {
            try
            {
                foreach (var key in Keys)
                {
                    string value;
                    if (saved.TryGetValue(key, out value))
                        Settings.config[key] = value;
                    else
                        Settings.config.Remove(key);
                }
            }
            finally
            {
                Settings.CustomUserDataDirectory = savedUserData;
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        }

        private static string[] Defaults(string field)
        {
            return (string[]) typeof(GCSViews.FlightData)
                .GetField(field, BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        }

        private static void Set(object target, string field, object value)
        {
            typeof(GCSViews.FlightData).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(target, value);
        }

        // a screen as it is before the DHH plugin adds its tab: tabs on the two strips, listed in TabListOriginal
        private static GCSViews.FlightData Screen(string[] hud, string[] map, out List<TabPage> pages)
        {
            var screen = (GCSViews.FlightData) FormatterServices.GetUninitializedObject(typeof(GCSViews.FlightData));
            var hudStrip = new Controls.ThemedTabStrip();
            var mapStrip = new Controls.ThemedTabStrip();
            pages = new List<TabPage>();
            foreach (var name in hud)
            {
                var page = new TabPage(name) {Name = name};
                pages.Add(page);
                hudStrip.AddTab(page);
            }
            foreach (var name in map)
            {
                var page = new TabPage(name) {Name = name};
                pages.Add(page);
                mapStrip.AddTab(page);
            }
            Set(screen, "_themedTabStrip", hudStrip);
            Set(screen, "_mapTabStrip", mapStrip);
            typeof(GCSViews.FlightData).GetField("TabListOriginal", BindingFlags.Public | BindingFlags.Instance)
                .SetValue(screen, new List<TabPage>(pages));
            typeof(GCSViews.FlightData).GetField("TabListDisplay", BindingFlags.Public | BindingFlags.Instance)
                .SetValue(screen, new Dictionary<string, bool>());
            return screen;
        }

        // what ArrangeTabs does once the DHH tab is in TabListOriginal: the tabs in the screen's order, and the saved keys
        private static (List<string> Hud, List<string> Map) ArrangeWith(IEnumerable<string> names)
        {
            return TabArrangement.Arrange(names.ToList(), Defaults("HudTabDefaults"), Defaults("MapTabDefaults"),
                Defaults("RemovedTabDefaults"), Settings.Instance["FlightData_HudTabs"],
                Settings.Instance["FlightData_MapTabs"], Settings.Instance["FlightData_RemovedTabs"]);
        }

        [TestMethod]
        public void SavingBeforeTheDhhTabIsAddedLeavesItFirstUnderTheHudAndSetsTheOldList()
        {
            List<TabPage> pages;
            var screen = Screen(new[] {"tabQuick", "tabActions"}, new[] {"tab3DMap"}, out pages);

            screen.saveTabControlActions();

            // the DHH plugin adds its tab afterwards
            var names = pages.Select(a => a.Name).Concat(new[] {"tabDHH"}).ToList();
            var sides = ArrangeWith(names);

            Assert.AreEqual("tabDHH", sides.Hud.FirstOrDefault(), "HUD tabs: " + string.Join(",", sides.Hud));
            Assert.IsFalse(string.IsNullOrEmpty(Settings.Instance["tabcontrolactions"]),
                "tabcontrolactions is empty after saveTabControlActions()");
        }

        [TestMethod]
        public void SavingKeepsTheOrderTheUserSaved()
        {
            // the saved order differs from the strips (no tabDHH on them, a tab removed): a save that rewrote the keys from the strips would change them
            List<TabPage> pages;
            var screen = Screen(new[] {"tabQuick", "tabActions"}, new[] {"tab3DMap"}, out pages);
            pages.Add(new TabPage("tabGauges") {Name = "tabGauges"});
            Settings.Instance["FlightData_HudTabs"] = "tabActions;tabQuick;";
            Settings.Instance["FlightData_MapTabs"] = "tabDHH;tab3DMap;";
            Settings.Instance["FlightData_RemovedTabs"] = "tabGauges;";

            screen.saveTabControlActions();

            Assert.AreEqual("tabActions;tabQuick;", Settings.Instance["FlightData_HudTabs"]);
            Assert.AreEqual("tabDHH;tab3DMap;", Settings.Instance["FlightData_MapTabs"]);
            Assert.AreEqual("tabGauges;", Settings.Instance["FlightData_RemovedTabs"]);
            var sides = ArrangeWith(pages.Select(a => a.Name).Concat(new[] {"tabDHH"}));
            CollectionAssert.AreEqual(new List<string> {"tabActions", "tabQuick"}, sides.Hud);
            Assert.AreEqual("tabDHH", sides.Map.FirstOrDefault(), "Map tabs: " + string.Join(",", sides.Map));
        }

        [TestMethod]
        public void TheUsersOwnSaveWritesAllThreeKeys()
        {
            List<TabPage> pages;
            var screen = Screen(new[] {"tabQuick", "tabActions"}, new[] {"tab3DMap"}, out pages);
            ((List<TabPage>) typeof(GCSViews.FlightData).GetField("TabListOriginal").GetValue(screen))
                .Add(new TabPage("tabGauges") {Name = "tabGauges"});

            // as the screen's own events call it (TabsRearranged, Remove, Reset): SaveTabs() with its default argument
            var save = typeof(GCSViews.FlightData).GetMethod("SaveTabs", BindingFlags.NonPublic | BindingFlags.Instance);
            save.Invoke(screen, save.GetParameters().Select(p => p.DefaultValue).ToArray());

            Assert.AreEqual("tabQuick;tabActions;", Settings.Instance["FlightData_HudTabs"]);
            Assert.AreEqual("tab3DMap;", Settings.Instance["FlightData_MapTabs"]);
            Assert.AreEqual("tabGauges;", Settings.Instance["FlightData_RemovedTabs"]);
        }
    }
}
