using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Controls.Tests
{
    /// <summary>
    /// View Log does not open the Titan UAV Log Viewer website: its window type and its web address are gone.
    /// </summary>
    [TestClass]
    public class LogViewerRemovedTests
    {
        private static Assembly[] Assemblies()
        {
            return new[]
            {
                typeof(MainV2).Assembly, typeof(MyButton).Assembly, typeof(MissionPlanner.Utilities.Settings).Assembly
            }.Distinct().ToArray();
        }

        [TestMethod]
        public void TheLogViewerWindowTypeIsGone()
        {
            foreach (var assembly in Assemblies())
                Assert.IsNull(assembly.GetType("MissionPlanner.Controls.LogViewerWindow", false),
                    "LogViewerWindow is still in " + assembly.GetName().Name);
        }

        [TestMethod]
        public void NoWebAddressOfTheLogViewerIsLeft()
        {
            // string constants sit in the assembly as UTF-16
            foreach (var needle in new[] {"UAVLog" + "Viewer", "logs.titanplanner" + ".example"})
            {
                var bytes = Encoding.Unicode.GetBytes(needle);
                foreach (var assembly in Assemblies())
                {
                    var data = File.ReadAllBytes(assembly.Location);
                    Assert.AreEqual(-1, IndexOf(data, bytes),
                        "'" + needle + "' is still in " + assembly.GetName().Name);
                }
            }
        }

        private static int IndexOf(byte[] data, byte[] pattern)
        {
            for (int i = 0; i <= data.Length - pattern.Length; i++)
            {
                int j = 0;
                while (j < pattern.Length && data[i + j] == pattern[j])
                    j++;
                if (j == pattern.Length)
                    return i;
            }

            return -1;
        }
    }
}
