using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    // MainV2.SwapTo throwing after the app's link is the new one (S9): a joystick turned on between the first turn off
    // and the throw is off before JoystickBase.LinkChanging is cleared.
    public partial class JoystickReleaseTests
    {
        // SwapTo finds the joystick off; it is turned on once comPort is the new link (the "Mav Changed" log line);
        // comPort's handler then throws, there being no views
        private static void TurnedOnBeforeSwapToThrows(Action<Swap> check)
        {
            // Swap puts these back when it is disposed, but not when its constructor fails
            var savedPort = MainV2.comPort;
            var savedJoystick = MainV2.joystick;
            try
            {
                using (var swap = new Swap(on: false, window: false))
                {
                    LinkChangingMember();
                    MAVLinkInterface linkThen = null;
                    swap.Hook.Run = () =>
                    {
                        linkThen = MainV2.comPort;
                        swap.Joystick.enabled = true;
                    };
                    Exception thrown = null;

                    try
                    {
                        SwapTo(swap.Links.PortB);
                    }
                    catch (Exception e)
                    {
                        thrown = e;
                    }

                    Assert.IsNull(swap.Hook.Failure, "the hook threw: " + swap.Hook.Failure);
                    Assert.AreEqual(1, swap.Hook.Times, "setup: the point between the change of link and the throw");
                    Assert.AreSame(swap.Links.PortB, linkThen, "setup: comPort at that point");
                    Assert.IsNotNull(thrown, "setup: SwapTo did not throw");
                    Assert.IsFalse(LinkChanging(), "LinkChanging is still set after SwapTo threw");

                    check(swap);
                }
            }
            finally
            {
                MainV2.joystick = savedJoystick;
                MainV2.comPort = savedPort;
            }
        }

        [TestMethod]
        public void SwapThrows_AJoystickTurnedOnBeforeTheThrowIsOffAfterIt()
        {
            TurnedOnBeforeSwapToThrows(swap =>
                Assert.IsFalse(swap.Joystick.enabled,
                    "the joystick turned on while SwapTo was changing links is still on after SwapTo threw"));
        }

        [TestMethod]
        public void SwapThrows_NoSteeringReachesTheNewLinkAfterTheThrow()
        {
            TurnedOnBeforeSwapToThrows(swap =>
            {
                var b = swap.Links.PortB;

                swap.Joystick.SendSteering(b, b.BaseStream, Steering(b));

                Assert.AreEqual(0, swap.Links.LinkB.Writes.Count,
                    "steering packets written to the new link after SwapTo threw");
            });
        }
    }
}
