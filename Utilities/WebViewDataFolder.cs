using System;
using System.IO;

namespace MissionPlanner.Utilities
{
    internal static class WebViewDataFolder
    {
        // WebView2 keeps its profile next to the exe by default, which fails with access denied when only admins can
        // write the install folder, so the profile goes to the user's local app data unless the variable is already set.
        public static void Set()
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER")))
                return;

            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Settings.AppConfigName, "WebView2"));
        }
    }
}