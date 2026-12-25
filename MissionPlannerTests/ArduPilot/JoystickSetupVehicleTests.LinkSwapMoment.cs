using System;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Comms;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    // T13, the moments in between: off by the end of the click is not enough, as the joystick's loop may send the
    // sticks while it is on
    public partial class JoystickSetupVehicleTests
    {
        // an open link that runs OnIsOpen once, at the next read of IsOpen
        private sealed class HookedLink : RealProxy
        {
            private readonly ICommsSerial link = new OpenLink();
            public Action OnIsOpen;

            public HookedLink() : base(typeof(ICommsSerial))
            {
            }

            public override IMessage Invoke(IMessage message)
            {
                var call = (IMethodCallMessage) message;
                if (call.MethodName == "get_IsOpen")
                {
                    var hook = OnIsOpen;
                    OnIsOpen = null;
                    hook?.Invoke();
                }

                var result = call.MethodBase.Invoke(link, call.Args);
                return new ReturnMessage(result, null, 0, call.LogicalCallContext, call);
            }
        }

        // the page's Enable; arrange is given what changes the app's link (or does nothing), to run where it chooses
        private static void TheUserEnablesWatched(bool theAppChangesLinks, Action<OpenedPage, Action> arrange,
            Action<OpenedPage, MAVLinkInterface, int> check)
        {
            using (var opened = new OpenedPage())
            {
                var two = CopterNumbered(22);
                var swap = typeof(MainV2).GetMethod("SwapTo", BindingFlags.Static | BindingFlags.NonPublic, null,
                    new[] {typeof(MAVLinkInterface)}, null);
                Assert.IsNotNull(swap, "MainV2.SwapTo(MAVLinkInterface) is not there");
                opened.Draw();
                arrange(opened, () =>
                {
                    if (theAppChangesLinks)
                        swap.Invoke(null, new object[] {two});
                });

                var onWithTheNewLink = 0;
                Action<JoystickBase> watch = stick =>
                {
                    if (stick == opened.Joystick && stick.enabled && MainV2.comPort == two)
                        onWithTheNewLink++;
                };
                JoystickBase.EnabledChanged += watch;
                try
                {
                    opened.Press();
                }
                finally
                {
                    JoystickBase.EnabledChanged -= watch;
                }

                check(opened, two, onWithTheNewLink);
            }
        }

        private static void AssertOnAndNothingSaid(OpenedPage opened)
        {
            Assert.AreEqual(1, opened.Joystick.Acquired, "setup: the click did not start the joystick");
            Assert.IsTrue(opened.Joystick.enabled, "setup: Enable did not turn the joystick on");
            Assert.AreEqual("", MainV2.comPort.MAV.cs.messageHigh, "a message with no change of link");
        }

        private static void AssertNeverOnForTheNewLink(OpenedPage opened, MAVLinkInterface two, int onWithTheNewLink)
        {
            Assert.AreSame(two, MainV2.comPort, "setup: the app's link did not change while Enable was under way");
            Assert.AreEqual(0, onWithTheNewLink,
                "the joystick was on with the new link chosen: a steering packet could reach the other vehicle");
            Assert.IsFalse(opened.Joystick.enabled,
                "the joystick enabled for the link that closed is on: the sticks steer the other vehicle");
            Assert.AreEqual("Joystick off: its link closed", two.MAV.cs.messageHigh,
                "the new vehicle's HUD does not say why the joystick is off");
        }

        [TestMethod]
        public void EnableUnderWayWhenTheAppChangesLinksIsAtNoMomentOnForTheNewLink()
        {
            // the app changes links while the device is opened
            Action<OpenedPage, Action> arrange = (opened, change) => opened.Joystick.Acquiring = change;

            // the control: with no change of link it is on, and nothing is said
            TheUserEnablesWatched(false, arrange, (opened, two, onWithTheNewLink) => AssertOnAndNothingSaid(opened));

            TheUserEnablesWatched(true, arrange, (opened, two, onWithTheNewLink) =>
            {
                Assert.AreEqual(1, opened.Joystick.Acquired, "setup: the click did not start the joystick");
                AssertNeverOnForTheNewLink(opened, two, onWithTheNewLink);
            });
        }

        [TestMethod]
        public void EnableUnderWayWhenTheAppChangesLinksBeforeTheStartIsAtNoMomentOnForTheNewLink()
        {
            MAVLinkInterface atAcquire = null;
            MAVLinkInterface atClick = null;
            var hookRan = false;
            // the app changes links as the page, clicked, looks at the link's vehicle: before it would call start
            Action<OpenedPage, Action> arrange = (opened, change) =>
            {
                atClick = MainV2.comPort;
                atAcquire = null;
                hookRan = false;
                var link = new HookedLink();
                atClick.BaseStream = (ICommsSerial) link.GetTransparentProxy();
                link.OnIsOpen = () =>
                {
                    hookRan = true;
                    change();
                };
                opened.Joystick.Acquiring = () => atAcquire = MainV2.comPort;
            };

            // the control: with no change of link it is on, and nothing is said
            TheUserEnablesWatched(false, arrange, (opened, two, onWithTheNewLink) =>
            {
                Assert.AreSame(atClick, atAcquire, "setup: another link at the start with no change of link");
                AssertOnAndNothingSaid(opened);
            });

            TheUserEnablesWatched(true, arrange, (opened, two, onWithTheNewLink) =>
            {
                // the page may stop without starting the joystick; AssertNeverOnForTheNewLink sees the link changed
                Assert.IsTrue(hookRan, "setup: the click did not reach where the app's link is changed");
                AssertNeverOnForTheNewLink(opened, two, onWithTheNewLink);
            });
        }
    }
}
