// Browsers - what every web page of the app shares: a browser started with crash reporting kept on the computer
// (a crash's data stays in the browser's folder instead of going out), and the cap on the crash dumps kept there.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DHH.Planner
{
    public static class Browsers
    {
        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(typeof(Browsers));

        /// <summary>The most crash dump bytes kept in one browser folder.</summary>
        public const long DumpLimit = 30L * 1024 * 1024;

        /// <summary>The browser options of the app's web pages: crash data stays on the computer; no other change.</summary>
        public static CoreWebView2EnvironmentOptions SharedOptions()
        {
            return new CoreWebView2EnvironmentOptions { IsCustomCrashReportingEnabled = true };
        }

        /// <summary>
        /// A new environment for a web page; its folder is the one WEBVIEW2_USER_DATA_FOLDER names (WebViewDataFolder).
        /// </summary>
        public static Task<CoreWebView2Environment> SharedEnvironment()
        {
            return CoreWebView2Environment.CreateAsync(null, null, SharedOptions());
        }

        /// <summary>
        /// The browser folders the app uses: the shared one when WEBVIEW2_USER_DATA_FOLDER names it, and the log viewer's.
        /// </summary>
        public static IEnumerable<string> Folders()
        {
            var folders = new List<string>();
            string shared = Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER");
            if (!string.IsNullOrEmpty(shared))
                folders.Add(shared);
            folders.Add(LogViewerAssets.UserDataFolder());
            return folders;
        }

        /// <summary>
        /// Keeps the newest crash dumps of a browser folder within limit bytes and deletes the older ones. Does nothing
        /// when the folder has no EBWebView\Crashpad\reports; touches nothing else.
        /// </summary>
        public static void ClearCrashDumps(string userDataFolder, long limit)
        {
            try
            {
                if (string.IsNullOrEmpty(userDataFolder))
                    return;

                string reports = Path.Combine(userDataFolder, "EBWebView", "Crashpad", "reports");
                if (!Directory.Exists(reports))
                    return;

                // by the extension itself: the pattern *.dmp also matches .dmpbak on this framework
                long kept = 0;
                var older = new DirectoryInfo(reports).GetFiles()
                    .Where(a => string.Equals(a.Extension, ".dmp", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(a => a.LastWriteTimeUtc)
                    .SkipWhile(a => (kept += a.Length) <= limit)
                    .ToList();

                // all from the first that doesn't fit, so none is left that is older than one deleted
                foreach (var dump in older)
                {
                    try
                    {
                        dump.Delete();
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // another program has it open
                        log.Debug("Left " + dump.Name + ": " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                log.Warn("The crash dumps of " + userDataFolder + " were not cleared", ex);
            }
        }

        /// <summary>Keeps each browser folder's crash dumps within DumpLimit; throws nothing.</summary>
        public static void ClearCrashDumps()
        {
            try
            {
                foreach (string folder in Folders())
                    ClearCrashDumps(folder, DumpLimit);
            }
            catch (Exception ex)
            {
                log.Warn("The browser crash dumps were not cleared", ex);
            }
        }
    }
}
