using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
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
    public partial class JoystickReleaseTests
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

            // the next write, of whatever packet, waits (at most 20 seconds) until Unstick is set; Holding says it is in
            public volatile bool HoldNextWrite;
            public readonly ManualResetEventSlim Holding = new ManualResetEventSlim(false);
            // run at every read of IsOpen, on the thread that reads it
            public Action OnIsOpen;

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
                if (HoldNextWrite)
                {
                    HoldNextWrite = false;
                    Holding.Set();
                    Unstick.Wait(TimeSpan.FromSeconds(20));
                }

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
            public bool IsOpen
            {
                get
                {
                    OnIsOpen?.Invoke();
                    return Up;
                }
            }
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

            /// <summary>Makes the link the app's and the joystick its own, with no sender thread.</summary>
            public void Attach()
            {
                MainV2.comPort = Port;
                MainV2.joystick = this.present ? Joystick : null;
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
            /// At the sender's next read of IsOpen made outside the send lock and the link's write lock (it has built
            /// its packet, and takes the send lock next), another thread starts the release (clearRCOverride, or
            /// clearOf), and the sender is held until the link has the release's first packet, so the release is in
            /// the lock; if that takes over 5 seconds ClearFailure says so.
            /// </summary>
            public void ClearAtTheNextRead(Action clearOf = null)
            {
                int armed = 1;
                Link.OnIsOpen = () =>
                {
                    // a read inside sendPacket, with a lock the release needs held: holding it there would hold the
                    // release too, for 5 seconds, and fail the test for nothing
                    if (Monitor.IsEntered(Joystick.SendLock) || Monitor.IsEntered(Port.writelock))
                        return;
                    if (Interlocked.Exchange(ref armed, 0) != 1)
                        return;

                    var clear = new Thread(() =>
                    {
                        try
                        {
                            (clearOf ?? new Action(Joystick.clearRCOverride))();
                        }
                        catch (Exception e)
                        {
                            ClearFailure = e;
                        }
                    });
                    clear.Start();
                    // published once it is running: the test joins it
                    ClearThread = clear;
                    if (!SpinWait.SpinUntil(() => Link.Writes.Any(a => a.Kind == Kind.Release), 5000))
                        ClearFailure = ClearFailure ?? new TimeoutException(
                            "the release wrote no packet within 5 seconds, so the sender was held in vain");
                };
            }

            private readonly ManualResetEventSlim senderGoesOn = new ManualResetEventSlim(false);
            public volatile Exception OtherFailure;

            /// <summary>
            /// Leaves the sender with a steering packet built and waiting for the link's write lock: at its next read
            /// of IsOpen made outside the send lock and the write lock (the packet is built, it sends it next) the
            /// sender is held while another thread's packet (a HEARTBEAT) goes into a write the link holds until
            /// Unstick, with the write lock; then the sender goes on, and this returns once it is blocked there.
            /// Returns that other thread.
            /// </summary>
            public Thread SteeringWaitsForTheWriteLock()
            {
                var atRead = new ManualResetEventSlim(false);
                Thread sender = null;
                int armed = 1;
                int goneOn = 0;
                Link.OnIsOpen = () =>
                {
                    if (Monitor.IsEntered(Joystick.SendLock) || Monitor.IsEntered(Port.writelock))
                        return;
                    if (Interlocked.Exchange(ref armed, 0) != 1)
                        return;

                    sender = Thread.CurrentThread;
                    atRead.Set();
                    senderGoesOn.Wait(TimeSpan.FromSeconds(20));
                    Volatile.Write(ref goneOn, 1);
                };
                Assert.IsTrue(atRead.Wait(5000), "setup: the sender never read IsOpen again");
                Link.OnIsOpen = null;

                Link.HoldNextWrite = true;
                var other = new Thread(() =>
                {
                    try
                    {
                        Port.sendPacket(new MAVLink.mavlink_heartbeat_t(), Port.MAV.sysid, Port.MAV.compid);
                    }
                    catch (Exception e)
                    {
                        OtherFailure = e;
                    }
                }) {IsBackground = true};
                other.Start();
                Assert.IsTrue(Link.Holding.Wait(5000), "setup: the other packet never reached the link");

                senderGoesOn.Set();
                // after the read the only wait on the sender's way is the link's write lock
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref goneOn) == 1 &&
                                                       (sender.ThreadState & System.Threading.ThreadState
                                                           .WaitSleepJoin) != 0, 5000),
                    "setup: the sender, let go with its packet built, did not block on the link's write lock");
                return other;
            }

            /// <summary>The held write ends, then every packet waiting for it: the send lock comes free.</summary>
            public void AssertTheHeldWritesEnd(Thread other)
            {
                Link.Unstick.Set();
                Assert.IsTrue(other.Join(10000), "the other packet's write did not end");
                Assert.IsNull(OtherFailure, "the other packet threw: " + OtherFailure);
                Assert.IsTrue(Monitor.TryEnter(Joystick.SendLock, 10000), "the send lock is still held");
                Monitor.Exit(Joystick.SendLock);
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
                    senderGoesOn.Set();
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

        // D: Disconnect hands the channels back like Disable does, through MainV2.ReleaseJoystickFor(link)

        private static MethodInfo ReleaseFor()
        {
            var method = typeof(MainV2).GetMethod("ReleaseJoystickFor", BindingFlags.Static | BindingFlags.Public |
                                                                        BindingFlags.NonPublic, null,
                new[] {typeof(MAVLinkInterface)}, null);
            Assert.IsNotNull(method, Main + ".ReleaseJoystickFor(MAVLinkInterface) (static) is not there: " +
                                     "Disconnect leaves the joystick on");
            return method;
        }

        // the release the call started, still running if it outlasted the wait; null when there was nothing to release
        private static Task ReleaseJoystickFor(MAVLinkInterface link)
        {
            var method = ReleaseFor();
            try
            {
                return method.Invoke(null, new object[] {link}) as Task;
            }
            catch (TargetInvocationException e)
            {
                Assert.Fail("ReleaseJoystickFor threw " + e.InnerException);
                return null;
            }
        }

        // the number of times the joystick says it was enabled or disabled
        private sealed class Changes : IDisposable
        {
            private readonly JoystickBase joystick;
            public int Count;

            public Changes(JoystickBase joystick)
            {
                this.joystick = joystick;
                JoystickBase.EnabledChanged += Raised;
            }

            private void Raised(JoystickBase who)
            {
                if (who == joystick)
                    Interlocked.Increment(ref Count);
            }

            public void Dispose() => JoystickBase.EnabledChanged -= Raised;
        }

        private static void AssertTheRelease(List<Seen> writes)
        {
            var packets = writes.Where(a => a.Rc.HasValue).Select(a => a.Rc.Value).ToList();
            Assert.AreEqual(writes.Count, packets.Count, "something other than RC_CHANNELS_OVERRIDE was written");
            Assert.AreEqual(9, packets.Count, "the number of packets");
            for (int i = 0; i < packets.Count; i++)
                for (int channel = 1; channel <= 18; channel++)
                {
                    // as ClearRCOverride_ReleasesTheExtraChannels...: the axes' channels 9 and 12 at 65534 in the first 6
                    int expected = (channel == 9 || channel == 12) && i < 6 ? 65534 : 0;
                    Assert.AreEqual(expected, (int) Channel(packets[i], channel),
                        "packet " + i + ", channel " + channel);
                }
        }

        [TestMethod]
        public void ReleaseJoystickFor_TheLinkOfAnEnabledJoystickGetsTheNinePacketsOfDisableAndTheJoystickIsOff()
        {
            using (var rig = new Rig())
            using (var changes = new Changes(rig.Joystick))
            {
                ReleaseFor();
                rig.Attach();
                Assert.IsTrue(rig.Joystick.enabled, "setup: the joystick is not enabled");

                ReleaseJoystickFor(rig.Port);

                AssertTheRelease(rig.Link.Writes);
                Assert.IsFalse(rig.Joystick.enabled, "the joystick is still enabled");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times");
            }
        }

        // a smoke test: whether the sender is between its packets when the release comes is the thread schedule's;
        // the release against a packet already built is forced in the next test and in J6
        [TestMethod]
        public void ReleaseJoystickFor_WithTheSenderRunningNoSteeringFollowsTheFirstReleasePacket()
        {
            using (var rig = new Rig())
            {
                ReleaseFor();
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(3, 5000), "setup: the sender sent no steering: " + rig.Describe());

                ReleaseJoystickFor(rig.Port);
                Thread.Sleep(300);
                var writes = rig.Link.Writes;

                int first = writes.FindIndex(a => a.Kind == Kind.Release);
                Assert.AreNotEqual(-1, first, "no release packet was written: " + rig.Describe());
                Assert.IsFalse(writes.Skip(first).Any(a => a.Kind == Kind.Drive),
                    "steering was written after the first release packet");
                Assert.AreEqual(9, Releases(writes).Count, "release packets on the link");
                Assert.IsFalse(rig.Joystick.enabled, "the joystick is still enabled");
            }
        }

        private static void ReleaseWritesNothingAndChangesNothing(Rig rig, MAVLinkInterface link, bool enabledBefore)
        {
            using (var changes = new Changes(rig.Joystick))
            {
                ReleaseFor();
                rig.Attach();
                Assert.AreEqual(enabledBefore, rig.Joystick.enabled, "setup: the joystick's state");

                Assert.IsNull(ReleaseJoystickFor(link), "ReleaseJoystickFor returned a release where there was " +
                                                        "nothing to release");

                Assert.AreEqual(0, rig.Link.Writes.Count, "packets were written: " + rig.Describe());
                Assert.AreEqual(enabledBefore, rig.Joystick.enabled, "the joystick's enabled state changed");
                Assert.AreEqual(0, changes.Count, "EnabledChanged was raised");
            }
        }

        [TestMethod]
        public void ReleaseJoystickFor_NoJoystickWritesNothing()
        {
            using (var rig = new Rig(present: false))
                ReleaseWritesNothingAndChangesNothing(rig, rig.Port, true);
        }

        [TestMethod]
        public void ReleaseJoystickFor_AJoystickThatIsNotEnabledWritesNothing()
        {
            using (var rig = new Rig(on: false))
                ReleaseWritesNothingAndChangesNothing(rig, rig.Port, false);
        }

        [TestMethod]
        public void ReleaseJoystickFor_NoLinkWritesNothing()
        {
            using (var rig = new Rig())
                ReleaseWritesNothingAndChangesNothing(rig, null, true);
        }

        [TestMethod]
        public void ReleaseJoystickFor_ALinkThatIsNotTheJoysticksWritesNothingAndLeavesTheJoystickOn()
        {
            using (var rig = new Rig())
            {
                var otherLink = new RecordingLink();
                var other = new MAVLinkInterface {BaseStream = otherLink};

                ReleaseWritesNothingAndChangesNothing(rig, other, true);

                Assert.AreEqual(0, otherLink.Writes.Count, "packets were written to the other link");
            }
        }

        [TestMethod]
        public void ReleaseJoystickFor_AClosedPortWritesNothing()
        {
            using (var rig = new Rig(open: false))
                ReleaseWritesNothingAndChangesNothing(rig, rig.Port, true);
        }

        [TestMethod]
        public void ReleaseJoystickFor_AStuckLinkHoldsTheCallForAboutTwoSecondsAndThrowsNothing()
        {
            using (var rig = new Rig())
            {
                ReleaseFor();
                rig.Link.Release = OnRelease.Stick;
                rig.Attach();

                using (var changes = new Changes(rig.Joystick))
                {
                    var watch = Stopwatch.StartNew();
                    var release = ReleaseJoystickFor(rig.Port);
                    var took = watch.Elapsed;

                    Assert.IsTrue(took >= TimeSpan.FromSeconds(1.8) && took <= TimeSpan.FromSeconds(3.5),
                        "ReleaseJoystickFor took " + took + ", not about 2 seconds");
                    Assert.IsTrue(Volatile.Read(ref rig.Link.ReleaseAttempts) > 0,
                        "the release never reached the link: the test proved nothing about the limit");
                    Assert.IsFalse(rig.Joystick.enabled, "the joystick is still enabled when the call returned");
                    Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times when the call returned");

                    // the link comes free: the release it was in ends, and the joystick is off
                    rig.Link.Unstick.Set();
                    AssertTheReleaseEnds(release);
                    Assert.IsFalse(rig.Joystick.enabled, "the joystick is still enabled after the release ended");
                    // the wait gave the release up: the packets not yet sent are dropped, the one in the write ends
                    Assert.IsTrue(rig.Link.Writes.Count <= 1, rig.Link.Writes.Count + " packets reached the link, " +
                                                              "more than the one being written when it stuck");
                    Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times");
                }
            }
        }

        // waits (at most 10 seconds) for the release ReleaseJoystickFor left running to end: the task it returned
        // completes, so whatever that release does is done by then
        private static void AssertTheReleaseEnds(Task release)
        {
            Assert.IsNotNull(release, "ReleaseJoystickFor returned no task: nothing tells when the release it left " +
                                      "running ends, so what that release does later cannot be checked");
            Assert.AreEqual(0, Task.WaitAny(new[] {release}, 10000),
                "the release ReleaseJoystickFor left running did not end within 10 seconds (" + release.Status + ")");
            Assert.IsFalse(release.IsFaulted, "the release ReleaseJoystickFor left running threw: " + release.Exception);
        }

        [TestMethod]
        public void ReleaseJoystickFor_WithAPacketAlreadyBuiltTheReleaseIsStillTheLastWord()
        {
            using (var rig = new Rig())
            {
                ReleaseFor();
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(3, 5000), "setup: the sender sent no steering: " + rig.Describe());

                var release = ReleaseFor();
                var port = rig.Port;
                rig.ClearAtTheNextRead(() => release.Invoke(null, new object[] {port}));
                Assert.IsTrue(SpinWait.SpinUntil(() => rig.ClearThread != null, 5000),
                    "setup: the sender never read BytesToWrite again");
                Assert.IsTrue(rig.ClearThread.Join(5000), "ReleaseJoystickFor did not return within 5 seconds");
                Thread.Sleep(300);
                var writes = rig.Link.Writes;

                Assert.IsNull(rig.ClearFailure, "ReleaseJoystickFor threw: " + rig.ClearFailure);
                int first = writes.FindIndex(a => a.Kind == Kind.Release);
                Assert.AreNotEqual(-1, first, "setup: no release was written: " + rig.Describe());
                Assert.IsFalse(writes.Skip(first).Any(a => a.Kind == Kind.Drive),
                    "a steering packet, built before the release, was written after it: the vehicle keeps it");
                Assert.AreEqual(Kind.Release, writes.Last(a => a.Rc.HasValue).Kind,
                    "the last RC_CHANNELS_OVERRIDE the vehicle got is not a release");
            }
        }

        // two vehicles on two links; the joystick's own link (what its Interface says) is the one in current
        private sealed class TwoLinks : IDisposable
        {
            public readonly RecordingLink LinkOne = new RecordingLink();
            public readonly RecordingLink LinkTwo = new RecordingLink();
            public readonly MAVLinkInterface PortOne;
            public readonly MAVLinkInterface PortTwo;
            public readonly ReadingJoystick Joystick;
            public volatile MAVLinkInterface Current;
            private readonly MAVLinkInterface savedPort = MainV2.comPort;
            private readonly JoystickBase savedJoystick = MainV2.joystick;

            public TwoLinks()
            {
                PortOne = Vehicle(LinkOne, 11, 1600, 1700);
                PortTwo = Vehicle(LinkTwo, 22, 1500, 1800);
                // built with no link, so that it reads no configuration of the user's (as Rig does); the link comes after
                Joystick = new ReadingJoystick(() => Current);
                Current = PortOne;
                foreach (var channel in new[] {1, 3, 9, 12})
                    Joystick.setChannel(channel, joystickaxis.ARx, false, 0);
                Assert.IsTrue(Joystick.start(null), "the stand-in joystick did not start");
            }

            // a vehicle of its own id, and steering of its own that the app has set on it
            private static MAVLinkInterface Vehicle(RecordingLink link, uint sysid, short first, short ninth)
            {
                var port = new MAVLinkInterface {BaseStream = link};
                port.sysidcurrent = sysid;
                port.compidcurrent = 1;
                port.MAV.mavlinkv2 = true;
                port.MAV.cs.rcoverridech1 = first;
                port.MAV.cs.rcoverridech9 = ninth;
                return port;
            }

            public void Attach()
            {
                MainV2.comPort = PortOne;
                MainV2.joystick = Joystick;
            }

            public void Dispose()
            {
                try
                {
                    LinkOne.Unstick.Set();
                    LinkTwo.Unstick.Set();
                    Joystick.enabled = false;
                    Joystick.Stop();
                }
                finally
                {
                    MainV2.joystick = savedJoystick;
                    MainV2.comPort = savedPort;
                }
            }
        }

        [TestMethod]
        public void ReleaseJoystickFor_AReleaseThatOutlastsTheWaitStaysOnTheLinkItWasGivenWhenTheAppSwitchesLinks()
        {
            using (var two = new TwoLinks())
            using (var changes = new Changes(two.Joystick))
            {
                ReleaseFor();
                two.Attach();
                two.LinkOne.Release = OnRelease.Stick;

                // the wait ends with the release held in its first write, on link one
                var release = ReleaseJoystickFor(two.PortOne);
                Assert.IsTrue(Volatile.Read(ref two.LinkOne.ReleaseAttempts) > 0, "setup: the release never reached link one");
                Assert.IsFalse(two.Joystick.enabled, "the joystick is still enabled when the call returned");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times when the call returned");
                // link one is closed, and the app's link is another that is open
                two.LinkOne.Up = false;
                two.Current = two.PortTwo;
                MainV2.comPort = two.PortTwo;
                two.LinkOne.Unstick.Set();
                AssertTheReleaseEnds(release);

                Assert.AreEqual(0, two.LinkTwo.Writes.Count,
                    "the other vehicle's link got " + two.LinkTwo.Writes.Count + " packets of the release");
                Assert.AreEqual(1500, two.PortTwo.MAV.cs.rcoverridech1, "the other vehicle's channel 1 override");
                Assert.AreEqual(1800, two.PortTwo.MAV.cs.rcoverridech9, "the other vehicle's channel 9 override");
                Assert.IsTrue(two.LinkOne.Writes.Count <= 1, "packets that reached the first link: " + two.LinkOne.Writes.Count + ", more than the one being written when it stuck");
                Assert.IsFalse(two.Joystick.enabled, "the joystick is still enabled");
                // the one event is the wait's, when it gave the release up; the release it left says nothing
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times");
            }
        }

        // JoystickBase.ReleaseChannels(link, stop): the release's packets alone. Called by reflection, public or not,
        // so that the tests build against the code before it became public
        private static void ReleaseChannels(JoystickBase joystick, MAVLinkInterface link, CancellationToken stop)
        {
            var method = typeof(JoystickBase).GetMethod("ReleaseChannels", Instance, null,
                new[] {typeof(MAVLinkInterface), typeof(CancellationToken)}, null);
            Assert.IsNotNull(method, "JoystickBase.ReleaseChannels(MAVLinkInterface, CancellationToken) is not there: " +
                                     "a release cannot be kept on one link");
            Invoke(method, joystick, link, stop);
        }

        // JoystickBase.TurnOff(link), or TurnOff() where there is no TurnOff(link) yet
        private static void TurnOff(JoystickBase joystick, MAVLinkInterface link)
        {
            var withLink = typeof(JoystickBase).GetMethod("TurnOff", BindingFlags.Instance | BindingFlags.Public, null,
                new[] {typeof(MAVLinkInterface)}, null);
            if (withLink != null)
            {
                Invoke(withLink, joystick, link);
                return;
            }

            var bare = typeof(JoystickBase).GetMethod("TurnOff", BindingFlags.Instance | BindingFlags.Public, null,
                Type.EmptyTypes, null);
            Assert.IsNotNull(bare, "JoystickBase.TurnOff(MAVLinkInterface) is not there");
            Invoke(bare, joystick);
        }

        // what the method throws, not the reflection's wrapper
        private static void Invoke(MethodInfo method, object target, params object[] arguments)
        {
            try
            {
                method.Invoke(target, arguments);
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
        }

        // the app's 18 channel overrides on the link's vehicle (MAV.cs.rcoverridech1..18)
        private static string Overrides(MAVLinkInterface port)
        {
            var cs = port.MAV.cs;
            return string.Join(",", Enumerable.Range(1, 18)
                .Select(n => cs.GetType().GetField("rcoverridech" + n).GetValue(cs)));
        }

        // channel n's override set to first + n
        private static void SetOverrides(MAVLinkInterface port, short first)
        {
            var cs = port.MAV.cs;
            for (int n = 1; n <= 18; n++)
                cs.GetType().GetField("rcoverridech" + n).SetValue(cs, (short) (first + n));
        }

        private static readonly string NoOverrides = string.Join(",", Enumerable.Repeat(0, 18));

        [TestMethod]
        public void ReleaseChannelsOfALink_SendsTheNinePacketsToThatLinkWhateverTheJoysticksInterfaceSays()
        {
            using (var two = new TwoLinks())
            using (var changes = new Changes(two.Joystick))
            {
                // the joystick's own link is the other one
                two.Current = two.PortTwo;

                ReleaseChannels(two.Joystick, two.PortOne, CancellationToken.None);

                AssertTheRelease(two.LinkOne.Writes);
                Assert.IsTrue(two.LinkOne.Writes.All(a => a.Rc.Value.target_system == 11),
                    "a packet is not for the vehicle of the link it was sent on");
                Assert.AreEqual(0, two.LinkTwo.Writes.Count, "the other link got packets");
                // the packets alone: the overrides, the joystick's state and its event are TurnOff's
                Assert.AreEqual(1600, two.PortOne.MAV.cs.rcoverridech1, "the link's channel 1 override");
                Assert.AreEqual(1700, two.PortOne.MAV.cs.rcoverridech9, "the link's channel 9 override");
                Assert.AreEqual(1500, two.PortTwo.MAV.cs.rcoverridech1, "the other link's channel 1 override");
                Assert.AreEqual(1800, two.PortTwo.MAV.cs.rcoverridech9, "the other link's channel 9 override");
                Assert.IsTrue(two.Joystick.enabled, "the packets of the release turned the joystick off");
                Assert.AreEqual(0, changes.Count, "EnabledChanged was raised this many times");
            }
        }

        [TestMethod]
        public void ReleaseChannelsOfALink_AStopGivenBeforeTheCallDoesNothingAtAll()
        {
            using (var two = new TwoLinks())
            using (var changes = new Changes(two.Joystick))
            using (var stop = new CancellationTokenSource())
            {
                stop.Cancel();

                ReleaseChannels(two.Joystick, two.PortOne, stop.Token);

                Assert.AreEqual(0, two.LinkOne.Writes.Count, "packets reached the link although the stop was given first");
                Assert.AreEqual(0, two.LinkTwo.Writes.Count, "packets reached the other link");
                Assert.IsTrue(two.Joystick.enabled, "the release changed the joystick although it was stopped first");
                Assert.AreEqual(0, changes.Count, "EnabledChanged was raised this many times");
                Assert.AreEqual(1600, two.PortOne.MAV.cs.rcoverridech1, "the link's channel 1 override");
                Assert.AreEqual(1700, two.PortOne.MAV.cs.rcoverridech9, "the link's channel 9 override");
            }
        }

        // a thread other than the test's holds the joystick's send lock now (a probe: it never waits for the lock)
        private static bool SendLockHeldElsewhere(JoystickBase joystick)
        {
            if (!Monitor.TryEnter(joystick.SendLock, 0))
                return true;
            Monitor.Exit(joystick.SendLock);
            return false;
        }

        // D9: the release waits for the link's write lock while the app reconnects the same MAVLinkInterface
        [TestMethod]
        public void ReleaseJoystickFor_AReleaseWaitingForTheWriteLockSendsNothingToTheStreamGivenAfterIt()
        {
            using (var two = new TwoLinks())
            using (var changes = new Changes(two.Joystick))
            {
                ReleaseFor();
                two.Attach();
                // another packet of the link is in its write, holding the link's write lock
                two.LinkOne.HoldNextWrite = true;
                Exception failure = null;
                var other = new Thread(() =>
                {
                    try
                    {
                        two.PortOne.sendPacket(new MAVLink.mavlink_heartbeat_t(), two.PortOne.MAV.sysid,
                            two.PortOne.MAV.compid);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                });
                other.Start();
                Assert.IsTrue(two.LinkOne.Holding.Wait(5000), "setup: the other packet never reached the link");

                // the release's first packet waits for the write lock; the wait gives it up after about 2 seconds. The
                // call runs on a thread of its own, so that the test sees the release in the lock before that
                var method = ReleaseFor();
                Exception callFailure = null;
                Task release = null;
                TimeSpan took = TimeSpan.Zero;
                var watch = Stopwatch.StartNew();
                var call = new Thread(() =>
                {
                    try
                    {
                        release = method.Invoke(null, new object[] {two.PortOne}) as Task;
                        took = watch.Elapsed;
                    }
                    catch (Exception e)
                    {
                        callFailure = e;
                    }
                }) {IsBackground = true};
                try
                {
                    call.Start();
                    // nothing else takes the send lock here: held, it is the pool thread's release, past its stop check
                    // and waiting for the write lock the other packet's write holds, well before the wait's 2 seconds
                    bool held = SpinWait.SpinUntil(() => SendLockHeldElsewhere(two.Joystick), 1500);
                    var seen = watch.Elapsed;
                    Assert.IsTrue(held && seen < TimeSpan.FromSeconds(1.8),
                        "setup: the release was not seen holding the send lock in time (held: " + held + ", at " +
                        seen + " into the call): the wait could give it up before it ever waited for the write lock");
                    Assert.IsTrue(other.IsAlive, "setup: the other packet's write had ended: the write lock was free");
                    Assert.AreEqual(0, two.LinkOne.Writes.Count, "setup: the link got packets while its write was held");
                    Assert.IsTrue(call.Join(8000), "ReleaseJoystickFor did not return within 8 seconds");
                }
                finally
                {
                    call.Join(5000);
                }

                Assert.IsNull(callFailure, "ReleaseJoystickFor threw " + callFailure);
                Assert.IsTrue(took >= TimeSpan.FromSeconds(1.8) && took <= TimeSpan.FromSeconds(3.5),
                    "ReleaseJoystickFor took " + took + ", not about 2 seconds");
                Assert.IsFalse(two.Joystick.enabled, "the joystick is still enabled when the call returned");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times when the call returned");

                // the app reconnects: the same object, a new stream, open
                two.PortOne.BaseStream = two.LinkTwo;
                two.LinkOne.Unstick.Set();
                Assert.IsTrue(other.Join(10000), "the other packet's write did not end");
                AssertTheReleaseEnds(release);

                Assert.IsNull(failure, "the other packet threw: " + failure);
                Assert.AreEqual(0, two.LinkTwo.Writes.Count(a => a.Rc.HasValue),
                    "the stream given after the wait got RC_CHANNELS_OVERRIDE packets of the release");
                Assert.IsFalse(two.Joystick.enabled, "the joystick is still enabled");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times in all");
            }
        }

        // D11: the release cannot even start (the send lock is held elsewhere): the call gives it up after about 2
        // seconds with the joystick off (off at once: D16), and the late release, once it has the lock, sends nothing
        [TestMethod]
        public void ReleaseJoystickFor_WithTheSendLockHeldElsewhereReturnsAfterAboutTwoSecondsAndTheLateReleaseSendsNothing()
        {
            using (var two = new TwoLinks())
            using (var changes = new Changes(two.Joystick))
            {
                ReleaseFor();
                two.Attach();

                // the lock is held by ANOTHER thread: a monitor is reentrant, so the test's own thread would
                // get through a TurnOff() that wrongly took SendLock
                var holding = new ManualResetEventSlim(false);
                var letGo = new ManualResetEventSlim(false);
                var holder = new Thread(() =>
                {
                    lock (two.Joystick.SendLock)
                    {
                        holding.Set();
                        letGo.Wait(30000);
                    }
                });
                // the call runs on its own thread too, so a call that hangs fails the test and does not hang the run
                Exception failure = null;
                TimeSpan took = TimeSpan.Zero;
                Task release = null;
                var call = new Thread(() =>
                {
                    try
                    {
                        var watch = Stopwatch.StartNew();
                        release = ReleaseFor().Invoke(null, new object[] {two.PortOne}) as Task;
                        took = watch.Elapsed;
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                });
                holder.IsBackground = true;
                call.IsBackground = true;
                try
                {
                    holder.Start();
                    Assert.IsTrue(holding.Wait(5000), "setup: the other thread never took the send lock");
                    call.Start();
                    Assert.IsTrue(call.Join(8000),
                        "ReleaseJoystickFor did not return within 8 seconds with the send lock held elsewhere");

                    Assert.IsNull(failure, "ReleaseJoystickFor threw " + failure);
                    Assert.IsTrue(took >= TimeSpan.FromSeconds(1.8) && took <= TimeSpan.FromSeconds(3.5),
                        "ReleaseJoystickFor took " + took + ", not about 2 seconds");
                    Assert.IsFalse(two.Joystick.enabled, "the joystick is still enabled when the wait returned");
                    Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times when the wait returned");
                }
                finally
                {
                    letGo.Set();
                    holder.Join(5000);
                    call.Join(5000);
                }

                // the late release has the lock now: what it does is done once the task the call returned ends
                AssertTheReleaseEnds(release);

                Assert.AreEqual(0, two.LinkOne.Writes.Count, "the late release wrote packets");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times in all");
                Assert.IsFalse(two.Joystick.enabled, "the joystick is enabled again");
            }
        }

        [TestMethod]
        public void ReleaseChannelsOfALink_AStopGivenWhileItIsInItsFirstWriteLetsNoMorePacketsOut()
        {
            using (var two = new TwoLinks())
            using (var changes = new Changes(two.Joystick))
            using (var stop = new CancellationTokenSource())
            {
                // the first write waits until the link is let go: the stop comes while the release is in it
                two.LinkOne.Release = OnRelease.Stick;
                Exception failure = null;
                var call = new Thread(() =>
                {
                    try
                    {
                        ReleaseChannels(two.Joystick, two.PortOne, stop.Token);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                });
                call.Start();
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref two.LinkOne.ReleaseAttempts) > 0, 5000),
                    "setup: the release never reached the link");

                stop.Cancel();
                two.LinkOne.Unstick.Set();
                Assert.IsTrue(call.Join(10000), "the release did not end within 10 seconds of the link coming free");

                Assert.IsNull(failure, "the release threw: " + failure);
                Assert.IsTrue(two.LinkOne.Writes.Count <= 1,
                    two.LinkOne.Writes.Count + " packets reached the link, more than the one being written at the stop");
                // the packets alone: the overrides, the joystick's state and its event are TurnOff's
                Assert.AreEqual(1600, two.PortOne.MAV.cs.rcoverridech1, "the link's channel 1 override");
                Assert.AreEqual(1700, two.PortOne.MAV.cs.rcoverridech9, "the link's channel 9 override");
                Assert.IsTrue(two.Joystick.enabled, "the packets of the release turned the joystick off");
                Assert.AreEqual(0, changes.Count, "EnabledChanged was raised this many times");
            }
        }

        // D12: no stop at all; the link is given another stream while the release is under way (the stream check alone)
        [TestMethod]
        public void ReleaseChannelsOfALink_AStreamGivenToTheLinkDuringTheReleaseGetsNothing()
        {
            using (var two = new TwoLinks())
            using (var changes = new Changes(two.Joystick))
            {
                two.LinkOne.Release = OnRelease.Stick;
                Exception failure = null;
                var call = new Thread(() =>
                {
                    try
                    {
                        ReleaseChannels(two.Joystick, two.PortOne, CancellationToken.None);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                });
                call.IsBackground = true;
                call.Start();
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref two.LinkOne.ReleaseAttempts) > 0, 5000),
                    "setup: the release never reached the link");

                // the app reconnects: the same object, a new stream, open; then the first write ends
                two.PortOne.BaseStream = two.LinkTwo;
                two.LinkOne.Unstick.Set();
                Assert.IsTrue(call.Join(10000), "the release did not end within 10 seconds of the link coming free");

                Assert.IsNull(failure, "the release threw: " + failure);
                Assert.AreEqual(0, two.LinkTwo.Writes.Count(a => a.Rc.HasValue),
                    "the stream given during the release got RC_CHANNELS_OVERRIDE packets of it");
                Assert.IsTrue(two.LinkOne.Writes.Count <= 1,
                    two.LinkOne.Writes.Count + " packets reached the first stream, more than the one being written");
                // the packets alone: the overrides, the joystick's state and its event are TurnOff's
                Assert.AreEqual(1600, two.PortOne.MAV.cs.rcoverridech1, "the link's channel 1 override");
                Assert.AreEqual(1700, two.PortOne.MAV.cs.rcoverridech9, "the link's channel 9 override");
                Assert.IsTrue(two.Joystick.enabled, "the packets of the release turned the joystick off");
                Assert.AreEqual(0, changes.Count, "EnabledChanged was raised this many times");
            }
        }

        // D13, D14: the sender's steering packet, built before a Disconnect whose release outlasted the wait, waits
        // for the link's write lock while the app reconnects the same MAVLinkInterface; when the lock comes free the
        // new stream gets nothing of the joystick's
        private static void ASteeringPacketWaitingForTheWriteLockGoesNotIntoTheStreamGivenAfterTheWait(bool manual)
        {
            using (var rig = new Rig(manual))
            {
                ReleaseFor();
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(3, 5000), "setup: the sender sent no steering: " + rig.Describe());
                var other = rig.SteeringWaitsForTheWriteLock();

                var watch = Stopwatch.StartNew();
                var release = ReleaseJoystickFor(rig.Port);
                var took = watch.Elapsed;
                Assert.IsTrue(took >= TimeSpan.FromSeconds(1.8) && took <= TimeSpan.FromSeconds(3.5),
                    "setup: ReleaseJoystickFor took " + took + ", not about 2 seconds: the release was not held");

                // the app reconnects: the same object, a new stream, open; then the link's write lock comes free
                var fresh = new RecordingLink();
                rig.Port.BaseStream = fresh;
                rig.AssertTheHeldWritesEnd(other);
                // the late release has the send lock next: what it lets through is written once its task ends
                AssertTheReleaseEnds(release);
                var writes = fresh.Writes;

                Assert.AreEqual(0, writes.Count(a => a.Kind == Kind.Drive && !a.Rc.HasValue),
                    "the stream given after the wait got MANUAL_CONTROL packets: " + writes.Count + " writes");
                Assert.AreEqual(0, writes.Count(a => a.Rc.HasValue),
                    "the stream given after the wait got RC_CHANNELS_OVERRIDE packets: " +
                    writes.Count(a => a.Kind == Kind.Drive) + " steering, " +
                    writes.Count(a => a.Kind == Kind.Release) + " release");
            }
        }

        [TestMethod]
        public void ChannelOverride_ReleaseJoystickFor_ASteeringPacketWaitingForTheWriteLockGoesNotIntoTheStreamGivenAfterTheWait()
        {
            ASteeringPacketWaitingForTheWriteLockGoesNotIntoTheStreamGivenAfterTheWait(false);
        }

        [TestMethod]
        public void ManualControl_ReleaseJoystickFor_ASteeringPacketWaitingForTheWriteLockGoesNotIntoTheStreamGivenAfterTheWait()
        {
            ASteeringPacketWaitingForTheWriteLockGoesNotIntoTheStreamGivenAfterTheWait(true);
        }

        // D15: the joystick is turned off (no Disconnect, the same stream) while a steering packet the sender built
        // waits for the link's write lock: when the lock comes free that packet is not written
        [TestMethod]
        public void TurnOff_ASteeringPacketWaitingForTheWriteLockIsNotWritten()
        {
            using (var rig = new Rig())
            {
                rig.Begin();
                Assert.IsTrue(rig.WaitForDrive(3, 5000), "setup: the sender sent no steering: " + rig.Describe());
                var other = rig.SteeringWaitsForTheWriteLock();
                int before = rig.Link.Writes.Count(a => a.Kind == Kind.Drive);

                // on its own thread: a TurnOff that wrongly waited for a lock fails the test and does not hang it
                Exception failure = null;
                var off = new Thread(() =>
                {
                    try
                    {
                        TurnOff(rig.Joystick, rig.Port);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                }) {IsBackground = true};
                off.Start();
                Assert.IsTrue(off.Join(5000), "TurnOff did not return within 5 seconds with a packet waiting to be written");
                Assert.IsNull(failure, "TurnOff threw: " + failure);
                Assert.IsFalse(rig.Joystick.enabled, "setup: TurnOff left the joystick enabled");

                rig.AssertTheHeldWritesEnd(other);
                // what the sender lets through shows within this time
                SpinWait.SpinUntil(() => rig.Link.Writes.Count(a => a.Kind == Kind.Drive) > before, 1500);

                Assert.AreEqual(before, rig.Link.Writes.Count(a => a.Kind == Kind.Drive),
                    "steering packets written after TurnOff: the one that waited for the write lock went out");
            }
        }

        // D16: with the send lock held elsewhere, the call turns the joystick off at once, not when its wait ends, and
        // what the late release finds is not changed by it
        [TestMethod]
        public void ReleaseJoystickFor_WithTheSendLockHeldElsewhereTurnsTheJoystickOffAtOnceAndTheLateReleaseChangesNothing()
        {
            using (var rig = new Rig())
            using (var changes = new Changes(rig.Joystick))
            {
                ReleaseFor();
                rig.Attach();
                SetOverrides(rig.Port, 1500);
                Assert.IsTrue(rig.Joystick.enabled, "setup: the joystick is not enabled");

                // held by ANOTHER thread: a monitor is reentrant
                var holding = new ManualResetEventSlim(false);
                var letGo = new ManualResetEventSlim(false);
                var holder = new Thread(() =>
                {
                    lock (rig.Joystick.SendLock)
                    {
                        holding.Set();
                        letGo.Wait(30000);
                    }
                }) {IsBackground = true};
                Exception failure = null;
                Task release = null;
                var call = new Thread(() =>
                {
                    try
                    {
                        release = ReleaseFor().Invoke(null, new object[] {rig.Port}) as Task;
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                }) {IsBackground = true};
                string again = null;
                try
                {
                    holder.Start();
                    Assert.IsTrue(holding.Wait(5000), "setup: the other thread never took the send lock");
                    call.Start();
                    SpinWait.SpinUntil(() => !rig.Joystick.enabled && Overrides(rig.Port) == NoOverrides &&
                                             Volatile.Read(ref changes.Count) >= 1, 500);
                    bool waiting = call.IsAlive;

                    Assert.IsTrue(waiting, "setup: the call returned within 500 ms: it did not wait for the release");
                    Assert.IsFalse(rig.Joystick.enabled,
                        "500 ms into the call, which still waits for the release, the joystick is still enabled");
                    Assert.AreEqual(NoOverrides, Overrides(rig.Port),
                        "500 ms into the call, the channel overrides 1-18 are not 0");
                    Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times in the first 500 ms");

                    Assert.IsTrue(call.Join(8000),
                        "ReleaseJoystickFor did not return within 8 seconds with the send lock held elsewhere");
                    Assert.IsNull(failure, "ReleaseJoystickFor threw " + failure);

                    // the app turns the joystick on again, and steers, before the lock comes free
                    rig.Joystick.enabled = true;
                    SetOverrides(rig.Port, 1600);
                    again = Overrides(rig.Port);
                }
                finally
                {
                    letGo.Set();
                    holder.Join(5000);
                    call.Join(5000);
                }

                // the late release has the lock now: what it does is done once the task the call returned ends
                AssertTheReleaseEnds(release);

                Assert.AreEqual(0, rig.Link.Writes.Count, "the late release wrote packets: " + rig.Describe());
                Assert.IsTrue(rig.Joystick.enabled, "the late release turned the joystick off again");
                Assert.AreEqual(again, Overrides(rig.Port), "the late release changed the channel overrides");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times in all");
            }
        }

        // D17: ReleaseChannels sends the nine packets and nothing else: the joystick stays on, the overrides stay
        [TestMethod]
        public void ReleaseChannels_SendsTheNinePacketsAndLeavesTheJoystickAndTheOverridesAsTheyWere()
        {
            using (var rig = new Rig())
            using (var changes = new Changes(rig.Joystick))
            {
                SetOverrides(rig.Port, 1500);
                string before = Overrides(rig.Port);
                Assert.IsTrue(rig.Joystick.enabled, "setup: the joystick is not enabled");

                ReleaseChannels(rig.Joystick, rig.Port, CancellationToken.None);

                AssertTheRelease(rig.Link.Writes);
                Assert.IsTrue(rig.Joystick.enabled, "ReleaseChannels turned the joystick off");
                Assert.AreEqual(before, Overrides(rig.Port), "ReleaseChannels changed the channel overrides 1-18");
                Assert.AreEqual(0, changes.Count, "EnabledChanged was raised this many times");
            }
        }

        // D18: clearRCOverride (Disable, a lost joystick, closing) with the send lock held by another thread, on a
        // thread of its own that waits for the lock
        private sealed class ClearWaitingForTheSendLock : IDisposable
        {
            private readonly ManualResetEventSlim holding = new ManualResetEventSlim(false);
            private readonly ManualResetEventSlim letGo = new ManualResetEventSlim(false);
            private readonly Thread holder;
            private readonly Thread call;
            private Exception failure;

            public ClearWaitingForTheSendLock(JoystickBase joystick)
            {
                // held by ANOTHER thread: a monitor is reentrant
                holder = new Thread(() =>
                {
                    lock (joystick.SendLock)
                    {
                        holding.Set();
                        letGo.Wait(30000);
                    }
                }) {IsBackground = true};
                holder.Start();
                Assert.IsTrue(holding.Wait(5000), "setup: the other thread never took the send lock");

                call = new Thread(() =>
                {
                    try
                    {
                        joystick.clearRCOverride();
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                }) {IsBackground = true};
                call.Start();
            }

            public bool Running => call.IsAlive;

            // blocked: with the lock held elsewhere, the lock is what it waits for
            public bool Blocked => (call.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0;

            /// <summary>The lock comes free, and the call is joined (at most 10 seconds).</summary>
            public void LetGo()
            {
                letGo.Set();
                Assert.IsTrue(call.Join(10000), "clearRCOverride did not return within 10 seconds of the send lock " +
                                                "coming free");
                Assert.IsNull(failure, "clearRCOverride threw: " + failure);
            }

            public void Dispose()
            {
                letGo.Set();
                holder.Join(5000);
                call.Join(5000);
            }
        }

        // a joystick that is on, with no reading thread and no sender: every write on the link is the test's
        private static Rig OnWithNoThreads()
        {
            var rig = new Rig(on: false);
            rig.Joystick.enabled = true;
            SetOverrides(rig.Port, 1500);
            return rig;
        }

        // in the first 500 ms of a clearRCOverride waiting for the send lock, the joystick is already off; then the
        // call is blocked on the lock (at most 5 seconds), with the link and its stream read
        private static void AssertOffAtOnceWhileItWaits(Rig rig, Changes changes, ClearWaitingForTheSendLock clear)
        {
            SpinWait.SpinUntil(() => !rig.Joystick.enabled && Overrides(rig.Port) == NoOverrides &&
                                     Volatile.Read(ref changes.Count) >= 1, 500);
            bool waiting = clear.Running;

            Assert.IsTrue(waiting, "clearRCOverride returned within 500 ms with the send lock held elsewhere: it " +
                                   "did not wait for the lock");
            Assert.IsFalse(rig.Joystick.enabled,
                "500 ms into clearRCOverride, which still waits for the send lock, the joystick is still enabled");
            Assert.AreEqual(NoOverrides, Overrides(rig.Port),
                "500 ms into clearRCOverride, which still waits for the send lock, the channel overrides 1-18 are not 0");
            Assert.AreEqual(1, changes.Count,
                "EnabledChanged was raised this many times in the first 500 ms of clearRCOverride");
            Assert.AreEqual(0, rig.Link.Writes.Count, "clearRCOverride wrote with the send lock held elsewhere: " +
                                                      rig.Describe());
            Assert.IsTrue(SpinWait.SpinUntil(() => clear.Blocked, 5000),
                "setup: clearRCOverride, the joystick off, never blocked on the send lock");
        }

        // D18a: turned on again while the call waits: the call, once it has the lock, leaves it all as it is
        [TestMethod]
        public void ClearRCOverride_WithTheSendLockHeldElsewhereTurnsTheJoystickOffAtOnceAndSendsNothingOnceItIsOnAgain()
        {
            using (var rig = OnWithNoThreads())
            using (var changes = new Changes(rig.Joystick))
            using (var clear = new ClearWaitingForTheSendLock(rig.Joystick))
            {
                AssertOffAtOnceWhileItWaits(rig, changes, clear);

                // the app turns the joystick on again, and steers, before the lock comes free
                rig.Joystick.enabled = true;
                SetOverrides(rig.Port, 1600);
                string again = Overrides(rig.Port);
                clear.LetGo();

                Assert.AreEqual(0, rig.Link.Writes.Count, "clearRCOverride, once it had the lock, wrote packets to " +
                                                          "a joystick on again: " + rig.Describe());
                Assert.IsTrue(rig.Joystick.enabled, "clearRCOverride, once it had the lock, turned the joystick off again");
                Assert.AreEqual(again, Overrides(rig.Port),
                    "clearRCOverride, once it had the lock, changed the channel overrides");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times in all");
            }
        }

        // D18b: the link is given another stream while the call waits: neither stream gets a packet of it
        [TestMethod]
        public void ClearRCOverride_WithTheSendLockHeldElsewhereSendsNothingToTheStreamTheLinkIsGivenMeanwhile()
        {
            using (var rig = OnWithNoThreads())
            using (var changes = new Changes(rig.Joystick))
            using (var clear = new ClearWaitingForTheSendLock(rig.Joystick))
            {
                AssertOffAtOnceWhileItWaits(rig, changes, clear);

                // the app reconnects: the same object, a new stream, open; then the lock comes free
                var fresh = new RecordingLink();
                rig.Port.BaseStream = fresh;
                clear.LetGo();

                Assert.AreEqual(0, fresh.Writes.Count, "the stream given while clearRCOverride waited got " +
                                                       fresh.Writes.Count + " packets of it");
                Assert.AreEqual(0, rig.Link.Writes.Count, "the stream the link had when clearRCOverride was called " +
                                                          "got packets after the link was given another: " +
                                                          rig.Describe());
                Assert.IsFalse(rig.Joystick.enabled, "the joystick is enabled again");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times in all");
            }
        }

        // D18c: nothing changes while the call waits: once the lock comes free the link gets the whole release
        [TestMethod]
        public void ClearRCOverride_WithTheSendLockHeldElsewhereSendsTheNinePacketsOnceTheLockComesFree()
        {
            using (var rig = OnWithNoThreads())
            using (var changes = new Changes(rig.Joystick))
            using (var clear = new ClearWaitingForTheSendLock(rig.Joystick))
            {
                Assert.IsTrue(SpinWait.SpinUntil(() => clear.Blocked, 5000),
                    "setup: clearRCOverride never blocked on the send lock");
                Assert.AreEqual(0, rig.Link.Writes.Count, "clearRCOverride wrote with the send lock held elsewhere: " +
                                                          rig.Describe());
                clear.LetGo();

                AssertTheRelease(rig.Link.Writes);
                Assert.IsFalse(rig.Joystick.enabled, "the joystick is still enabled after clearRCOverride");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times");
            }
        }

        // T6-1: clearRCOverride on a thread of its own, its first packet waiting for the link's write lock: another
        // packet (a HEARTBEAT) is in a write the link holds until LetGo, with the write lock
        private sealed class ClearWaitingForTheWriteLock : IDisposable
        {
            private readonly Rig rig;
            private readonly Thread other;
            private readonly Thread call;
            private Exception otherFailure;
            private Exception failure;

            public ClearWaitingForTheWriteLock(Rig rig)
            {
                this.rig = rig;
                rig.Link.HoldNextWrite = true;
                other = new Thread(() =>
                {
                    try
                    {
                        rig.Port.sendPacket(new MAVLink.mavlink_heartbeat_t(), rig.Port.MAV.sysid, rig.Port.MAV.compid);
                    }
                    catch (Exception e)
                    {
                        otherFailure = e;
                    }
                }) {IsBackground = true};
                other.Start();
                Assert.IsTrue(rig.Link.Holding.Wait(5000), "setup: the other packet never reached the link");

                call = new Thread(() =>
                {
                    try
                    {
                        rig.Joystick.clearRCOverride();
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                }) {IsBackground = true};
                call.Start();
            }

            /// <summary>
            /// The call holds the send lock and, after that, is blocked (at most 5 seconds); the other packet is still in
            /// its write and the link has no packet of the release. Nothing else takes the send lock here, and inside
            /// it, with no packet written, the only wait is for the link's write lock: the call is past its check of
            /// enabled under the send lock, with its first packet waiting for the write lock.
            /// </summary>
            public void AssertItWaitsForTheWriteLock()
            {
                // in this order: once the call has the send lock it keeps it until it returns
                Assert.IsTrue(SpinWait.SpinUntil(() => SendLockHeldElsewhere(rig.Joystick) &&
                                                       (call.ThreadState & System.Threading.ThreadState
                                                           .WaitSleepJoin) != 0, 5000),
                    "setup: clearRCOverride never blocked with the send lock held");
                Assert.IsTrue(other.IsAlive, "setup: the other packet's write had ended: the write lock was free");
                Assert.AreEqual(0, rig.Link.Writes.Count(a => a.Rc.HasValue),
                    "setup: clearRCOverride wrote with the write lock held elsewhere: " + rig.Describe());
                Assert.IsFalse(rig.Joystick.enabled, "setup: the joystick is still enabled while clearRCOverride waits");
            }

            /// <summary>The held write ends, and both threads are joined (at most 10 seconds each).</summary>
            public void LetGo()
            {
                rig.Link.Unstick.Set();
                Assert.IsTrue(other.Join(10000), "the other packet's write did not end");
                Assert.IsNull(otherFailure, "the other packet threw: " + otherFailure);
                Assert.IsTrue(call.Join(10000), "clearRCOverride did not return within 10 seconds of the link's " +
                                                "write lock coming free");
                Assert.IsNull(failure, "clearRCOverride threw: " + failure);
            }

            public void Dispose()
            {
                rig.Link.Unstick.Set();
                other.Join(5000);
                call.Join(5000);
            }
        }

        // T6-1: turned on again while the release's first packet waits for the write lock: that packet and the rest are
        // not written
        [TestMethod]
        public void ClearRCOverride_WithItsFirstPacketWaitingForTheWriteLockSendsNothingOnceTheJoystickIsOnAgain()
        {
            using (var rig = OnWithNoThreads())
            using (var changes = new Changes(rig.Joystick))
            using (var clear = new ClearWaitingForTheWriteLock(rig))
            {
                clear.AssertItWaitsForTheWriteLock();

                // the app turns the joystick on again (Enable) before the link's write lock comes free
                rig.Joystick.enabled = true;
                clear.LetGo();

                int released = rig.Link.Writes.Count(a => a.Rc.HasValue);
                Assert.AreEqual(0, released, "clearRCOverride, its first packet waiting for the link's write lock " +
                                             "when the joystick was turned on again, wrote " + released +
                                             " release packets after that: " + rig.Describe());
                Assert.IsTrue(rig.Joystick.enabled, "clearRCOverride turned the joystick off again");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times in all");
            }
        }

        // T6-1, the control: nothing changes while the first packet waits for the write lock: once the lock comes free
        // the link gets the whole release
        [TestMethod]
        public void ClearRCOverride_WithItsFirstPacketWaitingForTheWriteLockSendsTheNinePacketsOnceTheLockComesFree()
        {
            using (var rig = OnWithNoThreads())
            using (var changes = new Changes(rig.Joystick))
            using (var clear = new ClearWaitingForTheWriteLock(rig))
            {
                clear.AssertItWaitsForTheWriteLock();
                clear.LetGo();

                // the HEARTBEAT that held the write lock aside
                AssertTheRelease(rig.Link.Writes.Where(a => a.Rc.HasValue).ToList());
                Assert.IsFalse(rig.Joystick.enabled, "the joystick is still enabled after clearRCOverride");
                Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times");
            }
        }

        // T6-2: a handler of EnabledChanged that changes the link once, when the joystick says it is off. TurnOff raises
        // it on the calling thread before the release is started: after ReleaseJoystickFor has read the link, before
        // the release writes anything. Removed when disposed
        private sealed class ChangedAsItTurnsOff : IDisposable
        {
            private readonly JoystickBase joystick;
            private readonly Action change;
            private int armed = 1;
            public volatile bool Changed;

            public ChangedAsItTurnsOff(JoystickBase joystick, Action change)
            {
                this.joystick = joystick;
                this.change = change;
                JoystickBase.EnabledChanged += Raised;
            }

            private void Raised(JoystickBase who)
            {
                if (who != joystick || who.enabled || Interlocked.Exchange(ref armed, 0) != 1)
                    return;
                change();
                Changed = true;
            }

            public void Dispose() => JoystickBase.EnabledChanged -= Raised;
        }

        // T6-2a: Disconnect's release goes only into the stream the link had when ReleaseJoystickFor was called
        [TestMethod]
        public void ReleaseJoystickFor_AStreamTheLinkIsGivenAfterTheCallGetsNothingOfTheRelease()
        {
            using (var rig = OnWithNoThreads())
            using (var changes = new Changes(rig.Joystick))
            {
                ReleaseFor();
                rig.Attach();
                // the app reconnects: the same object, a new stream, open
                var fresh = new RecordingLink();
                using (var reconnect = new ChangedAsItTurnsOff(rig.Joystick, () => rig.Port.BaseStream = fresh))
                {
                    var watch = Stopwatch.StartNew();
                    var release = ReleaseJoystickFor(rig.Port);
                    var took = watch.Elapsed;
                    AssertTheReleaseEnds(release);

                    Assert.IsTrue(reconnect.Changed && ReferenceEquals(rig.Port.BaseStream, fresh),
                        "setup: the link was not given the new stream as the joystick turned off");
                    Assert.IsTrue(took < TimeSpan.FromSeconds(1.5), "ReleaseJoystickFor took " + took + ": the end of " +
                                                                    "its wait, not the stream, may have stopped the release");
                    int intoFresh = fresh.Writes.Count(a => a.Rc.HasValue);
                    Assert.AreEqual(0, intoFresh, "the stream the link was given after ReleaseJoystickFor was called " +
                                                  "got " + intoFresh + " RC_CHANNELS_OVERRIDE packets of the release");
                    Assert.AreEqual(0, rig.Link.Writes.Count, "the stream the link had at the call got packets after " +
                                                              "the link was given another: " + rig.Describe());
                    Assert.IsFalse(rig.Joystick.enabled, "the joystick is still enabled");
                    Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times");
                }
            }
        }

        // T6-2b: Disconnect's release is addressed to the vehicle the link had selected when ReleaseJoystickFor was called
        [TestMethod]
        public void ReleaseJoystickFor_TheReleaseGoesToTheVehicleTheLinkHadSelectedAtTheCall()
        {
            using (var two = new TwoLinks())
            using (var changes = new Changes(two.Joystick))
            {
                ReleaseFor();
                two.Attach();
                // a second vehicle on link one, of MAVLink 2 like the first (11/1): only the address tells them apart
                two.PortOne.MAVlist[33, 2].mavlinkv2 = true;
                // the app selects that vehicle on the link
                using (var select = new ChangedAsItTurnsOff(two.Joystick, () =>
                {
                    two.PortOne.sysidcurrent = 33;
                    two.PortOne.compidcurrent = 2;
                }))
                {
                    var watch = Stopwatch.StartNew();
                    var release = ReleaseJoystickFor(two.PortOne);
                    var took = watch.Elapsed;
                    AssertTheReleaseEnds(release);

                    Assert.IsTrue(select.Changed && two.PortOne.MAV.sysid == 33 && two.PortOne.MAV.compid == 2,
                        "setup: the link did not select the second vehicle as the joystick turned off");
                    Assert.IsTrue(took < TimeSpan.FromSeconds(1.5), "ReleaseJoystickFor took " + took);
                    var packets = two.LinkOne.Writes.Where(a => a.Rc.HasValue).Select(a => a.Rc.Value).ToList();
                    Assert.AreEqual(9, packets.Count, "release packets on the link");
                    string to = string.Join(", ", packets.Select(a => a.target_system + "/" + a.target_component)
                        .Distinct());
                    Assert.IsTrue(packets.All(a => a.target_system == 11 && a.target_component == 1),
                        "the release was addressed to " + to + ", not to 11/1, the vehicle the link had selected " +
                        "when ReleaseJoystickFor was called");
                    AssertTheRelease(two.LinkOne.Writes);
                    Assert.AreEqual(0, two.LinkTwo.Writes.Count, "the other link got packets");
                    Assert.IsFalse(two.Joystick.enabled, "the joystick is still enabled");
                    Assert.AreEqual(1, changes.Count, "EnabledChanged was raised this many times");
                }
            }
        }

        // T6-2c: ReleaseChannels(link, stop) reads the link's stream when it is called, not once it has the send lock: a
        // stream the link is given while it waits for that lock gets nothing, nor does the one it had
        [TestMethod]
        public void ReleaseChannelsOfALink_WaitingForTheSendLockSendsNothingToTheStreamTheLinkIsGivenMeanwhile()
        {
            using (var two = new TwoLinks())
            {
                // run once, stopped before it starts (it writes nothing), so that what the call runs is compiled and
                // found already: the wait the call blocks in is then the send lock's
                using (var stopped = new CancellationTokenSource())
                {
                    stopped.Cancel();
                    ReleaseChannels(two.Joystick, two.PortOne, stopped.Token);
                }

                // held by ANOTHER thread: a monitor is reentrant
                var holding = new ManualResetEventSlim(false);
                var letGo = new ManualResetEventSlim(false);
                var holder = new Thread(() =>
                {
                    lock (two.Joystick.SendLock)
                    {
                        holding.Set();
                        letGo.Wait(30000);
                    }
                }) {IsBackground = true};
                Exception failure = null;
                var call = new Thread(() =>
                {
                    try
                    {
                        ReleaseChannels(two.Joystick, two.PortOne, CancellationToken.None);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                }) {IsBackground = true};
                var fresh = new RecordingLink();
                try
                {
                    holder.Start();
                    Assert.IsTrue(holding.Wait(5000), "setup: the other thread never took the send lock");
                    call.Start();
                    Assert.IsTrue(SpinWait.SpinUntil(() => (call.ThreadState & System.Threading.ThreadState
                                                               .WaitSleepJoin) != 0, 5000),
                        "setup: ReleaseChannels never blocked on the send lock");
                    Assert.AreEqual(0, two.LinkOne.Writes.Count, "setup: ReleaseChannels wrote with the send lock " +
                                                                 "held elsewhere");

                    // the app reconnects: the same object, a new stream, open; then the lock comes free
                    two.PortOne.BaseStream = fresh;
                    letGo.Set();
                    Assert.IsTrue(call.Join(10000),
                        "ReleaseChannels did not return within 10 seconds of the send lock coming free");
                }
                finally
                {
                    letGo.Set();
                    holder.Join(5000);
                    call.Join(5000);
                }

                Assert.IsNull(failure, "ReleaseChannels threw: " + failure);
                int intoFresh = fresh.Writes.Count(a => a.Rc.HasValue);
                Assert.AreEqual(0, intoFresh, "the stream the link was given while ReleaseChannels waited for the send " +
                                              "lock got " + intoFresh + " RC_CHANNELS_OVERRIDE packets of it");
                Assert.AreEqual(0, two.LinkOne.Writes.Count, "the stream the link had when ReleaseChannels was called " +
                                                             "got " + two.LinkOne.Writes.Count + " packets after the " +
                                                             "link was given another");
            }
        }

        // T6-3: clearRCOverride turns the joystick off before it reads its link: with none, it is off whatever it throws
        [TestMethod]
        public void ClearRCOverride_WithNoLinkStillTurnsTheJoystickOff()
        {
            // the constructor takes a link that is null (and then reads no configuration of the user's)
            var joystick = new ReadingJoystick(() => null);
            try
            {
                joystick.enabled = true;
                Exception thrown = null;

                try
                {
                    joystick.clearRCOverride();
                }
                catch (Exception e)
                {
                    thrown = e;
                }

                Assert.IsFalse(joystick.enabled, "clearRCOverride with no link left the joystick enabled (it threw " +
                                                 (thrown == null ? "nothing" : thrown.GetType().Name) + ")");
            }
            finally
            {
                joystick.enabled = false;
            }
        }

        // D19: SendSteering's stream check on its own: the joystick is on, so only the stream can stop the packet
        private static MAVLink.mavlink_rc_channels_override_t Steering(MAVLinkInterface port)
        {
            return new MAVLink.mavlink_rc_channels_override_t
            {
                target_system = (byte) port.MAV.sysid, target_component = port.MAV.compid, chan1_raw = 1600,
                chan3_raw = 1400
            };
        }

        [TestMethod]
        public void SendSteering_AnEnabledJoystickWritesThePacketToTheStreamItWasBuiltFor()
        {
            using (var rig = OnWithNoThreads())
            {
                var builtFor = rig.Port.BaseStream;

                rig.Joystick.SendSteering(rig.Port, builtFor, Steering(rig.Port));

                var writes = rig.Link.Writes;
                Assert.AreEqual(1, writes.Count, "packets on the stream the packet was built for: " + rig.Describe());
                Assert.AreEqual(Kind.Drive, writes[0].Kind, "the packet written is not the steering");
            }
        }

        [TestMethod]
        public void SendSteering_AnEnabledJoystickWritesNothingWhenTheLinkHasAnotherStreamThanTheOneItWasBuiltFor()
        {
            using (var rig = OnWithNoThreads())
            {
                var builtFor = rig.Port.BaseStream;
                // the app reconnects between the packet's build and its write: the same object, a new stream, open
                var fresh = new RecordingLink();
                rig.Port.BaseStream = fresh;

                rig.Joystick.SendSteering(rig.Port, builtFor, Steering(rig.Port));

                Assert.IsTrue(rig.Joystick.enabled, "setup: the joystick is off: only the stream check was to stop it");
                Assert.AreEqual(0, fresh.Writes.Count,
                    "the stream the link was given after the packet was built got " + fresh.Writes.Count + " packets");
                Assert.AreEqual(0, rig.Link.Writes.Count, "the stream the packet was built for got packets: " +
                                                          rig.Describe());
            }
        }

        [TestMethod]
        public void ReleaseJoystickFor_ALinkThatThrowsOnTheWriteLetsNothingOut()
        {
            using (var rig = new Rig())
            {
                ReleaseFor();
                rig.Link.Release = OnRelease.Throw;
                rig.Attach();

                ReleaseJoystickFor(rig.Port);

                Assert.IsTrue(Volatile.Read(ref rig.Link.ReleaseAttempts) > 0,
                    "the release never reached the link: the test proved nothing about the error");
            }
        }

        [TestMethod]
        public void DoDisconnectHandsTheChannelsBackBeforeItClosesTheLink()
        {
            var ops = IlOps.Of(Method("doDisconnect"));

            int release = IlOps.First(ops, a => IlOps.Names(a, Main, "ReleaseJoystickFor"));
            int close = IlOps.First(ops, a => a.Member is MethodBase && a.Member.Name == "Close" &&
                                              a.Member.DeclaringType?.FullName == "MissionPlanner.MAVLinkInterface");

            Assert.AreNotEqual(-1, close, "doDisconnect no longer closes the link (MAVLinkInterface.Close)");
            Assert.AreNotEqual(-1, release, "doDisconnect doesn't call MainV2.ReleaseJoystickFor");
            Assert.IsTrue(release < close, "doDisconnect closes the link before it hands the channels back");
        }
    }
}
