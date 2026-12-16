using System;
using System.IO;
using System.Xml.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;
using MissionPlanner.Utilities;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// A joystick starts from a configuration of its own vehicle type (or one from before, with no type), never from
    /// another vehicle type's. All files are in a temporary user data folder.
    /// </summary>
    [TestClass]
    public class JoystickLoadConfigTests
    {
        private const string Plane = "ArduPlane";
        private const string Copter = "ArduCopter2";
        private const int Marked = 1;

        private sealed class TestJoystick : JoystickBase
        {
            public TestJoystick() : base(() => null)
            {
            }

            public override bool AcquireJoystick(string name) => false;
            public override int getNumberPOV() => 0;
            public override void UnAcquireJoyStick() { }
            public override int getNumButtons() => 0;
            public override bool IsJoystickValid() => false;
            public override IMyJoystickState GetCurrentState() => null;
        }

        private string root;
        private string savedUserData;
        private string dataDir;

        [TestInitialize]
        public void Setup()
        {
            savedUserData = Settings.CustomUserDataDirectory;
            root = Path.Combine(Path.GetTempPath(), "DHHJoystick-" + Guid.NewGuid().ToString("N"));
            Settings.CustomUserDataDirectory = root;
            dataDir = Settings.GetUserDataDirectory();
            Assert.IsTrue(dataDir.StartsWith(root), "the data folder is not the temporary one: " + dataDir);
            Directory.CreateDirectory(dataDir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            Settings.CustomUserDataDirectory = savedUserData;
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        // an axis file whose channel 1 is Rx, to tell it from the defaults (None)
        private void WriteAxisFile(string type, string device)
        {
            var channels = new JoyChannel[20];
            channels[Marked] = new JoyChannel {channel = Marked, axis = joystickaxis.Rx, reverse = true, expo = 7};
            var file = Path.Combine(dataDir, JoystickBase.ConfigFileName("joystickaxis", type, device));
            using (var writer = new StreamWriter(file))
                new XmlSerializer(typeof(JoyChannel[]), new[] {typeof(JoyChannel)}).Serialize(writer, channels);
        }

        [TestMethod]
        public void AnotherTypesFileOfTheSameJoystickIsNotLoaded()
        {
            WriteAxisFile(Plane, "PadA");
            var joystick = new TestJoystick();

            joystick.LoadConfig(Copter, "PadA");

            Assert.AreEqual(joystickaxis.None, joystick.getChannel(Marked).axis,
                "the plane's file was loaded for the copter");
        }

        [TestMethod]
        public void AnotherTypesFileFromBeforeIsNotLoaded()
        {
            WriteAxisFile(Plane, "");
            var joystick = new TestJoystick();

            joystick.LoadConfig(Copter, "PadA");

            Assert.AreEqual(joystickaxis.None, joystick.getChannel(Marked).axis,
                "the plane's file from before was loaded for the copter");
        }

        [TestMethod]
        public void TheTypesOwnFileForTheJoystickIsLoaded()
        {
            WriteAxisFile(Copter, "PadA");
            var joystick = new TestJoystick();

            joystick.LoadConfig(Copter, "PadA");

            Assert.AreEqual(joystickaxis.Rx, joystick.getChannel(Marked).axis);
        }

        [TestMethod]
        public void TheTypesFileFromBeforeIsLoaded()
        {
            WriteAxisFile(Copter, "");
            var joystick = new TestJoystick();

            joystick.LoadConfig(Copter, "PadA");

            Assert.AreEqual(joystickaxis.Rx, joystick.getChannel(Marked).axis);
        }

        [TestMethod]
        public void TheFileWithNoTypeIsNotLoadedForACopter()
        {
            // "" is the type of the other vehicles (Sub and so on), not "any type"
            WriteAxisFile("", "");
            var joystick = new TestJoystick();

            joystick.LoadConfig(Copter, "PadA");

            Assert.AreEqual(joystickaxis.None, joystick.getChannel(Marked).axis,
                "the file with no type was loaded for the copter");
        }

        [TestMethod]
        public void TheFileWithNoTypeOfAJoystickIsNotLoadedForAPlane()
        {
            WriteAxisFile("", "PadA");
            var joystick = new TestJoystick();

            joystick.LoadConfig(Plane, "PadA");

            Assert.AreEqual(joystickaxis.None, joystick.getChannel(Marked).axis,
                "the joystick's file with no type was loaded for the plane");
        }

        [TestMethod]
        public void TheFileWithNoTypeIsLoadedForTheOtherVehicles()
        {
            WriteAxisFile("", "");
            var joystick = new TestJoystick();

            joystick.LoadConfig("", "PadA");

            Assert.AreEqual(joystickaxis.Rx, joystick.getChannel(Marked).axis);
        }

        [TestMethod]
        public void TheSameTypesFileOfAnotherJoystickIsNotLoaded()
        {
            WriteAxisFile(Copter, "PadB");
            var joystick = new TestJoystick();

            joystick.LoadConfig(Copter, "PadA");

            Assert.AreEqual(joystickaxis.None, joystick.getChannel(Marked).axis);
        }

        [TestMethod]
        public void KeepingWhatItHoldsIgnoresAnotherTypesFile()
        {
            WriteAxisFile(Plane, "PadA");
            var joystick = new TestJoystick();
            joystick.setChannel(Marked, joystickaxis.Ry, false, 3);

            joystick.LoadConfig(Copter, "PadA", keepIfUnsaved: true);

            Assert.AreEqual(joystickaxis.Ry, joystick.getChannel(Marked).axis);
        }

        [TestMethod]
        public void KeepingWhatItHoldsIgnoresTheFileWithNoType()
        {
            WriteAxisFile("", "");
            var joystick = new TestJoystick();
            joystick.setChannel(Marked, joystickaxis.Ry, false, 3);

            joystick.LoadConfig(Copter, "PadA", keepIfUnsaved: true);

            Assert.AreEqual(joystickaxis.Ry, joystick.getChannel(Marked).axis);
        }
    }
}
