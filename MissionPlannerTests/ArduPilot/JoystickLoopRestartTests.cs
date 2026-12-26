using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Joystick;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// JoystickBase.start while the last reading thread is still alive after the 1 second wait (stuck in a read): it
    /// refuses, so that two loops never read one joystick; once that thread has ended, start works again. The real
    /// mainloop runs, on a stand-in joystick with no link.
    /// </summary>
    [TestClass]
    public class JoystickLoopRestartTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

        // the real start and mainloop; a read waits (at most 20 seconds) while the gate is closed
        private sealed class GatedJoystick : JoystickBase
        {
            public readonly ManualResetEventSlim Gate = new ManualResetEventSlim(false);
            public readonly ManualResetEventSlim Entered = new ManualResetEventSlim(false);
            // the threads that have read the joystick
            public readonly ConcurrentDictionary<Thread, bool> Readers = new ConcurrentDictionary<Thread, bool>();
            public int Acquired;

            public GatedJoystick() : base(() => null)
            {
            }

            public override bool AcquireJoystick(string name)
            {
                Interlocked.Increment(ref Acquired);
                return true;
            }

            public override IMyJoystickState GetCurrentState()
            {
                Readers[Thread.CurrentThread] = true;
                Entered.Set();
                Gate.Wait(TimeSpan.FromSeconds(20));
                return null;
            }

            public override int getNumberPOV() => 0;
            public override void UnAcquireJoyStick() { }
            public override int getNumButtons() => 0;
            public override bool IsJoystickValid() => true;
        }

        private static Thread LoopThread(JoystickBase joystick)
        {
            var field = typeof(JoystickBase).GetField("loopThread",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(field, "setup: JoystickBase.loopThread is not there");
            return (Thread) field.GetValue(joystick);
        }

        // a joystick whose reading thread is held in a read after Stop has given up waiting for it
        private static void WithAStuckReader(Action<GatedJoystick, Thread> test)
        {
            var joystick = new GatedJoystick();
            Thread first = null;
            try
            {
                Assert.IsTrue(joystick.start(null), "setup: the stand-in did not start");
                first = LoopThread(joystick);
                Assert.IsNotNull(first, "setup: no reading thread");
                Assert.IsTrue(joystick.Entered.Wait(Limit), "setup: the loop never read the joystick");
                joystick.Stop();
                Assert.IsTrue(first.IsAlive, "setup: the held reading thread ended");

                test(joystick, first);
            }
            finally
            {
                joystick.enabled = false;
                joystick.Gate.Set();
                var last = LoopThread(joystick);
                var threads = joystick.Readers.Keys.Concat(new[] {first, last}).Where(a => a != null).Distinct();
                foreach (var thread in threads.ToList())
                {
                    // again each time: a start that was let through has turned it back on
                    joystick.enabled = false;
                    thread.Join(Limit);
                }
            }
        }

        [TestMethod]
        public void RestartWhilePreviousReaderIsBlockedReturnsFalse()
        {
            WithAStuckReader((joystick, first) =>
            {
                int acquired = joystick.Acquired;

                bool started = joystick.start(null);

                bool on = joystick.enabled;
                var now = LoopThread(joystick);
                Assert.IsTrue(first.IsAlive, "setup: the held reading thread ended");
                Assert.IsFalse(started, "start returned true with the previous reading thread still alive" +
                                        (now != first ? " (a second reading thread was started)" : ""));
                Assert.IsFalse(on, "the joystick is on");
                Assert.AreEqual(acquired, joystick.Acquired, "the joystick was acquired again");
                Assert.AreSame(first, now, "the reading thread was replaced");
            });
        }

        [TestMethod]
        public void RestartAfterPreviousReaderExitsSucceeds()
        {
            WithAStuckReader((joystick, first) =>
            {
                Assert.IsFalse(joystick.start(null), "start returned true with the previous reading thread still alive");

                joystick.Gate.Set();
                Assert.IsTrue(first.Join(Limit), "the released reading thread did not end");

                Assert.IsTrue(joystick.start(null), "start refused after the previous reading thread had ended");

                Assert.IsTrue(joystick.enabled, "the joystick is off");
                var second = LoopThread(joystick);
                Assert.AreNotSame(first, second, "no new reading thread");
                Assert.IsTrue(SpinWait.SpinUntil(() => joystick.Readers.ContainsKey(second), Limit),
                    "the new loop never read the joystick");
            });
        }
    }
}
