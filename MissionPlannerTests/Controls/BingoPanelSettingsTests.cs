using System;
using System.Globalization;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.Utilities;

namespace MissionPlanner.Controls.PPS.Tests
{
    [TestClass]
    public class BingoPanelSettingsTests
    {
        private CultureInfo savedCulture;
        private string savedResistance;

        [TestInitialize]
        public void Save()
        {
            savedCulture = Thread.CurrentThread.CurrentCulture;
            savedResistance = Settings.Instance[BingoPanel.CellResistanceSetting];
        }

        [TestCleanup]
        public void Restore()
        {
            Thread.CurrentThread.CurrentCulture = savedCulture;
            if (savedResistance == null)
                Settings.Instance.Remove(BingoPanel.CellResistanceSetting);
            else
                Settings.Instance[BingoPanel.CellResistanceSetting] = savedResistance;
        }

        private static double ResistanceFrom(string culture, string stored)
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
            if (stored == null)
                Settings.Instance.Remove(BingoPanel.CellResistanceSetting);
            else
                Settings.Instance[BingoPanel.CellResistanceSetting] = stored;
            using (var panel = new BingoPanel())
                return panel.CellResistanceOhm;
        }

        [TestMethod]
        public void CellResistance_InvariantText_ReadBackUnderVietnamese()
        {
            Assert.AreEqual(0.0085, ResistanceFrom("vi-VN", "8.5"), 1e-9);
        }

        [TestMethod]
        public void CellResistance_InvariantText_ReadBackUnderGerman()
        {
            Assert.AreEqual(0.0085, ResistanceFrom("de-DE", "8.5"), 1e-9);
        }

        [TestMethod]
        public void CellResistance_InvariantText_ReadBackUnderEnglish()
        {
            Assert.AreEqual(0.0085, ResistanceFrom("en-US", "8.5"), 1e-9);
        }

        [TestMethod]
        public void CellResistance_NotSet_DefaultsToEightMilliohm()
        {
            foreach (var culture in new[] { "vi-VN", "de-DE", "en-US" })
                Assert.AreEqual(0.008, ResistanceFrom(culture, null), 1e-9, culture);
        }

        [TestMethod]
        public void CellResistance_GarbageText_DefaultsToEightMilliohm()
        {
            foreach (var culture in new[] { "vi-VN", "de-DE", "en-US" })
                Assert.AreEqual(0.008, ResistanceFrom(culture, "not a number"), 1e-9, culture);
        }

        [TestMethod]
        public void CellResistance_ChangedOnOnePanel_SameValueOnTheNext()
        {
            foreach (var culture in new[] { "vi-VN", "de-DE", "en-US" })
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
                Settings.Instance.Remove(BingoPanel.CellResistanceSetting);
                using (var first = new BingoPanel())
                {
                    var box = (NumericUpDown) typeof(BingoPanel)
                        .GetField("resistance", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(first);
                    box.Value = 12.5M;
                    Assert.AreEqual(0.0125, first.CellResistanceOhm, 1e-9, culture + " first panel");
                }

                using (var second = new BingoPanel())
                    Assert.AreEqual(0.0125, second.CellResistanceOhm, 1e-9, culture + " second panel");
            }
        }
    }
}
