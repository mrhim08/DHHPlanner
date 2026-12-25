using System;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    // The command line's joystick is the app's before start runs, so that MainV2.SwapTo sees the one being turned on
    // (S7). Stand-in joysticks whose start is their own: no device is listed or opened.
    public partial class JoystickReleaseTests
    {
        private sealed class MomentJoystick : JoystickBase
        {
            public Func<MomentJoystick, bool> Starting;

            public MomentJoystick() : base(() => null)
            {
            }

            public override bool start(string name) => Starting(this);
            public override bool AcquireJoystick(string name) => false;
            public override int getNumberPOV() => 0;
            public override void UnAcquireJoyStick() { }
            public override int getNumButtons() => 0;
            public override bool IsJoystickValid() => false;
            public override IMyJoystickState GetCurrentState() => null;
        }

        private static bool FromTheCommandLine(JoystickBase joystick)
        {
            var method = typeof(JoystickSetup).GetMethod("StartFromCommandLine",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
                new[] {typeof(JoystickBase), typeof(string)}, null);
            Assert.IsNotNull(method, "JoystickSetup.StartFromCommandLine(JoystickBase, string) is not there");
            return (bool) method.Invoke(null, new object[] {joystick, "a joystick no computer has"});
        }

        private static void WithTheAppsJoystick(JoystickBase before, Action<MAVLinkInterface, MAVLinkInterface> test)
        {
            var savedPort = MainV2.comPort;
            var savedJoystick = MainV2.joystick;
            try
            {
                var first = new MAVLinkInterface();
                first.sysidcurrent = 11;
                first.compidcurrent = 1;
                var other = new MAVLinkInterface();
                other.sysidcurrent = 22;
                other.compidcurrent = 1;
                MainV2.comPort = first;
                MainV2.joystick = before;
                test(first, other);
            }
            finally
            {
                MainV2.joystick = savedJoystick;
                MainV2.comPort = savedPort;
            }
        }

        private static void AFailedStart(JoystickBase before)
        {
            WithTheAppsJoystick(before, (first, other) =>
            {
                JoystickBase during = null;
                var joystick = new MomentJoystick
                {
                    Starting = a =>
                    {
                        during = MainV2.joystick;
                        return false;
                    }
                };

                Assert.IsFalse(FromTheCommandLine(joystick), "the answer");

                Assert.AreSame(joystick, during, "the app's joystick while start ran is not the one being started");
                Assert.AreSame(before, MainV2.joystick, "the app's joystick was not put back");
            });
        }

        [TestMethod]
        public void CommandLineMoment_AFailedStartWithNoJoystickBeforeLeavesNone()
        {
            AFailedStart(null);
        }

        [TestMethod]
        public void CommandLineMoment_AFailedStartPutsTheOtherJoystickBack()
        {
            AFailedStart(new MomentJoystick());
        }

        [TestMethod]
        public void CommandLineMoment_TheAppChangingLinksDuringStartTurnsThatJoystickOffThen()
        {
            WithTheAppsJoystick(null, (first, other) =>
            {
                bool onAfterTheChange = true;
                var joystick = new MomentJoystick
                {
                    Starting = a =>
                    {
                        a.enabled = true;
                        SwapTo(other);
                        onAfterTheChange = a.enabled;
                        return true;
                    }
                };

                FromTheCommandLine(joystick);

                Assert.IsFalse(onAfterTheChange,
                    "SwapTo, during start, did not see the joystick being started: it is on for the other link");
            });
        }
    }
}
