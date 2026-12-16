using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// DHHPlanner sends no usage statistics: Tracking is always opted out, whatever the code assigns.
    /// These tests never send anything: the event calls are made only once OptOut is seen to be true.
    /// </summary>
    [TestClass]
    public class TrackingOptOutTests
    {
        private bool savedOptOut;

        [TestInitialize]
        public void Setup()
        {
            savedOptOut = Tracking.OptOut;
        }

        [TestCleanup]
        public void Cleanup()
        {
            Tracking.OptOut = savedOptOut;
        }

        private static object StaticField(string name)
        {
            return typeof(Tracking).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
        }

        [TestMethod]
        public void OptOutStaysTrueWhenTheCodeAssignsFalse()
        {
            // MainV2 and ConfigPlanner assign false when the user ticks "send statistics"
            Tracking.OptOut = false;

            Assert.IsTrue(Tracking.OptOut, "Tracking.OptOut was false after the code assigned false");
        }

        [TestMethod]
        public void NoEventIsQueuedAndNoClientIsMade()
        {
            Tracking.OptOut = false;
            // Fail before any call that could queue an event, which would be sent to the network after 2 seconds
            if (!Tracking.OptOut)
                Assert.Fail("Tracking.OptOut is false after the code assigned false, so no event call was made");

            var queue = StaticField("queue") as IList;
            var clientBefore = StaticField("client");

            Tracking.AddEvent("category", "action", "label", "1");
            Tracking.AddEvent("vehicle_armed", new Dictionary<string, object> {{"a", 1}});
            Tracking.AddPage("some page", "some title");
            Tracking.AddException(new InvalidOperationException("tracking test"));
            Tracking.AddFW("firmware", "board");
            Tracking.AddTiming("category", "name", 12.0, "label");

            if (queue != null)
                Assert.AreEqual(0, queue.Count, "events were queued");
            Assert.AreEqual(clientBefore, StaticField("client"), "an HttpClient was created");
        }
    }
}
