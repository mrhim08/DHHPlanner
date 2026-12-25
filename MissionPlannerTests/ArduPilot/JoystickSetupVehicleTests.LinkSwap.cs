using System;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Controls;
using MissionPlanner.Joystick;
using MissionPlanner.Utilities;

namespace MissionPlanner.ArduPilot.Tests
{
    // What the user asks of the joystick when the app has changed links, or turned it off, by itself: the page's
    // Enable button and the toolbar menu's item. The page is made and marked open without being loaded, so that no
    // joystick of this computer is listed, opened or read; MainV2.joystick is a stand-in throughout.
    public partial class JoystickSetupVehicleTests
    {
        // JoystickBase's own start and turning off, on no device: its reading thread does nothing
        private sealed class StartingJoystick : JoystickBase
        {
            // run while start is under way, where a device is opened
            public Action Acquiring;
            public int Acquired;

            public StartingJoystick() : base(() => MainV2.comPort)
            {
            }

            public override bool AcquireJoystick(string name)
            {
                Acquired++;
                Acquiring?.Invoke();
                return true;
            }

            protected override void mainloop() { }
            public override int getNumberPOV() => 0;
            public override void UnAcquireJoyStick() { }
            public override int getNumButtons() => 0;
            public override bool IsJoystickValid() => false;
            public override IMyJoystickState GetCurrentState() => null;
        }

        private static FieldInfo PageField(string name, BindingFlags kind = BindingFlags.Instance)
        {
            var field = typeof(JoystickSetup).GetField(name, BindingFlags.NonPublic | kind);
            Assert.IsNotNull(field, "JoystickSetup." + name + " is not there");
            return field;
        }

        // a copter of its own id on an open link, as the app's link
        private static MAVLinkInterface CopterNumbered(uint sysid)
        {
            var port = new MAVLinkInterface {BaseStream = new OpenLink()};
            port.sysidcurrent = sysid;
            port.compidcurrent = 1;
            port.MAV.aptype = MAVLink.MAV_TYPE.QUADROTOR;
            port.MAV.cs.firmware = Firmwares.ArduCopter2;
            return port;
        }

        // the page open with a stand-in joystick; the page open before is put back
        private sealed class OpenedPage : IDisposable
        {
            public readonly JoystickSetup Page;
            public readonly StartingJoystick Joystick;
            public readonly MyButton Button;
            private readonly object saved = PageField("openPage", BindingFlags.Static).GetValue(null);

            public OpenedPage()
            {
                MainV2.comPort = CopterNumbered(11);
                Joystick = new StartingJoystick();
                MainV2.joystick = Joystick;
                Page = new JoystickSetup();
                // open already, so that nothing makes it open (and list and read the computer's joysticks)
                PageField("opened").SetValue(Page, true);
                PageField("startup").SetValue(Page, false);
                PageField("openPage", BindingFlags.Static).SetValue(null, Page);
                Button = (MyButton) PageField("BUT_enable").GetValue(Page);
                AssertNoRealJoystickCanBeReached();
            }

            // without this the click would look for this computer's joysticks and start one
            public void AssertNoRealJoystickCanBeReached()
            {
                Assert.AreSame(Page, PageField("openPage", BindingFlags.Static).GetValue(null),
                    "safety: the test page is not the open one");
                Assert.IsFalse(Page.IsDisposed, "safety: the test page is disposed");
                Assert.IsFalse((bool) PageField("startup").GetValue(Page), "safety: the test page is still starting");
                Assert.IsNull(PageField("reader").GetValue(Page), "safety: the page has a joystick open to read");
                Assert.AreSame(Joystick, MainV2.joystick, "safety: the app's joystick is not the stand-in");
            }

            /// <summary>As the page's timer draws it.</summary>
            public void Draw() => Call(Page, "ShowState");

            /// <summary>The user presses the page's button.</summary>
            public void Press()
            {
                AssertNoRealJoystickCanBeReached();
                Call(Page, "BUT_enable_Click", Button, EventArgs.Empty);
            }

            public void Enable()
            {
                Assert.IsTrue(Joystick.start(null), "setup: the stand-in joystick did not start");
                Draw();
            }

            public void Dispose()
            {
                Joystick.enabled = false;
                PageField("openPage", BindingFlags.Static).SetValue(null, saved);
                Page.Dispose();
            }
        }

        // T13

        private static void TheUserEnablesWhile(bool theAppChangesLinks, Action<OpenedPage, MAVLinkInterface> check)
        {
            using (var opened = new OpenedPage())
            {
                var two = CopterNumbered(22);
                var swap = typeof(MainV2).GetMethod("SwapTo", BindingFlags.Static | BindingFlags.NonPublic, null,
                    new[] {typeof(MAVLinkInterface)}, null);
                Assert.IsNotNull(swap, "MainV2.SwapTo(MAVLinkInterface) is not there");
                if (theAppChangesLinks)
                    opened.Joystick.Acquiring = () => swap.Invoke(null, new object[] {two});
                opened.Draw();

                opened.Press();

                Assert.AreEqual(1, opened.Joystick.Acquired, "setup: the click did not start the joystick");
                check(opened, two);
            }
        }

        [TestMethod]
        public void EnableUnderWayWhenTheAppChangesLinksLeavesTheJoystickOff()
        {
            // the control: with no change of link it is on
            TheUserEnablesWhile(false, (opened, two) =>
                Assert.IsTrue(opened.Joystick.enabled, "setup: Enable did not turn the joystick on"));

            TheUserEnablesWhile(true, (opened, two) =>
            {
                Assert.AreSame(two, MainV2.comPort, "setup: the app's link did not change while Enable was under way");
                Assert.IsFalse(opened.Joystick.enabled,
                    "the joystick enabled for the link that closed is on: the sticks steer the other vehicle");
            });
        }

        // T14

        // the menu is filled with the joystick in this state, then its first item is clicked
        private static void TheToolbarItemClicked(bool on, bool turnedOffBeforeTheClick, string says, Action<OpenedPage> check)
        {
            using (var opened = new OpenedPage())
            using (var button = new ToolStripJoystickButton())
            using (var menu = new ContextMenuStrip())
            {
                if (on)
                    opened.Enable();
                var fill = typeof(ToolStripJoystickButton).GetMethod("FillMenu",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.IsNotNull(fill, "ToolStripJoystickButton.FillMenu is not there");
                fill.Invoke(button, new object[] {menu});
                Assert.AreEqual(says, menu.Items[0].Text, "setup: the menu's item");

                if (turnedOffBeforeTheClick)
                    opened.Joystick.TurnOff(MainV2.comPort);
                opened.AssertNoRealJoystickCanBeReached();
                menu.Items[0].PerformClick();

                check(opened);
            }
        }

        [TestMethod]
        public void TheToolbarsDisableClickedAfterTheJoystickWasTurnedOffLeavesItOff()
        {
            // the controls: with nothing changed each item does what it says
            TheToolbarItemClicked(true, false, "Disable", opened =>
                Assert.IsFalse(opened.Joystick.enabled, "setup: the item Disable did not disable"));
            TheToolbarItemClicked(false, false, "Enable", opened =>
                Assert.IsTrue(opened.Joystick.enabled, "setup: the item Enable did not enable"));

            TheToolbarItemClicked(true, true, "Disable", opened =>
                Assert.IsFalse(opened.Joystick.enabled,
                    "the menu's item said Disable and turned the joystick on, after the app had turned it off"));
        }

        // T15

        [TestMethod]
        public void ThePagesDisableClickedAfterTheJoystickWasTurnedOffLeavesItOff()
        {
            string enable;
            // the control: with nothing changed Disable disables and Enable enables
            using (var opened = new OpenedPage())
            {
                enable = opened.Button.Text;
                opened.Enable();
                Assert.AreEqual("Disable", opened.Button.Text, "setup: the button of an enabled joystick");
                opened.Press();
                Assert.IsFalse(opened.Joystick.enabled, "setup: Disable did not disable");
                Assert.AreEqual(enable, opened.Button.Text, "setup: the button after Disable");
                opened.Press();
                Assert.IsTrue(opened.Joystick.enabled, "setup: Enable did not enable");
                Assert.AreEqual("Disable", opened.Button.Text, "setup: the button after Enable");
            }

            using (var opened = new OpenedPage())
            {
                opened.Enable();
                Assert.AreEqual("Disable", opened.Button.Text, "setup: the button of an enabled joystick");
                // turned off, and the page has not drawn again
                opened.Joystick.TurnOff(MainV2.comPort);

                opened.Press();

                Assert.IsFalse(opened.Joystick.enabled,
                    "the button said Disable and turned the joystick on, after the app had turned it off");
                Assert.AreEqual(enable, opened.Button.Text, "the button does not say Enable for a joystick that is off");
            }
        }
    }
}
