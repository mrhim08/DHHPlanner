using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    // The app changes links by itself when the chosen one is closed and another is open (MainV2.SerialReader). The
    // joystick is turned off before that change, through MainV2.SwapTo(link): the sticks and the buttons follow
    // MainV2.comPort, and would act on the other link's vehicle.
    public partial class JoystickReleaseTests
    {
        private const string LinkClosedMessage = "Joystick off: its link closed";

        private static MethodInfo SwapToMethod()
        {
            var method = typeof(MainV2).GetMethod("SwapTo", BindingFlags.Static | BindingFlags.Public |
                                                            BindingFlags.NonPublic, null,
                new[] {typeof(MAVLinkInterface)}, null);
            Assert.IsNotNull(method, Main + ".SwapTo(MAVLinkInterface) (static) is not there: when the app changes " +
                                     "links by itself the joystick stays on and steers the other vehicle");
            return method;
        }

        private static void SwapTo(MAVLinkInterface link) => Invoke(SwapToMethod(), null, link);

        // as the app makes it: its link is whatever MainV2.comPort is at the time. Built with no link, so that it
        // reads no configuration of the user's
        private static ReadingJoystick JoystickOfTheApp(bool on)
        {
            bool built = false;
            var joystick = new ReadingJoystick(() => built ? MainV2.comPort : null);
            built = true;
            foreach (var channel in new[] {1, 3, 9, 12})
                joystick.setChannel(channel, joystickaxis.ARx, false, 0);
            if (on)
                Assert.IsTrue(joystick.start(null), "the stand-in joystick did not start");
            return joystick;
        }

        // two vehicles on two links; the app's link is link one, closed, with link two open; the joystick is the app's
        private sealed class ClosedLink : IDisposable
        {
            public readonly TwoLinks Two = new TwoLinks();
            public readonly ReadingJoystick Joystick;

            public ClosedLink(bool on = true, bool present = true)
            {
                Two.Attach();
                Joystick = JoystickOfTheApp(on);
                MainV2.joystick = present ? Joystick : null;
                SetOverrides(Two.PortOne, 1500);
                SetOverrides(Two.PortTwo, 1600);
                Two.LinkOne.Up = false;
            }

            public void AssertNoMessage()
            {
                Assert.AreEqual("", Two.PortTwo.MAV.cs.messageHigh,
                    "the other vehicle shows a message although the joystick was not turned off");
                Assert.AreEqual("", Two.PortOne.MAV.cs.messageHigh, "the closed link's vehicle shows a message");
            }

            public void Dispose()
            {
                try
                {
                    Joystick.enabled = false;
                    Joystick.Stop();
                }
                finally
                {
                    // puts MainV2.comPort and MainV2.joystick back
                    Two.Dispose();
                }
            }
        }

        // T1

        [TestMethod]
        public void SwapTo_TurnsTheJoystickOffWhileTheClosedLinkIsStillTheApps()
        {
            SwapToMethod();
            using (var closed = new ClosedLink())
            using (var changes = new Changes(closed.Joystick))
            {
                MAVLinkInterface atTheEvent = null;
                bool onAtTheEvent = true;
                Action<JoystickBase> seen = who =>
                {
                    if (who != closed.Joystick)
                        return;
                    atTheEvent = MainV2.comPort;
                    onAtTheEvent = who.enabled;
                };
                JoystickBase.EnabledChanged += seen;
                try
                {
                    SwapTo(closed.Two.PortTwo);
                }
                finally
                {
                    JoystickBase.EnabledChanged -= seen;
                }

                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times");
                Assert.IsFalse(onAtTheEvent, "the joystick was still enabled when it said it had changed");
                Assert.AreSame(closed.Two.PortOne, atTheEvent,
                    "the app's link had already changed when the joystick was turned off: for that long the sticks " +
                    "steered the other vehicle");
                Assert.AreSame(closed.Two.PortTwo, MainV2.comPort, "the app's link did not change");
                Assert.IsFalse(closed.Joystick.enabled,
                    "the joystick is still enabled: the sticks steer the other vehicle");
            }
        }

        // T2

        [TestMethod]
        public void SwapTo_WritesNothingAndZeroesOnlyTheClosedLinksOverrides()
        {
            SwapToMethod();
            using (var closed = new ClosedLink())
            {
                var other = Overrides(closed.Two.PortTwo);

                SwapTo(closed.Two.PortTwo);
                Thread.Sleep(200);

                Assert.AreEqual(0, closed.Two.LinkOne.Writes.Count, "packets were written to the closed link");
                Assert.AreEqual(0, closed.Two.LinkTwo.Writes.Count,
                    "the other vehicle's link got packets of the joystick being turned off");
                Assert.AreEqual(NoOverrides, Overrides(closed.Two.PortOne),
                    "the closed link's overrides are still set: its vehicle gets them again when it reconnects");
                Assert.AreEqual(other, Overrides(closed.Two.PortTwo), "the other vehicle's overrides were changed");
            }
        }

        // T3

        [TestMethod]
        public void SwapTo_TellsOnTheOtherVehicleThatTheJoystickIsOff()
        {
            SwapToMethod();
            using (var closed = new ClosedLink())
            {
                SwapTo(closed.Two.PortTwo);

                Assert.AreEqual(LinkClosedMessage, closed.Two.PortTwo.MAV.cs.messageHigh,
                    "the HUD and the speech do not say that the joystick is off: the user finds out when the sticks " +
                    "do nothing");
            }
        }

        // T4

        private static void TheLinkChangesAndNothingElse(bool present)
        {
            SwapToMethod();
            using (var closed = new ClosedLink(on: false, present: present))
            using (var changes = new Changes(closed.Joystick))
            {
                SwapTo(closed.Two.PortTwo);

                Assert.AreSame(closed.Two.PortTwo, MainV2.comPort, "the app's link did not change");
                Assert.AreEqual(0, changes.Count, "EnabledChanged was raised with no joystick to turn off");
                closed.AssertNoMessage();
            }
        }

        [TestMethod]
        public void SwapTo_WithTheJoystickOffOnlyChangesTheLink()
        {
            TheLinkChangesAndNothingElse(true);
        }

        [TestMethod]
        public void SwapTo_WithNoJoystickOnlyChangesTheLink()
        {
            TheLinkChangesAndNothingElse(false);
        }

        // T5

        [TestMethod]
        public void SwapTo_FromALinkThatNeverHadAVehicleLeavesTheJoystickOn()
        {
            SwapToMethod();
            using (var closed = new ClosedLink())
            using (var changes = new Changes(closed.Joystick))
            {
                closed.Two.PortOne.sysidcurrent = 0;

                SwapTo(closed.Two.PortTwo);

                Assert.AreSame(closed.Two.PortTwo, MainV2.comPort, "the app's link did not change");
                Assert.IsTrue(closed.Joystick.enabled,
                    "the joystick enabled before anything connected was turned off by the first link");
                Assert.AreEqual(0, changes.Count, "EnabledChanged was raised this many times");
                closed.AssertNoMessage();
            }
        }

        // the app's link reading loop (MainV2.SerialReader), and with Send its joystick sender, run for real on one
        // uninitialized MainV2
        private sealed class AppLoops : IDisposable
        {
            public readonly TwoLinks Two = new TwoLinks();
            public readonly ReadingJoystick Joystick;

            private readonly List<MAVLinkInterface> savedPorts = MainV2.Comports;
            private readonly MainV2 app;
            private readonly ManualResetEvent readerEnded = new ManualResetEvent(false);
            private bool reading;
            private bool sending;

            public AppLoops()
            {
                Two.Attach();
                Joystick = JoystickOfTheApp(true);
                MainV2.joystick = Joystick;
                app = (MainV2) FormatterServices.GetUninitializedObject(typeof(MainV2));
                GC.SuppressFinalize(app);
                // the fields' values when the app is up
                Field("SerialThreadrunner").SetValue(app, readerEnded);
                Field("joysendThreadExited").SetValue(app, true);
            }

            private static FieldInfo Field(string name)
            {
                var field = typeof(MainV2).GetField(name, Instance);
                Assert.IsNotNull(field, Main + "." + name + " is not there");
                return field;
            }

            private void Run(string name)
            {
                var method = typeof(MainV2).GetMethod(name, Instance);
                Assert.IsNotNull(method, Main + "." + name + " is not there");
                method.Invoke(app, null);
            }

            public void Send()
            {
                sending = true;
                Run("joysticksend");
            }

            // the reading loop's window is not there: it must not be drawing the HUD for a silent link, so each link
            // is heard a minute from now, however slow the computer
            public void Read()
            {
                Two.PortOne.MAV.lastvalidpacket = DateTime.UtcNow.AddMinutes(1);
                Two.PortTwo.MAV.lastvalidpacket = DateTime.UtcNow.AddMinutes(1);
                reading = true;
                Run("SerialReader");
            }

            public void Dispose()
            {
                try
                {
                    bool read = true;
                    if (reading)
                    {
                        Field("serialThread").SetValue(app, false);
                        read = readerEnded.WaitOne(5000);
                    }

                    bool sent = true;
                    if (sending)
                    {
                        Field("joystickthreadrun").SetValue(app, false);
                        var exited = Field("joysendThreadExited");
                        sent = SpinWait.SpinUntil(() => (bool) exited.GetValue(app), 5000);
                    }

                    Joystick.enabled = false;
                    Joystick.Stop();
                    Assert.IsTrue(read, "teardown: the reading loop did not end");
                    Assert.IsTrue(sent, "teardown: the joystick sender did not end");
                }
                finally
                {
                    MainV2.Comports = savedPorts;
                    Two.Dispose();
                }
            }
        }

        // T6

        [TestMethod]
        public void ChannelOverride_TheAppChangingLinksByItselfTurnsTheJoystickOffBeforeTheOtherVehicleGetsSteering()
        {
            TheAppChangingLinksTurnsTheJoystickOffFirst(false);
        }

        [TestMethod]
        public void ManualControl_TheAppChangingLinksByItselfTurnsTheJoystickOffBeforeTheOtherVehicleGetsSteering()
        {
            TheAppChangingLinksTurnsTheJoystickOffFirst(true);
        }

        private static void TheAppChangingLinksTurnsTheJoystickOffFirst(bool manual)
        {
            using (var loops = new AppLoops())
            {
                var two = loops.Two;
                loops.Joystick.manual_control = manual;
                MainV2.Comports = new List<MAVLinkInterface> {two.PortOne, two.PortTwo};
                loops.Send();
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref two.LinkOne.DrivePackets) >= 3, 5000),
                    "setup: the joystick did not steer link one");
                Assert.AreEqual(0, Volatile.Read(ref two.LinkTwo.DrivePackets), "setup: link two is steered already");
                loops.Read();

                two.LinkOne.Up = false;

                Assert.IsTrue(SpinWait.SpinUntil(() => MainV2.comPort == two.PortTwo, 5000),
                    "setup: the app did not change to link two by itself");
                // 50 packets a second: a sender still on has time for many
                SpinWait.SpinUntil(() => Volatile.Read(ref two.LinkTwo.DrivePackets) > 0, 1000);
                int steered = Volatile.Read(ref two.LinkTwo.DrivePackets);
                Assert.AreEqual(0, steered,
                    "link two got " + steered + " steering packet(s) after the app changed to it by itself: the " +
                    "sticks steer the other vehicle");
                Assert.IsFalse(loops.Joystick.enabled, "the joystick is still enabled after the app changed links");

                // the control: Enable again, and the sticks steer the vehicle of the app's link
                Assert.IsTrue(loops.Joystick.start(null), "the joystick did not start again");
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref two.LinkTwo.DrivePackets) >= 3, 5000),
                    "enabled again, the joystick does not steer link two");
            }
        }

        // T7

        [TestMethod]
        public void TheAppsOnlyLinkClosingLeavesTheJoystickOn()
        {
            using (var loops = new AppLoops())
            using (var changes = new Changes(loops.Joystick))
            {
                var two = loops.Two;
                MainV2.Comports = new List<MAVLinkInterface> {two.PortOne};
                loops.Read();

                two.LinkOne.Up = false;
                int looks = 0;
                two.LinkOne.OnIsOpen = () => Interlocked.Increment(ref looks);
                // several times round the loop
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref looks) >= 30, 10000),
                    "setup: the reading loop is not looking at the closed link: " + looks);

                Assert.AreSame(two.PortOne, MainV2.comPort, "the app's link changed with no other link open");
                Assert.IsTrue(loops.Joystick.enabled, "the joystick was turned off with no other link to change to");
                Assert.AreEqual(0, changes.Count, "EnabledChanged was raised this many times");
                Assert.AreEqual("", two.PortOne.MAV.cs.messageHigh, "the vehicle shows a message");

                // the control: the loop does change links once another is open
                MainV2.Comports = new List<MAVLinkInterface> {two.PortOne, two.PortTwo};
                Assert.IsTrue(SpinWait.SpinUntil(() => MainV2.comPort == two.PortTwo, 5000),
                    "setup: the reading loop never changes links: the checks above proved nothing");
            }
        }

        private sealed class Sticks : IMyJoystickState
        {
            public bool Down;

            public int[] GetSlider() => new[] {32767, 32767};
            public int[] GetPointOfView() => new[] {-1};

            public bool[] GetButtons()
            {
                var buttons = new bool[128];
                buttons[0] = Down;
                return buttons;
            }

            public int AZ => 32767;
            public int AY => 32767;
            public int AX => 32767;
            public int ARz => 32767;
            public int ARy => 32767;
            // full over: a channel on this axis is worked out as 2000
            public int ARx => 65535;
            public int FRx => 32767;
            public int FRy => 32767;
            public int FRz => 32767;
            public int FX => 32767;
            public int FY => 32767;
            public int FZ => 32767;
            public int Rx => 32767;
            public int Ry => 32767;
            public int Rz => 32767;
            public int VRx => 32767;
            public int VRy => 32767;
            public int VRz => 32767;
            public int VX => 32767;
            public int VY => 32767;
            public int VZ => 32767;
            public int X => 32767;
            public int Y => 32767;
            public int Z => 32767;
        }

        // a window thread that has not come round yet: Send holds the caller until the test runs the action, which
        // it does on its own thread
        private sealed class HeldSend : SynchronizationContext
        {
            public readonly ManualResetEventSlim Pending = new ManualResetEventSlim(false);
            private readonly ManualResetEventSlim done = new ManualResetEventSlim(false);
            private SendOrPostCallback action;
            private object argument;
            private volatile bool ranOut;

            public override void Send(SendOrPostCallback d, object state)
            {
                action = d;
                argument = state;
                Pending.Set();
                if (!done.Wait(TimeSpan.FromSeconds(20)))
                    ranOut = true;
            }

            public void AssertHeld() => Assert.IsFalse(ranOut,
                "setup: the hold on the button's action ran out by itself: the reading went on without it");

            public void Run()
            {
                try
                {
                    action(argument);
                }
                finally
                {
                    done.Set();
                }
            }

            public void Abandon() => done.Set();
        }

        // a joystick whose reading thread is JoystickBase's own; its first reading, with button 0 down, is held until
        // Go, and then is a lost joystick if Lost. Button 0 sends the mount to neutral: that goes through the window's
        // thread (_context.Send) as Arm and Takeoff do, and is one command with no answer waited for
        private sealed class HeldReadingJoystick : JoystickBase
        {
            public readonly ManualResetEventSlim InHand = new ManualResetEventSlim(false);
            public readonly ManualResetEventSlim Go = new ManualResetEventSlim(false);
            // the reading thread is past its last reading
            public readonly ManualResetEventSlim Ended = new ManualResetEventSlim(false);
            public volatile bool Lost;
            // button 0, as the readings from here on find it
            public volatile bool Down = true;
            public int Readings;
            // the reading loops alive
            public int Loops;
            private volatile bool ranOut;

            private HeldReadingJoystick(Func<MAVLinkInterface> port) : base(port)
            {
            }

            /// <param name="window">the window's thread; null: the button's action runs where it is called</param>
            /// <param name="axes">the channels the joystick drives</param>
            public static HeldReadingJoystick Started(SynchronizationContext window = null, params int[] axes)
            {
                var context = SynchronizationContext.Current;
                bool built = false;
                HeldReadingJoystick joystick;
                try
                {
                    SynchronizationContext.SetSynchronizationContext(window);
                    joystick = new HeldReadingJoystick(() => built ? MainV2.comPort : null);
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(context);
                }

                built = true;
                foreach (var channel in axes)
                    joystick.setChannel(channel, joystickaxis.ARx, false, 0);
                joystick.setButton(0, new JoyButton {buttonno = 0, function = buttonfunction.Mount_Control_0});
                Assert.IsTrue(joystick.start(null), "the stand-in joystick did not start");
                return joystick;
            }

            protected override void mainloop()
            {
                Interlocked.Increment(ref Loops);
                try
                {
                    base.mainloop();
                }
                finally
                {
                    Interlocked.Decrement(ref Loops);
                    Ended.Set();
                }
            }

            public override IMyJoystickState GetCurrentState()
            {
                Interlocked.Increment(ref Readings);
                InHand.Set();
                if (!Go.Wait(TimeSpan.FromSeconds(20)))
                    ranOut = true;
                if (Lost)
                    throw new SharpDX.SharpDXException("the joystick is gone");
                return new Sticks {Down = Down};
            }

            public void AssertHeld() => Assert.IsFalse(ranOut,
                "setup: the hold on the reading ran out by itself: the reading may have gone on before the link changed");

            public void End()
            {
                Go.Set();
                Stop();
                Assert.IsTrue(Ended.Wait(10000) && SpinWait.SpinUntil(() => Volatile.Read(ref Loops) == 0, 10000),
                    "teardown: the reading thread did not end");
            }

            public override bool AcquireJoystick(string name) => true;
            public override int getNumberPOV() => 0;
            public override void UnAcquireJoyStick() { }
            public override int getNumButtons() => 1;
            public override bool IsJoystickValid() => true;
        }

        // the button's command (DO_MOUNT_CONTROL) as the vehicle reads it
        private static int MountCommands(RecordingLink link)
        {
            return link.Writes.Count(a =>
            {
                var message = new MAVLink.MavlinkParse().ReadPacket(new System.IO.MemoryStream(a.Bytes));
                return message != null && message.msgid == (uint) MAVLink.MAVLINK_MSG_ID.COMMAND_LONG &&
                       message.ToStructure<MAVLink.mavlink_command_long_t>().command ==
                       (ushort) MAVLink.MAV_CMD.DO_MOUNT_CONTROL;
            });
        }

        // the link closes, the joystick is turned off, then the app's link changes (SwapTo's order)
        private static void LinkOneClosesAndTheAppGoesToLinkTwo(TwoLinks two, JoystickBase joystick)
        {
            two.LinkOne.Up = false;
            joystick.TurnOff(two.PortOne);
            MainV2.comPort = two.PortTwo;
        }

        // T8

        [TestMethod]
        public void AReadingInHandWhenTheJoystickIsTurnedOffAndTheLinkChangesDoesNothingToTheOtherVehicle()
        {
            // the control: the same reading with nothing changed sends its command and sets its link's channels
            using (var two = new TwoLinks())
            {
                two.Attach();
                var joystick = HeldReadingJoystick.Started(null, 1, 3, 9, 12);
                try
                {
                    MainV2.joystick = joystick;
                    Assert.IsTrue(joystick.InHand.Wait(5000), "setup: the joystick was never read");
                    joystick.Go.Set();
                    Assert.IsTrue(SpinWait.SpinUntil(() => MountCommands(two.LinkOne) == 1, 5000),
                        "setup: the press sent no command, so its absence would prove nothing: " +
                        two.LinkOne.Writes.Count + " writes");
                    Assert.AreEqual(2000, two.PortOne.MAV.cs.rcoverridech1,
                        "setup: the reading set no channel, so an unchanged one would prove nothing");
                    Assert.AreEqual(0, two.LinkTwo.Writes.Count, "setup: the other link got packets");
                }
                finally
                {
                    joystick.End();
                }
            }

            using (var two = new TwoLinks())
            {
                two.Attach();
                var joystick = HeldReadingJoystick.Started(null, 1, 3, 9, 12);
                try
                {
                    MainV2.joystick = joystick;
                    SetOverrides(two.PortTwo, 1600);
                    var others = Overrides(two.PortTwo);
                    Assert.IsTrue(joystick.InHand.Wait(5000), "setup: the joystick was never read");

                    LinkOneClosesAndTheAppGoesToLinkTwo(two, joystick);
                    joystick.Go.Set();
                    Assert.IsTrue(joystick.Ended.Wait(10000), "setup: the reading thread did not end");
                    joystick.AssertHeld();

                    int commands = MountCommands(two.LinkTwo);
                    Assert.AreEqual(0, commands,
                        "the other vehicle got " + commands + " command(s) from a button read while the joystick was " +
                        "turned off and the link changed: it could as well be Arm or Takeoff");
                    Assert.AreEqual(0, two.LinkTwo.Writes.Count, "the other link got packets");
                    Assert.AreEqual(others, Overrides(two.PortTwo),
                        "a reading in hand when the link changed set the other vehicle's channel overrides: they stay " +
                        "there, and go to it from the app");
                }
                finally
                {
                    joystick.End();
                }
            }
        }

        // T9

        // nothing changes, or the link changes, while the press waits for the window's thread
        private static void APressWaitingForTheWindow(bool linkChanges, Action<TwoLinks> check)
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
                    Assert.AreEqual(0, two.LinkOne.Writes.Count + two.LinkTwo.Writes.Count,
                        "setup: the action ran before the window's thread did");

                    if (linkChanges)
                        LinkOneClosesAndTheAppGoesToLinkTwo(two, joystick);
                    window.Run();
                    window.AssertHeld();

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
        public void AButtonPressWaitingForTheWindowWhenTheLinkChangesSendsNothingOnTheNewLink()
        {
            // the control: with nothing changed the action writes on its link
            APressWaitingForTheWindow(false, two =>
            {
                Assert.AreEqual(1, MountCommands(two.LinkOne),
                    "setup: the action sent no command, so its absence would prove nothing");
                Assert.AreEqual(0, two.LinkTwo.Writes.Count, "setup: the other link got packets");
            });

            APressWaitingForTheWindow(true, two =>
            {
                int commands = MountCommands(two.LinkTwo);
                Assert.AreEqual(0, commands,
                    "the other vehicle got " + commands + " command(s) from a button pressed before the link changed, " +
                    "and run by the window's thread after it: it could as well be Arm or Takeoff");
                Assert.AreEqual(0, two.LinkTwo.Writes.Count, "the other link got packets");
            });
        }

        // T10

        // the joystick is lost in the reading in hand, with nothing changed or after the link has
        private static void AJoystickLostInAReading(bool linkChanges, Action<TwoLinks, string> check)
        {
            using (var two = new TwoLinks())
            {
                two.Attach();
                var joystick = HeldReadingJoystick.Started();
                try
                {
                    MainV2.joystick = joystick;
                    SetOverrides(two.PortTwo, 1600);
                    var others = Overrides(two.PortTwo);
                    joystick.Lost = true;
                    Assert.IsTrue(joystick.InHand.Wait(5000), "setup: the joystick was never read");

                    if (linkChanges)
                        LinkOneClosesAndTheAppGoesToLinkTwo(two, joystick);
                    joystick.Go.Set();
                    // past the release: the reading thread ends after it
                    Assert.IsTrue(joystick.Ended.Wait(10000), "setup: the reading thread did not end");
                    joystick.AssertHeld();

                    check(two, others);
                }
                finally
                {
                    joystick.End();
                }
            }
        }

        // T11

        // the press waits for the window's thread while the joystick is turned off and started again, so that the
        // first reading loop, held, is still alive beside the new one
        private static void APressHeldWhileASecondLoopReads(bool linkChanges, Action<TwoLinks> check)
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
                    // the button is up from here: a command seen from now on is the earlier press's
                    joystick.Down = false;
                    int readings = joystick.Readings;
                    // start gives the held loop its one second, then starts another
                    Assert.IsTrue(joystick.start(null), "the joystick did not start again");
                    Assert.IsTrue(SpinWait.SpinUntil(() => joystick.Readings >= readings + 3, 5000),
                        "setup: the second loop is not reading");
                    Assert.AreEqual(2, joystick.Loops, "setup: the two reading loops are not both alive");
                    Assert.AreEqual(0, two.LinkOne.Writes.Count + two.LinkTwo.Writes.Count,
                        "setup: something was written before the window's thread ran the action");

                    window.Run();
                    window.AssertHeld();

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
        public void AButtonPressHeldWhileASecondReadingLoopRunsSendsNothingOnTheNewLink()
        {
            // the control: with the app's link unchanged the held action writes on it
            APressHeldWhileASecondLoopReads(false, two =>
            {
                Assert.AreEqual(1, MountCommands(two.LinkOne),
                    "setup: the held action sent no command, so its absence would prove nothing");
                Assert.AreEqual(0, two.LinkTwo.Writes.Count, "setup: the other link got packets");
            });

            APressHeldWhileASecondLoopReads(true, two =>
            {
                int commands = MountCommands(two.LinkTwo);
                Assert.AreEqual(0, commands,
                    "the other vehicle got " + commands + " command(s) from a button pressed before the link changed: " +
                    "a second reading loop gave the held press its own link");
                Assert.AreEqual(0, two.LinkTwo.Writes.Count, "the other link got packets");
            });
        }

        // T12

        [TestMethod]
        public void SwapTo_TurnsOffAJoystickTurnedOnAgainWhileItWasTurningItOff()
        {
            SwapToMethod();
            using (var closed = new ClosedLink())
            {
                int armed = 1;
                bool turnedOn = false;
                Action<JoystickBase> enable = who =>
                {
                    if (who != closed.Joystick || who.enabled || Interlocked.Exchange(ref armed, 0) != 1)
                        return;
                    who.enabled = true;
                    turnedOn = true;
                };
                JoystickBase.EnabledChanged += enable;
                try
                {
                    SwapTo(closed.Two.PortTwo);
                }
                finally
                {
                    JoystickBase.EnabledChanged -= enable;
                }

                Assert.IsTrue(turnedOn, "setup: the joystick was not turned on again while it was being turned off");
                Assert.AreSame(closed.Two.PortTwo, MainV2.comPort, "the app's link did not change");
                Assert.IsFalse(closed.Joystick.enabled,
                    "a joystick turned on for the link that closed is still on: it steers the other vehicle");
            }
        }

        [TestMethod]
        public void AJoystickLostInAReadingWhenTheLinkChangesReleasesNothingOnTheNewLink()
        {
            // the control: with nothing changed the release goes on its link
            AJoystickLostInAReading(false, (two, others) =>
            {
                Assert.AreEqual(9, Releases(two.LinkOne.Writes).Count,
                    "setup: the lost joystick released nothing, so no release would prove nothing");
                Assert.AreEqual(0, two.LinkTwo.Writes.Count, "setup: the other link got packets");
            });

            AJoystickLostInAReading(true, (two, others) =>
            {
                int packets = two.LinkTwo.Writes.Count;
                Assert.AreEqual(0, packets,
                    "the other vehicle got " + packets + " packet(s) of the release for a joystick lost in a reading " +
                    "taken before the link changed: it takes the channels from whoever steers that vehicle");
                Assert.AreEqual(others, Overrides(two.PortTwo), "the other vehicle's channel overrides were changed");
            });
        }
    }
}
