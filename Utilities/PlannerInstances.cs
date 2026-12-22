using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MissionPlanner.Utilities
{
    /// <summary>
    /// Which running copies of the app run from one folder: an update needs all of them gone, as each holds the
    /// folder's files. Linked into Updater.csproj too, so it uses nothing but the framework.
    /// </summary>
    public static class PlannerInstances
    {
        /// <summary>
        /// The processes the Updater waits for: the one that started it (even if it isn't in the list any more) and
        /// every other MissionPlanner.exe from the folder. <paramref name="running"/> is (pid, the exe's path, null or
        /// empty where it couldn't be read).
        /// </summary>
        public static int[] PidsToWait(int? requestedPid, IEnumerable<KeyValuePair<int, string>> running, string folder)
        {
            var pids = new List<int>();
            if (requestedPid.HasValue)
                pids.Add(requestedPid.Value);
            pids.AddRange(InFolder(running, folder));
            return pids.Distinct().ToArray();
        }

        /// <summary>The copies from the folder other than this one (<paramref name="ownPid"/>).</summary>
        public static int[] OtherInstances(int ownPid, IEnumerable<KeyValuePair<int, string>> running, string folder)
        {
            return InFolder(running, folder).Where(pid => pid != ownPid).Distinct().ToArray();
        }

        public static string CloseOthersMessage(int count)
        {
            return count == 1
                ? "Another DHHPlanner is running from this folder. Close it, then update again."
                : count + " other copies of DHHPlanner are running from this folder. Close them, then update again.";
        }

        private static IEnumerable<int> InFolder(IEnumerable<KeyValuePair<int, string>> running, string folder)
        {
            var wanted = Trim(folder);
            foreach (var item in running ?? Enumerable.Empty<KeyValuePair<int, string>>())
            {
                if (string.IsNullOrEmpty(item.Value))
                    continue;

                string dir, name;
                try
                {
                    dir = Path.GetDirectoryName(item.Value);
                    name = Path.GetFileName(item.Value);
                }
                catch (ArgumentException)
                {
                    continue; // not a path
                }

                if (string.Equals(name, "MissionPlanner.exe", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Trim(dir), wanted, StringComparison.OrdinalIgnoreCase))
                    yield return item.Key;
            }
        }

        private static string Trim(string folder)
        {
            return (folder ?? "").TrimEnd('\\', '/');
        }
    }
}
