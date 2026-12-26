using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using log4net;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Controls;
using MissionPlanner.Controls.PreFlight;
using MissionPlanner.Joystick;
using MissionPlanner.Warnings;

namespace MissionPlanner.ArduPilot.Tests
{
    // No steering packet is written while MainV2.SwapTo is changing links (S6), and the link turning null while start
    // is turning the joystick on leaves it off (S8).
    public partial class JoystickReleaseTests
    {
        private static MemberInfo LinkChangingMember()
        {
            const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var member = (MemberInfo) typeof(JoystickBase).GetField("LinkChanging", any) ??
                         typeof(JoystickBase).GetProperty("LinkChanging", any);
            if (member == null)
                Assert.Fail("JoystickBase.LinkChanging (static field or property) is not there: nothing keeps steering " +
                            "off while MainV2.SwapTo changes the link");
            return member;
        }

        private static bool LinkChanging()
        {
            var member = LinkChangingMember();
            return (bool) (member is FieldInfo field
                ? field.GetValue(null)
                : ((PropertyInfo) member).GetValue(null));
        }

        private static void SetLinkChanging(bool value)
        {
            var member = LinkChangingMember();
            if (member is FieldInfo field)
                field.SetValue(null, value);
            else
                ((PropertyInfo) member).SetValue(null, value);
        }

        // S6a: SendSteering and the flag

        private static void WithTheFlag(Action<Rig> test)
        {
            LinkChangingMember();
            bool saved = LinkChanging();
            try
            {
                using (var rig = OnWithNoThreads())
                    test(rig);
            }
            finally
            {
                SetLinkChanging(saved);
            }
        }

        private static void Send(Rig rig, bool manual)
        {
            object packet = manual
                ? (object) new MAVLink.mavlink_manual_control_t {target = (byte) rig.Port.sysidcurrent, x = 500}
                : Steering(rig.Port);
            rig.Joystick.SendSteering(rig.Port, rig.Port.BaseStream, packet);
        }

        private static void NothingIsWrittenWhileTheFlagIsSet(bool manual)
        {
            WithTheFlag(rig =>
            {
                SetLinkChanging(true);

                Send(rig, manual);

                Assert.AreEqual(0, rig.Link.Writes.Count,
                    "steering was written while LinkChanging is set: " + rig.Describe());
                Assert.IsTrue(rig.Joystick.enabled, "setup: the joystick is off");
            });
        }

        [TestMethod]
        public void LinkChanging_ChannelOverride_SendSteeringWritesNothingWhileSet()
        {
            NothingIsWrittenWhileTheFlagIsSet(false);
        }

        [TestMethod]
        public void LinkChanging_ManualControl_SendSteeringWritesNothingWhileSet()
        {
            NothingIsWrittenWhileTheFlagIsSet(true);
        }

        private static void ThePacketIsWrittenWithTheFlagClear(bool manual)
        {
            WithTheFlag(rig =>
            {
                SetLinkChanging(false);

                Send(rig, manual);

                Assert.AreEqual(1, rig.Link.Writes.Count, "steering packets with LinkChanging clear");
                Assert.AreEqual(Kind.Drive, rig.Link.Writes[0].Kind, "the packet written is not the steering");
            });
        }

        [TestMethod]
        public void LinkChanging_ChannelOverride_SendSteeringWritesAsBeforeWhileClear()
        {
            ThePacketIsWrittenWithTheFlagClear(false);
        }

        [TestMethod]
        public void LinkChanging_ManualControl_SendSteeringWritesAsBeforeWhileClear()
        {
            ThePacketIsWrittenWithTheFlagClear(true);
        }

        [TestMethod]
        public void LinkChanging_APacketWaitingForTheWriteLockIsNotWrittenOnceTheFlagIsSet()
        {
            WithTheFlag(rig =>
            {
                SetLinkChanging(false);
                Exception failure = null;
                var sender = new Thread(() =>
                {
                    try
                    {
                        Send(rig, false);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                }) {IsBackground = true};

                lock (rig.Port.writelock)
                {
                    sender.Start();
                    Assert.IsTrue(SpinWait.SpinUntil(() => (sender.ThreadState &
                                                            System.Threading.ThreadState.WaitSleepJoin) != 0, 5000),
                        "setup: SendSteering never blocked on the link's write lock");
                    SetLinkChanging(true);
                }

                Assert.IsTrue(sender.Join(5000), "SendSteering did not return");
                Assert.IsNull(failure, "SendSteering threw: " + failure);
                Assert.AreEqual(0, rig.Link.Writes.Count,
                    "the flag was not read under the link's write lock: " + rig.Describe());
            });
        }

        [TestMethod]
        public void LinkChanging_TheReleaseIsStillWrittenWhileSet()
        {
            WithTheFlag(rig =>
            {
                SetLinkChanging(true);

                rig.Joystick.clearRCOverride();

                AssertTheRelease(rig.Link.Writes);
            });
        }

        // S6b, S6c: MainV2.SwapTo

        // runs an action at each "Mav Changed" MainV2 logs: comPort's setter does, on the thread that sets it, after
        // the app's link is the new one and before the setter returns
        private sealed class AtMavChanged : AppenderSkeleton
        {
            public Action Run;
            public volatile Exception Failure;
            public int Times;

            protected override void Append(LoggingEvent loggingEvent)
            {
                if (!loggingEvent.RenderedMessage.StartsWith("Mav Changed"))
                    return;
                Times++;
                try
                {
                    Run?.Invoke();
                }
                catch (Exception e)
                {
                    Failure = e;
                }
            }
        }

        // two vehicles' links, a joystick of the app's with no threads, and (with hooked) an uninitialized MainV2 as
        // MainV2.instance so that setting comPort runs its MavChanged handler
        private sealed class Swap : IDisposable
        {
            public readonly TwoLinksOnly Links = new TwoLinksOnly();
            public readonly ReadingJoystick Joystick;
            public readonly AtMavChanged Hook = new AtMavChanged();

            private readonly MAVLinkInterface savedPort = MainV2.comPort;
            private readonly JoystickBase savedJoystick = MainV2.joystick;
            private readonly MainV2 savedInstance = MainV2.instance;
            private readonly object savedHud = HUD.Custom.src;
            private readonly object savedWarning = CustomWarning.defaultsrc;
            private readonly object savedCheck = CheckListItem.defaultsrc;
            private readonly Logger logger;
            private readonly Level savedLevel;
            private readonly bool savedConfigured;
            private readonly bool? savedFlag;

            /// <param name="on">the joystick is enabled</param>
            /// <param name="window">false: comPort's handler fails (no views), so that SwapTo throws midway</param>
            public Swap(bool on, bool hooked = true, bool window = true)
            {
                var flag = typeof(JoystickBase).GetField("LinkChanging",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                savedFlag = (bool?) flag?.GetValue(null);
                var repository = (Hierarchy) LogManager.GetRepository(typeof(MainV2).Assembly);
                logger = (Logger) repository.GetLogger("MissionPlanner.MainV2");
                savedLevel = logger.Level;
                savedConfigured = repository.Configured;

                // using never gets a half-built one: put back what was changed
                try
                {
                    MainV2.comPort = Links.PortA;
                    MAVLinkInterface linked = null;
                    Joystick = new ReadingJoystick(() => linked);
                    linked = Links.PortA;
                    MainV2.joystick = Joystick;
                    Joystick.enabled = on;

                    if (!hooked)
                        return;

                    var app = (MainV2) FormatterServices.GetUninitializedObject(typeof(MainV2));
                    GC.SuppressFinalize(app);
                    if (window)
                    {
                        var views = typeof(MainV2).GetField("MyView", Instance);
                        Assert.IsNotNull(views, "setup: MainV2.MyView is not there");
                        var switcher = (MainSwitcher) FormatterServices.GetUninitializedObject(typeof(MainSwitcher));
                        GC.SuppressFinalize(switcher);
                        switcher.current =
                            (MainSwitcher.Screen) FormatterServices.GetUninitializedObject(typeof(MainSwitcher.Screen));
                        views.SetValue(app, switcher);
                    }

                    logger.AddAppender(Hook);
                    logger.Level = Level.Info;
                    repository.Configured = true;
                    MainV2.instance = app;
                }
                catch
                {
                    try
                    {
                        Dispose();
                    }
                    catch
                    {
                        // the first failure is the one to report
                    }

                    throw;
                }
            }

            public void Dispose()
            {
                try
                {
                    if (Joystick != null)
                        Joystick.enabled = false;
                    // before comPort goes back, so that its handler does not run
                    MainV2.instance = savedInstance;
                    logger.RemoveAppender(Hook);
                    logger.Level = savedLevel;
                    ((Hierarchy) LogManager.GetRepository(typeof(MainV2).Assembly)).Configured = savedConfigured;
                    HUD.Custom.src = savedHud;
                    CustomWarning.defaultsrc = savedWarning;
                    CheckListItem.defaultsrc = savedCheck;
                    if (savedFlag.HasValue)
                        SetLinkChanging(savedFlag.Value);
                }
                finally
                {
                    MainV2.joystick = savedJoystick;
                    MainV2.comPort = savedPort;
                }
            }
        }

        private sealed class TwoLinksOnly
        {
            public readonly RecordingLink LinkA = new RecordingLink();
            public readonly RecordingLink LinkB = new RecordingLink();
            public readonly MAVLinkInterface PortA;
            public readonly MAVLinkInterface PortB;

            public TwoLinksOnly()
            {
                PortA = Vehicle(LinkA, 11);
                PortB = Vehicle(LinkB, 22);
            }

            private static MAVLinkInterface Vehicle(RecordingLink link, uint sysid)
            {
                var port = new MAVLinkInterface {BaseStream = link};
                port.sysidcurrent = sysid;
                port.compidcurrent = 1;
                return port;
            }
        }

        // runs an action when the joystick says it is off
        private static void WhenItSaysItIsOff(JoystickBase joystick, Action<int> off, Action during)
        {
            int times = 0;
            Action<JoystickBase> handler = who =>
            {
                if (who == joystick && !who.enabled)
                    off(++times);
            };
            JoystickBase.EnabledChanged += handler;
            try
            {
                during();
            }
            finally
            {
                JoystickBase.EnabledChanged -= handler;
            }
        }

        [TestMethod]
        public void LinkChanging_IsSetWhenSwapToTurnsTheJoystickOffAndClearAfterIt()
        {
            using (var swap = new Swap(on: true, hooked: false))
            {
                LinkChangingMember();
                var seen = new List<bool>();
                MAVLinkInterface linkThen = null;

                WhenItSaysItIsOff(swap.Joystick, n =>
                {
                    seen.Add(LinkChanging());
                    linkThen = MainV2.comPort;
                }, () => SwapTo(swap.Links.PortB));

                Assert.AreSame(swap.Links.PortA, linkThen, "setup: the first turn off was not before the change");
                CollectionAssert.AreEqual(new[] {true}, seen, "LinkChanging as SwapTo turned the joystick off");
                Assert.IsFalse(LinkChanging(), "LinkChanging is still set after SwapTo");
            }
        }

        [TestMethod]
        public void LinkChanging_IsStillSetAtSwapTosLastTurnOff()
        {
            using (var swap = new Swap(on: false))
            {
                LinkChangingMember();
                bool? between = null;
                var atTheLastOff = new List<bool>();
                swap.Hook.Run = () =>
                {
                    between = LinkChanging();
                    swap.Joystick.enabled = true;
                };

                WhenItSaysItIsOff(swap.Joystick, n => atTheLastOff.Add(LinkChanging()),
                    () => SwapTo(swap.Links.PortB));

                Assert.IsNull(swap.Hook.Failure, "the hook threw: " + swap.Hook.Failure);
                Assert.AreEqual(true, between, "LinkChanging once comPort is the new link");
                CollectionAssert.AreEqual(new[] {true}, atTheLastOff, "LinkChanging at the last turn off");
                Assert.IsFalse(LinkChanging(), "LinkChanging is still set after SwapTo");
            }
        }

        [TestMethod]
        public void LinkChanging_IsClearAfterASwapToThatThrowsMidway()
        {
            using (var swap = new Swap(on: true, window: false))
            {
                LinkChangingMember();
                bool? atTheOff = null;
                Exception thrown = null;

                WhenItSaysItIsOff(swap.Joystick, n => atTheOff = LinkChanging(), () =>
                {
                    try
                    {
                        SwapTo(swap.Links.PortB);
                    }
                    catch (Exception e)
                    {
                        thrown = e;
                    }
                });

                Assert.IsNotNull(thrown, "setup: SwapTo did not throw");
                Assert.AreEqual(true, atTheOff, "LinkChanging as SwapTo turned the joystick off");
                Assert.IsFalse(LinkChanging(), "LinkChanging is still set after SwapTo threw: no steering ever again");
            }
        }

        [TestMethod]
        public void LinkChanging_IsNeverSetFromALinkThatNeverHadAVehicle()
        {
            using (var swap = new Swap(on: true))
            {
                LinkChangingMember();
                swap.Links.PortA.sysidcurrent = 0;
                bool? between = null;
                swap.Hook.Run = () =>
                {
                    between = LinkChanging();
                    swap.Joystick.SendSteering(swap.Links.PortB, swap.Links.PortB.BaseStream,
                        Steering(swap.Links.PortB));
                };

                SwapTo(swap.Links.PortB);

                Assert.IsNull(swap.Hook.Failure, "the hook threw: " + swap.Hook.Failure);
                Assert.AreEqual(false, between, "LinkChanging once comPort is the new link");
                Assert.AreEqual(1, swap.Links.LinkB.Writes.Count, "steering packets during the change");
                Assert.IsFalse(LinkChanging(), "LinkChanging is set after SwapTo");
            }
        }

        // the review's case: SwapTo found the joystick off; start turns it on; SwapTo has assigned comPort = B and not
        // yet taken its last look; the send thread writes a packet built for B
        private static void NoSteeringOnceComPortIsTheNewLink(bool manual)
        {
            using (var swap = new Swap(on: false))
            {
                var b = swap.Links.PortB;
                MAVLinkInterface linkThen = null;
                swap.Hook.Run = () =>
                {
                    linkThen = MainV2.comPort;
                    swap.Joystick.enabled = true;
                    object packet = manual
                        ? (object) new MAVLink.mavlink_manual_control_t {target = 22, x = 500}
                        : Steering(b);
                    swap.Joystick.SendSteering(b, b.BaseStream, packet);
                };

                SwapTo(b);

                Assert.IsNull(swap.Hook.Failure, "the hook threw: " + swap.Hook.Failure);
                Assert.AreEqual(1, swap.Hook.Times, "setup: the point between the change and the last look");
                Assert.AreSame(b, linkThen, "setup: comPort at that point");
                Assert.IsFalse(swap.Joystick.enabled, "setup: SwapTo's last look left the joystick on");
                Assert.AreEqual(0, swap.Links.LinkB.Writes.Count,
                    "the other vehicle got steering between SwapTo's change of link and its last turn off");
            }
        }

        [TestMethod]
        public void LinkChanging_ChannelOverride_NoSteeringBetweenTheChangeOfLinkAndTheLastTurnOff()
        {
            NoSteeringOnceComPortIsTheNewLink(false);
        }

        [TestMethod]
        public void LinkChanging_ManualControl_NoSteeringBetweenTheChangeOfLinkAndTheLastTurnOff()
        {
            NoSteeringOnceComPortIsTheNewLink(true);
        }

        [TestMethod]
        public void LinkChanging_NoSteeringFromAJoystickTurnedOnAgainWhileSwapToTurnsItOff()
        {
            using (var swap = new Swap(on: true, hooked: false))
            {
                var b = swap.Links.PortB;
                bool turnedOn = false;

                WhenItSaysItIsOff(swap.Joystick, n =>
                {
                    if (n != 1)
                        return;
                    swap.Joystick.enabled = true;
                    turnedOn = true;
                    swap.Joystick.SendSteering(b, b.BaseStream, Steering(b));
                }, () => SwapTo(b));

                Assert.IsTrue(turnedOn, "setup: SwapTo never turned the joystick off");
                Assert.AreEqual(0, swap.Links.LinkB.Writes.Count(a => a.Kind == Kind.Drive),
                    "the other vehicle got steering while SwapTo was changing links");
            }
        }

        // S8

        private sealed class GoneLink : IDisposable
        {
            public readonly WindowJoystick Joystick;
            public readonly List<bool> Events = new List<bool>();
            public bool Gone;

            public GoneLink()
            {
                var port = new MAVLinkInterface {BaseStream = new RecordingLink()};
                port.sysidcurrent = 11;
                port.compidcurrent = 1;
                bool built = false;
                Joystick = new WindowJoystick(() =>
                {
                    if (!built)
                        return null;
                    Gone = Gone || Joystick.enabled;
                    return Gone ? null : port;
                });
                built = true;
                JoystickBase.EnabledChanged += Changed;
            }

            private void Changed(JoystickBase who)
            {
                if (who == Joystick)
                    Events.Add(who.enabled);
            }

            public bool Start()
            {
                try
                {
                    bool answer = Joystick.start(null);
                    Assert.IsTrue(Gone, "setup: start never read the link once the joystick was on");
                    return answer;
                }
                catch (Exception e) when (!(e is UnitTestAssertException))
                {
                    Assert.Fail("start threw " + e.GetType().Name + " with the link gone: " +
                                e.StackTrace.Split('\n')[0].Trim());
                    return false;
                }
            }

            public void Dispose()
            {
                JoystickBase.EnabledChanged -= Changed;
                Joystick.Stop();
            }
        }

        [TestMethod]
        public void LinkGone_StartReturnsTrueAndLeavesTheJoystickOff()
        {
            using (var gone = new GoneLink())
            {
                Assert.IsTrue(gone.Start(), "start's answer");
                Assert.IsFalse(gone.Joystick.enabled, "the joystick is on");
                Assert.IsNull(StartingFor(gone.Joystick), "StartingFor is still set");
            }
        }

        [TestMethod]
        public void LinkGone_StartTellsTheListenersThatTheJoystickIsOff()
        {
            using (var gone = new GoneLink())
            {
                gone.Start();

                Assert.IsTrue(gone.Events.Count > 0, "EnabledChanged was not raised");
                Assert.IsFalse(gone.Events[gone.Events.Count - 1], "the last EnabledChanged found the joystick on");
            }
        }
    }
}
