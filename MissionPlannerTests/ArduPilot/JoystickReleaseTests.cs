using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Comms;
using MissionPlanner.Joystick;
using MissionPlanner.Utilities.Tests;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// Closing the app with the joystick on hands the channels back: the sender thread (MainV2.joysticksend, run for
    /// real on an uninitialized MainV2) writes the release, then stops the reading thread, and only then reports that
    /// it has exited; OnClosing waits for that before the views are disposed and the link is closed. The vehicle is a
    /// link in memory that decodes every write; nothing leaves the process.
    /// </summary>
    [TestClass]
    public class JoystickReleaseTests
    {
        private const string Main = "MissionPlanner.MainV2";

        private enum Kind
        {
            Other,
            Drive, // RC_CHANNELS_OVERRIDE with a value in channels 1-8, or MANUAL_CONTROL
            Release // RC_CHANNELS_OVERRIDE with channels 1-8 all 0
        }

        private enum OnRelease
        {
            Pass,
            Stick, // the write waits (at most 20 seconds) until Unstick is set
            Throw,
            ThrowFirst // only the first release write fails
        }

        private sealed class Seen
        {
            public byte[] Bytes;
            public bool SenderExited;
            public Kind Kind;
            public MAVLink.mavlink_rc_channels_override_t? Rc;
        }

        // the vehicle's end of the link
        private sealed class RecordingLink : ICommsSerial
        {
            private readonly List<Seen> seen = new List<Seen>();
            public Func<bool> SenderExited = () => false;
            public volatile bool Up = true;
            public volatile OnRelease Release = OnRelease.Pass;
            public readonly ManualResetEventSlim Unstick = new ManualResetEventSlim(false);
            public int ReleaseAttempts;
            public int DrivePackets;

            public List<Seen> Writes
            {
                get
                {
                    lock (seen)
                        return seen.ToList();
                }
            }

            public void Write(byte[] buffer, int offset, int count)
            {
                var bytes = new byte[count];
                Array.Copy(buffer, offset, bytes, 0, count);
                var entry = Decode(bytes);
                entry.SenderExited = SenderExited();
                if (entry.Kind == Kind.Release && Release != OnRelease.Pass)
                {
                    int attempt = Interlocked.Increment(ref ReleaseAttempts);
                    if (Release == OnRelease.Throw || Release == OnRelease.ThrowFirst && attempt == 1)
                        throw new IOException("the link failed");
                    if (Release == OnRelease.Stick)
                        Unstick.Wait(TimeSpan.FromSeconds(20));
                }

                lock (seen)
                    seen.Add(entry);
                if (entry.Kind == Kind.Drive)
                    Interlocked.Increment(ref DrivePackets);
            }

            public Stream BaseStream => Stream.Null;
            public int BaudRate { get; set; }
            public int BytesToRead => 0;
            // the sender reads it right before it writes
            public Func<int> OnBytesToWrite;
            public int BytesToWrite => OnBytesToWrite?.Invoke() ?? 0;
            public int DataBits { get; set; }
            public bool DtrEnable { get; set; }
            public bool IsOpen => Up;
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
            public void WriteLine(string text) { }
            public void toggleDTR() { }
            public void Dispose() { }
        }

        private static Seen Decode(byte[] bytes)
        {
            var seen = new Seen {Bytes = bytes};
            var message = new MAVLink.MavlinkParse().ReadPacket(new MemoryStream(bytes));
            if (message == null)
                return seen;
            if (message.msgid == (uint) MAVLink.MAVLINK_MSG_ID.MANUAL_CONTROL)
            {
                seen.Kind = Kind.Drive;
            }
            else if (message.msgid == (uint) MAVLink.MAVLINK_MSG_ID.RC_CHANNELS_OVERRIDE)
            {
                var rc = message.ToStructure<MAVLink.mavlink_rc_channels_override_t>();
                seen.Rc = rc;
                seen.Kind = Enumerable.Range(1, 8).All(a => Channel(rc, a) == 0) ? Kind.Release : Kind.Drive;
            }

            return seen;
        }

        private static ushort Channel(MAVLink.mavlink_rc_channels_override_t rc, int number)
        {
            return (ushort) typeof(MAVLink.mavlink_rc_channels_override_t).GetField("chan" + number + "_raw")
                .GetValue(rc);
        }

        // a joystick whose reading thread is the real one (started by start), and does what a reading does for the
        // sender: wakes it
        private sealed class ReadingJoystick : JoystickBase
        {
            private static readonly MethodInfo Signal = typeof(JoystickBase).GetMethod("SignalReading",
                BindingFlags.NonPublic | BindingFlags.Instance);

            public ReadingJoystick(Func<MAVLinkInterface> port) : base(port)
            {
            }

            public volatile bool Ended;

            protected override void mainloop()
            {
                try
                {
                    while (enabled)
                    {
                        Thread.Sleep(20);
                        Signal?.Invoke(this, null);
                    }
                }
                finally
                {
                    // a reading in hand when it is told to end, so that it ends after the sender's release is written
                    Thread.Sleep(400);
                    Ended = true;
                }
            }

            public override bool AcquireJoystick(string name) => true;
            public override int getNumberPOV() => 0;
            public override void UnAcquireJoyStick() { }
            public override int getNumButtons() => 0;
            public override bool IsJoystickValid() => true;
            public override IMyJoystickState GetCurrentState() => null;
        }

        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        // a vehicle on the link, a joystick on the vehicle, and an uninitialized MainV2 to run its sender on
        private sealed class Rig : IDisposable
        {
            public readonly RecordingLink Link = new RecordingLink();
            public readonly MAVLinkInterface Port;
            public readonly ReadingJoystick Joystick;
            public readonly MainV2 Sender;

            private readonly MAVLinkInterface savedPort = MainV2.comPort;
            private readonly JoystickBase savedJoystick = MainV2.joystick;
            private readonly bool joystickOn;
            private readonly FieldInfo run = typeof(MainV2).GetField("joystickthreadrun", Instance);
            private readonly FieldInfo exited = typeof(MainV2).GetField("joysendThreadExited", Instance);
            private readonly MethodInfo send = typeof(MainV2).GetMethod("joysticksend", Instance);

            /// <param name="manual">MANUAL_CONTROL instead of a channel override</param>
            /// <param name="on">the joystick is started (its reading thread runs)</param>
            /// <param name="present">there is a joystick (MainV2.joystick is not null)</param>
            /// <param name="axes">the channels the joystick drives</param>
            public Rig(bool manual = false, bool on = true, bool present = true, bool open = true, int[] axes = null)
            {
                Assert.IsNotNull(run, "MainV2.joystickthreadrun is not there");
                Assert.IsNotNull(exited, "MainV2.joysendThreadExited is not there");
                Assert.IsNotNull(send, "MainV2.joysticksend is not there");

                Port = new MAVLinkInterface {BaseStream = Link};
                // channels 9-18 are in the packet only from MAVLink 2
                Port.MAV.mavlinkv2 = true;
                Port.MAV.cs.rcoverridech1 = 1600;
                Port.MAV.cs.rcoverridech3 = 1400;
                Port.MAV.cs.rcoverridech9 = 1700;
                Port.MAV.cs.rcoverridech12 = 1300;

                // built with no link, so that it reads no configuration of the user's
                MAVLinkInterface linked = null;
                Joystick = new ReadingJoystick(() => linked);
                linked = Port;
                foreach (var channel in axes ?? new[] {1, 3, 9, 12})
                    Joystick.setChannel(channel, joystickaxis.ARx, false, 0);
                Joystick.manual_control = manual;

                Link.Up = open;
                Link.SenderExited = () => Exited;
                Sender = (MainV2) FormatterServices.GetUninitializedObject(typeof(MainV2));
                GC.SuppressFinalize(Sender);
                // the field's value when the app is up
                exited.SetValue(Sender, true);
                joystickOn = on;
                if (on)
                    Assert.IsTrue(Joystick.start(null), "the stand-in joystick did not start");
                this.present = present;
            }

            private readonly bool present;

            public bool Exited => (bool) exited.GetValue(Sender);

            /// <summary>Starts the sender thread, as the app does with the joystick page's Enable.</summary>
            public void Begin()
            {
                MainV2.comPort = Port;
                MainV2.joystick = this.present ? Joystick : null;
                // the field's value when the app is up
                exited.SetValue(Sender, true);
                send.Invoke(Sender, null);
            }

            /// <summary>What OnClosing does to the sender.</summary>
            public void Stop() => run.SetValue(Sender, false);

            public bool WaitForExit(int milliseconds) => SpinWait.SpinUntil(() => Exited, milliseconds);

            public bool WaitForDrive(int packets, int milliseconds)
            {
                return SpinWait.SpinUntil(() => Volatile.Read(ref Link.DrivePackets) >= packets, milliseconds);
            }

            public MethodInfo WaitMethod()
            {
                var method = typeof(MainV2).GetMethod("WaitForJoystickSend", Instance | BindingFlags.DeclaredOnly,
                    null, Type.EmptyTypes, null);
                Assert.IsNotNull(method, Main + ".WaitForJoystickSend() is not there: nothing makes OnClosing wait " +
                                         "for the sender thread");
                return method;
            }

            public TimeSpan Wait(MethodInfo method)
            {
                var watch = Stopwatch.StartNew();
                method.Invoke(Sender, null);
                return watch.Elapsed;
            }

            public volatile Thread ClearThread;
            public volatile Exception ClearFailure;

            /// <summary>
            /// At the sender's next read of BytesToWrite (it has built its packet, and writes next), another thread
            /// calls clearRCOverride, and the read waits for it for at most 500 ms.
            /// </summary>
            public void ClearAtTheNextRead()
            {
                int armed = 1;
                Link.OnBytesToWrite = () =>
                {
                    if (Interlocked.Exchange(ref armed, 0) == 1)
                    {
                        var clear = new Thread(() =>
                        {
                            try
                            {
                                Joystick.clearRCOverride();
                            }
                            catch (Exception e)
                            {
                                ClearFailure = e;
                            }
                        });
                        clear.Start();
                        // published once it is running: the test joins it
                        ClearThread = clear;
                        clear.Join(500);
                    }

                    return 0;
                };
            }

            public string Describe()
            {
                var writes = Link.Writes;
                return writes.Count + " writes (" + writes.Count(a => a.Kind == Kind.Drive) + " steering, " +
                       writes.Count(a => a.Kind == Kind.Release) + " release)";
            }

            public void Dispose()
            {
                try
                {
                    Link.Unstick.Set();
                    run.SetValue(Sender, false);
                    SpinWait.SpinUntil(() => Exited, 5000);
                    Joystick.enabled = false;
                    if (joystickOn)
                        Joystick.Stop();
                }
                finally
                {
                    MainV2.joystick = savedJoystick;
                    MainV2.comPort = savedPort;
                }
            }
        }

        private static List<Seen> Releases(List<Seen> writes) => writes.Where(a => a.Kind == Kind.Release).ToList();

        // J1: the steering stops with the release, which comes first

        private static void TheLastPacketIsTheReleaseAndTheSenderReportsExitAfterIt(bool manual)
        {
            using (var rig = new Rig(manual))
            {
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(5, 5000), "setup: the sender sent no steering: " + rig.Describe());

                rig.Stop();
                Assert.IsTrue(rig.WaitForExit(5000), "the sender did not exit within 5 seconds of the stop");
                bool enabled = rig.Joystick.enabled;
                bool ended = rig.Joystick.Ended;
                int atExit = rig.Link.Writes.Count;
                Thread.Sleep(300);
                var writes = rig.Link.Writes;

                int first = writes.FindIndex(a => a.Kind == Kind.Release);
                Assert.AreNotEqual(-1, first, "no release packet (RC_CHANNELS_OVERRIDE, channels 1-8 at 0) was " +
                                              "written after the stop: the vehicle keeps its last steering; " +
                                              rig.Describe());
                Assert.IsFalse(writes.Skip(first).Any(a => a.Kind == Kind.Drive),
                    "steering was written after the first release packet");
                Assert.AreEqual(Kind.Release, writes.Last(a => a.Rc.HasValue).Kind,
                    "the last RC_CHANNELS_OVERRIDE the vehicle got is not a release");
                Assert.IsFalse(Releases(writes).Any(a => a.SenderExited),
                    "a release was written when joysendThreadExited was already true");
                Assert.IsFalse(enabled, "the joystick is still enabled when the sender reports it exited");
                Assert.IsTrue(ended, "the joystick's reading thread is still running when the sender reports it exited");
                Assert.AreEqual(atExit, writes.Count, "something was written after the sender reported it exited");
            }
        }

        [TestMethod]
        public void ChannelOverride_TheLastPacketIsTheReleaseAndTheSenderReportsExitAfterIt()
        {
            TheLastPacketIsTheReleaseAndTheSenderReportsExitAfterIt(false);
        }

        [TestMethod]
        public void ManualControl_TheLastPacketIsTheReleaseAndTheSenderReportsExitAfterIt()
        {
            TheLastPacketIsTheReleaseAndTheSenderReportsExitAfterIt(true);
        }

        // J2: nothing to hand back, nothing sent

        [TestMethod]
        public void AJoystickNotEnabledSendsNothingAndTheSenderExits()
        {
            using (var rig = new Rig(on: false))
            {
                rig.Begin();
                Thread.Sleep(300);
                rig.Stop();

                Assert.IsTrue(rig.WaitForExit(5000), "the sender did not exit within 5 seconds of the stop");
                Assert.AreEqual(0, rig.Link.Writes.Count, "packets were written: " + rig.Describe());
            }
        }

        [TestMethod]
        public void NoJoystickSendsNothingAndTheSenderExits()
        {
            using (var rig = new Rig(present: false))
            {
                rig.Begin();
                Thread.Sleep(300);
                rig.Stop();

                Assert.IsTrue(rig.WaitForExit(5000), "the sender did not exit within 5 seconds of the stop");
                Assert.AreEqual(0, rig.Link.Writes.Count, "packets were written: " + rig.Describe());
            }
        }

        [TestMethod]
        public void AClosedLinkGetsNothingAndTheSenderExits()
        {
            using (var rig = new Rig(open: false))
            {
                rig.Begin();
                Thread.Sleep(300);
                rig.Stop();

                Assert.IsTrue(rig.WaitForExit(5000), "the sender did not exit within 5 seconds of the stop");
                Assert.AreEqual(0, rig.Link.Writes.Count, "packets were written: " + rig.Describe());
            }
        }

        // J3: a link that holds or fails the write

        [TestMethod]
        public void AStuckLinkHoldsTheWaitForAboutTwoSeconds()
        {
            using (var rig = new Rig())
            {
                var wait = rig.WaitMethod();
                rig.Link.Release = OnRelease.Stick;
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(3, 5000), "setup: the sender sent no steering: " + rig.Describe());

                rig.Stop();
                var took = rig.Wait(wait);

                Assert.IsTrue(took >= TimeSpan.FromSeconds(1.8) && took <= TimeSpan.FromSeconds(3.5),
                    "WaitForJoystickSend took " + took + ", not about 2 seconds");
                Assert.IsFalse(rig.Exited, "the sender was not held: the test proved nothing about the limit");
            }
        }

        [TestMethod]
        public void ALinkThatFailsTheWriteDoesNotStopTheSenderFromExiting()
        {
            using (var rig = new Rig())
            {
                rig.Link.Release = OnRelease.Throw;
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(3, 5000), "setup: the sender sent no steering: " + rig.Describe());

                rig.Stop();

                Assert.IsTrue(rig.WaitForExit(5000), "the sender did not exit within 5 seconds of the stop");
                Assert.IsTrue(Volatile.Read(ref rig.Link.ReleaseAttempts) > 0,
                    "the sender never tried to hand the channels back");
            }
        }

        [TestMethod]
        public void WithAnOrdinaryLinkTheWaitIsShortAndTheReleaseIsAlreadyWritten()
        {
            using (var rig = new Rig())
            {
                var wait = rig.WaitMethod();
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(3, 5000), "setup: the sender sent no steering: " + rig.Describe());

                rig.Stop();
                var took = rig.Wait(wait);
                var atReturn = rig.Link.Writes;
                Thread.Sleep(200);
                var later = rig.Link.Writes;

                Assert.IsTrue(took < TimeSpan.FromSeconds(1.5), "WaitForJoystickSend took " + took);
                Assert.IsTrue(rig.Exited, "the sender had not exited when the wait returned");
                Assert.IsTrue(atReturn.Any(a => a.Kind == Kind.Release),
                    "no release was written when the wait returned");
                Assert.AreEqual(atReturn.Count, later.Count, "packets were written after the wait returned");
            }
        }

        // J6: a release between the sender's read of the link and its write is still the last word

        private static void AReleaseBetweenTheSendersReadAndWriteIsTheLastWord(bool manual)
        {
            using (var rig = new Rig(manual))
            {
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(3, 5000), "setup: the sender sent no steering: " + rig.Describe());

                rig.ClearAtTheNextRead();
                Assert.IsTrue(SpinWait.SpinUntil(() => rig.ClearThread != null, 5000),
                    "setup: the sender never read BytesToWrite again");
                Assert.IsTrue(rig.ClearThread.Join(5000), "clearRCOverride did not return within 5 seconds");
                Thread.Sleep(300);
                var writes = rig.Link.Writes;

                Assert.IsNull(rig.ClearFailure, "clearRCOverride threw: " + rig.ClearFailure);
                int first = writes.FindIndex(a => a.Kind == Kind.Release);
                Assert.AreNotEqual(-1, first, "setup: clearRCOverride wrote no release: " + rig.Describe());
                Assert.IsFalse(writes.Skip(first).Any(a => a.Kind == Kind.Drive),
                    "a steering packet, built before the release, was written after it: the vehicle keeps it");
                Assert.AreEqual(Kind.Release, writes.Last(a => a.Rc.HasValue).Kind,
                    "the last RC_CHANNELS_OVERRIDE the vehicle got is not a release");
            }
        }

        [TestMethod]
        public void ChannelOverride_AReleaseBetweenTheSendersReadAndWriteIsTheLastWord()
        {
            AReleaseBetweenTheSendersReadAndWriteIsTheLastWord(false);
        }

        [TestMethod]
        public void ManualControl_AReleaseBetweenTheSendersReadAndWriteIsTheLastWord()
        {
            AReleaseBetweenTheSendersReadAndWriteIsTheLastWord(true);
        }

        // J7: a write that fails costs one packet of the release, not the rest

        [TestMethod]
        public void ClearRCOverride_AFailedFirstWriteLeavesTheOtherEightPackets()
        {
            using (var rig = new Rig(on: false))
            {
                rig.Link.Release = OnRelease.ThrowFirst;

                rig.Joystick.clearRCOverride();

                var packets = rig.Link.Writes.Where(a => a.Rc.HasValue).Select(a => a.Rc.Value).ToList();
                Assert.AreEqual(8, packets.Count, "the packets on the link after the first write failed");
                for (int i = 0; i < packets.Count; i++)
                    for (int channel = 1; channel <= 18; channel++)
                    {
                        // the 9 packets are 6 with the axes' channels at 65534, then 3 at 0; the first one is gone
                        int expected = (channel == 9 || channel == 12) && i < 5 ? 65534 : 0;
                        Assert.AreEqual(expected, (int) Channel(packets[i], channel),
                            "packet " + i + " of those that arrived, channel " + channel);
                    }
            }
        }

        // J8: closing while a release is being written waits for it

        [TestMethod]
        public void TheSenderDoesNotReportExitWhileAReleaseIsStillBeingWritten()
        {
            using (var rig = new Rig())
            {
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(3, 5000), "setup: the sender sent no steering: " + rig.Describe());

                // a release (Disable, or a lost joystick) held by the link at its first write
                rig.Link.Release = OnRelease.Stick;
                var clear = new Thread(() => rig.Joystick.clearRCOverride());
                clear.Start();
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref rig.Link.ReleaseAttempts) > 0, 5000),
                    "setup: the release never reached the link");

                rig.Stop();
                Thread.Sleep(500);
                bool exitedTooSoon = rig.Exited;
                rig.Link.Unstick.Set();

                Assert.IsFalse(exitedTooSoon,
                    "the sender reported it exited while a release was still being written: the app may close the link");
                Assert.IsTrue(rig.WaitForExit(2000), "the sender did not exit within 2 seconds of the release's end");
                int releases = Releases(rig.Link.Writes).Count;
                Assert.IsTrue(clear.Join(5000), "clearRCOverride did not return");
                Assert.AreEqual(9, releases, "release packets on the link when the sender reported it exited");
            }
        }

        // J4: the order in which the app closes

        private static MethodBase Method(string name)
        {
            var method = IlReader.Find(typeof(MainV2), name);
            Assert.IsNotNull(method, Main + "." + name + " is not there");
            return method;
        }

        [TestMethod]
        public void OnClosingWaitsForTheSenderAfterStoppingItAndBeforeTheViewsAndTheLinkGo()
        {
            var ops = IlOps.Of(Method("OnClosing"));

            int stop = IlOps.First(ops, a => a.Code == OpCodes.Stfld && IlOps.Names(a, Main, "joystickthreadrun"));
            Assert.AreNotEqual(-1, stop, "OnClosing no longer stops the sender (joystickthreadrun)");
            Assert.AreEqual(OpCodes.Ldc_I4_0, ops[stop - 1].Code, "OnClosing does not set joystickthreadrun to false");
            int wait = IlOps.First(ops, a => IlOps.Names(a, Main, "WaitForJoystickSend"));
            int views = IlOps.First(ops, a => IlOps.Names(a, Main, "MyView"));
            int close = IlOps.First(ops, a => a.Member is MethodBase && a.Member.Name == "Close" &&
                                              a.Member.DeclaringType?.FullName == "MissionPlanner.MAVLinkInterface");

            Assert.AreNotEqual(-1, wait, "OnClosing doesn't call MainV2.WaitForJoystickSend");
            Assert.AreNotEqual(-1, views, "OnClosing no longer touches MyView");
            Assert.AreNotEqual(-1, close, "OnClosing no longer closes the link (MAVLinkInterface.Close)");
            Assert.IsTrue(stop < wait, "OnClosing waits for the sender before it tells it to stop");
            Assert.IsTrue(wait < views, "OnClosing disposes the views before the wait for the sender");
            Assert.IsTrue(wait < close, "OnClosing closes the link before the wait for the sender");
            Assert.IsTrue(views < close, "OnClosing closes the link before it disposes the views");
        }

        [TestMethod]
        public void OnFormClosedWaitsForTheSenderBeforeItStopsAndDisposesTheJoystick()
        {
            var touched = IlReader.Touched(Method("OnFormClosed"));

            int wait = IlReader.First(touched, a => IlReader.Is(a, Main, "WaitForJoystickSend"));
            int stop = IlReader.First(touched, a => IlReader.Is(a, "MissionPlanner.Joystick.JoystickBase", "Stop"));
            int dispose = IlReader.First(touched,
                a => IlReader.Is(a, "MissionPlanner.Joystick.JoystickBase", "Dispose"));

            Assert.AreNotEqual(-1, wait, "OnFormClosed doesn't call MainV2.WaitForJoystickSend");
            Assert.AreNotEqual(-1, stop, "OnFormClosed doesn't call JoystickBase.Stop");
            Assert.AreNotEqual(-1, dispose, "OnFormClosed doesn't call JoystickBase.Dispose");
            Assert.IsTrue(wait < stop, "OnFormClosed stops the joystick before the wait for the sender");
            Assert.IsTrue(stop < dispose, "OnFormClosed disposes the joystick before it stops it");
        }

        // J5: what clearRCOverride sends

        private static List<MAVLink.mavlink_rc_channels_override_t> Cleared(params int[] axes)
        {
            using (var rig = new Rig(on: false, axes: axes))
            {
                rig.Joystick.clearRCOverride();
                return rig.Link.Writes.Where(a => a.Rc.HasValue).Select(a => a.Rc.Value).ToList();
            }
        }

        [TestMethod]
        public void ClearRCOverride_ReleasesTheExtraChannelsTheJoystickDrivesWith65534ThenZero()
        {
            var packets = Cleared(1, 3, 9, 12);

            Assert.AreEqual(9, packets.Count, "the number of packets");
            for (int i = 0; i < packets.Count; i++)
                for (int channel = 1; channel <= 18; channel++)
                {
                    int expected = (channel == 9 || channel == 12) && i < 6 ? 65534 : 0;
                    Assert.AreEqual(expected, (int) Channel(packets[i], channel),
                        "packet " + i + ", channel " + channel);
                }
        }

        [TestMethod]
        public void ClearRCOverride_SendsOnlyZeroWhenTheJoystickDrivesChannels1To8Only()
        {
            var packets = Cleared(1, 2, 3, 4, 8);

            Assert.AreEqual(9, packets.Count, "the number of packets");
            for (int i = 0; i < packets.Count; i++)
                for (int channel = 1; channel <= 18; channel++)
                    Assert.AreEqual(0, (int) Channel(packets[i], channel), "packet " + i + ", channel " + channel);
        }
    }
}
