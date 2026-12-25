using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;
using MissionPlanner.Utilities.Tests;

namespace MissionPlanner.ArduPilot.Tests
{
    // What the stand-in list of the class rests on
    public partial class JoystickSetupVehicleTests
    {
        // read from the IL and not called: without the look, a call would search this computer's devices
        [TestMethod]
        public void OpeningAJoystickByNameLooksAtTheStandInListBeforeTheComputersDevices()
        {
            var open = IlOps.Of(typeof(JoystickBase).GetMethod("getJoyStickByName"));
            var look = IlOps.First(open, a => IlOps.Names(a, "MissionPlanner.Joystick.JoystickBase", "DeviceLister"));
            var platform = IlOps.First(open, a => a.Member?.Name == "getJoyStickByName");

            Assert.IsTrue(platform >= 0, "setup: getJoyStickByName() calls no platform getJoyStickByName");
            Assert.IsTrue(look >= 0 && look < platform, "JoystickBase.getJoyStickByName() does not look at " +
                "DeviceLister before it goes to this computer's devices: with a stand-in list it may open one");
        }

        [TestMethod]
        public void TheStandInListIsPutBackAtTheEndOfTheClass()
        {
            var cleanup = typeof(JoystickSetupVehicleTests).GetMethod("ListTheComputersJoysticksAgain",
                BindingFlags.Static | BindingFlags.Public);
            Assert.IsNotNull(cleanup, "setup: the class cleanup that puts the list back is not there");
            var attribute = cleanup.GetCustomAttribute<ClassCleanupAttribute>();
            Assert.IsNotNull(attribute, "setup: it is not the class cleanup");

            Assert.AreEqual(ClassCleanupBehavior.EndOfClass, attribute.CleanupBehavior,
                "MSTest 2.2 runs a class cleanup at the end of the assembly: later classes keep the stand-in list");
        }
    }
}
