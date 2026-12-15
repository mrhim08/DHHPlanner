// ProfileFolder - pure logic for the aircraft profile folder (no WinForms, no MainV2) so tests can call it.
using System;
using System.Text;

namespace DHH.Planner
{
    public static class ProfileFolder
    {
        public class Choice
        {
            public string Folder;    // folder to read profiles from
            public bool Custom;      // the user chose it (not one of the defaults)
            public bool Missing;     // the folder does not exist
        }

        // Settings key for the folder of one machine; config.xml may be shared by several machines.
        public static string SettingKey(string machineName)
        {
            if (string.IsNullOrWhiteSpace(machineName)) return "dhh_profile_folder_UNKNOWN";
            var sb = new StringBuilder("dhh_profile_folder_");
            foreach (var ch in machineName.ToUpperInvariant())
            {
                bool allowed = (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_';
                sb.Append(allowed ? ch : '_');
            }
            return sb.ToString();
        }

        // A chosen folder that is gone is reported as missing; it never falls back to a default.
        public static Choice Resolve(string configured, string userDefault, string installDefault, Func<string, bool> exists)
        {
            var path = configured == null ? "" : configured.Trim();
            if (path.Length > 0)
                return new Choice { Folder = path, Custom = true, Missing = !exists(path) };
            if (exists(userDefault)) return new Choice { Folder = userDefault };
            if (exists(installDefault)) return new Choice { Folder = installDefault };
            return new Choice { Folder = userDefault, Missing = true };
        }

        // Why a profile is left out of the list, or null when it is usable.
        public static string SkipReason(string matchFirmware, int requireParamCount)
        {
            if (string.IsNullOrWhiteSpace(matchFirmware))
                return "thiếu match.firmware trong profile.json, hồ sơ bị bỏ qua";
            return requireParamCount <= 0
                ? "thiếu match.requireParams trong profile.json, hồ sơ bị bỏ qua"
                : null;
        }

        // "Last seen armed" flag: set by any armed reading, cleared only by a live disarmed one.
        // Without live data (link lost, stale) the previous value stays.
        public static bool ArmedLatch(bool latched, bool live, bool armed)
        {
            if (armed) return true;
            return live ? false : latched;
        }

        // The folder may only change while the vehicle is disarmed and no command is in flight.
        public static bool CanChange(bool armed, bool busy)
        {
            return !armed && !busy;
        }
    }
}
