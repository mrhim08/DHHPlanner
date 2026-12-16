using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Microsoft.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    // WebView2 puts its profile next to the exe unless WEBVIEW2_USER_DATA_FOLDER is set. When the install folder
    // is writable only by admins, that fails with 0x80070005 and the web pages stay blank.
    // MissionPlanner.Utilities.WebViewDataFolder.Set() must point the profile at <LocalAppData>\<AppConfigName>\WebView2
    // unless the variable already has a value. The class is reached by reflection so the project builds before it exists.
    [TestClass]
    public class WebViewDataFolderTests
    {
        const string Variable = "WEBVIEW2_USER_DATA_FOLDER";
        const string TypeName = "MissionPlanner.Utilities.WebViewDataFolder";
        const int Inconclusive = 77;

        string _savedVariable;
        string _savedName;

        [TestInitialize]
        public void Init()
        {
            _savedVariable = Environment.GetEnvironmentVariable(Variable);
            _savedName = Settings.AppConfigName;
            Environment.SetEnvironmentVariable(Variable, null);
        }

        [TestCleanup]
        public void Restore()
        {
            Environment.SetEnvironmentVariable(Variable, _savedVariable);
            Settings.AppConfigName = _savedName;
        }

        static Type FindType()
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies().ToList();
            assemblies.Add(typeof(Settings).Assembly);
            try { assemblies.Add(Assembly.Load("MissionPlanner")); } catch { }
            return assemblies.Select(a => a.GetType(TypeName, false)).FirstOrDefault(t => t != null);
        }

        static Type RequireType()
        {
            var type = FindType();
            Assert.IsNotNull(type, "class " + TypeName + " does not exist (expected in Utilities\\WebViewDataFolder.cs)");
            return type;
        }

        static void CallSet()
        {
            var method = RequireType().GetMethod("Set",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            Assert.IsNotNull(method, TypeName + " has no static parameterless Set()");
            try
            {
                method.Invoke(null, null);
            }
            catch (TargetInvocationException ex)
            {
                Assert.Fail("Set() threw " + ex.InnerException);
            }
        }

        static string Expected(string name)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name, "WebView2");
        }

        [TestMethod]
        public void Set_WhenVariableIsEmpty_PointsToLocalAppDataConfigNameWebView2()
        {
            Settings.AppConfigName = "DHHPlannerUnitTest";
            CallSet();
            Assert.AreEqual(Expected("DHHPlannerUnitTest"), Environment.GetEnvironmentVariable(Variable),
                Variable + " after Set() with no value before");
        }

        [TestMethod]
        public void Set_WhenVariableAlreadyHasValue_KeepsIt()
        {
            Settings.AppConfigName = "DHHPlannerUnitTest";
            var custom = Path.Combine(Path.GetTempPath(), "custom-webview-profile");
            Environment.SetEnvironmentVariable(Variable, custom);
            CallSet();
            Assert.AreEqual(custom, Environment.GetEnvironmentVariable(Variable),
                Variable + " must keep the value the user set");
        }

        [TestMethod]
        public void Set_FollowsAppConfigName()
        {
            Settings.AppConfigName = "OtherAppName";
            CallSet();
            Assert.AreEqual(Expected("OtherAppName"), Environment.GetEnvironmentVariable(Variable),
                Variable + " must use the current Settings.AppConfigName");
        }

        [TestMethod]
        public void Set_DoesNotCreateTheFolder()
        {
            var name = "DHHPlannerNoCreate_" + Guid.NewGuid().ToString("N");
            Settings.AppConfigName = name;
            CallSet();
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name);
            try
            {
                Assert.AreEqual(Expected(name), Environment.GetEnvironmentVariable(Variable));
                Assert.IsFalse(Directory.Exists(root), "Set() created " + root + " (WebView2 creates it itself)");
            }
            finally
            {
                try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
            }
        }

        // IL offset of the first call to target inside body, or -1 (scans for the call opcode 0x28 and resolves its token)
        internal static int FirstCallOffset(MethodBase body, MethodBase target)
        {
            var il = body.GetMethodBody().GetILAsByteArray();
            for (var i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x28)
                    continue;
                MethodBase called;
                try { called = body.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1), body.DeclaringType.GetGenericArguments(), null); }
                catch (Exception) { continue; }
                if (called != null && called.MetadataToken == target.MetadataToken && called.Module == target.Module)
                    return i;
            }
            return -1;
        }

        // the app must set the variable before anything can start WebView2, so Main calls Set() before Start()
        [TestMethod]
        public void ProgramMain_CallsSetBeforeStart()
        {
            var set = RequireType().GetMethod("Set", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            Assert.IsNotNull(set, TypeName + " has no static parameterless Set()");
            var program = Assembly.Load("MissionPlanner").GetType("MissionPlanner.Program", true);
            var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var main = program.GetMethod("Main", flags);
            var start = program.GetMethod("Start", flags);
            Assert.IsNotNull(main, "Program.Main not found");
            Assert.IsNotNull(start, "Program.Start not found");

            var setAt = FirstCallOffset(main, set);
            var startAt = FirstCallOffset(main, start);
            Assert.IsTrue(setAt >= 0, "Program.Main does not call WebViewDataFolder.Set()");
            Assert.IsTrue(startAt >= 0, "Program.Main does not call Program.Start()");
            Assert.IsTrue(setAt < startAt, "Program.Main calls WebViewDataFolder.Set() at IL " + setAt + ", after Program.Start() at IL " + startAt);
        }

        // the scanner itself: a method without the call must be reported as not calling it
        static void WithCall() { Environment.GetEnvironmentVariable("x"); }
        static void WithoutCall() { Environment.GetCommandLineArgs(); }

        [TestMethod]
        public void FirstCallOffset_FindsPresentCallAndMissesAbsentOne()
        {
            var target = typeof(Environment).GetMethod("GetEnvironmentVariable", new[] { typeof(string) });
            var flags = BindingFlags.Static | BindingFlags.NonPublic;
            Assert.IsTrue(FirstCallOffset(typeof(WebViewDataFolderTests).GetMethod("WithCall", flags), target) >= 0, "call not found");
            Assert.AreEqual(-1, FirstCallOffset(typeof(WebViewDataFolderTests).GetMethod("WithoutCall", flags), target));
        }

        // ---- real behavior: WebView2 started from an exe whose folder refuses writes ----

        // args: scenario(set|noset) settingsAssemblyPath configName folderAssemblyPath
        const string ChildSource = @"
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

static class Child
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    [STAThread]
    static int Main(string[] a)
    {
        try
        {
            if (string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString())) { Console.WriteLine(""no WebView2 runtime""); return 77; }
        }
        catch (Exception ex) { Console.WriteLine(""no WebView2 runtime: "" + ex.Message); return 77; }

        var settings = Assembly.LoadFrom(a[1]).GetType(""MissionPlanner.Utilities.Settings"");
        settings.GetProperty(""AppConfigName"").SetValue(null, a[2], null);
        if (a[0] == ""set"")
        {
            var type = Assembly.LoadFrom(a[3]).GetType(""MissionPlanner.Utilities.WebViewDataFolder"");
            type.GetMethod(""Set"", All, null, Type.EmptyTypes, null).Invoke(null, null);
        }

        var form = new Form { ShowInTaskbar = false, Width = 300, Height = 300 };
        var web = new WebView2 { Dock = DockStyle.Fill };
        form.Controls.Add(web);
        form.Show();
        try
        {
            var task = web.EnsureCoreWebView2Async(null);
            var sw = Stopwatch.StartNew();
            while (!task.IsCompleted && sw.ElapsedMilliseconds < 60000) { Application.DoEvents(); Thread.Sleep(10); }
            if (!task.IsCompleted) { Console.WriteLine(""EnsureCoreWebView2Async timed out""); return 3; }
            task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.WriteLine(""THREW "" + ex.GetType().Name + "" 0x"" + ex.HResult.ToString(""X8"") + "": "" + ex.Message);
            return 2;
        }

        var exeDir = AppDomain.CurrentDomain.BaseDirectory;
        var beside = Directory.GetDirectories(exeDir, ""*.WebView2"");
        if (beside.Length > 0) { Console.WriteLine(""profile next to the exe: "" + beside[0]); return 4; }
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), a[2], ""WebView2"");
        if (!Directory.Exists(expected)) { Console.WriteLine(""profile folder not created at "" + expected); return 5; }
        web.Dispose();
        form.Dispose();
        Console.WriteLine(""OK"");
        return 0;
    }
}";

        static string RunChild(string scenario, string configName, out int exitCode)
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var dir = Path.Combine(Path.GetTempPath(), "WebViewLocked_" + Guid.NewGuid().ToString("N"));
            var user = WindowsIdentity.GetCurrent().User;
            DirectorySecurity security = null;
            FileSystemAccessRule deny = null;
            var profileRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), configName);
            try
            {
                Directory.CreateDirectory(dir);
                var exe = Path.Combine(dir, "WebViewChild.exe");
                var options = new CompilerParameters { OutputAssembly = exe, GenerateExecutable = true };
                foreach (var r in new[]
                         {
                             "System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll",
                             Path.Combine(baseDir, "Microsoft.Web.WebView2.Core.dll"),
                             Path.Combine(baseDir, "Microsoft.Web.WebView2.WinForms.dll")
                         })
                    options.ReferencedAssemblies.Add(r);
                var result = new CSharpCodeProvider().CompileAssemblyFromSource(options, ChildSource);
                if (result.Errors.HasErrors)
                    Assert.Fail("test setup: child exe did not compile" + Environment.NewLine +
                                string.Join(Environment.NewLine, result.Errors.Cast<CompilerError>().Select(e => e.ToString())));

                foreach (var f in new[] { "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll" })
                    File.Copy(Path.Combine(baseDir, f), Path.Combine(dir, f));
                foreach (var loader in Directory.GetFiles(Path.Combine(baseDir, "runtimes"), "WebView2Loader.dll", SearchOption.AllDirectories))
                {
                    var rel = loader.Substring(baseDir.Length).TrimStart('\\', '/');
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, rel)));
                    File.Copy(loader, Path.Combine(dir, rel));
                }
                var config = Path.Combine(baseDir, "MissionPlannerTests.dll.config");
                if (File.Exists(config))
                    File.Copy(config, exe + ".config", true);

                // refuse creating files and folders in the exe's folder for the current user (an admin-only install folder)
                security = Directory.GetAccessControl(dir);
                deny = new FileSystemAccessRule(user,
                    FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories | FileSystemRights.AppendData |
                    FileSystemRights.WriteData | FileSystemRights.DeleteSubdirectoriesAndFiles,
                    InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
                security.AddAccessRule(deny);
                Directory.SetAccessControl(dir, security);

                try
                {
                    File.WriteAllText(Path.Combine(dir, "probe.txt"), "x");
                    Assert.Inconclusive("test setup: the ACL did not stop writing to " + dir);
                }
                catch (UnauthorizedAccessException)
                {
                }

                var psi = new ProcessStartInfo(exe, scenario + " \"" + typeof(Settings).Assembly.Location + "\" " + configName +
                                                   " \"" + (FindType() ?? typeof(Settings)).Assembly.Location + "\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.EnvironmentVariables.Remove(Variable);

                using (var p = Process.Start(psi))
                {
                    var stdout = p.StandardOutput.ReadToEndAsync();
                    var stderr = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(120000))
                    {
                        p.Kill();
                        Assert.Fail(scenario + ": child timed out");
                    }
                    p.WaitForExit();
                    exitCode = p.ExitCode;
                    var output = (stdout.Result + stderr.Result).Trim();
                    return output.Length > 800 ? output.Substring(0, 800) : output;
                }
            }
            finally
            {
                try
                {
                    if (security != null && deny != null)
                    {
                        security.RemoveAccessRuleSpecific(deny);
                        Directory.SetAccessControl(dir, security);
                    }
                }
                catch { }
                Cleanup(dir);
                Cleanup(profileRoot);
            }
        }

        // the browser processes the child started can hold the profile for a moment after it exits
        static void Cleanup(string path)
        {
            if (!Directory.Exists(path))
                return;
            for (var i = 0; i < 20; i++)
            {
                try
                {
                    Directory.Delete(path, true);
                    return;
                }
                catch
                {
                    Thread.Sleep(500);
                }
            }
        }

        [TestMethod]
        public void WebView_InFolderThatRefusesWrites_StartsAfterSet()
        {
            RequireType();
            int code;
            var output = RunChild("set", "DHHPlannerWebViewTest_" + Guid.NewGuid().ToString("N"), out code);
            if (code == Inconclusive)
                Assert.Inconclusive(output);
            Assert.AreEqual(0, code, "EnsureCoreWebView2Async(null) after Set() from a write-protected exe folder: exit 0x" +
                                     code.ToString("X") + Environment.NewLine + output);
            StringAssert.EndsWith(output, "OK");
        }

        // control: without Set() the same setup must fail with 0x80070005, so the test above would catch a missing fix
        [TestMethod]
        public void WebView_InFolderThatRefusesWrites_FailsWithAccessDeniedWithoutSet()
        {
            int code;
            var output = RunChild("noset", "DHHPlannerWebViewTest_" + Guid.NewGuid().ToString("N"), out code);
            if (code == Inconclusive)
                Assert.Inconclusive(output);
            Assert.AreEqual(2, code, "expected EnsureCoreWebView2Async to throw, exit 0x" + code.ToString("X") + Environment.NewLine + output);
            StringAssert.Contains(output, "80070005");
        }
    }
}
