using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;
using MissionPlanner.Utilities.Tests;

namespace MissionPlanner.ArduPilot.Tests
{
    // The whole class runs on a stand-in list of joysticks, an empty one, as on a computer with none plugged in: the
    // page then has no name to open a device by. JoystickBase.DeviceLister stands in for the listing of getDevices()
    public partial class JoystickSetupVehicleTests
    {
        private static int standInListings;
        private static Func<IList<string>> savedLister;

        private static readonly Func<IList<string>> NoJoysticks = () =>
        {
            Interlocked.Increment(ref standInListings);
            return new List<string>();
        };

        private static FieldInfo ListerField()
        {
            return typeof(JoystickBase).GetField("DeviceLister",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        }

        [ClassInitialize]
        public static void ListNoJoystick(TestContext context)
        {
            var field = ListerField();
            if (field == null || field.FieldType != typeof(Func<IList<string>>))
                return; // the tests below say so
            savedLister = (Func<IList<string>>) field.GetValue(null);
            field.SetValue(null, NoJoysticks);
        }

        [ClassCleanup(ClassCleanupBehavior.EndOfClass)]
        public static void ListTheComputersJoysticksAgain()
        {
            var field = ListerField();
            if (field != null && field.FieldType == typeof(Func<IList<string>>))
                field.SetValue(null, savedLister);
        }

        // checked before getDevices() is called, so that a failing test lists nothing of this computer's
        private static FieldInfo TheListerGetDevicesUses()
        {
            var field = ListerField();
            Assert.IsNotNull(field, "static JoystickBase.DeviceLister is not there: these tests list, and may open, the " +
                                    "joystick plugged into this computer");
            Assert.AreEqual(typeof(Func<IList<string>>), field.FieldType, "JoystickBase.DeviceLister's type");
            var ops = IlOps.Of(typeof(JoystickBase).GetMethod("getDevices"));
            Assert.IsTrue(ops.Any(a => IlOps.Names(a, "MissionPlanner.Joystick.JoystickBase", "DeviceLister")),
                "JoystickBase.getDevices() does not look at DeviceLister");
            return field;
        }

        [TestMethod]
        public void GetDevicesGivesTheStandInsListAndNotTheComputers()
        {
            var field = TheListerGetDevicesUses();
            Assert.AreSame(NoJoysticks, field.GetValue(null), "the class does not run on its stand-in list");
            var list = new List<string> {"a joystick no computer has"};
            field.SetValue(null, (Func<IList<string>>) (() => list));
            try
            {
                CollectionAssert.AreEqual(list, JoystickBase.getDevices().ToList());
            }
            finally
            {
                field.SetValue(null, NoJoysticks);
            }
        }

        [TestMethod]
        public void OpeningThePageListsTheStandInsJoysticksAndOpensNone()
        {
            var field = TheListerGetDevicesUses();
            Assert.AreSame(NoJoysticks, field.GetValue(null), "the class does not run on its stand-in list");
            MainV2.comPort = Plane_();
            MainV2.joystick = new TestJoystick();
            var before = standInListings;

            OpenPage();

            Assert.IsTrue(standInListings > before, "the page did not list through JoystickBase.DeviceLister");
            Assert.AreEqual(0, ((ComboBox) PageField("CMB_joysticks").GetValue(page)).Items.Count,
                "the page lists a joystick the stand-in does not have");
            Assert.IsNull(PageField("reader").GetValue(page), "the page opened a joystick to read");
        }
    }
}
