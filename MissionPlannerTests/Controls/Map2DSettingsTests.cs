using System;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Utilities;

namespace MissionPlanner.Controls.Tests
{
    /// <summary>
    /// Clicking a waypoint on the 2D map to go there is off until the user turns it on.
    /// </summary>
    [TestClass]
    public class Map2DSettingsTests
    {
        private const string Key = "Map2D_ClickWaypointGoThere";
        private const string BoxText = "Click on a waypoint to go there";

        private string savedUserData;
        private bool hadValue;
        private string savedValue;

        [TestInitialize]
        public void Setup()
        {
            // never the user's own folder, should the settings load for the first time here
            savedUserData = Settings.CustomUserDataDirectory;
            Settings.CustomUserDataDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "DHHMap2D-" + Guid.NewGuid().ToString("N"));

            hadValue = Settings.config.TryGetValue(Key, out savedValue);
            Settings.Instance.Remove(Key);
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (hadValue)
                Settings.config[Key] = savedValue;
            else
                Settings.config.Remove(Key);
            Settings.CustomUserDataDirectory = savedUserData;
        }

        [TestMethod]
        public void ClickingAWaypointIsOffWhenNothingIsSaved()
        {
            Assert.IsFalse(Map2DSettings.ClickWaypointGoThere, "it is on with nothing saved");
        }

        [TestMethod]
        public void ClickingAWaypointStaysOnForAUserWhoSavedOn()
        {
            Settings.Instance[Key] = "True";

            Assert.IsTrue(Map2DSettings.ClickWaypointGoThere);
        }

        [TestMethod]
        public void ClickingAWaypointStaysOffForAUserWhoSavedOff()
        {
            Settings.Instance[Key] = "False";

            Assert.IsFalse(Map2DSettings.ClickWaypointGoThere);
        }

        [TestMethod]
        public void TheSettingsWindowShowsItUnticked()
        {
            var box = BuildInteractionBox(out _, out _);

            Assert.IsFalse(box.Checked, "the box is ticked with nothing saved");
        }

        [TestMethod]
        public void ResetInTheSettingsWindowUnticksIt()
        {
            Settings.Instance[Key] = "True";
            var box = BuildInteractionBox(out var pending, out var pendingType);
            Assert.IsTrue(box.Checked, "setup: the box should show the saved on");

            pendingType.GetMethod("ResetAll").Invoke(pending, null);

            Assert.IsFalse(box.Checked, "Reset left the box ticked");
        }

        // The window's "On the Map" group built as Show builds it, without showing the window
        private static CheckBox BuildInteractionBox(out object pending, out Type pendingType)
        {
            const BindingFlags all = BindingFlags.NonPublic | BindingFlags.Static;
            var dialog = typeof(Map2DSettingsDialog);
            pendingType = dialog.GetNestedType("Pending", BindingFlags.NonPublic);
            pending = Activator.CreateInstance(pendingType, true);

            var column = dialog.GetMethod("NewColumn", all).Invoke(null, null);
            var table = dialog.GetMethod("AddGroup", all).Invoke(null, new[] {column, "On the Map"});
            dialog.GetMethod("AddInteraction", all).Invoke(null, new[] {table, pending});

            var box = Find((Control) column);
            Assert.IsNotNull(box, "no box named '" + BoxText + "'");
            return box;
        }

        private static CheckBox Find(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (child is CheckBox box && box.Text == BoxText)
                    return box;
                var inner = Find(child);
                if (inner != null)
                    return inner;
            }

            return null;
        }
    }
}
