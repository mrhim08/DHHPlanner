using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// The IL check must know where the delegate it invokes came from (the stand-in field, not another of its type) and
    /// that the method returns what that call returned. The samples are only read, never run.
    /// </summary>
    [TestClass]
    public class JoystickDeviceListIlProvenanceTests
    {
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static Func<IList<string>> SampleLister;
        private static Func<IList<string>> OtherSampleLister;

        private static IList<string> SampleRealList()
        {
            throw new InvalidOperationException("a sample: never run");
        }

        private static IList<string> SampleInvokesAnotherField()
        {
            if (SampleLister != null)
                return OtherSampleLister();
            return SampleRealList();
        }

        private static IList<string> SampleDropsTheAnswer()
        {
            if (SampleLister != null)
            {
                SampleLister();
                return null;
            }

            return SampleRealList();
        }

        private static IList<string> SampleRightThroughLocals()
        {
            IList<string> result;
            var lister = SampleLister;
            if (lister != null)
                result = lister();
            else
                result = SampleRealList();
            return result;
        }

        private static string Check(string sample)
        {
            var method = typeof(JoystickDeviceListIlProvenanceTests).GetMethod(sample, Static);
            var field = typeof(JoystickDeviceListIlProvenanceTests).GetField("SampleLister", Static);
            Assert.IsNotNull(method, "setup: no sample " + sample);
            Assert.IsNotNull(field, "setup: no SampleLister");

            var found = string.Join("; ", JoystickDeviceListIlCheck.WithTheStandIn(method, field,
                called => called.Name == "SampleRealList"));
            Console.WriteLine(sample + ": " + (found == "" ? "nothing wrong" : found));
            return found;
        }

        [TestMethod]
        public void SameDelegateTypeButWrongFieldIsRejected()
        {
            Assert.AreNotEqual("", Check("SampleInvokesAnotherField"),
                "accepted a method that invokes another delegate field of the same type");
        }

        [TestMethod]
        public void CallsStandInButReturnsAnotherValueIsRejected()
        {
            Assert.AreNotEqual("", Check("SampleDropsTheAnswer"),
                "accepted a method that calls the stand-in and returns another value");
        }

        [TestMethod]
        public void TheDelegateAndTheResultInLocalsAreAccepted()
        {
            Assert.AreEqual("", Check("SampleRightThroughLocals"));
        }
    }
}
