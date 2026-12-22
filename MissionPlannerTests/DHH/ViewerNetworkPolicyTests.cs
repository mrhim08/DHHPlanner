using System;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlannerTests.DHH
{
    /// <summary>
    /// What the packaged log viewer may reach: its own host, the one log being viewed, and in-page data. The policy
    /// class is looked up by name, so a missing class fails an assertion instead of stopping the build.
    /// </summary>
    [TestClass]
    public class ViewerNetworkPolicyTests
    {
        private const string TypeName = "DHH.Planner.ViewerNetworkPolicy";
        private const string Viewer = "viewer.dhhplanner.example";
        private const string Logs = "logs.titanplanner.example";

        private static Type Policy()
        {
            var type = typeof(MissionPlanner.MainV2).Assembly.GetType(TypeName, false);
            Assert.IsNotNull(type, TypeName + " is not in MissionPlanner.exe");
            return type;
        }

        private static bool Request(string url, string logFileName)
        {
            var method = Policy().GetMethod("IsAllowedRequest", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(string), typeof(string)}, null);
            Assert.IsNotNull(method, TypeName + ".IsAllowedRequest(string, string) is not there");
            return (bool) method.Invoke(null, new object[] {url, logFileName});
        }

        private static bool Navigation(string url)
        {
            var method = Policy().GetMethod("IsAllowedNavigation", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(string)}, null);
            Assert.IsNotNull(method, TypeName + ".IsAllowedNavigation(string) is not there");
            return (bool) method.Invoke(null, new object[] {url});
        }

        private static void AssertRequest(bool expected, string url, string logFileName = "flight.bin")
        {
            Assert.AreEqual(expected, Request(url, logFileName),
                "IsAllowedRequest(" + (url ?? "null") + ", " + (logFileName ?? "null") + ")");
        }

        private static void AssertNavigation(bool expected, string url)
        {
            Assert.AreEqual(expected, Navigation(url), "IsAllowedNavigation(" + (url ?? "null") + ")");
        }

        [TestMethod]
        public void Hosts_AreTheContractedNames()
        {
            var viewer = Policy().GetField("ViewerHost", BindingFlags.Public | BindingFlags.Static);
            var logs = Policy().GetField("LogsHost", BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(viewer, "ViewerNetworkPolicy.ViewerHost is not there");
            Assert.IsNotNull(logs, "ViewerNetworkPolicy.LogsHost is not there");
            Assert.AreEqual(Viewer, viewer.GetRawConstantValue());
            Assert.AreEqual(Logs, logs.GetRawConstantValue());
        }

        [TestMethod]
        public void LogsHost_IsTheOneTheWindowMaps()
        {
            var window = typeof(MissionPlanner.MainV2).Assembly.GetType("MissionPlanner.Controls.LogViewerWindow", true);
            var mapped = window.GetField("LogsHost", BindingFlags.NonPublic | BindingFlags.Static);
            var allowed = Policy().GetField("LogsHost", BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(mapped, "LogViewerWindow.LogsHost is not there");
            Assert.IsNotNull(allowed, "ViewerNetworkPolicy.LogsHost is not there");
            Assert.AreEqual(mapped.GetRawConstantValue(), allowed.GetRawConstantValue());
        }

        // requests: allowed

        [TestMethod]
        public void Request_ViewerPages_Allowed()
        {
            AssertRequest(true, "https://viewer.dhhplanner.example/index.html");
            AssertRequest(true, "https://viewer.dhhplanner.example/assets/app.js?x=1#top");
            AssertRequest(true, "https://viewer.dhhplanner.example/");
        }

        [TestMethod]
        public void Request_ViewerHost_IgnoresCase()
        {
            AssertRequest(true, "HTTPS://Viewer.DHHPlanner.Example/index.html");
        }

        [TestMethod]
        public void Request_ViewerHost_AllowedWithoutALog()
        {
            AssertRequest(true, "https://viewer.dhhplanner.example/index.html", null);
        }

        [TestMethod]
        public void Request_TheLogBeingViewed_Allowed()
        {
            AssertRequest(true, "https://logs.titanplanner.example/flight.bin");
            AssertRequest(true, "https://logs.titanplanner.example/my%20flight.bin", "my flight.bin");
            AssertRequest(true, "https://LOGS.titanplanner.example/flight.bin");
        }

        [TestMethod]
        public void Request_InPageSchemes_Allowed()
        {
            AssertRequest(true, "data:text/plain;base64,AAAA");
            AssertRequest(true, "blob:https://viewer.dhhplanner.example/1b2c3d4e-0000-0000-0000-000000000000");
            AssertRequest(true, "about:blank");
        }

        // requests: refused

        [TestMethod]
        public void Request_Http_Refused()
        {
            AssertRequest(false, "http://viewer.dhhplanner.example/index.html");
            AssertRequest(false, "http://logs.titanplanner.example/flight.bin");
        }

        [TestMethod]
        public void Request_OtherSchemes_Refused()
        {
            AssertRequest(false, "ws://viewer.dhhplanner.example/socket");
            AssertRequest(false, "wss://viewer.dhhplanner.example/socket");
            AssertRequest(false, "file:///C:/Windows/win.ini");
            AssertRequest(false, "ftp://viewer.dhhplanner.example/index.html");
        }

        [TestMethod]
        public void Request_OutsideHosts_Refused()
        {
            foreach (var url in new[]
                     {
                         "https://www.google-analytics.com/collect",
                         "https://mt0.google.com/vt/lyrs=m",
                         "https://titan-dynamics.github.io/UAVLogViewer/",
                         "https://ipv4.icanhazip.com/"
                     })
                AssertRequest(false, url);
        }

        [TestMethod]
        public void Request_LookAlikeHosts_Refused()
        {
            AssertRequest(false, "https://viewer.dhhplanner.example.evil.com/index.html");
            AssertRequest(false, "https://evilviewer.dhhplanner.example/index.html");
            AssertRequest(false, "https://viewer.dhhplanner.example@evil.com/");
            AssertRequest(false, "https://evil.com/viewer.dhhplanner.example/index.html");
        }

        [TestMethod]
        public void Request_OtherPort_Refused()
        {
            AssertRequest(false, "https://viewer.dhhplanner.example:8443/index.html");
            AssertRequest(false, "https://logs.titanplanner.example:8443/flight.bin");
        }

        [TestMethod]
        public void Request_BlobOfAnotherOrigin_Refused()
        {
            AssertRequest(false, "blob:https://evil.com/1b2c3d4e-0000-0000-0000-000000000000");
            AssertRequest(false, "blob:http://viewer.dhhplanner.example/1b2c");
            AssertRequest(false, "blob:null/1b2c");
        }

        [TestMethod]
        public void Request_LogsHostWithoutALog_Refused()
        {
            AssertRequest(false, "https://logs.titanplanner.example/flight.bin", null);
            AssertRequest(false, "https://logs.titanplanner.example/", null);
        }

        [TestMethod]
        public void Request_AnotherFileOnTheLogsHost_Refused()
        {
            AssertRequest(false, "https://logs.titanplanner.example/other.bin");
            AssertRequest(false, "https://logs.titanplanner.example/flight.bin.bak");
            AssertRequest(false, "https://logs.titanplanner.example/");
        }

        [TestMethod]
        public void Request_LogsHostSubfolderOrTraversal_Refused()
        {
            AssertRequest(false, "https://logs.titanplanner.example/sub/x.bin", "x.bin");
            AssertRequest(false, "https://logs.titanplanner.example/sub/flight.bin");
            AssertRequest(false, "https://logs.titanplanner.example/../x");
            AssertRequest(false, "https://logs.titanplanner.example/%2e%2e/x", "x");
            AssertRequest(false, "https://logs.titanplanner.example/sub%2Fflight.bin");
        }

        [TestMethod]
        public void Request_NotAUrl_RefusedWithoutThrowing()
        {
            AssertRequest(false, null);
            AssertRequest(false, "");
            AssertRequest(false, "   ");
            AssertRequest(false, "not a url");
            AssertRequest(false, "https://");
            AssertRequest(false, "viewer.dhhplanner.example/index.html");
        }

        // edge cases

        [TestMethod]
        public void Request_TrailingDotHost_Refused()
        {
            AssertRequest(false, "https://viewer.dhhplanner.example./index.html");
            AssertRequest(false, "https://logs.titanplanner.example./flight.bin");
        }

        [TestMethod]
        public void Request_Ipv6AndNumericHosts_Refused()
        {
            AssertRequest(false, "https://[::1]/index.html");
            AssertRequest(false, "https://127.0.0.1/index.html");
            AssertRequest(false, "https://[::ffff:127.0.0.1]/flight.bin");
        }

        [TestMethod]
        public void Request_UppercaseSchemes_FollowTheSameRules()
        {
            AssertRequest(true, "HTTPS://viewer.dhhplanner.example/index.html");
            AssertRequest(true, "DATA:text/plain,x");
            AssertRequest(true, "BLOB:https://viewer.dhhplanner.example/1b2c");
            AssertRequest(false, "HTTP://viewer.dhhplanner.example/index.html");
            AssertRequest(false, "WSS://viewer.dhhplanner.example/s");
        }

        [TestMethod]
        public void Request_NestedOrCredentialedBlob_Refused()
        {
            AssertRequest(false, "blob:blob:https://viewer.dhhplanner.example/1b2c");
            AssertRequest(false, "blob:data:text/plain,x");
            AssertRequest(false, "blob:https://viewer.dhhplanner.example@evil.com/1b2c");
            AssertRequest(false, "blob:https://viewer.dhhplanner.example:8443/1b2c");
            AssertRequest(false, "blob:");
        }

        [TestMethod]
        public void Request_LogNamesWithSpecialCharacters_MatchOnlyWhenEscapedRight()
        {
            foreach (var name in new[] {"my flight.bin", "a#b.bin", "100%.bin", "50%25.bin", "tên bay 飞行.bin", "a+b.bin", "a&b=c.bin"})
            {
                var url = "https://logs.titanplanner.example/" + Uri.EscapeDataString(name);
                AssertRequest(true, url, name);
                AssertRequest(false, url, name + "x");
            }
        }

        [TestMethod]
        public void Request_UnescapedHashInLogName_IsAFragmentNotAFile()
        {
            // "/a#b.bin" asks for "/a" with a fragment: not the log "a#b.bin"
            AssertRequest(false, "https://logs.titanplanner.example/a#b.bin", "a#b.bin");
        }

        [TestMethod]
        public void Request_EmptyLogName_Refused()
        {
            AssertRequest(false, "https://logs.titanplanner.example/", "");
            AssertRequest(false, "https://logs.titanplanner.example/x", "");
        }

        [TestMethod]
        public void Request_LogNameIsCaseSensitive()
        {
            AssertRequest(false, "https://logs.titanplanner.example/FLIGHT.BIN", "flight.bin");
        }

        [TestMethod]
        public void Request_BackslashOrDoubleEncodedLogPath_Refused()
        {
            AssertRequest(false, @"https://logs.titanplanner.example\flight.bin");
            AssertRequest(false, "https://logs.titanplanner.example/%5Cflight.bin");
            AssertRequest(false, "https://logs.titanplanner.example/%252e%252e/flight.bin");
        }

        [TestMethod]
        public void Navigation_TrailingDotAndLookAlikes_Refused()
        {
            AssertNavigation(false, "https://viewer.dhhplanner.example./index.html");
            AssertNavigation(false, "https://viewer.dhhplanner.example@evil.com/");
            AssertNavigation(false, "https://[::1]/");
            AssertNavigation(true, "HTTPS://VIEWER.DHHPLANNER.EXAMPLE/index.html");
            AssertNavigation(false, "ABOUT:BLANK.evil");
        }

        // navigation

        [TestMethod]
        public void Navigation_ViewerAndBlank_Allowed()
        {
            AssertNavigation(true, "https://viewer.dhhplanner.example/index.html");
            AssertNavigation(true, "https://viewer.dhhplanner.example/index.html?file=https%3A%2F%2Flogs.titanplanner.example%2Fa.bin");
            AssertNavigation(true, "about:blank");
        }

        [TestMethod]
        public void Navigation_EverythingElse_Refused()
        {
            foreach (var url in new[]
                     {
                         "https://logs.titanplanner.example/flight.bin",
                         "data:text/html,<h1>x</h1>",
                         "blob:https://viewer.dhhplanner.example/1b2c",
                         "https://titan-dynamics.github.io/UAVLogViewer/",
                         "https://evil.com/",
                         "http://viewer.dhhplanner.example/index.html",
                         "https://viewer.dhhplanner.example.evil.com/",
                         "https://viewer.dhhplanner.example:8443/",
                         null,
                         ""
                     })
                AssertNavigation(false, url);
        }
    }
}
