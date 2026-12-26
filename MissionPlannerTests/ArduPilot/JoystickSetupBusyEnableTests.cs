using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Comms;
using MissionPlanner.Controls;
using MissionPlanner.Joystick;
using MissionPlanner.Utilities;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// The joystick page's Enable while start refuses because the last reading thread is still alive: the page must not
    /// release or acquire the device that thread is reading. The real page and the real start and mainloop, on a
    /// stand-in joystick, a stand-in (empty) list of joysticks, a stand-in link and settings in a temporary folder.
    /// </summary>
    [TestClass]
    public class JoystickSetupBusyEnableTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

        // the real start and mainloop; a read waits (at most 20 seconds) while the gate is closed
        private sealed class GatedJoystick : JoystickBase
        {
            public readonly ManualResetEventSlim Gate = new ManualResetEventSlim(false);
            public readonly ManualResetEventSlim Entered = new ManualResetEventSlim(false);
            // the threads that have read the joystick
            public readonly ConcurrentDictionary<Thread, bool> Readers = new ConcurrentDictionary<Thread, bool>();
            public bool Opens = true;
            public int Acquired;
            public int Released;

            public GatedJoystick() : base(() => MainV2.comPort)
            {
            }

            public override bool AcquireJoystick(string name)
            {
                Interlocked.Increment(ref Acquired);
                return Opens;
            }

            public override void UnAcquireJoyStick() => Interlocked.Increment(ref Released);

            public override IMyJoystickState GetCurrentState()
            {
                Readers[Thread.CurrentThread] = true;
                Entered.Set();
                Gate.Wait(TimeSpan.FromSeconds(20));
                return null;
            }

            public override int getNumberPOV() => 0;
            public override int getNumButtons() => 0;
            public override bool IsJoystickValid() => true;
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

        private readonly List<string> messages = new List<string>();
        private CustomMessageBox.ShowDelegate onMessage;
        private Func<IList<string>> savedLister;
        private string root;
        private string savedUserData;
        private MAVLinkInterface savedPort;
        private JoystickBase savedJoystick;
        private object savedPage;
        private bool hadName;
        private string savedName;
        private GatedJoystick joystick;
        private JoystickSetup page;

        private static FieldInfo ListerField()
        {
            var field = typeof(JoystickBase).GetField("DeviceLister",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "safety: JoystickBase.DeviceLister is not there");
            return field;
        }

        private static FieldInfo PageField(string name, BindingFlags kind = BindingFlags.Instance)
        {
            var field = typeof(JoystickSetup).GetField(name, BindingFlags.NonPublic | kind);
            Assert.IsNotNull(field, "setup: JoystickSetup." + name + " is not there");
            return field;
        }

        [TestInitialize]
        public void Setup()
        {
            savedLister = (Func<IList<string>>) ListerField().GetValue(null);
            ListerField().SetValue(null, (Func<IList<string>>) (() => new List<string>()));

            // no message box is shown: each is noted and answered OK
            onMessage = (text, caption, buttons, icon, yes, no) =>
            {
                messages.Add(text);
                return CustomMessageBox.DialogResult.OK;
            };
            CustomMessageBox.ShowEvent += onMessage;

            savedUserData = Settings.CustomUserDataDirectory;
            root = Path.Combine(Path.GetTempPath(), "DHHJoystickBusy-" + Guid.NewGuid().ToString("N"));
            Settings.CustomUserDataDirectory = root;
            Directory.CreateDirectory(Settings.GetUserDataDirectory());

            hadName = Settings.config.TryGetValue("joystick_name", out savedName);
            Settings.Instance.Remove("joystick_name");
            savedPort = MainV2.comPort;
            savedJoystick = MainV2.joystick;
            savedPage = PageField("openPage", BindingFlags.Static).GetValue(null);

            var port = new MAVLinkInterface {BaseStream = new OpenLink()};
            port.sysidcurrent = 11;
            port.compidcurrent = 1;
            port.MAV.aptype = MAVLink.MAV_TYPE.QUADROTOR;
            port.MAV.cs.firmware = Firmwares.ArduCopter2;
            MainV2.comPort = port;

            joystick = new GatedJoystick();
            joystick.LoadConfig(JoystickBase.VehicleConfigType(port), "");
            MainV2.joystick = joystick;

            // made and marked open without being loaded, so that nothing lists or opens a joystick
            page = new JoystickSetup();
            PageField("opened").SetValue(page, true);
            PageField("startup").SetValue(page, false);
            PageField("openPage", BindingFlags.Static).SetValue(null, page);
        }

        [TestCleanup]
        public void Cleanup()
        {
            try
            {
                joystick.enabled = false;
                joystick.Gate.Set();
                var threads = joystick.Readers.Keys.Concat(new[] {LoopThread()}).Where(a => a != null).Distinct();
                foreach (var thread in threads.ToList())
                {
                    // again each time: a start that was let through has turned it back on
                    joystick.enabled = false;
                    Assert.IsTrue(thread.Join(Limit), "cleanup: a reading thread did not end");
                }
            }
            finally
            {
                PageField("openPage", BindingFlags.Static).SetValue(null, savedPage);
                page?.Dispose();
                MainV2.joystick = savedJoystick;
                MainV2.comPort = savedPort;
                if (hadName)
                    Settings.config["joystick_name"] = savedName;
                else
                    Settings.config.Remove("joystick_name");
                Settings.CustomUserDataDirectory = savedUserData;
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
                CustomMessageBox.ShowEvent -= onMessage;
                ListerField().SetValue(null, savedLister);
            }
        }

        private Thread LoopThread()
        {
            var field = typeof(JoystickBase).GetField("loopThread",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(field, "setup: JoystickBase.loopThread is not there");
            return (Thread) field.GetValue(joystick);
        }

        private MyButton EnableButton() => (MyButton) PageField("BUT_enable").GetValue(page);

        // the user presses the page's Enable
        private void PressEnable()
        {
            Assert.AreSame(page, PageField("openPage", BindingFlags.Static).GetValue(null),
                "safety: the test page is not the open one");
            Assert.IsNull(PageField("reader").GetValue(page), "safety: the page has a joystick open to read");
            Assert.AreSame(joystick, MainV2.joystick, "safety: the app's joystick is not the stand-in");
            Assert.AreEqual(PageField("_enableText").GetValue(page), EnableButton().Text,
                "setup: the button does not say Enable");
            var click = typeof(JoystickSetup).GetMethod("BUT_enable_Click",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(click, "setup: JoystickSetup.BUT_enable_Click is not there");
            click.Invoke(page, new object[] {EnableButton(), EventArgs.Empty});
        }

        [TestMethod]
        public void EnableRefusedForAStuckReaderLeavesTheDeviceAlone()
        {
            Assert.IsTrue(joystick.start(""), "setup: the stand-in did not start");
            var first = LoopThread();
            Assert.IsNotNull(first, "setup: no reading thread");
            Assert.IsTrue(joystick.Entered.Wait(Limit), "setup: the loop never read the joystick");
            joystick.Stop();
            Assert.IsTrue(first.IsAlive, "setup: the held reading thread ended");
            int acquired = joystick.Acquired;
            int released = joystick.Released;

            PressEnable();

            Assert.IsTrue(first.IsAlive, "setup: the held reading thread ended");
            Assert.IsFalse(joystick.enabled, "setup: start was not refused, the joystick is on");
            Assert.AreSame(first, LoopThread(), "setup: start was not refused, a second reading thread");
            Assert.AreEqual(PageField("_enableText").GetValue(page), EnableButton().Text,
                "the button does not say Enable for a joystick that is off");
            Assert.AreEqual("released 0, acquired 0",
                "released " + (joystick.Released - released) + ", acquired " + (joystick.Acquired - acquired),
                "the page released or acquired the device while its old reading thread was still reading it");
        }

        // the control: no reading thread, and the device cannot be opened
        [TestMethod]
        public void EnableThatCannotOpenTheDeviceStillOpensThePagesOwnAgain()
        {
            joystick.Opens = false;

            PressEnable();

            Assert.IsFalse(joystick.enabled, "setup: start was not refused, the joystick is on");
            Assert.IsNull(LoopThread(), "setup: a reading thread was started");
            // one acquire is start's own try, the other the page's
            Assert.AreEqual("released 1, acquired 2",
                "released " + joystick.Released + ", acquired " + joystick.Acquired,
                "the page did not open its own again");
            Assert.AreEqual(1, messages.Count, "the user was not told once");
        }
    }
}
