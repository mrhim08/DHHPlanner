using System;
using System.Diagnostics;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// JoystickBase.Stop: enabled goes false and the reading thread is waited for at most 1 second; never started,
    /// already ended, called twice or called on the reading thread itself it returns at once; it raises no
    /// EnabledChanged and sends nothing to the vehicle (the stand-in has no link).
    /// </summary>
    [TestClass]
    public class JoystickStopTests
    {
        private static TimeSpan Timed(JoystickBase joystick)
        {
            var watch = Stopwatch.StartNew();
            joystick.Stop();
            return watch.Elapsed;
        }

        // a joystick whose reading thread runs what the test says; it is started by the real start
        private sealed class LoopJoystick : JoystickBase
        {
            public LoopJoystick() : base(() => null)
            {
            }

            /// <summary>The thread ignores enabled and waits for this instead (for at most 20 seconds).</summary>
            public readonly ManualResetEventSlim Release = new ManualResetEventSlim(false);

            public volatile bool Stuck;
            public volatile bool Ended;
            public Action OnReadingThread;

            protected override void mainloop()
            {
                try
                {
                    OnReadingThread?.Invoke();
                    if (Stuck)
                        Release.Wait(TimeSpan.FromSeconds(20));
                    while (enabled)
                        Thread.Sleep(5);
                }
                finally
                {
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

        private static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(300);

        [TestMethod]
        public void ARunningReadingThreadEndsAndStopReturns()
        {
            var joystick = new LoopJoystick();
            try
            {
                Assert.IsTrue(joystick.start(null), "the stand-in did not start");
                Assert.IsTrue(joystick.enabled);

                var took = Timed(joystick);

                Assert.IsFalse(joystick.enabled, "enabled is still true");
                Assert.IsTrue(joystick.Ended, "the reading thread is still running when Stop returns");
                Assert.IsTrue(took < TimeSpan.FromMilliseconds(900), "Stop took " + took);
            }
            finally
            {
                joystick.enabled = false;
                joystick.Release.Set();
            }
        }

        [TestMethod]
        public void AReadingThreadStuckForLongerThanASecondIsWaitedForAboutASecond()
        {
            var joystick = new LoopJoystick {Stuck = true};
            try
            {
                Assert.IsTrue(joystick.start(null), "the stand-in did not start");

                var took = Timed(joystick);

                Assert.IsFalse(joystick.enabled, "enabled is still true");
                Assert.IsFalse(joystick.Ended, "the stuck thread ended: the test made nothing of the wait");
                Assert.IsTrue(took > TimeSpan.FromMilliseconds(800) && took < TimeSpan.FromMilliseconds(2500),
                    "Stop took " + took + ", not about 1 second");
            }
            finally
            {
                joystick.enabled = false;
                joystick.Release.Set();
            }
        }

        [TestMethod]
        public void StopOnTheReadingThreadItselfReturnsAtOnce()
        {
            var joystick = new LoopJoystick();
            TimeSpan took = TimeSpan.MaxValue;
            Exception failed = null;
            joystick.OnReadingThread = () =>
            {
                try
                {
                    took = Timed(joystick);
                }
                catch (Exception e)
                {
                    failed = e;
                }
            };
            try
            {
                Assert.IsTrue(joystick.start(null), "the stand-in did not start");
                SpinWait.SpinUntil(() => joystick.Ended || failed != null, 5000);

                Assert.IsNull(failed, "Stop on the reading thread failed: " + failed);
                Assert.IsTrue(joystick.Ended, "the reading thread did not finish");
                Assert.IsTrue(took < Quick, "Stop on the reading thread took " + took);
                Assert.IsFalse(joystick.enabled, "enabled is still true");
            }
            finally
            {
                joystick.enabled = false;
                joystick.Release.Set();
            }
        }

        [TestMethod]
        public void StopOnAJoystickNeverStartedReturnsAtOnce()
        {
            var joystick = new LoopJoystick();

            var took = Timed(joystick);

            Assert.IsTrue(took < Quick, "Stop took " + took);
            Assert.IsFalse(joystick.enabled);
        }

        [TestMethod]
        public void StopTwiceDoesNothingTheSecondTime()
        {
            var joystick = new LoopJoystick();
            try
            {
                Assert.IsTrue(joystick.start(null), "the stand-in did not start");
                joystick.Stop();

                var took = Timed(joystick);

                Assert.IsTrue(took < Quick, "the second Stop took " + took);
                Assert.IsFalse(joystick.enabled);
            }
            finally
            {
                joystick.enabled = false;
                joystick.Release.Set();
            }
        }

        [TestMethod]
        public void StopRaisesNoEnabledChangedAndNeedsNoVehicle()
        {
            var joystick = new LoopJoystick();
            int raised = 0;
            Action<JoystickBase> count = j => Interlocked.Increment(ref raised);
            try
            {
                Assert.IsTrue(joystick.start(null), "the stand-in did not start");
                JoystickBase.EnabledChanged += count;

                joystick.Stop();

                Assert.AreEqual(0, raised, "EnabledChanged was raised");
            }
            finally
            {
                JoystickBase.EnabledChanged -= count;
                joystick.enabled = false;
                joystick.Release.Set();
            }
        }
    }
}
