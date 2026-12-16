using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Microsoft.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Controls.Tests
{
    // HUD.Dispose must not touch GL from the finalizer thread or from another control's context. Calling GL
    // without a current context can raise an AccessViolation that kills the whole process, so each scenario runs
    // in a child process (a tiny exe compiled on the fly) and the test asserts on its exit code and output.
    [TestClass]
    public class HudDisposeTests
    {
        const int Inconclusive = 77;

        // args[0] picks the scenario; the child prints "OK" and exits 0 when the behavior is right
        const string ChildSource = @"
using System;
using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using OpenTK;
using MissionPlanner.Controls;
using OpenTK.Graphics.OpenGL;

static class Child
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    static object NewCharacter(HUD h, int textureId)
    {
        var type = typeof(HUD).GetNestedType(""character"", BindingFlags.NonPublic);
        var c = Activator.CreateInstance(type, true);
        type.GetField(""gltextureid"").SetValue(c, textureId);
        return c;
    }

    // fills one slot of _texture and one entry of charDict with fake texture ids
    static int NewTexture()
    {
        int id;
        GL.GenTextures(1, out id);
        GL.BindTexture(TextureTarget.Texture2D, id);
        return GL.IsTexture(id) ? id : 0;
    }

    static void Seed(HUD h, int textureId)
    {
        Seed(h, textureId, textureId + 1);
    }

    static void Seed(HUD h, int textureId, int dictTextureId)
    {
        var texture = (Array)typeof(HUD).GetField(""_texture"", All).GetValue(h);
        texture.SetValue(NewCharacter(h, textureId), 0);

        var dict = typeof(HUD).GetField(""charDict"", All).GetValue(h);
        var keyType = dict.GetType().GetGenericArguments()[0];
        var key = Activator.CreateInstance(keyType, 1, 1, 1);
        dict.GetType().GetMethod(""Add"").Invoke(dict, new object[] { key, NewCharacter(h, dictTextureId) });
    }

    // a HUD left for the finalizer thread, as when an app closes without disposing it
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Abandon()
    {
        Seed(new HUD(), 1234);
    }

    // the on-screen HUD has painted and owns real textures, so dispose it properly before the process exits
    static void Finish(Form form, HUD other)
    {
        other.MakeCurrent();
        other.Dispose();
        form.Dispose();
    }

    static void Dispose(HUD h, bool disposing)
    {
        try
        {
            if (disposing)
                h.Dispose(); // public path, also suppresses the finalizer
            else
                typeof(HUD).GetMethod(""Dispose"", All, null, new[] { typeof(bool) }, null).Invoke(h, new object[] { false });
        }
        catch (Exception ex)
        {
            var inner = ex is TargetInvocationException ? ex.InnerException : ex;
            Console.WriteLine(""THREW "" + inner.GetType().Name + "": "" + inner.Message);
            Environment.Exit(2);
        }
    }

    static int Main(string[] args)
    {
        switch (args[0])
        {
            case ""finalizer"":
            {
                var h = new HUD();
                Seed(h, 1234);
                var icons = (IDictionary)typeof(HUD).GetField(""iconCache"", All).GetValue(h);
                var bmp = new Bitmap(4, 4);
                icons[""x""] = bmp;
                Dispose(h, false);
                if (icons.Count != 1) { Console.WriteLine(""iconCache cleared from the finalizer path""); return 3; }
                try { var w = bmp.Width; }
                catch (Exception) { Console.WriteLine(""iconCache bitmap disposed from the finalizer path""); return 4; }
                Console.WriteLine(""OK"");
                return 0;
            }
            case ""gc"":
            {
                Abandon();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Console.WriteLine(""OK"");
                return 0;
            }
            case ""dummy"":
            {
                // a GLControl that fell back to its dummy implementation: handle but no real context
                var h = new HUD();
                var designMode = typeof(GLControl).GetField(""_designMode"", All);
                if (designMode == null) { Console.WriteLine(""no _designMode field""); return 77; }
                designMode.SetValue(h, true);
                var icons = (IDictionary)typeof(HUD).GetField(""iconCache"", All).GetValue(h);
                icons[""x""] = new Bitmap(4, 4);
                h.Visible = false; // a visible control runs HUD.OnLoad, which calls GL itself
                var unused = h.Handle;
                if (!h.IsHandleCreated || h.HasValidContext || OpenTK.Graphics.GraphicsContext.CurrentContext != null)
                {
                    Console.WriteLine(""no dummy context: handle="" + h.IsHandleCreated + "" valid="" + h.HasValidContext);
                    return 77;
                }
                Seed(h, 1234);
                Dispose(h, true);
                if (icons.Count != 0) { Console.WriteLine(""iconCache was not cleared""); return 8; }
                Console.WriteLine(""OK"");
                return 0;
            }
            case ""nohandle"":
            {
                var h = new HUD();
                var created = false;
                h.HandleCreated += (s, e) => created = true;
                Seed(h, 1234);
                Dispose(h, true);
                Dispose(h, true);
                if (created) { Console.WriteLine(""handle was created by Dispose""); return 5; }
                Console.WriteLine(""OK"");
                return 0;
            }
            case ""destroyed"":
            case ""live"":
            {
                HUD h; HUD other;
                Form form;
                try
                {
                    form = new Form { Width = 300, Height = 300, ShowInTaskbar = false };
                    h = new HUD { Dock = DockStyle.Left, Width = 100 };
                    other = new HUD { Dock = DockStyle.Right, Width = 100 };
                    form.Controls.Add(h);
                    form.Controls.Add(other);
                    form.Show();
                    Application.DoEvents();
                    if (!h.IsHandleCreated || !other.IsHandleCreated || !h.HasValidContext || !other.HasValidContext) { Console.WriteLine(""no handle or real context""); return 77; }
                    other.MakeCurrent();
                    GL.GetInteger(GetPName.MaxTextureSize);
                }
                catch (Exception ex)
                {
                    Console.WriteLine(""no GL context: "" + ex.Message);
                    return 77;
                }

                if (args[0] == ""destroyed"")
                {
                    Seed(h, 1234);
                    typeof(Control).GetMethod(""DestroyHandle"", All).Invoke(h, null);
                    var created = false;
                    h.HandleCreated += (s, e) => created = true;
                    other.Context.MakeCurrent(null); // the thread has no context, as on the finalizer thread
                    Dispose(h, true);
                    Dispose(h, true);
                    if (created) { Console.WriteLine(""handle was recreated by Dispose""); return 5; }
                    Finish(form, other);
                    Console.WriteLine(""OK"");
                    return 0;
                }

                // contexts share objects, so this HUD's own textures must go and the other control's must stay
                int own1, own2, theirs;
                h.MakeCurrent();
                own1 = NewTexture();
                own2 = NewTexture();
                other.MakeCurrent();
                theirs = NewTexture();
                if (own1 == 0 || own2 == 0 || theirs == 0) { Console.WriteLine(""setup: texture not created""); Finish(form, other); return 77; }
                Seed(h, own1, own2);
                if (!GL.IsTexture(own1) || !GL.IsTexture(own2)) { Console.WriteLine(""setup: own textures not visible from the other context""); Finish(form, other); return 77; }
                other.Context.MakeCurrent(null);
                Dispose(h, true);
                other.MakeCurrent();
                var result = 0;
                if (GL.IsTexture(own1) || GL.IsTexture(own2)) { Console.WriteLine(""own textures were not deleted""); result = 6; }
                else if (!GL.IsTexture(theirs)) { Console.WriteLine(""deleted a texture of the other control""); result = 7; }
                Finish(form, other);
                if (result == 0) Console.WriteLine(""OK"");
                return result;
            }
        }
        return 99;
    }
}";

        static string _exe;

        static string BuildChild()
        {
            if (_exe != null)
                return _exe;

            var dir = AppDomain.CurrentDomain.BaseDirectory;
            var exe = Path.Combine(dir, "HudDisposeChild_" + Guid.NewGuid().ToString("N") + ".exe");
            var options = new CompilerParameters { OutputAssembly = exe, GenerateExecutable = true };
            foreach (var r in new[]
                     {
                         "System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll",
                         Path.Combine(dir, "MissionPlanner.Controls.dll"), Path.Combine(dir, "OpenTK.dll"),
                         Path.Combine(dir, "OpenTK.GLControl.dll")
                     })
                options.ReferencedAssemblies.Add(r);

            var result = new CSharpCodeProvider().CompileAssemblyFromSource(options, ChildSource);
            if (result.Errors.HasErrors)
            {
                var text = "";
                foreach (CompilerError e in result.Errors)
                    text += e + Environment.NewLine;
                Assert.Fail("test setup: child exe did not compile" + Environment.NewLine + text);
            }

            // same binding redirects as the test assembly
            var config = Path.Combine(dir, "MissionPlannerTests.dll.config");
            if (File.Exists(config))
                File.Copy(config, exe + ".config", true);

            _exe = exe;
            return exe;
        }

        [ClassCleanup]
        public static void Cleanup()
        {
            try
            {
                if (_exe != null)
                {
                    File.Delete(_exe);
                    File.Delete(_exe + ".config");
                }
            }
            catch
            {
            }
        }

        static void Run(string scenario)
        {
            var psi = new ProcessStartInfo(BuildChild(), scenario)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var p = Process.Start(psi))
            {
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(60000))
                {
                    p.Kill();
                    Assert.Fail(scenario + ": child timed out");
                }

                p.WaitForExit();
                var output = (stdout.Result + stderr.Result).Trim();
                if (output.Length > 600)
                    output = output.Substring(0, 600);

                if (p.ExitCode == Inconclusive)
                    Assert.Inconclusive(scenario + ": " + output);

                Assert.AreEqual(0, p.ExitCode,
                    scenario + ": child exit code 0x" + p.ExitCode.ToString("X") + Environment.NewLine + output);
                StringAssert.EndsWith(output, "OK");
            }
        }

        [TestMethod]
        public void Dispose_FromFinalizer_DoesNotCallGlOrTouchIconCache()
        {
            Run("finalizer");
        }

        [TestMethod]
        public void Finalizer_RunningOnAbandonedHud_DoesNotCrashTheProcess()
        {
            Run("gc");
        }

        [TestMethod]
        public void Dispose_WithHandleButNoRealContext_SkipsGl()
        {
            Run("dummy");
        }

        [TestMethod]
        public void Dispose_WithoutHandle_SkipsGlAndDoesNotCreateHandle()
        {
            Run("nohandle");
        }

        [TestMethod]
        public void Dispose_AfterHandleDestroyed_SkipsGlAndDoesNotRecreateHandle()
        {
            Run("destroyed");
        }

        [TestMethod]
        public void Dispose_WithLiveHandle_DeletesOwnTexturesAndKeepsOthers()
        {
            Run("live");
        }
    }
}





