using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    // The order in SwapTo's finally when it throws: the joystick is turned off first, LinkChanging lowered after
    public partial class JoystickReleaseTests
    {
        [TestMethod]
        public void SwapThrows_LinkChangingRemainsSetAtFinalTurnOff()
        {
            // Swap puts these back when it is disposed, but not when its constructor fails
            var savedPort = MainV2.comPort;
            var savedJoystick = MainV2.joystick;
            try
            {
                using (var swap = new Swap(on: false, window: false))
                {
                    swap.Hook.Run = () => swap.Joystick.enabled = true;
                    // LinkChanging at each time the joystick went off; only recorded, a handler's throw is swallowed
                    var atTheOff = new List<bool>();
                    Action<JoystickBase> off = who =>
                    {
                        if (who == swap.Joystick && !who.enabled)
                            atTheOff.Add(Volatile.Read(ref JoystickBase.LinkChanging));
                    };
                    Exception thrown = null;

                    JoystickBase.EnabledChanged += off;
                    try
                    {
                        SwapTo(swap.Links.PortB);
                    }
                    catch (Exception e)
                    {
                        thrown = e;
                    }
                    finally
                    {
                        JoystickBase.EnabledChanged -= off;
                    }

                    Assert.IsNull(swap.Hook.Failure, "the hook threw: " + swap.Hook.Failure);
                    Assert.AreEqual(1, swap.Hook.Times, "setup: the point between the change of link and the throw");
                    Assert.IsNotNull(thrown, "setup: SwapTo did not throw");
                    CollectionAssert.AreEqual(new[] {true}, atTheOff,
                        "LinkChanging at the final turn off: [" + string.Join(", ", atTheOff) + "]");
                    Assert.IsFalse(LinkChanging(), "LinkChanging is still set after SwapTo threw");
                    Assert.IsFalse(swap.Joystick.enabled, "the joystick is on");

                    var b = swap.Links.PortB;
                    swap.Joystick.SendSteering(b, b.BaseStream, Steering(b));

                    Assert.AreEqual(0, swap.Links.LinkA.Writes.Count, "steering packets on the old link");
                    Assert.AreEqual(0, swap.Links.LinkB.Writes.Count, "steering packets on the new link");
                }
            }
            finally
            {
                MainV2.joystick = savedJoystick;
                MainV2.comPort = savedPort;
            }
        }
    }
}
