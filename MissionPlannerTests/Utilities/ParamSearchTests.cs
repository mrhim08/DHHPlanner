using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.GCSViews.ConfigurationView;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// The Parameters page's search: text that is not a valid pattern is searched for as plain text, and the table is
    /// never left hidden.
    /// </summary>
    [TestClass]
    public class ParamSearchTests
    {
        private static Regex Filter(string searchfor)
        {
            var type = typeof(MainV2).Assembly.GetType("MissionPlanner.Utilities.ParamSearch");
            Assert.IsNotNull(type, "MissionPlanner.Utilities.ParamSearch is not there: text such as a[ throws");
            var method = type.GetMethod("Filter", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] {typeof(string)}, null);
            Assert.IsNotNull(method, "static Regex ParamSearch.Filter(string) is not there");
            try
            {
                return (Regex) method.Invoke(null, new object[] {searchfor});
            }
            catch (TargetInvocationException e)
            {
                Assert.Fail("ParamSearch.Filter(\"" + searchfor + "\") threw " + e.InnerException.GetType().Name);
                return null;
            }
        }

        private static void Matches(string searchfor, string[] found, string[] notFound)
        {
            var filter = Filter(searchfor);
            foreach (var text in found)
                Assert.IsTrue(filter.IsMatch(text), searchfor + " does not find " + text);
            foreach (var text in notFound)
                Assert.IsFalse(filter.IsMatch(text), searchfor + " finds " + text);
        }

        [TestMethod]
        public void AnOpenBracketIsSearchedForAsText()
        {
            Matches("a[", new[] {"XA[1", "a["}, new[] {"AB", "a"});
        }

        [TestMethod]
        public void AnOpenParenthesisIsSearchedForAsText()
        {
            Matches("(", new[] {"Speed (m/s)"}, new[] {"Speed"});
        }

        [TestMethod]
        public void ALoneBackslashIsSearchedForAsText()
        {
            Matches("\\", new[] {"a\\b"}, new[] {"ab"});
        }

        [TestMethod]
        public void AStarInTextThatIsNotAPatternIsStillAnyRunOfCharacters()
        {
            Matches("*[", new[] {"ab[1", "["}, new[] {"ab"});
            Matches("AT*(", new[] {"atc_x (deg)"}, new[] {"ATC_X", "A("});
        }

        [TestMethod]
        public void TheRestOfTextThatIsNotAPatternIsPlain()
        {
            Matches("a.[", new[] {"xa.[x"}, new[] {"ab["});
        }

        [TestMethod]
        public void AValidPatternGivesTheRegexOfToday()
        {
            const RegexOptions today = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline;
            foreach (var text in new[] {"ATC*P", "^ATC", "ATC..*P", "a|b", ""})
            {
                var filter = Filter(text);
                Assert.AreEqual(text.Replace("*", ".*").Replace("..*", ".*"), filter.ToString(), "pattern of " + text);
                Assert.AreEqual(today, filter.Options, "options of " + text);
            }

            Matches("ATC*P", new[] {"ATC_RAT_RLL_P", "atc_p"}, new[] {"ATC_X"});
            Matches("^ATC", new[] {"ATC_X", "atc_x"}, new[] {"Q_ATC_X"});
        }

        // the real page, not shown, with these parameter names in its table
        private static void OnThePage(Action<DataGridView, Action<string>> check, params object[] names)
        {
            OnThePage(check, page => { }, names);
        }

        private static void OnThePage(Action<DataGridView, Action<string>> check, Action<ConfigRawParams> made,
            params object[] names)
        {
            var saved = Settings.CustomUserDataDirectory;
            var root = Path.Combine(Path.GetTempPath(), "DHHParamSearch-" + Guid.NewGuid().ToString("N"));
            Settings.CustomUserDataDirectory = root;
            Directory.CreateDirectory(Settings.GetUserDataDirectory());
            try
            {
                using (var page = new ConfigRawParams())
                {
                    const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
                    var table = (DataGridView) typeof(ConfigRawParams).GetField("Params", instance).GetValue(page);
                    var command = (DataGridViewColumn) typeof(ConfigRawParams).GetField("Command", instance)
                        .GetValue(page);
                    // the page's own flag while it fills the table: no options control for the current row, which would
                    // want a vehicle
                    typeof(ConfigRawParams).GetField("_filling", instance).SetValue(page, true);
                    foreach (var name in names)
                        table.Rows[table.Rows.Add()].Cells[command.Index].Value = name;
                    Assert.IsTrue(table.Visible, "setup: the table is not visible before the search");
                    var filterList = typeof(ConfigRawParams).GetMethod("filterList", instance);
                    Assert.IsNotNull(filterList, "setup: ConfigRawParams.filterList is not there");

                    made(page);
                    check(table, text => filterList.Invoke(page, new object[] {text}));
                }
            }
            finally
            {
                Settings.CustomUserDataDirectory = saved;
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        }

        [TestMethod]
        public void ThePageSearchedForTextThatIsNotAPatternShowsTheNamesThatContainIt()
        {
            OnThePage((table, search) =>
            {
                Exception thrown = null;
                try
                {
                    search("a[");
                }
                catch (TargetInvocationException e)
                {
                    thrown = e.InnerException;
                }

                Assert.IsNull(thrown, "the search for a[ threw " + thrown?.GetType().Name + ", the table visible: " +
                                      table.Visible);
                Assert.IsTrue(table.Visible, "the table is left hidden");
                CollectionAssert.AreEqual(new[] {true, false},
                    table.Rows.Cast<DataGridViewRow>().Where(a => !a.IsNewRow).Select(a => a.Visible).ToArray(),
                    "the rows shown");
            }, "XA[1", "ATC_P");
        }

        // a cell whose text cannot be had: something goes wrong in the middle of the search
        private sealed class Unreadable
        {
            public int Thrown;

            public override string ToString()
            {
                Thrown++;
                throw new InvalidOperationException("unreadable");
            }
        }

        [TestMethod]
        public void ThePagesTableIsShownAgainWhenTheSearchThrows()
        {
            var unreadable = new Unreadable();
            OnThePage((table, search) =>
            {
                var before = unreadable.Thrown;
                try
                {
                    search("ATC");
                }
                catch (TargetInvocationException)
                {
                    // whether it passes the error on is the page's choice
                }

                Assert.IsTrue(unreadable.Thrown > before, "setup: nothing was thrown while the search filtered");
                Assert.IsTrue(table.Visible, "the search threw in the middle and left the table hidden");
            }, unreadable);
        }

        [TestMethod]
        public void ThePagesRowsAndStateAreAsBeforeWhenTheSearchThrowsInTheMiddle()
        {
            var unreadable = new Unreadable();
            ConfigRawParams thePage = null;
            OnThePage((table, search) =>
            {
                var searchedEarly = typeof(ConfigRawParams).GetField("_searchedEarly",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(searchedEarly, "setup: ConfigRawParams._searchedEarly is not there");
                var rows = table.Rows.Cast<DataGridViewRow>().Where(a => !a.IsNewRow).ToArray();
                // the first is hidden already and the search would show it; the second is shown and it would hide it
                rows[0].Visible = false;
                var shown = rows.Select(a => a.Visible).ToArray();
                var early = searchedEarly.GetValue(thePage);
                var before = unreadable.Thrown;

                try
                {
                    search("XY");
                }
                catch (TargetInvocationException)
                {
                    // whether it passes the error on is the page's choice
                }

                Assert.IsTrue(unreadable.Thrown > before, "setup: nothing was thrown while the search filtered");
                Assert.AreEqual(
                    "rows shown: " + string.Join(",", shown) + "; _searchedEarly: " + early,
                    "rows shown: " + string.Join(",", rows.Select(a => a.Visible)) + "; _searchedEarly: " +
                    searchedEarly.GetValue(thePage),
                    "the search threw on the last row and left what it had set");
            }, page => thePage = page, "XY_FIRST", "ATC_P", unreadable);
        }
    }
}
