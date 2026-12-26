using System;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    // The link gone while start turns the joystick on (S8): no reading thread, seen in the field, with no wait
    public partial class JoystickReleaseTests
    {
        [TestMethod]
        public void LinkGone_StartLeavesNoLoopThread()
        {
            var field = typeof(JoystickBase).GetField("loopThread", Instance);
            Assert.IsNotNull(field, "setup: JoystickBase.loopThread is not there");

            using (var gone = new GoneLink())
            {
                gone.Start();

                var thread = (Thread) field.GetValue(gone.Joystick);
                if (thread != null)
                {
                    gone.Joystick.enabled = false;
                    thread.Join(TimeSpan.FromSeconds(5));
                }

                Assert.IsNull(thread, "start opened a reading thread with the link gone");
            }
        }
    }
}
