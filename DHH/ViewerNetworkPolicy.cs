// ViewerNetworkPolicy - what the packaged log viewer may reach (pure logic, no WebView2) so tests can call it.
using System;

namespace DHH.Planner
{
    public static class ViewerNetworkPolicy
    {
        public const string ViewerHost = "viewer.dhhplanner.example";

        // the name the log viewer window maps to the folder of the log shown
        public const string LogsHost = "logs.titanplanner.example";

        // A request the viewer page may make: its own files, the one log being viewed, in-page data. Never throws.
        public static bool IsAllowedRequest(string url, string logFileName)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                || string.Equals(url, "about:blank", StringComparison.OrdinalIgnoreCase))
                return true;
            if (url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                return IsHttps(url.Substring(5), ViewerHost) != null;

            var uri = IsHttps(url, ViewerHost) ?? IsHttps(url, LogsHost);
            if (uri == null)
                return false;
            if (uri.Host == ViewerHost)
                return true;

            // the logs host serves one file; judged on the text sent, before the Uri class tidies dots away
            if (string.IsNullOrEmpty(logFileName))
                return false;
            var scheme = url.IndexOf("://", StringComparison.Ordinal);
            if (scheme < 0)
                return false;
            var rest = url.Substring(scheme + 3);
            var end = rest.IndexOfAny(new[] {'?', '#'});
            if (end >= 0)
                rest = rest.Substring(0, end);
            var slash = rest.IndexOf('/');
            if (slash < 0 || rest.IndexOf('\\') >= 0)
                return false;
            var path = rest.Substring(slash);
            try
            {
                return string.Equals(Uri.UnescapeDataString(path), "/" + logFileName, StringComparison.Ordinal);
            }
            catch (UriFormatException)
            {
                return false;
            }
        }

        // Where the viewer window may go: its own pages (and the blank page it starts on).
        public static bool IsAllowedNavigation(string url)
        {
            if (string.Equals(url, "about:blank", StringComparison.OrdinalIgnoreCase))
                return true;
            return !string.IsNullOrWhiteSpace(url) && IsHttps(url, ViewerHost) != null;
        }

        // The Uri when url is https on the default port, without credentials, at exactly this host; else null.
        private static Uri IsHttps(string url, string host)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return null;
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0)
                return null;
            return uri.Host == host ? uri : null;
        }
    }
}
