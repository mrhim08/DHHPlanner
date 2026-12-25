using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace MissionPlanner.Utilities
{
    /// <summary>
    /// The Parameters page's search.
    /// </summary>
    public static class ParamSearch
    {
        /// <summary>
        /// The pattern for the text in the search box, * being any run of characters. Text that is not a valid pattern
        /// (a[) is searched for as plain text. Never throws.
        /// </summary>
        public static Regex Filter(string searchfor)
        {
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline;
            searchfor = searchfor ?? "";
            try
            {
                return new Regex(searchfor.Replace("*", ".*").Replace("..*", ".*"), options);
            }
            catch (ArgumentException)
            {
                return new Regex(string.Join(".*", searchfor.Split('*').Select(Regex.Escape)), options);
            }
        }
    }
}
