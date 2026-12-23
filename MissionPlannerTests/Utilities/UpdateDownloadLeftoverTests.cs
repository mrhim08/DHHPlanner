using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// A download removes the *.new files an earlier run left (the Updater would put a stale one in place), in a run
    /// that fetches files and in one that fetches none, in subfolders, in any case. Kept: checksums.txt.new, and the
    /// .new of a listed file whose installed copy differs from the release. A leftover that can't be deleted ends the
    /// download as failed ("disk", its full path in the error) before anything is fetched, and nothing behind a
    /// junction is touched. The release is a small zip served from memory.
    /// </summary>
    [TestClass]
    public class UpdateDownloadLeftoverTests
    {
        private static readonly string[] Listed = {"plugins/a.dll", "version.txt", "Drivers/b.dll"};

        private static byte[] Content(string name)
        {
            return Encoding.ASCII.GetBytes("release " + name + new string('x', 300));
        }

        private static string Md5(byte[] bytes)
        {
            using (var md5 = MD5.Create())
                return BitConverter.ToString(md5.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static byte[] ZipOfRelease()
        {
            var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
                foreach (var name in Listed)
                    using (var stream = zip.CreateEntry(name, CompressionLevel.NoCompression).Open())
                    {
                        var bytes = Content(name);
                        stream.Write(bytes, 0, bytes.Length);
                    }

            return memory.ToArray();
        }

        private static string ChecksumsText()
        {
            return string.Concat(Listed.Select(a => Md5(Content(a)) + "  net461/" + a + "\r\n"));
        }

        private sealed class Install : IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(),
                "UpdateDownloadLeftoverTests_" + Guid.NewGuid().ToString("N"));

            private readonly List<IDisposable> _held = new List<IDisposable>();
            private readonly List<string> _links = new List<string>();

            public Install()
            {
                Directory.CreateDirectory(Root);
            }

            public string P(string relative) => Path.Combine(Root, relative);

            public void Put(string relative, byte[] bytes)
            {
                var path = P(relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, bytes);
            }

            public void Put(string relative, string text) => Put(relative, Encoding.ASCII.GetBytes(text));

            public bool Has(string relative) => File.Exists(P(relative));

            public byte[] Bytes(string relative) => File.ReadAllBytes(P(relative));

            /// <summary>Every listed file installed as the release has it, except those named.</summary>
            public void InstallRelease(params string[] except)
            {
                foreach (var name in Listed.Except(except))
                    Put(name, Content(name));
            }

            public void Hold(string relative)
            {
                _held.Add(new FileStream(P(relative), FileMode.Open, FileAccess.Read, FileShare.None));
            }

            /// <summary>Lets go of every file held open.</summary>
            public void LetGo()
            {
                foreach (var held in _held)
                    held.Dispose();
                _held.Clear();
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

            public static List<string> Snapshot(string root)
            {
                using (var sha = SHA256.Create())
                    return Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
                        .Select(a => a.Substring(root.Length).ToLowerInvariant() + (Directory.Exists(a)
                            ? "\\"
                            : " " + BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(a)))))
                        .OrderBy(a => a, StringComparer.Ordinal).ToList();
            }

            public void Dispose()
            {
                foreach (var held in _held)
                    held.Dispose();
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

        // ranges of the zip the last Run asked for (tests in this class run one after another)
        private static int _rangesAsked;

        private static UpdateDownload Run(Install install, FileSetDownload.Stage expected = FileSetDownload.Stage.Done)
        {
            var zip = ZipOfRelease();
            _rangesAsked = 0;
            var download = new UpdateDownload("http://test.invalid/checksums.txt", "http://test.invalid/DHHPlanner.zip",
                install.Root)
            {
                SendGet = (url, cancel) => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(ChecksumsText())
                },
                SendRange = (from, to, cancel) =>
                {
                    Interlocked.Increment(ref _rangesAsked);
                    to = Math.Min(to, zip.Length - 1);
                    var part = new byte[to - from + 1];
                    Array.Copy(zip, from, part, 0, part.Length);
                    var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new ByteArrayContent(part)
                    };
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, zip.Length);
                    return response;
                },
                Wait = (time, cancel) => Task.CompletedTask
            };

            download.RunAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.AreEqual(expected, download.State, "the download: " + download.Error);
            return download;
        }

        private static void PutLeftovers(Install install)
        {
            // unlisted, in a subfolder, in capitals, of a listed file that is installed as the release has it, read-only
            install.Put("gone1.dll.new", "stale");
            install.Put(@"plugins\other.dll.new", "stale");
            install.Put(@"Sub2\Deep\GONE3.DLL.NEW", "stale");
            install.Put(@"Drivers\b.dll.new", "stale");
            install.Put("readonly.dll.new", "stale");
            File.SetAttributes(install.P("readonly.dll.new"), FileAttributes.ReadOnly);
        }

        private static readonly string[] LeftoversPut =
        {
            "gone1.dll.new", @"plugins\other.dll.new", @"Sub2\Deep\GONE3.DLL.NEW", @"Drivers\b.dll.new",
            "readonly.dll.new"
        };

        private static void AssertGone(Install install)
        {
            foreach (var file in LeftoversPut)
                Assert.IsFalse(install.Has(file), file + " is still there");
        }

        [TestMethod]
        public void LeftoverNewFilesAreRemovedInARunThatFetchesFiles()
        {
            using (var install = new Install())
            {
                install.InstallRelease("version.txt");
                PutLeftovers(install);

                Run(install);

                AssertGone(install);
                CollectionAssert.AreEqual(Content("version.txt"), install.Bytes("version.txt.new"),
                    "the file fetched");
            }
        }

        [TestMethod]
        public void LeftoverNewFilesAreRemovedInARunThatFetchesNothing()
        {
            using (var install = new Install())
            {
                install.InstallRelease();
                PutLeftovers(install);

                var download = Run(install);

                Assert.AreEqual(0, download.FilesToGet, "files fetched");
                AssertGone(install);
            }
        }

        [TestMethod]
        public void TheNewFileOfAListedFileThatDiffersAndChecksumsNewStay()
        {
            using (var install = new Install())
            {
                // installed differs from the release, and its new file is already the release's
                install.InstallRelease("version.txt");
                install.Put("version.txt", "an older version");
                install.Put("version.txt.new", Content("version.txt"));
                install.Put("checksums.txt.new", "an earlier list");

                Run(install);

                CollectionAssert.AreEqual(Content("version.txt"), install.Bytes("version.txt.new"));
                Assert.AreEqual(ChecksumsText(), Encoding.ASCII.GetString(install.Bytes("checksums.txt.new")));
            }
        }

        [TestMethod]
        public void TheNewFileOfAListedFileThatDiffersIsFetchedAgainWhenItIsNotTheReleases()
        {
            using (var install = new Install())
            {
                install.InstallRelease("plugins/a.dll");
                install.Put("plugins/a.dll", "an older dll");
                install.Put("plugins/a.dll.new", "half of a download");
                install.Put("gone.dll.new", "stale");

                Run(install);

                CollectionAssert.AreEqual(Content("plugins/a.dll"), install.Bytes("plugins/a.dll.new"));
                Assert.IsFalse(install.Has("gone.dll.new"), "gone.dll.new is still there");
            }
        }

        [TestMethod]
        public void AFileThatOnlyStartsWithNewAsItsExtensionIsKept()
        {
            using (var install = new Install())
            {
                install.InstallRelease();
                install.Put("notes.newer", "not a leftover");
                install.Put("gone.dll.new", "stale");

                Run(install);

                Assert.IsFalse(install.Has("gone.dll.new"), "gone.dll.new is still there");
                Assert.AreEqual("not a leftover", Encoding.ASCII.GetString(install.Bytes("notes.newer")));
            }
        }

        [TestMethod]
        public void ALeftoverHeldOpenEndsTheDownloadAsADiskFailureNamingItAndFetchesNothing()
        {
            using (var install = new Install())
            {
                // version.txt differs from the release, so a download that went on would fetch it
                install.InstallRelease("version.txt");
                install.Put("held.dll.new", "held");
                install.Put("gone.dll.new", "stale");
                install.Hold("held.dll.new");

                var download = Run(install, FileSetDownload.Stage.Failed);

                Assert.AreEqual("disk", download.FailureKind);
                var held = Path.GetFullPath(install.P("held.dll.new"));
                Assert.IsTrue((download.Error ?? "").IndexOf(held, StringComparison.OrdinalIgnoreCase) >= 0,
                    "the error does not hold the full path " + held + ": " + download.Error);
                Assert.IsTrue(install.Has("held.dll.new"), "the file held open was deleted");
                Assert.IsFalse(install.Has("version.txt.new"), "a file was fetched");
                Assert.AreEqual(0, download.FilesDone, "files fetched");
                Assert.AreEqual(0, _rangesAsked, "ranges of the zip asked for");

                // control: with nothing held the same download asks for ranges, so the counter works
                install.LetGo();
                Run(install);
                Assert.IsTrue(_rangesAsked > 0, "the control download asked for no range");
                Assert.IsTrue(install.Has("version.txt.new"), "the control download fetched nothing");
            }
        }

        [TestMethod]
        public void NothingBehindAJunctionIsTouched()
        {
            using (var outside = new Install())
            using (var install = new Install())
            {
                outside.Put("z.dll.new", "outside");
                outside.Put(@"deep\y.dll.new", "outside");
                install.InstallRelease();
                install.Put("gone.dll.new", "stale");
                install.Junction("link", outside.Root);
                var before = Install.Snapshot(outside.Root);

                Run(install);

                Assert.IsFalse(install.Has("gone.dll.new"), "gone.dll.new is still there");
                CollectionAssert.AreEqual(before, Install.Snapshot(outside.Root), "the folder behind the junction");
            }
        }
    }
}
