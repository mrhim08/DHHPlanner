using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// A profile name ends up in a config file name, so only a name Settings.IsValidConfigName accepts is kept.
    /// </summary>
    [TestClass]
    public class SettingsProfileNameTests
    {
        [TestMethod]
        public void TheDefaultNameIsKept()
        {
            Assert.AreEqual("Default", Settings.ValidProfileName("Default"));
        }

        [TestMethod]
        public void ANameOfLettersDigitsAndUnderscoreIsKept()
        {
            Assert.AreEqual("Plane_1", Settings.ValidProfileName("Plane_1"));
        }

        [TestMethod]
        public void ANullNameBecomesDefault()
        {
            Assert.AreEqual("Default", Settings.ValidProfileName(null));
        }

        [TestMethod]
        public void AnEmptyNameBecomesDefault()
        {
            Assert.AreEqual("Default", Settings.ValidProfileName(""));
        }

        [TestMethod]
        public void ANameWithAParentFolderBecomesDefault()
        {
            Assert.AreEqual("Default", Settings.ValidProfileName(@"..\x"));
        }

        [TestMethod]
        public void ANameWithAForwardSlashBecomesDefault()
        {
            Assert.AreEqual("Default", Settings.ValidProfileName("a/b"));
        }

        [TestMethod]
        public void ANameThatClimbsOutOfTheFolderBecomesDefault()
        {
            Assert.AreEqual("Default", Settings.ValidProfileName(@"x\..\..\y"));
        }

        [TestMethod]
        public void ANameWithASpaceBecomesDefault()
        {
            Assert.AreEqual("Default", Settings.ValidProfileName("a b"));
        }

        [TestMethod]
        public void ANameWithAHyphenBecomesDefault()
        {
            Assert.AreEqual("Default", Settings.ValidProfileName("my-profile"));
        }

        [TestMethod]
        public void ANameWithADotBecomesDefault()
        {
            Assert.AreEqual("Default", Settings.ValidProfileName("a.b"));
        }
    }
}
