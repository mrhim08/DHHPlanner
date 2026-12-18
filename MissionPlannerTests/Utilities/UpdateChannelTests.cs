using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    [TestClass]
    public class UpdateChannelTests
    {
        private static readonly Version DevBuild = new Version(1, 3, 9846, 23257);
        private static readonly Version NewRelease = new Version(1, 3, 9847, 13209);
        private static readonly Version OldRelease = new Version(1, 3, 9845, 1000);

        [TestMethod]
        public void ADevBuildWithANewerReleaseAndAnUnchangedDevBuildUsesTheReleaseChannel()
        {
            var releases = new List<Version> {OldRelease, NewRelease};

            Assert.IsFalse(Update.UseDevChannel(DevBuild, releases, DevBuild, false));
        }

        [TestMethod]
        public void ADevBuildWithANewerDevBuildAndNoNewerReleaseUsesTheDevChannel()
        {
            var releases = new List<Version> {OldRelease};
            var dev = new Version(1, 3, 9846, 23300);

            Assert.IsTrue(Update.UseDevChannel(DevBuild, releases, dev, false));
        }

        [TestMethod]
        public void ADevBuildWhereTheDevBuildIsNewestUsesTheDevChannel()
        {
            var releases = new List<Version> {OldRelease, NewRelease};
            var dev = new Version(1, 3, 9848, 100);

            Assert.IsTrue(Update.UseDevChannel(DevBuild, releases, dev, false));
        }

        [TestMethod]
        public void ADevBuildWhereTheReleaseIsNewestUsesTheReleaseChannel()
        {
            var releases = new List<Version> {OldRelease, NewRelease};
            var dev = new Version(1, 3, 9846, 23300);

            Assert.IsFalse(Update.UseDevChannel(DevBuild, releases, dev, false));
        }

        [TestMethod]
        public void ADevBuildWithANewerReleaseAndNoDevVersionUsesTheReleaseChannel()
        {
            var releases = new List<Version> {NewRelease};

            Assert.IsFalse(Update.UseDevChannel(DevBuild, releases, null, false));
        }

        [TestMethod]
        public void ADevBuildWithNothingNewerUsesTheDevChannel()
        {
            var releases = new List<Version> {OldRelease};

            Assert.IsTrue(Update.UseDevChannel(DevBuild, releases, DevBuild, false));
        }

        [TestMethod]
        public void ARunningReleaseUsesTheReleaseChannel()
        {
            var releases = new List<Version> {OldRelease, NewRelease};

            Assert.IsFalse(Update.UseDevChannel(OldRelease, releases, OldRelease, false));
        }

        [TestMethod]
        public void ARunningReleaseUsesTheReleaseChannelEvenWhenANewerDevBuildExists()
        {
            var releases = new List<Version> {OldRelease, NewRelease};
            var dev = new Version(1, 3, 9850, 1);

            Assert.IsFalse(Update.UseDevChannel(NewRelease, releases, dev, false));
        }

        [TestMethod]
        public void NoReleaseListUsesTheReleaseChannel()
        {
            Assert.IsFalse(Update.UseDevChannel(DevBuild, null, DevBuild, false));
        }

        [TestMethod]
        public void AnEmptyReleaseListUsesTheReleaseChannel()
        {
            Assert.IsFalse(Update.UseDevChannel(DevBuild, new List<Version>(), DevBuild, false));
        }

        [TestMethod]
        public void AskingForDevUpdatesUsesTheDevChannelEvenWhenAReleaseIsNewer()
        {
            var releases = new List<Version> {OldRelease, NewRelease};

            Assert.IsTrue(Update.UseDevChannel(DevBuild, releases, DevBuild, true));
        }

        [TestMethod]
        public void ReleasesInAnyOrderStillGiveTheNewestOne()
        {
            var releases = new List<Version> {OldRelease, NewRelease, new Version(1, 3, 9844, 5)};

            Assert.IsFalse(Update.UseDevChannel(DevBuild, releases, DevBuild, false));
        }

        [TestMethod]
        public void ADevBuildWhereTheNewestReleaseEqualsTheDevVersionUsesTheReleaseChannel()
        {
            var releases = new List<Version> {OldRelease, NewRelease};

            Assert.IsFalse(Update.UseDevChannel(DevBuild, releases, NewRelease, false));
        }

        [TestMethod]
        public void ADevBuildWithOnlyOlderReleasesAndNoDevVersionUsesTheDevChannel()
        {
            var releases = new List<Version> {OldRelease};

            Assert.IsTrue(Update.UseDevChannel(DevBuild, releases, null, false));
        }

        [TestMethod]
        public void AskingForDevUpdatesOnARunningReleaseUsesTheDevChannel()
        {
            var releases = new List<Version> {OldRelease, NewRelease};

            Assert.IsTrue(Update.UseDevChannel(NewRelease, releases, null, true));
        }

        [TestMethod]
        public void AskingForDevUpdatesWithNoReleaseListUsesTheDevChannel()
        {
            Assert.IsTrue(Update.UseDevChannel(DevBuild, null, null, true));
        }
    }
}
