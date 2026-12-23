using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// What MainV2.OnFormClosed does, and in which order, read from its IL (the form can't be closed in a test): the base
    /// call, ExitGuard.Start, and then for a joystick: the sender thread's wait (limited, to the 2000 milliseconds
    /// of the constant in its IL), Stop, Dispose. The IL shows the limit is set, not that the wait ends when it is
    /// over: that is left to a measurement on the running app.
    /// </summary>
    [TestClass]
    public class FormClosedOrderTests
    {
        private const string Main = "MissionPlanner.MainV2";

        private static List<MemberInfo> OnFormClosed()
        {
            var method = IlReader.Find(typeof(MainV2), "OnFormClosed");
            Assert.IsNotNull(method, "MainV2.OnFormClosed is not there");
            return IlReader.Touched(method);
        }

        private static bool IsJoystickBase(MemberInfo a, string name)
        {
            return a.Name == name && a.DeclaringType?.FullName == "MissionPlanner.Joystick.JoystickBase";
        }

        [TestMethod]
        public void TheExitGuardStartsRightAfterTheBaseCloseAndBeforeAnythingOnTheJoystick()
        {
            var touched = OnFormClosed();

            int baseCall = IlReader.First(touched, a => a.Name == "OnFormClosed");
            int guard = IlReader.First(touched, a => IlReader.Is(a, "MissionPlanner.Utilities.ExitGuard", "Start"));
            int joystick = IlReader.First(touched, a => IlReader.Is(a, Main, "get_joystick"));

            Assert.AreNotEqual(-1, guard, "OnFormClosed doesn't call ExitGuard.Start");
            Assert.AreNotEqual(-1, joystick, "OnFormClosed no longer looks at the joystick");
            Assert.AreNotEqual(-1, baseCall, "OnFormClosed doesn't call base.OnFormClosed");
            Assert.IsTrue(baseCall < guard, "ExitGuard.Start is called before base.OnFormClosed");
            Assert.IsTrue(guard < joystick, "something on the joystick comes before ExitGuard.Start");
            foreach (var name in new[] {"joystickthreadrun", "joysendThreadExited"})
            {
                int field = IlReader.First(touched, a => IlReader.Is(a, Main, name));
                Assert.IsTrue(field == -1 || guard < field, name + " is touched before ExitGuard.Start");
            }
        }

        [TestMethod]
        public void TheJoystickIsStoppedBeforeItIsDisposed()
        {
            var touched = OnFormClosed();

            int stop = IlReader.First(touched, a => IsJoystickBase(a, "Stop"));
            int dispose = IlReader.First(touched, a => IsJoystickBase(a, "Dispose"));

            Assert.AreNotEqual(-1, dispose, "OnFormClosed no longer disposes the joystick");
            Assert.AreNotEqual(-1, stop, "OnFormClosed doesn't call JoystickBase.Stop");
            Assert.IsTrue(stop < dispose, "the joystick is disposed before it is stopped");
        }

        [TestMethod]
        public void TheWaitForTheSenderThreadHasALimit()
        {
            // the method, and the methods of MainV2 it calls, as the wait may be a method of its own
            var touched = OnFormClosed();
            var own = touched.OfType<MethodInfo>().Where(a => a.DeclaringType == typeof(MainV2) &&
                                                               a.GetMethodBody() != null).Distinct().ToList();
            var everything = new List<MemberInfo>(touched);
            foreach (var method in own)
                everything.AddRange(IlReader.Touched(method));

            Assert.IsTrue(everything.Any(a => IlReader.Is(a, Main, "joysendThreadExited")),
                "nothing waits for the sender thread any more: the spec has OnFormClosed wait for it, at most 2 seconds");
            Assert.IsTrue(everything.Any(ReadsTheClock),
                "OnFormClosed waits for joysendThreadExited with no clock in the loop: no limit");
        }

        [TestMethod]
        public void TheLimitOfTheWaitForTheSenderThreadIs2000Milliseconds()
        {
            // the methods that read joysendThreadExited: OnFormClosed itself, or a method of MainV2 it calls
            var method = IlReader.Find(typeof(MainV2), "OnFormClosed");
            Assert.IsNotNull(method, "MainV2.OnFormClosed is not there");
            var own = IlReader.Touched(method).OfType<MethodInfo>().Where(a => a.DeclaringType == typeof(MainV2) &&
                                                                               a.GetMethodBody() != null);
            var waiting = new[] {method}.Concat(own).Distinct()
                .Where(a => IlOps.Of(a).Any(b => IlOps.Names(b, Main, "joysendThreadExited"))).ToList();

            Assert.AreNotEqual(0, waiting.Count, "nothing waits for the sender thread any more");
            var limits = waiting.SelectMany(IlOps.Of).Where(a => a.Number.HasValue && a.Number.Value >= 100)
                .Select(a => a.Number.Value).ToList();
            CollectionAssert.AreEqual(new long[] {2000}, limits.Distinct().ToList(),
                "the constants of the wait, from 100 up: " + string.Join(", ", limits));
        }

        private static bool ReadsTheClock(MemberInfo a)
        {
            var type = a.DeclaringType;
            if (type == typeof(System.Diagnostics.Stopwatch))
                return true;
            if (type == typeof(DateTime) && (a.Name == "get_Now" || a.Name == "get_UtcNow"))
                return true;
            if (type == typeof(Environment) && a.Name.StartsWith("get_TickCount"))
                return true;
            if (type == typeof(System.Threading.SpinWait) && a.Name == "SpinUntil")
                return true;
            return typeof(System.Threading.WaitHandle).IsAssignableFrom(type ?? typeof(object)) && a.Name == "WaitOne";
        }
    }
}
