using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// The delegate the IL check accepts must be the one the stand-in field held: a method that writes the field and then
    /// invokes it calls something else. The sample is only read, never run.
    /// </summary>
    [TestClass]
    public class JoystickDeviceListIlFieldWriteTests
    {
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static Func<IList<string>> SampleLister;
        private static Func<IList<string>> OtherSampleLister;

        private static IList<string> SampleRealList()
        {
            throw new InvalidOperationException("a sample: never run");
        }

        private static IList<string> SampleWritesTheFieldFirst()
        {
            if (SampleLister != null)
            {
                SampleLister = OtherSampleLister;
                return SampleLister();
            }

            return SampleRealList();
        }

        private static string Check(string sample)
        {
            var method = typeof(JoystickDeviceListIlFieldWriteTests).GetMethod(sample, Static);
            var field = typeof(JoystickDeviceListIlFieldWriteTests).GetField("SampleLister", Static);
            Assert.IsNotNull(method, "setup: no sample " + sample);
            Assert.IsNotNull(field, "setup: no SampleLister");

            var found = string.Join("; ", JoystickDeviceListIlCheck.WithTheStandIn(method, field,
                called => called.Name == "SampleRealList"));
            Console.WriteLine(sample + ": " + (found == "" ? "nothing wrong" : found));
            return found;
        }

        [TestMethod]
        public void WritesTheStandInFieldBeforeInvokingIsRejected()
        {
            Assert.AreNotEqual("", Check("SampleWritesTheFieldFirst"),
                "accepted a method that writes the stand-in field before invoking it");
        }
    }
}
