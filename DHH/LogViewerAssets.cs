// LogViewerAssets - the log viewer packaged as LogViewer\viewer.zip next to the exe: unpacked once into the user's
// folder, served to the window at https://viewer.dhhplanner.example/ (a WebView2 virtual host). Requests to a virtual
// host don't pass WebResourceRequested (measured), so what the page may read there is what the host maps: the viewer's
// folder, and a folder holding only the log shown (LogFolder). The handlers keep it from the rest (ViewerNetworkPolicy).
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DHH.Planner
{
    public static class LogViewerAssets
    {
        public const string ViewerUrl = "https://viewer.dhhplanner.example/index.html";

        // Measured: with these two, and without an old Local State (DropLocalState), no DNS query, socket or STUN
        // packet leaves the machine. No proxy is needed, and the --force-webrtc-... spelling of the second does
        // nothing.
        public const string BrowserArguments =
            "--host-resolver-rules=\"MAP * ~NOTFOUND\" --webrtc-ip-handling-policy=disable_non_proxied_udp";

        private const string UserDataVariable = "WEBVIEW2_USER_DATA_FOLDER";

        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(typeof(LogViewerAssets));

        private const string Complete = ".complete";

        // per browser: its handlers are added once, the log it may read changes with each navigation
        private sealed class State
        {
            public volatile string LogFile;
        }

        private static readonly ConditionalWeakTable<CoreWebView2, State> states =
            new ConditionalWeakTable<CoreWebView2, State>();

        // the browser of the window opened last (UI thread only)
        private static Process lastBrowser;

        /// <summary>
        /// Unpacks the viewer zip into <c>rootFolder\hash8</c> (hash8: the zip's SHA-256, 8 hex digits) unless that
        /// folder is already complete, drops the folders of other versions, and returns the folder.
        /// </summary>
        public static string Extract(string zipPath, string rootFolder)
        {
            if (!File.Exists(zipPath))
                throw new FileNotFoundException("The log viewer zip is not there", zipPath);

            byte[] data = File.ReadAllBytes(zipPath);
            string hash;
            using (var sha = SHA256.Create())
                hash = string.Concat(sha.ComputeHash(data).Take(4).Select(b => b.ToString("x2")));
            string folder = Path.Combine(rootFolder, hash);

            if (!File.Exists(Path.Combine(folder, Complete)))
            {
                using (var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
                {
                    // every name is checked before anything is written
                    var targets = zip.Entries.Select(a => new {Entry = a, Path = Target(folder, a.FullName)}).ToList();
                    if (Directory.Exists(folder))
                        Directory.Delete(folder, true);
                    Directory.CreateDirectory(folder);
                    foreach (var target in targets)
                    {
                        if (target.Entry.FullName.EndsWith("/") || target.Entry.FullName.EndsWith("\\"))
                        {
                            Directory.CreateDirectory(target.Path);
                            continue;
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(target.Path));
                        using (var input = target.Entry.Open())
                        using (var output = File.Create(target.Path))
                            input.CopyTo(output);
                    }
                }

                File.WriteAllText(Path.Combine(folder, Complete), hash);
            }

            DropFolders(rootFolder, folder);

            return folder;
        }

        /// <summary>A folder of its own with the one log in it (see <see cref="LogFolder(string, string)"/>).</summary>
        public static string LogFolder(string logPath)
        {
            return LogFolder(logPath, LogRoot());
        }

        /// <summary>
        /// Makes <c>rootFolder\hhhhhhhh</c> (8 random hex digits) holding only this log, as a hard link to it or, where
        /// that can't be, a copy, and returns it. That folder is what the page may read: a virtual host's requests
        /// don't pass WebResourceRequested, so the folder, not a filter, keeps the log's neighbors from it. Folders
        /// of earlier calls go (those locked stay); the log itself is never touched.
        /// </summary>
        public static string LogFolder(string logPath, string rootFolder)
        {
            if (!File.Exists(logPath))
                throw new FileNotFoundException("The log is not there", logPath);

            string folder;
            do
                folder = Path.Combine(rootFolder, Guid.NewGuid().ToString("N").Substring(0, 8));
            while (Directory.Exists(folder));

            Directory.CreateDirectory(folder);
            try
            {
                string target = Path.Combine(folder, Path.GetFileName(logPath));
                if (!CreateHardLink(target, logPath, IntPtr.Zero))
                    File.Copy(logPath, target);
            }
            catch
            {
                Directory.Delete(folder, true);
                throw;
            }

            DropFolders(rootFolder, folder);

            return folder;
        }

        /// <summary>Drops the folders <see cref="LogFolder(string, string)"/> made (those locked stay).</summary>
        public static void ClearLogFolders(string rootFolder)
        {
            DropFolders(rootFolder, null);
        }

        // drops the folders this class makes (8 hex digits) but keep; one in use stays for the next time
        private static void DropFolders(string rootFolder, string keep)
        {
            string[] folders;
            try
            {
                folders = Directory.GetDirectories(rootFolder);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return;
            }

            foreach (var other in folders)
                if (!string.Equals(other, keep, StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(Path.GetFileName(other), "^[0-9a-f]{8}$"))
                    try
                    {
                        // first: a viewer folder only half deleted must not pass for a complete one
                        File.Delete(Path.Combine(other, Complete));
                        Directory.Delete(other, true);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        log.Warn("Log viewer: an old folder is still in use");
                    }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string newName, string existing, IntPtr security);

        // where a zip entry goes, which must be inside folder
        private static string Target(string folder, string name)
        {
            try
            {
                string root = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(Path.Combine(root, name));
                if (name.IndexOf(':') < 0 && full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return full;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
            }

            throw new InvalidDataException("The log viewer zip has an entry outside its folder: " + name);
        }

        /// <summary>
        /// Before the page's browser exists: makes the environment it starts from, with <see cref="BrowserArguments"/>,
        /// <see cref="BrowserOptions"/> and a folder of its own, as browsers with different arguments can't share one.
        /// Throws if the page has no WebView2, so it never loads.
        /// </summary>
        public static Task<CoreWebView2Environment> Prepare(Control page)
        {
            var view = Browser(page);
            if (view == null)
                throw new InvalidOperationException("The log viewer page has no WebView2");

            // what the browser still holds stays until the next log is opened
            view.Disposed += (s, e) => ClearLogFolders(LogRoot());
            view.CoreWebView2InitializationCompleted += (s, e) =>
            {
                if (e.IsSuccess)
                    KeepBrowser(view);
            };
            // the browser of the window closed last writes its state back as it ends
            WaitForBrowser(lastBrowser);
            lastBrowser?.Dispose();
            lastBrowser = null;
            DropLocalState(UserDataFolder());

            // The variable (WebViewDataFolder sets it for the app) wins over the folder given to CreateAsync. It is read
            // during this call, so it is away only that long; the page starts its browser from the environment returned.
            string shared = Environment.GetEnvironmentVariable(UserDataVariable);
            Environment.SetEnvironmentVariable(UserDataVariable, null);
            try
            {
                return CoreWebView2Environment.CreateAsync(null, UserDataFolder(), BrowserOptions());
            }
            finally
            {
                Environment.SetEnvironmentVariable(UserDataVariable, shared);
            }
        }

        internal static CoreWebView2EnvironmentOptions BrowserOptions()
        {
            return new CoreWebView2EnvironmentOptions(BrowserArguments) {IsCustomCrashReportingEnabled = true};
        }

        private static void KeepBrowser(WebView2 view)
        {
            try
            {
                var browser = Process.GetProcessById((int) view.CoreWebView2.BrowserProcessId);
                // opened now, so that Windows doesn't give its pid to another process
                var handle = browser.Handle;
                lastBrowser?.Dispose();
                lastBrowser = browser;
            }
            catch (Exception e)
            {
                log.Warn("The log viewer's browser process could not be opened", e);
            }
        }

        /// <summary>
        /// Waits at most 3 seconds for a browser (null: none) to exit. The messages it sends to this thread as it ends
        /// are still answered.
        /// </summary>
        internal static void WaitForBrowser(Process browser)
        {
            try
            {
                if (browser != null && !browser.WaitForExit(3000))
                    log.Warn("The log viewer's last browser is still running");
            }
            catch (Exception e)
            {
                log.Warn("The log viewer's last browser could not be waited for", e);
            }
        }

        /// <summary>
        /// Deletes the browser-wide state of the last run: a browser that starts with it connects to Microsoft. The
        /// page's own data stays.
        /// </summary>
        public static void DropLocalState(string userDataFolder)
        {
            try
            {
                var file = new FileInfo(Path.Combine(userDataFolder, "EBWebView", "Local State"));
                if (!file.Exists)
                    return;
                if (file.IsReadOnly)
                    file.IsReadOnly = false;
                file.Delete();
            }
            catch (Exception e)
            {
                log.Warn("The log viewer's browser state could not be deleted", e);
            }
        }

        private static WebView2 Browser(Control control)
        {
            return control as WebView2 ??
                   control.Controls.Cast<Control>().Select(Browser).FirstOrDefault(a => a != null);
        }

        /// <summary>
        /// Before each navigation of the log viewer window: serves the viewer (the packaged one, or a page saying it
        /// is not there) at <see cref="ViewerNetworkPolicy.ViewerHost"/>, and keeps the window from reaching anything
        /// but that and the log at <paramref name="logPath"/> (null: none).
        /// </summary>
        public static void Apply(CoreWebView2 core, string logPath)
        {
            // Prepare failed, or something overrode its folder: this browser lacks the arguments, so nothing loads
            if (!string.Equals(Path.GetFullPath(core.Environment.UserDataFolder), Path.GetFullPath(UserDataFolder()),
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The log viewer's browser is not in its own folder");

            string logFile = logPath == null ? null : Path.GetFileName(logPath);
            states.GetValue(core, Watch).LogFile = logFile;

            string folder;
            try
            {
                folder = Extract(Path.Combine(MissionPlanner.Utilities.Settings.GetRunningDirectory(), "LogViewer", "viewer.zip"),
                    Path.Combine(LocalRoot(), "LogViewer"));
            }
            catch (Exception e)
            {
                log.Error("The log viewer could not be unpacked", e);
                folder = MissingPage(e is FileNotFoundException
                    ? "LogViewer\\viewer.zip is not next to the program."
                    : "LogViewer\\viewer.zip could not be unpacked.");
            }

            if (folder == null)
                return;
            try
            {
                core.ClearVirtualHostNameToFolderMapping(ViewerNetworkPolicy.ViewerHost);
            }
            catch (ArgumentException)
            {
                // not mapped yet
            }

            // DenyCors: the pages of this host read each other, nothing else may read them
            core.SetVirtualHostNameToFolderMapping(ViewerNetworkPolicy.ViewerHost, folder,
                CoreWebView2HostResourceAccessKind.DenyCors);
        }

        private static string LocalRoot()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                MissionPlanner.Utilities.Settings.AppConfigName);
        }

        private static string LogRoot()
        {
            return Path.Combine(LocalRoot(), "LogViewerLog");
        }

        internal static string UserDataFolder()
        {
            return Path.Combine(LocalRoot(), "WebView2Viewer");
        }

        // a folder with a page that says the viewer is not in this build; null if even that can't be written
        private static string MissingPage(string reason)
        {
            try
            {
                string folder = Path.Combine(LocalRoot(), "LogViewerMissing");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "index.html"),
                    "<!DOCTYPE html><html><head><meta charset=\"utf-8\">" +
                    "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">" +
                    "<title>Log Viewer</title><style>body{font:16px Segoe UI,sans-serif;margin:3em}</style></head><body>" +
                    "<h2>The log viewer is not in this build.</h2><p>" + System.Net.WebUtility.HtmlEncode(reason) +
                    "</p></body></html>", new UTF8Encoding(false));
                return folder;
            }
            catch (Exception e)
            {
                log.Error("The log viewer's missing page could not be written", e);
                return null;
            }
        }

        // the first Apply on a browser: its settings and the guards that hold for every page it shows
        private static State Watch(CoreWebView2 core)
        {
            var state = new State();

            // only this window's browser (the others of the app keep theirs)
            Setting(() => core.Settings.IsReputationCheckingRequired = false);
            Setting(() => core.Settings.IsPasswordAutosaveEnabled = false);
            Setting(() => core.Settings.IsGeneralAutofillEnabled = false);

            // a second guard under the page's own: for what goes out to the network (virtual host requests don't pass here)
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (s, e) =>
            {
                if (ViewerNetworkPolicy.IsAllowedRequest(e.Request.Uri, state.LogFile))
                    return;
                log.Warn("Log viewer: blocked request to " + Short(e.Request.Uri));
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            };
            core.NavigationStarting += (s, e) =>
            {
                if (!ViewerNetworkPolicy.IsAllowedNavigation(e.Uri))
                {
                    log.Warn("Log viewer: blocked navigation to " + Short(e.Uri));
                    e.Cancel = true;
                }
            };
            core.FrameNavigationStarting += (s, e) =>
            {
                if (!ViewerNetworkPolicy.IsAllowedNavigation(e.Uri))
                {
                    log.Warn("Log viewer: blocked frame navigation to " + Short(e.Uri));
                    e.Cancel = true;
                }
            };
            // a window of the browser's own would not have these guards, and one outside would reach the network:
            // a link opens nothing
            core.NewWindowRequested += (s, e) =>
            {
                e.Handled = true;
                log.Info("Log viewer: no new window for " + Short(e.Uri));
            };
            core.LaunchingExternalUriScheme += (s, e) =>
            {
                e.Cancel = true;
                log.Warn("Log viewer: blocked external link " + Short(e.Uri));
            };
            return state;
        }

        private static void Setting(Action set)
        {
            try
            {
                set();
            }
            catch (Exception e)
            {
                log.Warn("Log viewer: a browser setting is not available", e);
            }
        }

        // for the log: the address without its query, cut short
        private static string Short(string url)
        {
            if (url == null)
                return "";
            int end = url.IndexOfAny(new[] {'?', '#'});
            if (end >= 0)
                url = url.Substring(0, end);
            return url.Length > 120 ? url.Substring(0, 120) + "..." : url;
        }
    }
}
