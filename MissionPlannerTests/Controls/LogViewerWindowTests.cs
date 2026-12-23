using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Controls.Tests
{
    /// <summary>
    /// View Log is TitanPlanner's: it opens the UAV Log Viewer website in <c>LogViewerWindow</c>, a <c>WebWindow</c> of its
    /// own, on the log the user picked (the log's folder served to the page by a WebView2 virtual host; nothing is
    /// uploaded). The window type is looked up by name, and the call sites are read from the methods' IL, so a missing
    /// type fails an assertion instead of stopping the build.
    /// </summary>
    [TestClass]
    public class LogViewerWindowTests
    {
        private const string TypeName = "MissionPlanner.Controls.LogViewerWindow";

        private static Assembly App => typeof(MainV2).Assembly;

        private static Type Window => App.GetType(TypeName, false);

        private static Type RequireWindow()
        {
            var type = Window;
            Assert.IsNotNull(type, TypeName + " is not in " + App.GetName().Name);
            return type;
        }

        private static MethodInfo Method(string typeName, string name)
        {
            var type = App.GetType(typeName, true);
            var method = type
                .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
                            BindingFlags.DeclaredOnly)
                .FirstOrDefault(a => a.Name == name);
            Assert.IsNotNull(method, typeName + "." + name + " is not there");
            return method;
        }

        [TestMethod]
        public void TheLogViewerWindowIsAWebWindow()
        {
            var type = RequireWindow();

            Assert.IsTrue(type.IsPublic, "LogViewerWindow is not public");
            Assert.AreEqual(typeof(WebWindow), type.BaseType, "LogViewerWindow is not a WebWindow");
        }

        [TestMethod]
        public void TheLogViewerWindowOpensAndShowsALog()
        {
            var type = RequireWindow();

            var show = type.GetMethod("ShowWindow", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes,
                null);
            Assert.IsNotNull(show, "LogViewerWindow.ShowWindow() is not there");
            var showLog = type.GetMethod("ShowLog", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(string)}, null);
            Assert.IsNotNull(showLog, "LogViewerWindow.ShowLog(string) is not there");
        }

        [TestMethod]
        public void TheViewerIsThePackagedPageAndTheLogsFolderIsServedFromAVirtualHost()
        {
            var type = RequireWindow();

            Assert.AreEqual("https://viewer.dhhplanner.example/index.html", Constant(type, "ViewerUrl"));
            Assert.AreEqual("logs.titanplanner.example", Constant(type, "LogsHost"));
        }

        [TestMethod]
        public void ThePageNeverProbesTheNetwork()
        {
            // a non-null UnreachableMessage makes ConfigWebPage try a TCP connection to the host first
            var page = RequireWindow().GetNestedType("Page", BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(page, "LogViewerWindow.Page is not there");

            var property = page.GetProperty("UnreachableMessage",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            Assert.IsNull(property, "LogViewerWindow.Page still overrides UnreachableMessage");
        }

        [TestMethod]
        public void ThePageSetsUpTheLocalViewerBeforeItNavigates()
        {
            var before = Method("MissionPlanner.Controls.LogViewerWindow+Page", "BeforeNavigate");

            Assert.IsTrue(
                Called(before).Any(a => a.DeclaringType?.FullName == "DHH.Planner.LogViewerAssets" &&
                                        a.Name == "Apply"),
                "LogViewerWindow.Page.BeforeNavigate doesn't call LogViewerAssets.Apply");
        }

        private static object Constant(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(field, "LogViewerWindow." + name + " is not there");
            return field.GetRawConstantValue();
        }

        [TestMethod]
        public void TheViewerAndItsHostAreInTheBuild()
        {
            // string constants sit in the assembly as UTF-16
            var data = File.ReadAllBytes(App.Location);
            foreach (var needle in new[] {"viewer.dhhplanner.example", "logs.titanplanner.example"})
                Assert.AreNotEqual(-1, IndexOf(data, Encoding.Unicode.GetBytes(needle)),
                    "'" + needle + "' is not in " + App.GetName().Name);
        }

        [TestMethod]
        public void ThePageMapsAFolderWithOnlyTheLogNotTheLogsOwnFolder()
        {
            // the virtual host reads every file of its folder and WebView2 raises no request event for it
            var before = Method("MissionPlanner.Controls.LogViewerWindow+Page", "BeforeNavigate");
            var called = Called(before);

            Assert.IsTrue(
                called.Any(a => a.DeclaringType?.FullName == "DHH.Planner.LogViewerAssets" && a.Name == "LogFolder"),
                "BeforeNavigate doesn't call LogViewerAssets.LogFolder");
            Assert.IsFalse(called.Any(a => a.DeclaringType == typeof(Path) && a.Name == "GetDirectoryName"),
                "BeforeNavigate still maps the log's own folder (Path.GetDirectoryName)");
        }

        [TestMethod]
        public void NoPageOfTitansIsInTheBuild()
        {
            // no address on Titan's site at all: not the log viewer, not the TitanLRS flasher
            var data = File.ReadAllBytes(App.Location);
            const string needle = "titan-dynamics.github.io";
            Assert.AreEqual(-1, IndexOf(data, Encoding.Unicode.GetBytes(needle)),
                "'" + needle + "' (UTF-16) is still in " + App.GetName().Name);
            Assert.AreEqual(-1, IndexOf(data, Encoding.UTF8.GetBytes(needle)),
                "'" + needle + "' (UTF-8) is still in " + App.GetName().Name);
        }

        [TestMethod]
        public void TheViewerUrlIsOneConstantInTheWindowAndTheAssets()
        {
            var assets = App.GetType("DHH.Planner.LogViewerAssets", false);
            Assert.IsNotNull(assets, "DHH.Planner.LogViewerAssets is not in " + App.GetName().Name);
            var field = assets.GetField("ViewerUrl", BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(field, "LogViewerAssets.ViewerUrl is not there");

            Assert.AreEqual(Constant(RequireWindow(), "ViewerUrl"), field.GetRawConstantValue());
        }

        [TestMethod]
        public void TheFlyScreensViewLogOpensTheLogViewerWindow()
        {
            var window = RequireWindow();
            var click = Method("MissionPlanner.GCSViews.FlightData", "BUT_logbrowse_Click");

            Assert.IsTrue(Called(click).Any(a => a.DeclaringType == window && a.Name == "ShowLog"),
                "View Log doesn't call LogViewerWindow.ShowLog");
            Assert.IsFalse(Makes(click, "MissionPlanner.Log.LogBrowse"),
                "View Log still makes a LogBrowse itself");
        }

        [TestMethod]
        public void TheLogIndexViewsALogInTheLogViewerWindow()
        {
            var window = RequireWindow();
            var view = Method("MissionPlanner.Log.LogIndex", "View");

            Assert.IsTrue(Called(view).Any(a => a.DeclaringType == window && a.Name == "ShowLog"),
                "Log Index's View doesn't call LogViewerWindow.ShowLog");
        }

        [TestMethod]
        public void TheLogIndexSendsTextLogsToTheLogBrowser()
        {
            // the viewer doesn't read text logs (.log): those go to the log browser
            var view = Method("MissionPlanner.Log.LogIndex", "View");

            Assert.IsTrue(Makes(view, "MissionPlanner.Log.LogBrowse"), "Log Index's View makes no LogBrowse for .log logs");
            Assert.IsTrue(Strings(view).Contains(".log"), "Log Index's View doesn't test for .log logs");
            Assert.IsFalse(Strings(view).Contains(".tlog"),
                "Log Index's View stops .tlog logs (the viewer opens them)");
        }

        [TestMethod]
        public void TheLogsTabKeepsReviewLogLegacyOnTheLogBrowser()
        {
            var review = Method("MissionPlanner.GCSViews.FlightData", "ReviewLogLegacy");

            Assert.IsTrue(Makes(review, "MissionPlanner.Log.LogBrowse"), "ReviewLogLegacy doesn't make a LogBrowse");
            var data = File.ReadAllBytes(App.Location);
            Assert.AreNotEqual(-1, IndexOf(data, Encoding.Unicode.GetBytes("Review Log [Legacy]")),
                "the Logs tab has no 'Review Log [Legacy]' action");
        }

        [TestMethod]
        public void TheCallReaderSeesACallAMethodMakes()
        {
            // the same in DHHPlanner's View and Titan's: a log that isn't there is said so
            var view = Method("MissionPlanner.Log.LogIndex", "View");

            Assert.IsTrue(Called(view).Any(a => a.DeclaringType == typeof(File) && a.Name == "Exists"),
                "the IL reader found no File.Exists in LogIndex.View");
        }

        [TestMethod]
        public void TheWebWindowStillOpensAnotherSite()
        {
            // Motor Setup's guide
            var open = typeof(WebWindow).GetMethod("Open", BindingFlags.Public | BindingFlags.Static, null,
                new[] {typeof(string), typeof(string), typeof(string)}, null);

            Assert.IsNotNull(open, "WebWindow.Open(title, url, unreachable) is not there");
        }

        [TestMethod]
        public void ThePageGetsItsBrowserEnvironmentFromPrepare()
        {
            // the browser's folder, arguments and crash reporting are options of its environment, made before the
            // page starts its CoreWebView2 with it
            var environment = Method("MissionPlanner.Controls.LogViewerWindow+Page", "BrowserEnvironment");

            Assert.IsTrue(
                Called(environment).Any(a => a.DeclaringType?.FullName == "DHH.Planner.LogViewerAssets" &&
                                             a.Name == "Prepare"),
                "LogViewerWindow.Page.BrowserEnvironment doesn't call LogViewerAssets.Prepare");
        }

        [TestMethod]
        public void ThePageNoLongerPreparesTheBrowserInBeforeFirstLoad()
        {
            // the environment is made once, by BrowserEnvironment: Prepare in both would make two
            var type = App.GetType("MissionPlanner.Controls.LogViewerWindow+Page", true);
            var before = type.GetMethod("BeforeFirstLoad", BindingFlags.Instance | BindingFlags.Public |
                                                           BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

            Assert.IsTrue(before == null || !Called(before).Any(a => a.Name == "Prepare"),
                "LogViewerWindow.Page.BeforeFirstLoad still calls Prepare");
        }

        private sealed class BlankPage : GCSViews.ConfigurationView.ConfigWebPage
        {
            protected override string Url => "about:blank";
        }

        [TestMethod]
        public void AConfigWebPageKeepsTheSharedBrowserByDefault()
        {
            // the page's own environment is null: the app's shared browser, as before
            var method = typeof(GCSViews.ConfigurationView.ConfigWebPage).GetMethod("BrowserEnvironment",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            Assert.IsNotNull(method, "ConfigWebPage.BrowserEnvironment() is not there");
            Assert.IsTrue(method.IsFamily && method.IsVirtual && !method.IsAbstract,
                "ConfigWebPage.BrowserEnvironment() is not protected virtual");

            object task = null;
            string failure = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    using (var page = new BlankPage())
                        task = method.Invoke(page, null);
                }
                catch (Exception e)
                {
                    failure = e.ToString();
                }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            Assert.IsTrue(thread.Join(30000), "the call did not return within 30 seconds");

            Assert.IsNull(failure, failure);
            var typed = task as System.Threading.Tasks.Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment>;
            Assert.IsNotNull(typed, "BrowserEnvironment() did not return a Task<CoreWebView2Environment>");
            Assert.IsTrue(typed.Wait(5000), "the task did not complete");
            Assert.IsNull(typed.Result, "the default environment is not null");
        }

        // everything LogViewerAssets runs: its methods, and those of its nested types (lambdas, closures)
        private static List<MethodBase> AssetsCalls()
        {
            var assets = App.GetType("DHH.Planner.LogViewerAssets", false);
            Assert.IsNotNull(assets, "DHH.Planner.LogViewerAssets is not in " + App.GetName().Name);
            var all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
                      BindingFlags.DeclaredOnly;
            var result = new List<MethodBase>();
            var types = new Stack<Type>();
            types.Push(assets);
            while (types.Count > 0)
            {
                var type = types.Pop();
                foreach (var nested in type.GetNestedTypes(all))
                    types.Push(nested);
                var methods = type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all));
                foreach (var method in methods)
                    if (method.GetMethodBody() != null)
                        result.AddRange(Called(method));
            }

            return result;
        }

        [TestMethod]
        public void TheAssetsNeverStartAProcess()
        {
            // a link in the viewer opens nothing outside the window
            var starts = AssetsCalls().Where(a => a.DeclaringType == typeof(System.Diagnostics.Process) &&
                                                  a.Name == "Start").ToList();

            Assert.AreEqual(0, starts.Count, "LogViewerAssets still calls Process.Start");
        }

        [TestMethod]
        public void TheAssetsWatchExternalUriSchemes()
        {
            Assert.IsTrue(AssetsCalls().Any(a => a.Name == "add_LaunchingExternalUriScheme"),
                "LogViewerAssets doesn't subscribe to LaunchingExternalUriScheme");
        }

        [TestMethod]
        public void TheAssetsFilterRequestsOfEverySourceKind()
        {
            var filters = AssetsCalls().Where(a => a.Name == "AddWebResourceRequestedFilter").ToList();

            Assert.IsTrue(filters.Count > 0, "LogViewerAssets doesn't call AddWebResourceRequestedFilter");
            Assert.IsTrue(filters.All(a => a.GetParameters().Length == 3),
                "AddWebResourceRequestedFilter is called without the SourceKinds argument");
        }

        private static int IndexOf(byte[] data, byte[] pattern)
        {
            for (int i = 0; i <= data.Length - pattern.Length; i++)
            {
                int j = 0;
                while (j < pattern.Length && data[i + j] == pattern[j])
                    j++;
                if (j == pattern.Length)
                    return i;
            }

            return -1;
        }

        private static bool Makes(MethodBase method, string typeName)
        {
            return Called(method).Any(a => a.IsConstructor && a.DeclaringType?.FullName == typeName);
        }

        // the methods and constructors a method calls, read from its IL
        private static List<MethodBase> Called(MethodBase method)
        {
            var result = new List<MethodBase>();
            foreach (var instruction in Read(method))
                if (instruction.Code.OperandType == OperandType.InlineMethod)
                    try
                    {
                        result.Add(method.Module.ResolveMethod(instruction.Token));
                    }
                    catch (ArgumentException)
                    {
                    }

            return result;
        }

        // the strings a method loads
        private static List<string> Strings(MethodBase method)
        {
            return Read(method).Where(a => a.Code == OpCodes.Ldstr)
                .Select(a => method.Module.ResolveString(a.Token)).ToList();
        }

        private struct Instruction
        {
            public OpCode Code;
            public int Token;
        }

        private static readonly Dictionary<short, OpCode> OpCodeTable = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static).Select(a => (OpCode) a.GetValue(null))
            .ToDictionary(a => a.Value);

        private static List<Instruction> Read(MethodBase method)
        {
            var il = method.GetMethodBody().GetILAsByteArray();
            var list = new List<Instruction>();
            int i = 0;
            while (i < il.Length)
            {
                short value = il[i++];
                if (value == 0xFE)
                    value = (short) (0xFE00 | il[i++]);
                var code = OpCodeTable[value];
                int token = 0;
                switch (code.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        i += 1;
                        break;
                    case OperandType.InlineVar:
                        i += 2;
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        i += 8;
                        break;
                    case OperandType.InlineSwitch:
                        i += 4 + 4 * BitConverter.ToInt32(il, i);
                        break;
                    default:
                        token = BitConverter.ToInt32(il, i);
                        i += 4;
                        break;
                }

                list.Add(new Instruction {Code = code, Token = token});
            }

            return list;
        }
    }
}
