using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// The Updater changes every file or none: UpdateSwap puts each X.new in place of X (X goes to X.old), and when one
    /// can't be changed it puts everything back. UpdateSwap is reached by reflection through the nested Swap
    /// adapter: Updater.exe holds a copy of its source, so the test project sees the name in two assemblies and
    /// can't write it. Each test works in a temporary folder with small Tries and Pause, and compares the SHA-256 of
    /// every file of the tree before and after.
    /// </summary>
    [TestClass]
    public class UpdateSwapTests
    {
        // ---- the adapter: the only place that knows UpdateSwap by name ----

        private sealed class Swap
        {
            private const string TypeName = "MissionPlanner.Utilities.UpdateSwap";
            private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            private readonly object _instance;

            public readonly List<string> Said = new List<string>();
            public readonly List<KeyValuePair<string, string>> Moves = new List<KeyValuePair<string, string>>();

            private static Type Type
            {
                get
                {
                    var type = typeof(MainV2).Assembly.GetType(TypeName, false);
                    Assert.IsNotNull(type, TypeName + " is not in the app");
                    return type;
                }
            }

            /// <param name="small">Few tries and a short pause, so a failing test ends quickly.</param>
            public Swap(string folder, bool say = true, bool small = true)
            {
                Action<string> sink = line =>
                {
                    lock (Said)
                        Said.Add(line);
                };
                _instance = Activator.CreateInstance(Type, folder, say ? sink : null);
                if (small)
                {
                    Tries = 3;
                    Pause = TimeSpan.FromMilliseconds(1);
                }
            }

            private PropertyInfo Property(string name)
            {
                var property = Type.GetProperty(name, Any);
                Assert.IsNotNull(property, "UpdateSwap." + name + " is not there");
                return property;
            }

            public int Tries
            {
                get => (int) Property("Tries").GetValue(_instance);
                set => Property("Tries").SetValue(_instance, value);
            }

            public TimeSpan Pause
            {
                get => (TimeSpan) Property("Pause").GetValue(_instance);
                set => Property("Pause").SetValue(_instance, value);
            }

            /// <summary>What a move does, in place of File.Move; it sees every move, and calls File.Move itself.</summary>
            public Action<string, string> Move
            {
                set => Property("Move").SetValue(_instance, value);
            }

            public bool AccessDenied => (bool) Property("AccessDenied").GetValue(_instance);

            public string[] NotPutBack =>
                ((IEnumerable<string>) Property("NotPutBack").GetValue(_instance)).ToArray();

            /// <summary>Outcome as its name: Updated, PutBack or Damaged.</summary>
            public string Run()
            {
                var method = Type.GetMethod("Run", Any, null, Type.EmptyTypes, null);
                Assert.IsNotNull(method, "UpdateSwap.Run() is not there");
                try
                {
                    return method.Invoke(_instance, null).ToString();
                }
                catch (TargetInvocationException e)
                {
                    ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
            }

            /// <summary>Records every move, then does it as File.Move does, unless <paramref name="fail"/> throws.</summary>
            public void Watch(Action<string, string> fail = null)
            {
                Move = (from, to) =>
                {
                    lock (Moves)
                        Moves.Add(new KeyValuePair<string, string>(from, to));
                    fail?.Invoke(from, to);
                    File.Move(from, to);
                };
            }
        }

        // ---- a folder of files to update ----

        private sealed class Tree : IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(),
                "UpdateSwapTests_" + Guid.NewGuid().ToString("N"));

            private readonly List<IDisposable> _held = new List<IDisposable>();
            private readonly List<KeyValuePair<string, FileSystemAccessRule>> _denied =
                new List<KeyValuePair<string, FileSystemAccessRule>>();
            private readonly List<string> _links = new List<string>();

            public Tree()
            {
                Directory.CreateDirectory(Root);
            }

            public string P(string relative)
            {
                return Path.Combine(Root, relative);
            }

            public void Put(string relative, string text)
            {
                var path = P(relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text, new UTF8Encoding(false));
            }

            /// <summary>X with its old content and X.new with its new one.</summary>
            public void Pair(string relative)
            {
                Put(relative, Old(relative));
                Put(relative + ".new", New(relative));
            }

            public static string Old(string relative) => "old " + relative;
            public static string New(string relative) => "new " + relative;

            public string Text(string relative) => File.ReadAllText(P(relative));

            public bool Has(string relative) => File.Exists(P(relative));

            /// <summary>
            /// Three folders' worth with old copies, two files with none, one with no update:
            /// a.dll, sub\b.dll, sub\deeper\c.dll, d.dll.new, sub\e.dll.new, keep.txt.
            /// </summary>
            public void Standard()
            {
                Pair("a.dll");
                Pair(@"sub\b.dll");
                Pair(@"sub\deeper\c.dll");
                Put("d.dll.new", New("d.dll"));
                Put(@"sub\e.dll.new", New(@"sub\e.dll"));
                Put("keep.txt", "keep");
            }

            public static readonly string[] WithOldCopy = {"a.dll", @"sub\b.dll", @"sub\deeper\c.dll"};
            public static readonly string[] WithNoOldCopy = {"d.dll", @"sub\e.dll"};

            public void Hold(string relative)
            {
                _held.Add(new FileStream(P(relative), FileMode.Open, FileAccess.Read, FileShare.None));
            }

            public void Release()
            {
                foreach (var held in _held)
                    held.Dispose();
                _held.Clear();
            }

            public void DenyListing(string relative)
            {
                var dir = P(relative);
                var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.ListDirectory,
                    InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
                var security = Directory.GetAccessControl(dir);
                security.AddAccessRule(rule);
                Directory.SetAccessControl(dir, security);
                _denied.Add(new KeyValuePair<string, FileSystemAccessRule>(dir, rule));
            }

            public void AllowListing()
            {
                foreach (var denied in _denied)
                {
                    var security = Directory.GetAccessControl(denied.Key);
                    security.RemoveAccessRule(denied.Value);
                    Directory.SetAccessControl(denied.Key, security);
                }

                _denied.Clear();
            }

            public void Junction(string relative, string target)
            {
                var link = P(relative);
                var info = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var process = Process.Start(info))
                {
                    Assert.IsTrue(process.WaitForExit(20000), "mklink took too long");
                    Assert.AreEqual(0, process.ExitCode, "mklink /J failed");
                }

                _links.Add(link);
            }

            /// <summary>Every file and folder with the SHA-256 of its bytes: the tree as it is, for before and after.</summary>
            public List<string> Snapshot()
            {
                return Snapshot(Root);
            }

            public static List<string> Snapshot(string root)
            {
                var lines = new List<string>();
                using (var sha = SHA256.Create())
                    foreach (var entry in Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories))
                    {
                        var name = entry.Substring(root.Length).ToLowerInvariant();
                        lines.Add(Directory.Exists(entry)
                            ? name + "\\"
                            : name + " " + BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(entry))));
                    }

                lines.Sort(StringComparer.Ordinal);
                return lines;
            }

            public void Dispose()
            {
                Release();
                try
                {
                    AllowListing();
                }
                catch (Exception)
                {
                }

                foreach (var link in _links)
                    try
                    {
                        Directory.Delete(link, false);
                    }
                    catch (Exception)
                    {
                    }

                try
                {
                    foreach (var file in Directory.GetFiles(Root, "*", SearchOption.AllDirectories))
                        File.SetAttributes(file, FileAttributes.Normal);
                    Directory.Delete(Root, true);
                }
                catch (Exception)
                {
                }
            }
        }

        private static void AssertSame(List<string> before, List<string> after, string what)
        {
            CollectionAssert.AreEqual(before, after, what + ": the tree is not as it was\nbefore:\n" +
                                                      string.Join("\n", before) + "\nafter:\n" + string.Join("\n", after));
        }

        private static void AssertUpdated(Tree tree, string relative)
        {
            Assert.AreEqual(Tree.New(relative), tree.Text(relative), relative + " is not the new file");
            Assert.IsFalse(tree.Has(relative + ".new"), relative + ".new is still there");
        }

        private static void AssertNoOldLeft(Tree tree)
        {
            var left = Directory.GetFiles(tree.Root, "*.old", SearchOption.AllDirectories);
            Assert.AreEqual(0, left.Length, "left: " + string.Join(", ", left));
        }

        // ---- changing everything ----

        [TestMethod]
        public void EveryFileIsChangedIncludingSubfoldersAndFilesWithNoOldCopy()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                var swap = new Swap(tree.Root);

                Assert.AreEqual("Updated", swap.Run());

                foreach (var file in Tree.WithOldCopy.Concat(Tree.WithNoOldCopy))
                    AssertUpdated(tree, file);
                AssertNoOldLeft(tree);
                Assert.AreEqual("keep", tree.Text("keep.txt"));
                Assert.IsFalse(swap.AccessDenied);
                Assert.AreEqual(0, swap.NotPutBack.Length);
            }
        }

        [TestMethod]
        public void TheDefaultsAreTenTriesAndHalfASecond()
        {
            using (var tree = new Tree())
            {
                var swap = new Swap(tree.Root, true, false);

                Assert.AreEqual(10, swap.Tries);
                Assert.AreEqual(TimeSpan.FromSeconds(0.5), swap.Pause);
            }
        }

        [TestMethod]
        public void ANewFileInCapitalsIsHandledToo()
        {
            using (var tree = new Tree())
            {
                tree.Put("a.dll", Tree.Old("a.dll"));
                tree.Put("a.dll.NEW", Tree.New("a.dll"));
                tree.Put("b.Dll.New", Tree.New("b.dll"));
                var swap = new Swap(tree.Root);

                Assert.AreEqual("Updated", swap.Run());

                Assert.AreEqual(Tree.New("a.dll"), tree.Text("a.dll"));
                Assert.AreEqual(Tree.New("b.dll"), tree.Text("b.dll"));
                Assert.AreEqual(0, Directory.GetFiles(tree.Root, "*.new").Length, "a new file is still there");
                AssertNoOldLeft(tree);
            }
        }

        [TestMethod]
        public void ANullSayIsFine()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                var swap = new Swap(tree.Root, false);

                Assert.AreEqual("Updated", swap.Run());
            }
        }

        [TestMethod]
        public void EveryFileChangedIsSaidOnALineOfItsOwn()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                var swap = new Swap(tree.Root);

                swap.Run();

                Assert.IsTrue(swap.Said.Count >= 5, "lines said: " + swap.Said.Count);
                Assert.IsFalse(swap.Said.Any(a => a == null || a.Contains("\n") || a.Contains("\r")),
                    "a line is empty or runs over several lines");
            }
        }

        // ---- an update cut short is finished by the next run ----

        [TestMethod]
        public void AnUpdateCutShortIsFinishedByTheNextRun()
        {
            using (var tree = new Tree())
            {
                // a.dll done: the new file in place, the old one beside it
                tree.Put("a.dll", Tree.New("a.dll"));
                tree.Put("a.dll.old", Tree.Old("a.dll"));
                // b.dll in the middle: its old file moved away, the new one not yet in its place
                tree.Put("b.dll.old", Tree.Old("b.dll"));
                tree.Put("b.dll.new", Tree.New("b.dll"));
                // c.dll not begun
                tree.Pair("c.dll");
                // d.dll with no old copy
                tree.Put("d.dll.new", Tree.New("d.dll"));
                // sub\e.dll not begun, in a subfolder
                tree.Pair(@"sub\e.dll");
                var swap = new Swap(tree.Root);

                var outcome = swap.Run();

                Assert.AreEqual("Updated", outcome);
                foreach (var file in new[] {"a.dll", "b.dll", "c.dll", "d.dll", @"sub\e.dll"})
                    AssertUpdated(tree, file);
                AssertNoOldLeft(tree);
                Assert.AreEqual(0, swap.NotPutBack.Length);
            }
        }

        // ---- a file that can't be changed: everything goes back ----

        [TestMethod]
        public void OneFileHeldOpenWhicheverItIsPutsEveryFileBack()
        {
            foreach (var held in Tree.WithOldCopy)
                using (var tree = new Tree())
                {
                    tree.Standard();
                    var before = tree.Snapshot();
                    var swap = new Swap(tree.Root);
                    tree.Hold(held);

                    var outcome = swap.Run();
                    tree.Release();

                    Assert.AreEqual("PutBack", outcome, "holding " + held);
                    AssertSame(before, tree.Snapshot(), "holding " + held);
                    Assert.IsFalse(swap.AccessDenied, "holding " + held);
                    Assert.AreEqual(0, swap.NotPutBack.Length, "holding " + held);
                }
        }

        [TestMethod]
        public void TheNewFileItselfHeldOpenPutsEveryFileBack()
        {
            foreach (var held in Tree.WithOldCopy.Concat(Tree.WithNoOldCopy))
                using (var tree = new Tree())
                {
                    tree.Standard();
                    var before = tree.Snapshot();
                    var swap = new Swap(tree.Root);
                    tree.Hold(held + ".new");

                    var outcome = swap.Run();
                    tree.Release();

                    Assert.AreEqual("PutBack", outcome, "holding " + held + ".new");
                    AssertSame(before, tree.Snapshot(), "holding " + held + ".new");
                }
        }

        [TestMethod]
        public void AFileWithNoOldCopyLeavesNoneAfterThePutBack()
        {
            using (var tree = new Tree())
            {
                tree.Put("d1.dll.new", Tree.New("d1.dll"));
                tree.Put("d2.dll.new", Tree.New("d2.dll"));
                tree.Put(@"sub\d3.dll.new", Tree.New(@"sub\d3.dll"));
                tree.Pair("z.dll");
                var before = tree.Snapshot();
                var swap = new Swap(tree.Root);
                tree.Hold("z.dll");

                var outcome = swap.Run();
                tree.Release();

                Assert.AreEqual("PutBack", outcome);
                foreach (var file in new[] {"d1.dll", "d2.dll", @"sub\d3.dll"})
                {
                    Assert.IsFalse(tree.Has(file), file + " is there with no old copy");
                    Assert.IsTrue(tree.Has(file + ".new"), file + ".new is gone");
                }

                AssertSame(before, tree.Snapshot(), "put back");
            }
        }

        [TestMethod]
        public void AFolderThatCantBeListedChangesNothingAndSaysAccessDenied()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                var before = tree.Snapshot();
                var swap = new Swap(tree.Root);
                tree.DenyListing("sub");

                string outcome;
                try
                {
                    outcome = swap.Run();
                }
                finally
                {
                    tree.AllowListing();
                }

                Assert.AreEqual("PutBack", outcome);
                Assert.IsTrue(swap.AccessDenied, "AccessDenied");
                AssertSame(before, tree.Snapshot(), "nothing changed");
            }
        }

        // ---- .old files ----

        [TestMethod]
        public void AnOldThatIsHeldOpenIsLeftAndNumberedOneIsUsedAndTheUpdateStillSucceeds()
        {
            using (var tree = new Tree())
            {
                tree.Pair("a.dll");
                tree.Put("a.dll.old", "an older one");
                var swap = new Swap(tree.Root);
                swap.Watch();
                tree.Hold("a.dll.old");

                var outcome = swap.Run();
                tree.Release();

                Assert.AreEqual("Updated", outcome);
                AssertUpdated(tree, "a.dll");
                Assert.IsTrue(swap.Moves.Any(a => Same(a.Key, tree.P("a.dll")) && Same(a.Value, tree.P("a.dll.1.old"))),
                    "a.dll was not moved to a.dll.1.old; moves: " + Show(swap.Moves));
                Assert.AreEqual("an older one", tree.Text("a.dll.old"), "the held old was changed");
                Assert.IsFalse(tree.Has("a.dll.1.old"), "a.dll.1.old is left after the update");
            }
        }

        [TestMethod]
        public void AnExistingReadOnlyOldIsGone()
        {
            using (var tree = new Tree())
            {
                tree.Pair("a.dll");
                tree.Put("a.dll.old", "an older one");
                File.SetAttributes(tree.P("a.dll.old"), FileAttributes.ReadOnly);
                var swap = new Swap(tree.Root);

                Assert.AreEqual("Updated", swap.Run());

                AssertUpdated(tree, "a.dll");
                AssertNoOldLeft(tree);
            }
        }

        [TestMethod]
        public void EveryOldInTheTreeIsDeletedWhenTheUpdateSucceedsEvenReadOnlyOnes()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                tree.Put("stale.old", "stale");
                tree.Put(@"sub\deeper\stale2.old", "stale");
                File.SetAttributes(tree.P(@"sub\deeper\stale2.old"), FileAttributes.ReadOnly);
                var swap = new Swap(tree.Root);

                Assert.AreEqual("Updated", swap.Run());

                AssertNoOldLeft(tree);
            }
        }

        [TestMethod]
        public void AnOldThatCantBeDeletedStaysForNextTimeAndIsNoFailure()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                tree.Put(@"sub\stale.old", "stale");
                var swap = new Swap(tree.Root);
                tree.Hold(@"sub\stale.old");

                var outcome = swap.Run();
                tree.Release();

                Assert.AreEqual("Updated", outcome);
                Assert.AreEqual("stale", tree.Text(@"sub\stale.old"));
                Assert.AreEqual(Tree.New("a.dll"), tree.Text("a.dll"));
            }
        }

        // ---- files left alone ----

        [TestMethod]
        public void TheUpdatersOwnNewFilesAndAFileNamedJustNewAreLeftAlone()
        {
            using (var tree = new Tree())
            {
                tree.Pair("a.dll");
                tree.Put("Updater.exe", "the old updater");
                tree.Put("Updater.exe.new", "the new updater");
                tree.Put("Updater.exe.config", "the old config");
                tree.Put("Updater.exe.config.new", "the new config");
                tree.Put(@"sub\UPDATER.EXE.CONFIG.NEW", "capitals");
                tree.Put(@"sub\Updater.exe.new", "in a subfolder");
                tree.Put(".new", "just new");
                tree.Put(@"sub\.new", "just new in a subfolder");
                var swap = new Swap(tree.Root);
                tree.Hold("Updater.exe.new");

                var outcome = swap.Run();
                tree.Release();

                Assert.AreEqual("Updated", outcome);
                AssertUpdated(tree, "a.dll");
                Assert.AreEqual("the old updater", tree.Text("Updater.exe"));
                Assert.AreEqual("the new updater", tree.Text("Updater.exe.new"));
                Assert.AreEqual("the old config", tree.Text("Updater.exe.config"));
                Assert.AreEqual("the new config", tree.Text("Updater.exe.config.new"));
                Assert.AreEqual("capitals", tree.Text(@"sub\UPDATER.EXE.CONFIG.NEW"));
                Assert.AreEqual("in a subfolder", tree.Text(@"sub\Updater.exe.new"));
                Assert.AreEqual("just new", tree.Text(".new"));
                Assert.AreEqual("just new in a subfolder", tree.Text(@"sub\.new"));
                Assert.IsFalse(tree.Has("Updater.exe.old"), "the updater was moved to .old");
            }
        }

        [TestMethod]
        public void AFileThatOnlyStartsWithNewAsItsExtensionIsLeftAlone()
        {
            using (var tree = new Tree())
            {
                tree.Pair("a.dll");
                tree.Put("notes.newer", "not an update");
                var swap = new Swap(tree.Root);

                Assert.AreEqual("Updated", swap.Run());

                Assert.AreEqual("not an update", tree.Text("notes.newer"));
                Assert.IsFalse(tree.Has("notes"), "notes.newer was taken for an update");
            }
        }

        // ---- the Explorer's thumbnail handler ----

        [TestMethod]
        public void TheThumbnailHandlerHeldOpenIsPutBackAloneAndTheRestIsUpdated()
        {
            foreach (var heldName in new[] {"tlogThumbnailHandler.dll", "tlogThumbnailHandler.dll.new"})
                using (var tree = new Tree())
                {
                    tree.Standard();
                    tree.Pair("tlogThumbnailHandler.dll");
                    var handlerBefore = new[] {tree.Text("tlogThumbnailHandler.dll"), tree.Text("tlogThumbnailHandler.dll.new")};
                    var swap = new Swap(tree.Root);
                    tree.Hold(heldName);

                    var outcome = swap.Run();
                    tree.Release();

                    Assert.AreEqual("Updated", outcome, "holding " + heldName);
                    foreach (var file in Tree.WithOldCopy.Concat(Tree.WithNoOldCopy))
                        AssertUpdated(tree, file);
                    Assert.AreEqual(handlerBefore[0], tree.Text("tlogThumbnailHandler.dll"), "the handler was changed");
                    Assert.AreEqual(handlerBefore[1], tree.Text("tlogThumbnailHandler.dll.new"), "its new file was moved");
                    Assert.IsFalse(tree.Has("tlogThumbnailHandler.dll.old"), "its old file is left");
                    Assert.AreEqual(0, swap.NotPutBack.Length);
                }
        }

        [TestMethod]
        public void IfEvenTheThumbnailHandlerCantBePutBackTheWholeUpdateIsPutBackAndItIsDamaged()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                tree.Pair("tlogThumbnailHandler.dll");
                var swap = new Swap(tree.Root);
                var handler = tree.P("tlogThumbnailHandler.dll");
                // nothing can be put in the handler's place: not its new file, not its old one back
                swap.Watch((from, to) =>
                {
                    if (Same(to, handler))
                        throw new IOException("the handler is held");
                });

                var outcome = swap.Run();

                Assert.AreEqual("Damaged", outcome);
                CollectionAssert.AreEqual(new[] {handler}, swap.NotPutBack.Select(Path.GetFullPath).ToArray());
                Assert.AreEqual(Tree.Old("tlogThumbnailHandler.dll"), tree.Text("tlogThumbnailHandler.dll.old"));
                foreach (var file in Tree.WithOldCopy)
                {
                    Assert.AreEqual(Tree.Old(file), tree.Text(file), file + " is not as it was");
                    Assert.AreEqual(Tree.New(file), tree.Text(file + ".new"), file + ".new is not as it was");
                }
            }
        }

        // ---- a link inside the folder ----

        [TestMethod]
        public void AJunctionInsideTheFolderLeadingOutsideIsNotFollowed()
        {
            using (var outside = new Tree())
            using (var tree = new Tree())
            {
                outside.Pair("z.dll");
                outside.Put("stale.old", "stale");
                outside.Put(@"deep\y.dll.new", "y");
                tree.Pair("a.dll");
                tree.Junction("link", outside.Root);
                var outsideBefore = outside.Snapshot();
                var swap = new Swap(tree.Root);

                var outcome = swap.Run();

                Assert.AreEqual("Updated", outcome);
                AssertUpdated(tree, "a.dll");
                AssertSame(outsideBefore, outside.Snapshot(), "outside the folder");
            }
        }

        // ---- moves that fail, through the Move seam ----

        [TestMethod]
        public void AMoveThatWorksOnlyOnTheThirdTryIsUpdatedAndNeverMovesTheNewFileToOld()
        {
            foreach (var step in new[] {"old", "new"})
                using (var tree = new Tree())
                {
                    tree.Standard();
                    var swap = new Swap(tree.Root) {Tries = 3};
                    int failures = 0;
                    var target = tree.P(@"sub\b.dll");
                    swap.Watch((from, to) =>
                    {
                        bool thisStep = step == "old"
                            ? Same(from, target) && to.EndsWith(".old", StringComparison.OrdinalIgnoreCase)
                            : Same(from, target + ".new") && Same(to, target);
                        if (thisStep && failures < 2)
                            {
                                failures++;
                                throw new IOException("busy");
                            }
                    });

                    var outcome = swap.Run();

                    Assert.AreEqual("Updated", outcome, "failing the move of the " + step + " file");
                    Assert.AreEqual(2, failures);
                    AssertUpdated(tree, @"sub\b.dll");
                    AssertNoOldLeft(tree);
                    Assert.IsFalse(swap.Moves.Any(a => a.Key.EndsWith(".new", StringComparison.OrdinalIgnoreCase) &&
                                                       a.Value.EndsWith(".old", StringComparison.OrdinalIgnoreCase)),
                        "a new file was moved to .old; moves: " + Show(swap.Moves));
                }
        }

        [TestMethod]
        public void AMoveThatNeedsMoreTriesThanItHasPutsEverythingBack()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                var before = tree.Snapshot();
                var swap = new Swap(tree.Root) {Tries = 2};
                int failures = 0;
                var target = tree.P(@"sub\b.dll");
                swap.Watch((from, to) =>
                {
                    if (Same(from, target) && to.EndsWith(".old", StringComparison.OrdinalIgnoreCase) && failures++ < 2)
                        throw new IOException("busy");
                });

                var outcome = swap.Run();

                Assert.AreEqual("PutBack", outcome);
                Assert.AreEqual(2, failures, "tries");
                AssertSame(before, tree.Snapshot(), "put back");
            }
        }

        [TestMethod]
        public void AnUnauthorizedAccessFromAMoveSaysAccessDeniedAndPutsEverythingBack()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                var before = tree.Snapshot();
                var swap = new Swap(tree.Root);
                var target = tree.P(@"sub\b.dll");
                swap.Watch((from, to) =>
                {
                    if (Same(from, target))
                        throw new UnauthorizedAccessException("no access");
                });

                var outcome = swap.Run();

                Assert.AreEqual("PutBack", outcome);
                Assert.IsTrue(swap.AccessDenied, "AccessDenied");
                AssertSame(before, tree.Snapshot(), "put back");
            }
        }

        [TestMethod]
        public void AFileThatCantBePutBackIsListedKeepsItsOldAndTheOthersGoBack()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                var before = tree.Snapshot();
                var swap = new Swap(tree.Root);
                var target = tree.P(@"sub\b.dll");
                // its new file can't go in place, and its old file can't come back
                swap.Watch((from, to) =>
                {
                    if (Same(to, target))
                        throw new IOException("held");
                });

                var outcome = swap.Run();

                Assert.AreEqual("Damaged", outcome);
                CollectionAssert.AreEqual(new[] {target}, swap.NotPutBack.Select(Path.GetFullPath).ToArray());
                Assert.AreEqual(Tree.Old(@"sub\b.dll"), tree.Text(@"sub\b.dll.old"), "its old file");
                Assert.AreEqual(Tree.New(@"sub\b.dll"), tree.Text(@"sub\b.dll.new"), "its new file");
                Assert.IsFalse(tree.Has(@"sub\b.dll"));
                // all the rest as it was
                var expected = before.Where(a => !a.StartsWith(@"\sub\b.dll")).ToList();
                var after = tree.Snapshot().Where(a => !a.StartsWith(@"\sub\b.dll")).ToList();
                AssertSame(expected, after, "the other files");
            }
        }

        [TestMethod]
        public void AnythingAMoveThrowsIsAnOutcomeNotAnException()
        {
            using (var tree = new Tree())
            {
                tree.Standard();
                var before = tree.Snapshot();
                var swap = new Swap(tree.Root);
                var target = tree.P("a.dll");
                swap.Watch((from, to) =>
                {
                    if (Same(from, target))
                        throw new InvalidOperationException("something odd");
                });

                string outcome = null;
                Exception thrown = null;
                try
                {
                    outcome = swap.Run();
                }
                catch (Exception e) when (!(e is AssertFailedException))
                {
                    thrown = e;
                }

                Assert.IsNull(thrown, "Run threw " + thrown);
                Assert.AreEqual("PutBack", outcome);
                AssertSame(before, tree.Snapshot(), "put back");
            }
        }

        [TestMethod]
        public void AFolderThatIsNotThereIsAnOutcomeNotAnException()
        {
            var swap = new Swap(Path.Combine(Path.GetTempPath(), "UpdateSwapTests_none_" + Guid.NewGuid().ToString("N")));

            Exception thrown = null;
            try
            {
                swap.Run();
            }
            catch (Exception e) when (!(e is AssertFailedException))
            {
                thrown = e;
            }

            Assert.IsNull(thrown, "Run threw " + thrown);
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string Show(IEnumerable<KeyValuePair<string, string>> moves)
        {
            return string.Join("; ", moves.Select(a => Path.GetFileName(a.Key) + " -> " + Path.GetFileName(a.Value)));
        }
    }
}
