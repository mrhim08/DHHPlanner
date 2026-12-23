using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// The error box sends nothing: the report address, the form it posts to and its question are not in the built app
    /// (MissionPlanner.exe and the MissionPlanner*.dll of its own beside it), in the UTF-16 of string constants or in
    /// UTF-8. firmware.oborne.me and raw.oborne.me are download hosts and stay.
    /// </summary>
    [TestClass]
    public class NoErrorReportTests
    {
        private static string[] AppFiles()
        {
            var folder = Path.GetDirectoryName(typeof(MainV2).Assembly.Location);
            // the tests' own assembly holds these strings as the needles
            return new[] {typeof(MainV2).Assembly.Location}
                .Concat(Directory.GetFiles(folder, "MissionPlanner*.dll")
                    .Where(a => !Path.GetFileName(a).StartsWith("MissionPlannerTests", StringComparison.OrdinalIgnoreCase)))
                .ToArray();
        }

        private static List<string> Hits(string needle)
        {
            var hits = new List<string>();
            foreach (var file in AppFiles())
            {
                var data = File.ReadAllBytes(file);
                if (IndexOf(data, Encoding.Unicode.GetBytes(needle)) != -1)
                    hits.Add(Path.GetFileName(file) + " (UTF-16)");
                if (IndexOf(data, Encoding.UTF8.GetBytes(needle)) != -1)
                    hits.Add(Path.GetFileName(file) + " (UTF-8)");
            }

            return hits;
        }

        private static void AssertNowhere(string needle)
        {
            var hits = Hits(needle);
            Assert.AreEqual(0, hits.Count, "'" + needle + "' is still in " + string.Join(", ", hits));
        }

        [TestMethod]
        public void TheErrorReportServerIsNotInTheBuiltApp()
        {
            AssertNowhere("vps.oborne.me");
        }

        [TestMethod]
        public void TheErrorReportFormIsNotInTheBuiltApp()
        {
            AssertNowhere("mail.php");
        }

        [TestMethod]
        public void TheReportThisErrorQuestionIsNotInTheBuiltApp()
        {
            AssertNowhere("Report this Error");
        }

        [TestMethod]
        public void TheScanSeesADownloadHostThatStays()
        {
            // the scan reads the files it should: a host that stays is found, so an empty result means absent
            Assert.AreNotEqual(0, Hits("firmware.oborne.me").Count, "firmware.oborne.me is not in the built app");
        }

        private static int IndexOf(byte[] data, byte[] pattern)
        {
            int at = 0;
            while (at <= data.Length - pattern.Length)
            {
                at = Array.IndexOf(data, pattern[0], at, data.Length - pattern.Length + 1 - at);
                if (at < 0)
                    return -1;
                int j = 1;
                while (j < pattern.Length && data[at + j] == pattern[j])
                    j++;
                if (j == pattern.Length)
                    return at;
                at++;
            }

            return -1;
        }
    }
}
