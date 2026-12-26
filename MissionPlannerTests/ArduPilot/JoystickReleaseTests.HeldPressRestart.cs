using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.ArduPilot.Tests
{
    // A button's action held for the window's thread keeps the reading loop alive: start is refused meanwhile, and the
    // action, run afterwards, does not reach a link the app has changed to
    public partial class JoystickReleaseTests
    {
        private static void APressHeldWhileStartIsRefused(bool linkChanges, Action<TwoLinks> check)
        {
            using (var two = new TwoLinks())
            {
                two.Attach();
                var window = new HeldSend();
                var joystick = HeldReadingJoystick.Started(window);
                try
                {
                    MainV2.joystick = joystick;
                    joystick.Go.Set();
                    Assert.IsTrue(window.Pending.Wait(5000),
                        "setup: the button's action was never sent to the window's thread");

                    if (linkChanges)
                        LinkOneClosesAndTheAppGoesToLinkTwo(two, joystick);
                    else
                        joystick.TurnOff(two.PortOne);

                    // start gives the held loop its one second, then refuses
                    Assert.IsFalse(joystick.start(null), "start returned true with the reading loop still held");
                    Assert.AreEqual(1, joystick.Loops, "a second reading loop was started");
                    Assert.IsFalse(joystick.enabled, "the joystick is on after start refused");
                    Assert.AreEqual(0, two.LinkOne.Writes.Count + two.LinkTwo.Writes.Count,
                        "setup: something was written before the window's thread ran the action");

                    window.Run();
                    window.AssertHeld();
                    Assert.IsTrue(joystick.Ended.Wait(10000), "setup: the reading thread did not end");

                    check(two);
                }
                finally
                {
                    window.Abandon();
                    joystick.End();
                }
            }
        }

        [TestMethod]
        public void AButtonPressHeldWhileStartIsRefusedSendsNothingOnTheNewLink()
        {
            // the control: with the app's link unchanged the held action writes on it
            APressHeldWhileStartIsRefused(false, two =>
            {
                Assert.AreEqual(1, MountCommands(two.LinkOne),
                    "setup: the held action sent no command, so its absence would prove nothing");
                Assert.AreEqual(0, two.LinkTwo.Writes.Count, "setup: the other link got packets");
            });

            APressHeldWhileStartIsRefused(true, two =>
            {
                int commands = MountCommands(two.LinkTwo);
                Assert.AreEqual(0, commands,
                    "the other vehicle got " + commands + " command(s) from a button pressed before the link changed");
                Assert.AreEqual(0, two.LinkTwo.Writes.Count, "the other link got packets");
            });
        }
    }
}
