using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;
using MissionPlanner.Utilities.Tests;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// The joystick of the command line ("joy:name"), through JoystickSetup.StartFromCommandLine (S4). Stand-in
    /// joysticks whose start is their own: no device is listed or opened, no configuration is read.
    /// </summary>
    [TestClass]
    public class JoystickCommandLineTests
    {
        private const string Name = "a joystick no computer has";

        private sealed class CommandJoystick : JoystickBase
        {
            // what start does, and what it answers
            public Func<CommandJoystick, bool> Starting;
            public string StartedName;

            // built with no link, so that it reads no configuration of the user's
            public CommandJoystick() : base(() => null)
            {
            }

            public override bool start(string name)
            {
                StartedName = name;
                return Starting(this);
            }

            public override bool AcquireJoystick(string name) => false;
            public override int getNumberPOV() => 0;
            public override void UnAcquireJoyStick() { }
            public override int getNumButtons() => 0;
            public override bool IsJoystickValid() => false;
            public override IMyJoystickState GetCurrentState() => null;
        }

        private MAVLinkInterface savedPort;
        private JoystickBase savedJoystick;
        private MAVLinkInterface first;
        private MAVLinkInterface other;
        private CommandJoystick before;

        [TestInitialize]
        public void Setup()
        {
            savedPort = MainV2.comPort;
            savedJoystick = MainV2.joystick;
            first = Vehicle(11);
            other = Vehicle(22);
            before = new CommandJoystick();
            MainV2.comPort = first;
            MainV2.joystick = before;
        }

        [TestCleanup]
        public void Cleanup()
        {
            MainV2.joystick = savedJoystick;
            MainV2.comPort = savedPort;
        }

        private static MAVLinkInterface Vehicle(uint sysid)
        {
            var port = new MAVLinkInterface();
            port.sysidcurrent = sysid;
            port.compidcurrent = 1;
            return port;
        }

        private static bool StartFromCommandLine(JoystickBase joystick)
        {
            var method = typeof(JoystickSetup).GetMethod("StartFromCommandLine",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
                new[] {typeof(JoystickBase), typeof(string)}, null);
            Assert.IsNotNull(method, "JoystickSetup.StartFromCommandLine(JoystickBase, string) (static) is not there");
            Assert.AreEqual(typeof(bool), method.ReturnType, "StartFromCommandLine's return type");
            return (bool) method.Invoke(null, new object[] {joystick, Name});
        }

        [TestMethod]
        public void StartLeavingTheJoystickOffIsNotTurnedOnByTheCommandLine()
        {
            // start's "True, but left off"
            var joystick = new CommandJoystick {Starting = a => true};

            bool started = StartFromCommandLine(joystick);

            Assert.IsTrue(started, "the answer");
            Assert.AreEqual(Name, joystick.StartedName, "the name given to start");
            Assert.AreSame(joystick, MainV2.joystick, "the app's joystick");
            Assert.IsFalse(joystick.enabled, "the joystick start left off was turned on");
        }

        [TestMethod]
        public void StartFailingLeavesTheAppsJoystickAsItWas()
        {
            var joystick = new CommandJoystick {Starting = a => false};

            bool started = StartFromCommandLine(joystick);

            Assert.IsFalse(started, "the answer");
            Assert.AreSame(before, MainV2.joystick, "the app's joystick changed");
            Assert.IsFalse(joystick.enabled, "the joystick is on");
        }

        [TestMethod]
        public void StartTurningTheJoystickOnLeavesItOn()
        {
            var joystick = new CommandJoystick {Starting = a => a.enabled = true};

            bool started = StartFromCommandLine(joystick);

            Assert.IsTrue(started, "the answer");
            Assert.AreSame(joystick, MainV2.joystick, "the app's joystick");
            Assert.IsTrue(joystick.enabled, "the joystick is off");
        }

        [TestMethod]
        public void TheAppChangingLinksDuringStartLeavesTheJoystickOff()
        {
            // on, and the link changed with the app's joystick not yet this one: SwapTo could not turn it off
            var joystick = new CommandJoystick
            {
                Starting = a =>
                {
                    MainV2.comPort = other;
                    return a.enabled = true;
                }
            };

            bool started = StartFromCommandLine(joystick);

            Assert.IsTrue(started, "the answer");
            Assert.AreSame(joystick, MainV2.joystick, "the app's joystick");
            Assert.IsFalse(joystick.enabled,
                "the joystick started for the first link is on: the sticks steer the other vehicle");
        }

        [TestMethod]
        public void ALinkWithNoVehicleChangedDuringStartLeavesTheJoystickOn()
        {
            first.sysidcurrent = 0;
            var joystick = new CommandJoystick
            {
                Starting = a =>
                {
                    MainV2.comPort = other;
                    return a.enabled = true;
                }
            };

            StartFromCommandLine(joystick);

            Assert.IsTrue(joystick.enabled, "the joystick enabled before anything connected is off");
        }

        [TestMethod]
        public void TheCommandLineStartsItsJoystickThroughStartFromCommandLine()
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                     BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            const string joystickType = "MissionPlanner.Joystick.JoystickBase";
            var commandLine = new[] {typeof(MainV2)}.Concat(typeof(MainV2).GetNestedTypes(all))
                .SelectMany(type => type.GetMethods(all))
                .Where(method => method.GetMethodBody() != null)
                .Select(method => IlOps.Of(method))
                .Where(ops => ops.Any(a => IlOps.Names(a, joystickType, "Create")))
                .ToList();
            Assert.AreEqual(1, commandLine.Count, "setup: the methods of MainV2 that make a joystick");
            var il = commandLine[0];

            Assert.IsTrue(il.Any(a => IlOps.Names(a, "MissionPlanner.Joystick.JoystickSetup", "StartFromCommandLine")),
                "the command line does not start its joystick through JoystickSetup.StartFromCommandLine");
            Assert.IsFalse(il.Any(a => a.Code == OpCodes.Stfld && IlOps.Names(a, joystickType, "enabled")),
                "the command line sets the joystick's enabled itself");
            Assert.IsTrue(il.Any(a => a.Text == "Failed to start joystick"),
                "the command line no longer says that the joystick failed to start");
        }
    }
}
