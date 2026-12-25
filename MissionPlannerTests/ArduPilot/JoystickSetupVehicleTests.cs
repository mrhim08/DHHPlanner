using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Comms;
using MissionPlanner.Joystick;
using MissionPlanner.Utilities;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// The joystick page never runs a configuration of another vehicle type than the connected vehicle's, once the
    /// joystick is not enabled. The real page, with a stand-in joystick and links, files in a temporary folder.
    /// It lists a stand-in list of joysticks (Devices.cs): the page's joystick box is empty, as the stand-in's device.
    /// </summary>
    [TestClass]
    public partial class JoystickSetupVehicleTests
    {
        private const string Plane = "ArduPlane";
        private const string Copter = "ArduCopter2";

        private sealed class TestJoystick : JoystickBase
        {
            public TestJoystick() : base(() => MainV2.comPort)
            {
            }

            // what it ran on as it started: no reading loop or thread, nothing to stop
            public string StartedType;
            public joystickaxis StartedAxis = joystickaxis.UINT16_MAX;

            public override bool start(string name)
            {
                StartedType = ConfigType;
                StartedAxis = getChannel(1).axis;
                enabled = true;
                return true;
            }

            public override bool AcquireJoystick(string name) => false;
            public override int getNumberPOV() => 0;
            public override void UnAcquireJoyStick() { }
            public override int getNumButtons() => 0;
            public override bool IsJoystickValid() => false;
            public override IMyJoystickState GetCurrentState() => null;
        }

        private sealed class OpenLink : ICommsSerial
        {
            public Stream BaseStream => Stream.Null;
            public int BaudRate { get; set; }
            public int BytesToRead => 0;
            public int BytesToWrite => 0;
            public int DataBits { get; set; }
            public bool DtrEnable { get; set; }
            public bool IsOpen => true;
            public string PortName { get; set; } = "test";
            public int ReadBufferSize { get; set; }
            public int ReadTimeout { get; set; } = 100;
            public bool RtsEnable { get; set; }
            public int WriteBufferSize { get; set; }
            public int WriteTimeout { get; set; }
            public void Close() { }
            public void Open() { }
            public void DiscardInBuffer() { }
            public int Read(byte[] buffer, int offset, int count) => 0;
            public int ReadByte() => -1;
            public int ReadChar() => -1;
            public string ReadExisting() => "";
            public string ReadLine() => "";
            public void Write(string text) { }
            public void Write(byte[] buffer, int offset, int count) { }
            public void WriteLine(string text) { }
            public void toggleDTR() { }
            public void Dispose() { }
        }

        private string root;
        private string savedUserData;
        private MAVLinkInterface savedPort;
        private JoystickBase savedJoystick;
        private bool hadName;
        private string savedName;
        private JoystickSetup page;

        [TestInitialize]
        public void Setup()
        {
            savedUserData = Settings.CustomUserDataDirectory;
            root = Path.Combine(Path.GetTempPath(), "DHHJoystickPage-" + Guid.NewGuid().ToString("N"));
            Settings.CustomUserDataDirectory = root;
            Directory.CreateDirectory(Settings.GetUserDataDirectory());

            hadName = Settings.config.TryGetValue("joystick_name", out savedName);
            Settings.Instance.Remove("joystick_name");
            savedPort = MainV2.comPort;
            savedJoystick = MainV2.joystick;
        }

        [TestCleanup]
        public void Cleanup()
        {
            try
            {
                page?.Dispose();
            }
            finally
            {
                MainV2.joystick = savedJoystick;
                MainV2.comPort = savedPort;
                if (hadName)
                    Settings.config["joystick_name"] = savedName;
                else
                    Settings.config.Remove("joystick_name");
                Settings.CustomUserDataDirectory = savedUserData;
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        }

        // a vehicle connected: its link open, its heartbeat heard, of this firmware
        private static MAVLinkInterface Vehicle(Firmwares firmware, MAVLink.MAV_TYPE type)
        {
            var port = new MAVLinkInterface {BaseStream = new OpenLink()};
            port.MAV.aptype = type;
            port.MAV.cs.firmware = firmware;
            return port;
        }

        private static MAVLinkInterface Plane_() => Vehicle(Firmwares.ArduPlane, MAVLink.MAV_TYPE.FIXED_WING);
        private static MAVLinkInterface Copter_() => Vehicle(Firmwares.ArduCopter2, MAVLink.MAV_TYPE.QUADROTOR);

        private static object Call(object target, string method, params object[] args)
        {
            return typeof(JoystickSetup).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(target, args);
        }

        // the joystick the page shows first: the first plugged in (none on a machine without), as its box lists them
        private static string PageDevice()
        {
            try
            {
                return JoystickBase.getDevices().FirstOrDefault() ?? "";
            }
            catch
            {
                return "";
            }
        }

        private JoystickSetup OpenPage()
        {
            page = new JoystickSetup();
            Call(page, "Joystick_Load", page, EventArgs.Empty);
            return page;
        }

        [TestMethod]
        public void TheStandInsAreRecognizedAsTheVehiclesTypes()
        {
            Assert.AreEqual(Plane, JoystickBase.VehicleConfigType(Plane_()));
            Assert.AreEqual(Copter, JoystickBase.VehicleConfigType(Copter_()));
        }

        [TestMethod]
        public void DisablingThenEnablingOnAnotherVehicleTypeGoesToThatTypesConfiguration()
        {
            // enabled on a plane's configuration
            MainV2.comPort = Plane_();
            var joystick = new TestJoystick();
            joystick.LoadConfig(Plane, PageDevice());
            MainV2.joystick = joystick;
            OpenPage();
            joystick.enabled = true;

            // a copter connects: the enabled joystick keeps the one it runs on
            MainV2.comPort = Copter_();
            Call(page, "FollowVehicle");
            Assert.AreEqual(Plane, joystick.ConfigType, "setup: an enabled joystick keeps its configuration");

            // Disable, and the page's next beat
            Call(page, "BUT_enable_Click", page, EventArgs.Empty);
            Assert.IsFalse(joystick.enabled, "setup: Disable should have disabled it");
            Call(page, "FollowVehicle");

            Assert.AreEqual(Copter, joystick.ConfigType, "the page still holds the plane's configuration, to Enable");
        }

        // a saved axis file whose channel 1 is this axis
        private static void WriteAxisFile(string type, string device, joystickaxis axis)
        {
            var channels = new JoyChannel[20];
            channels[1] = new JoyChannel {channel = 1, axis = axis};
            var file = Path.Combine(Settings.GetUserDataDirectory(),
                JoystickBase.ConfigFileName("joystickaxis", type, device));
            using (var writer = new StreamWriter(file))
                new System.Xml.Serialization.XmlSerializer(typeof(JoyChannel[]), new[] {typeof(JoyChannel)})
                    .Serialize(writer, channels);
        }

        [TestMethod]
        public void DisablingThenEnablingAtOnceOnAnotherVehicleTypeStartsOnThatTypesConfiguration()
        {
            var device = PageDevice();
            WriteAxisFile(Plane, device, joystickaxis.Rx);
            WriteAxisFile(Copter, device, joystickaxis.Ry);

            MainV2.comPort = Plane_();
            var joystick = new TestJoystick();
            joystick.LoadConfig(Plane, device);
            MainV2.joystick = joystick;
            OpenPage();
            joystick.enabled = true;
            Assert.AreEqual(joystickaxis.Rx, joystick.getChannel(1).axis, "setup: the plane's mapping");

            // a copter connects while it runs; Disable and Enable with no beat of the page's timer between
            MainV2.comPort = Copter_();
            Call(page, "BUT_enable_Click", page, EventArgs.Empty);
            Assert.IsFalse(joystick.enabled, "setup: Disable should have disabled it");
            Call(page, "BUT_enable_Click", page, EventArgs.Empty);

            Assert.AreEqual(Copter, joystick.StartedType, "it started on the plane's configuration");
            Assert.AreEqual(joystickaxis.Ry, joystick.StartedAxis, "it started on the plane's mapping");
        }

        // running on a plane's configuration (Rx), a copter connected and seen by one beat (skipped: it is running)
        private TestJoystick RunningOnAPlaneWithACopterSeen()
        {
            var device = PageDevice();
            WriteAxisFile(Plane, device, joystickaxis.Rx);
            WriteAxisFile(Copter, device, joystickaxis.Ry);

            MainV2.comPort = Plane_();
            var joystick = new TestJoystick();
            joystick.LoadConfig(Plane, device);
            MainV2.joystick = joystick;
            OpenPage();
            joystick.enabled = true;

            MainV2.comPort = Copter_();
            Call(page, "FollowVehicle");
            Assert.AreEqual(Plane, joystick.ConfigType, "setup: a running joystick keeps its configuration");
            return joystick;
        }

        [TestMethod]
        public void ARunningJoystickKeepsItsConfigurationThroughManyBeats()
        {
            var joystick = RunningOnAPlaneWithACopterSeen();

            for (var i = 0; i < 5; i++)
                Call(page, "FollowVehicle");

            Assert.AreEqual(Plane, joystick.ConfigType);
            Assert.AreEqual(joystickaxis.Rx, joystick.getChannel(1).axis);
        }

        [TestMethod]
        public void AJoystickThatStoppedOnItsOwnGoesToTheVehiclesTypeAtTheNextBeat()
        {
            var joystick = RunningOnAPlaneWithACopterSeen();

            // unplugged: the reading loop sets it, not the Disable button
            joystick.enabled = false;
            Call(page, "FollowVehicle");

            Assert.AreEqual(Copter, joystick.ConfigType, "it stopped on the plane's configuration, to Enable");
        }

        [TestMethod]
        public void AJoystickThatStoppedOnItsOwnStartsOnTheVehiclesTypeAtOnce()
        {
            var joystick = RunningOnAPlaneWithACopterSeen();

            joystick.enabled = false;
            Call(page, "BUT_enable_Click", page, EventArgs.Empty);

            Assert.AreEqual(Copter, joystick.StartedType, "it started on the plane's configuration");
            Assert.AreEqual(joystickaxis.Ry, joystick.StartedAxis, "it started on the plane's mapping");
        }

        [TestMethod]
        public void OpeningThePageOnAnotherVehicleTypeGoesToThatTypesConfiguration()
        {
            // a joystick that stopped (unplugged) on a plane's configuration, a copter now connected
            var joystick = new TestJoystick();
            joystick.LoadConfig(Plane, PageDevice());
            MainV2.joystick = joystick;
            MainV2.comPort = Copter_();

            OpenPage();

            Assert.AreEqual(Copter, joystick.ConfigType, "the page opened on the plane's configuration");
        }

        [TestMethod]
        public void OpeningThePageOnTheSameVehicleTypeKeepsItsConfiguration()
        {
            var joystick = new TestJoystick();
            joystick.LoadConfig(Plane, PageDevice());
            // a mapping not the default and not saved
            joystick.setChannel(1, joystickaxis.Rz, true, 5);
            MainV2.joystick = joystick;
            MainV2.comPort = Plane_();

            OpenPage();

            Assert.AreEqual(Plane, joystick.ConfigType);
            Assert.AreEqual(joystickaxis.Rz, joystick.getChannel(1).axis, "the unsaved mapping was lost");
            Assert.IsTrue(joystick.getChannel(1).reverse, "the unsaved mapping was lost");
        }
    }
}

