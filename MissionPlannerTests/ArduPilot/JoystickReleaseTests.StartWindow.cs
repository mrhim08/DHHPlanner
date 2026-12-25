using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    // The app changes links by itself (MainV2.SwapTo) while start is turning the joystick on: it is not left on for
    // the other link (S1), and no steering packet goes to another link than the one it is being turned on for (S2).
    public partial class JoystickReleaseTests
    {
        private static MemberInfo StartingForMember()
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                     BindingFlags.NonPublic;
            var member = (MemberInfo) typeof(JoystickBase).GetField("StartingFor", any) ??
                         typeof(JoystickBase).GetProperty("StartingFor", any);
            if (member == null)
                Assert.Fail("JoystickBase.StartingFor (field or property) is not there: nothing keeps steering off " +
                            "another link while start turns the joystick on");
            return member;
        }

        private static object StartingFor(JoystickBase joystick)
        {
            var member = StartingForMember();
            return member is FieldInfo field
                ? field.GetValue(joystick)
                : ((PropertyInfo) member).GetValue(joystick);
        }

        private static void SetStartingFor(JoystickBase joystick, MAVLinkInterface link)
        {
            var member = StartingForMember();
            if (member is FieldInfo field)
                field.SetValue(joystick, link);
            else
                ((PropertyInfo) member).SetValue(joystick, link);
        }

        // JoystickBase's own start on no device; its reading thread only says that it runs
        private sealed class WindowJoystick : JoystickBase
        {
            public int Loops;

            public WindowJoystick(Func<MAVLinkInterface> port) : base(port)
            {
            }

            protected override void mainloop()
            {
                Interlocked.Increment(ref Loops);
                while (enabled)
                    Thread.Sleep(10);
            }

            public override bool AcquireJoystick(string name) => true;
            public override int getNumberPOV() => 0;
            public override void UnAcquireJoyStick() { }
            public override int getNumButtons() => 0;
            public override bool IsJoystickValid() => true;
            public override IMyJoystickState GetCurrentState() => null;
        }

        // two vehicles' links. The joystick's link is A until it is on, then (if the app changes links) B: every read
        // of the link made before the joystick is on finds A, every one from the first made after it finds B
        private sealed class StartingWindow : IDisposable
        {
            public readonly RecordingLink LinkA = new RecordingLink();
            public readonly RecordingLink LinkB = new RecordingLink();
            public readonly MAVLinkInterface PortA;
            public readonly MAVLinkInterface PortB;
            public readonly WindowJoystick Joystick;
            // what enabled was at each EnabledChanged
            public readonly List<bool> Events = new List<bool>();
            // whether the link was read after the joystick was on, and what StartingFor was at the first such read
            public bool ReadAfterOn;
            public object StartingForAtThatRead;
            private readonly bool appChanges;

            public StartingWindow(bool appChanges, uint sysidOfA = 11)
            {
                this.appChanges = appChanges;
                PortA = Vehicle(LinkA, sysidOfA);
                PortB = Vehicle(LinkB, 22);
                // built with no link, so that it reads no configuration of the user's
                bool built = false;
                Joystick = new WindowJoystick(() => built ? Read() : null);
                built = true;
                JoystickBase.EnabledChanged += Changed;
            }

            private static MAVLinkInterface Vehicle(RecordingLink link, uint sysid)
            {
                var port = new MAVLinkInterface {BaseStream = link};
                port.sysidcurrent = sysid;
                port.compidcurrent = 1;
                return port;
            }

            private MAVLinkInterface Read()
            {
                if (!ReadAfterOn && Joystick.enabled)
                {
                    ReadAfterOn = true;
                    var field = typeof(JoystickBase).GetField("StartingFor", Instance);
                    StartingForAtThatRead = field?.GetValue(Joystick);
                }

                return ReadAfterOn && appChanges ? PortB : PortA;
            }

            private void Changed(JoystickBase who)
            {
                if (who == Joystick)
                    Events.Add(who.enabled);
            }

            public void Start() => Assert.IsTrue(Joystick.start(null), "start did not return true");

            // the reading thread, if start opened one, has had time to say so
            public int LoopsAfterAWhile()
            {
                SpinWait.SpinUntil(() => Volatile.Read(ref Joystick.Loops) > 0, 500);
                return Volatile.Read(ref Joystick.Loops);
            }

            public void Dispose()
            {
                JoystickBase.EnabledChanged -= Changed;
                Joystick.Stop();
            }
        }

        // S1

        [TestMethod]
        public void Start_TheLinkChangedAsItTurnsOnLeavesTheJoystickOff()
        {
            using (var window = new StartingWindow(appChanges: true))
            {
                window.Start();

                Assert.IsFalse(window.Joystick.enabled,
                    "start returned with the joystick on although the app's link is another by now: the sticks steer " +
                    "the other vehicle");
            }
        }

        [TestMethod]
        public void Start_TheLinkChangedAsItTurnsOnOpensNoReadingThread()
        {
            using (var window = new StartingWindow(appChanges: true))
            {
                window.Start();

                Assert.AreEqual(0, window.LoopsAfterAWhile(), "start opened the joystick's reading thread");
            }
        }

        [TestMethod]
        public void Start_TheLinkChangedAsItTurnsOnNeverLeavesAListenerBelievingItIsOn()
        {
            using (var window = new StartingWindow(appChanges: true))
            {
                window.Start();

                Assert.IsTrue(window.Events.Count == 0 || !window.Events[window.Events.Count - 1],
                    "the last EnabledChanged found the joystick on (" + window.Events.Count + " raised)");
            }
        }

        [TestMethod]
        public void Start_TheLinkChangedAsItTurnsOnZeroesTheOverridesOfTheLinkNow()
        {
            using (var window = new StartingWindow(appChanges: true))
            {
                SetOverrides(window.PortB, 1600);

                window.Start();

                Assert.AreEqual(NoOverrides, Overrides(window.PortB), "the channel overrides of the link now are set");
            }
        }

        [TestMethod]
        public void Start_NamesTheLinkItTurnsOnForWhenItReadsTheLinkAgain()
        {
            using (var window = new StartingWindow(appChanges: false))
            {
                StartingForMember();

                window.Start();

                Assert.IsTrue(window.ReadAfterOn, "start never read the link again once the joystick was on");
                Assert.AreSame(window.PortA, window.StartingForAtThatRead,
                    "StartingFor at that read is not the link at the call");
            }
        }

        [TestMethod]
        public void Start_TheLinkChangedAsItTurnsOnLeavesStartingForEmpty()
        {
            using (var window = new StartingWindow(appChanges: true))
            {
                window.Start();

                Assert.IsNull(StartingFor(window.Joystick), "StartingFor is still set after start");
            }
        }

        [TestMethod]
        public void Start_TheLinkUnchangedLeavesStartingForEmpty()
        {
            using (var window = new StartingWindow(appChanges: false))
            {
                window.Start();

                Assert.IsNull(StartingFor(window.Joystick),
                    "StartingFor is still set after start: the joystick cannot follow a link the user chooses");
            }
        }

        [TestMethod]
        public void Start_TheLinkUnchangedTurnsTheJoystickOnAsBefore()
        {
            using (var window = new StartingWindow(appChanges: false))
            {
                window.Start();

                Assert.IsTrue(window.Joystick.enabled, "the joystick is off");
                Assert.AreEqual(1, window.LoopsAfterAWhile(), "reading threads opened");
                CollectionAssert.AreEqual(new[] {true}, window.Events, "EnabledChanged");
            }
        }

        [TestMethod]
        public void Start_WithNoVehicleOnTheLinkAtTheCallDoesNotCheckTheLink()
        {
            using (var window = new StartingWindow(appChanges: true, sysidOfA: 0))
            {
                window.Start();

                Assert.IsTrue(window.Joystick.enabled, "the joystick enabled before anything connected is off");
                Assert.AreEqual(1, window.LoopsAfterAWhile(), "reading threads opened");
            }
        }

        // S2

        private static object Packet(bool manual, MAVLinkInterface port)
        {
            if (manual)
                return new MAVLink.mavlink_manual_control_t {target = (byte) port.sysidcurrent, x = 500};
            return Steering(port);
        }

        // the joystick on, StartingFor link A, a packet for link "to": the steering packets each link gets
        private static void SteeringWhileStarting(bool manual, bool toTheOtherLink, int expected)
        {
            using (var window = new StartingWindow(appChanges: false))
            {
                var to = toTheOtherLink ? window.PortB : window.PortA;
                var link = toTheOtherLink ? window.LinkB : window.LinkA;
                SetStartingFor(window.Joystick, window.PortA);
                window.Joystick.enabled = true;

                window.Joystick.SendSteering(to, to.BaseStream, Packet(manual, to));

                Assert.AreEqual(expected, link.Writes.Count, "steering packets on the link the packet was built for");
                if (expected == 1)
                    Assert.AreEqual(Kind.Drive, link.Writes[0].Kind, "the packet written is not the steering");
            }
        }

        [TestMethod]
        public void ChannelOverride_SendSteering_WritesNothingToAnotherLinkThanTheOneStartIsTurningOnFor()
        {
            SteeringWhileStarting(false, true, 0);
        }

        [TestMethod]
        public void ManualControl_SendSteering_WritesNothingToAnotherLinkThanTheOneStartIsTurningOnFor()
        {
            SteeringWhileStarting(true, true, 0);
        }

        [TestMethod]
        public void ChannelOverride_SendSteering_WritesToTheLinkStartIsTurningOnFor()
        {
            SteeringWhileStarting(false, false, 1);
        }

        [TestMethod]
        public void ManualControl_SendSteering_WritesToTheLinkStartIsTurningOnFor()
        {
            SteeringWhileStarting(true, false, 1);
        }

        // the control: after start has ended the joystick follows the link the user chooses
        private static void SteeringToAnotherLinkAfterStart(bool manual)
        {
            using (var window = new StartingWindow(appChanges: false))
            {
                window.Start();

                window.Joystick.SendSteering(window.PortB, window.PortB.BaseStream, Packet(manual, window.PortB));

                Assert.AreEqual(1, window.LinkB.Writes.Count, "steering packets on the link the user chose");
                Assert.AreEqual(Kind.Drive, window.LinkB.Writes[0].Kind, "the packet written is not the steering");
            }
        }

        [TestMethod]
        public void ChannelOverride_SendSteering_WithNoStartUnderWayWritesToAnotherLink()
        {
            SteeringToAnotherLinkAfterStart(false);
        }

        [TestMethod]
        public void ManualControl_SendSteering_WithNoStartUnderWayWritesToAnotherLink()
        {
            SteeringToAnotherLinkAfterStart(true);
        }
    }
}
