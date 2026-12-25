using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// With a stand-in list (JoystickBase.DeviceLister), getDevices() never lists this computer's joysticks (S5):
    /// read from its IL, nothing is run. The samples below show that the check catches the wrong forms.
    /// </summary>
    [TestClass]
    public class JoystickDeviceListIlTests
    {
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly Func<MethodBase, bool> RealLister = method =>
            method.DeclaringType?.FullName == "MissionPlanner.Joystick.JoystickWindows" ||
            method.DeclaringType?.FullName == "MissionPlanner.Joystick.JoystickLinux";

        private static MethodInfo GetDevices => typeof(JoystickBase).GetMethod("getDevices", Static);

        private static FieldInfo Lister
        {
            get
            {
                var field = typeof(JoystickBase).GetField("DeviceLister", Static);
                Assert.IsNotNull(field, "static JoystickBase.DeviceLister is not there");
                return field;
            }
        }

        [TestMethod]
        public void GetDevicesWithAStandInListOnlyCallsItAndReturns()
        {
            var wrong = JoystickDeviceListIlCheck.WithTheStandIn(GetDevices, Lister, RealLister);

            Assert.AreEqual("", string.Join("; ", wrong), "getDevices() with DeviceLister set");
        }

        [TestMethod]
        public void TheCheckSeesBothRealListersOfGetDevices()
        {
            // without this the check above would pass with a predicate that matches nothing
            var real = JoystickDeviceListIlCheck.RealListersWithout(GetDevices, Lister, RealLister);
            real.Sort();

            CollectionAssert.AreEqual(new[] {"JoystickLinux.getDevices", "JoystickWindows.getDevices"}, real);
        }

        // the samples

        private static Func<IList<string>> SampleLister;
        private static bool sampleOtherSystem;

        private static IList<string> SampleRealList()
        {
            throw new InvalidOperationException("a sample: never run");
        }

        private static IList<string> SampleRight()
        {
            if (SampleLister != null)
                return SampleLister();
            if (sampleOtherSystem)
                return SampleRealList();
            return SampleRealList();
        }

        private static IList<string> SampleRightTheOtherWayRound()
        {
            if (SampleLister == null)
                return SampleRealList();
            return SampleLister();
        }

        private static IList<string> SampleCallsBoth()
        {
            if (SampleLister != null)
            {
                var list = SampleLister();
                SampleRealList();
                return list;
            }

            return SampleRealList();
        }

        private static IList<string> SampleListsForRealBeforeItLooks()
        {
            var real = SampleRealList();
            if (SampleLister != null)
                return SampleLister();
            return real;
        }

        private static IList<string> SampleNeverLooks()
        {
            return SampleRealList();
        }

        private static string Check(string sample)
        {
            var wrong = JoystickDeviceListIlCheck.WithTheStandIn(
                typeof(JoystickDeviceListIlTests).GetMethod(sample, Static),
                typeof(JoystickDeviceListIlTests).GetField("SampleLister", Static),
                method => method.Name == "SampleRealList");
            var found = string.Join("; ", wrong);
            Console.WriteLine(sample + ": " + (found == "" ? "nothing wrong" : found));
            return found;
        }

        [TestMethod]
        public void TheCheckPassesTheRightForm()
        {
            Assert.AreEqual("", Check("SampleRight"));
        }

        [TestMethod]
        public void TheCheckPassesTheRightFormWrittenTheOtherWayRound()
        {
            Assert.AreEqual("", Check("SampleRightTheOtherWayRound"));
        }

        [TestMethod]
        public void TheCheckCatchesAFormThatCallsBoth()
        {
            StringAssert.Contains(Check("SampleCallsBoth"), "calls the real lister");
        }

        [TestMethod]
        public void TheCheckCatchesAFormThatListsForRealBeforeItLooks()
        {
            StringAssert.Contains(Check("SampleListsForRealBeforeItLooks"), "calls the real lister");
        }

        [TestMethod]
        public void TheCheckCatchesAFormThatNeverLooks()
        {
            var found = Check("SampleNeverLooks");

            StringAssert.Contains(found, "calls the real lister");
            StringAssert.Contains(found, "returns without calling SampleLister");
        }
    }
}
