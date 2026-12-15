using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MissionPlanner.Utilities.Tests
{
    [TestClass]
    public class UpdateDownloadTests
    {
        [TestMethod]
        public void TheChecksumsGiveEachFileFromTheInstallFolder()
        {
            var list = UpdateDownload.ParseChecksums(
                "0123abcd  net461/MissionPlanner.exe\r\nffee00  net461/plugins/a.dll\r\n");

            Assert.AreEqual(2, list.Count);
            Assert.AreEqual("MissionPlanner.exe", list[0].File);
            Assert.AreEqual("0123abcd", list[0].Hash);
            Assert.AreEqual("plugins/a.dll", list[1].File);
            Assert.AreEqual("ffee00", list[1].Hash);
        }

        [TestMethod]
        public void TheDirectoryGivesEachFileAndWhereItIs()
        {
            // written to a stream that can seek, and to one that can't (sizes after the data, in data descriptors)
            foreach (var seekable in new[] {true, false})
            {
                var zip = Zip(Files(), seekable);
                var entries = ReadDirectory(zip);

                using (var archive = new ZipArchive(new MemoryStream(zip)))
                {
                    CollectionAssert.AreEquivalent(archive.Entries.Select(a => a.FullName).ToList(),
                        entries.Select(a => a.Name).ToList());
                    foreach (var entry in entries)
                    {
                        var other = archive.GetEntry(entry.Name);
                        Assert.AreEqual(other.CompressedLength, entry.CompressedSize, entry.Name);
                        Assert.AreEqual(other.Length, entry.Size, entry.Name);
                    }
                }

                // in zip order, each ending where the next starts
                Assert.AreEqual(0, entries[0].Offset);
                for (int i = 0; i + 1 < entries.Count; i++)
                    Assert.AreEqual(entries[i + 1].Offset, entries[i].End);
            }
        }

        [TestMethod]
        public void TheChangedFilesComeOutOfTheirParts()
        {
            foreach (var seekable in new[] {true, false})
            {
                var files = Files();
                var zip = Zip(files, seekable);
                var entries = ReadDirectory(zip);
                // all but one in the middle, so there is a gap
                var wanted = entries.Where(a => a.Name != "plugins/a.dll").ToList();

                foreach (var gap in new[] {0L, UpdateDownload.MergeGap})
                {
                    var runs = UpdateDownload.PlanRuns(wanted, gap, UpdateDownload.MaxRun);
                    // the gap is crossed only when it may be
                    Assert.AreEqual(gap == 0 ? 2 : 1, runs.Count);

                    var got = new Dictionary<string, MemoryStream>();
                    long read = 0;
                    foreach (var run in runs)
                    {
                        // only the run's bytes, as a ranged response has them
                        var part = new MemoryStream(zip, (int) run.Start, (int) run.Length);
                        UpdateDownload.ExtractRun(part, run, entry => got[entry.Name] = new MemoryStream(),
                            read: n => read += n);
                        Assert.AreEqual(part.Length, part.Position, "the run is read to its end");
                    }

                    CollectionAssert.AreEquivalent(wanted.Select(a => a.Name).ToList(), got.Keys.ToList());
                    foreach (var entry in wanted)
                        CollectionAssert.AreEqual(files[entry.Name], got[entry.Name].ToArray(), entry.Name);
                    Assert.AreEqual(wanted.Sum(a => a.CompressedSize), read);
                }
            }
        }

        [TestMethod]
        public void NearFilesShareARequest()
        {
            var a = Entry(0, 100);
            var b = Entry(100, 250);
            var c = Entry(1250, 1300);
            var d = Entry(5000, 6000);

            var runs = UpdateDownload.PlanRuns(new[] {d, a, c, b}, 1000, 10000);
            Assert.AreEqual(2, runs.Count);
            CollectionAssert.AreEqual(new[] {a, b, c}, runs[0].Entries);
            Assert.AreEqual(0, runs[0].Start);
            Assert.AreEqual(1300, runs[0].End);
            CollectionAssert.AreEqual(new[] {d}, runs[1].Entries);
            Assert.AreEqual(1000, runs[1].Length);

            // nor longer than the longest request
            Assert.AreEqual(3, UpdateDownload.PlanRuns(new[] {a, b, c}, 1000, 200).Count);
        }

        [TestMethod]
        public void AZip64DirectoryIsFoundThroughItsRecord()
        {
            // a zip64 end record, its locator, and an end record pointing there
            var tail = new byte[56 + 20 + 22];
            Put(tail, 0, 0x06064b50, 4);
            Put(tail, 40, 1234, 8);
            Put(tail, 48, 5000000000, 8);
            Put(tail, 56, 0x07064b50, 4);
            Put(tail, 56 + 8, 7000000000, 8);
            Put(tail, 76, 0x06054b50, 4);
            Put(tail, 76 + 10, 0xFFFF, 2);
            Put(tail, 76 + 12, 0xFFFFFFFF, 4);
            Put(tail, 76 + 16, 0xFFFFFFFF, 4);

            long offset, size, zip64End;
            Assert.IsTrue(UpdateDownload.FindEndOfDirectory(tail, out offset, out size, out zip64End));
            Assert.AreEqual(7000000000, zip64End);
            Assert.IsTrue(UpdateDownload.ReadZip64End(tail, out offset, out size));
            Assert.AreEqual(5000000000, offset);
            Assert.AreEqual(1234, size);
        }

        // ---- waiting between tries (a release just published has no blob for a minute or two) ----

        private const string StillPublishing = "The update is still being published. Try again in a minute or two.";

        private static TimeSpan[] Seconds(params int[] s) => s.Select(a => TimeSpan.FromSeconds(a)).ToArray();

        [TestMethod]
        public void AFileRunThatAnswers404ThenSucceedsWaitsTwoThenFiveSeconds()
        {
            var server = new RangeServer(Zip(Files(), true), HttpStatusCode.NotFound, HttpStatusCode.NotFound);
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                ZipRunAndFile(server, out var run, out var wanted, out var bytes);

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsNull(error, "a 404 that passes should not fail the run: " + error);
                CollectionAssert.AreEqual(Seconds(2, 5), server.Waits, "waits between the tries");
                Assert.AreEqual(3, server.Calls.Count, "tries");
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(folder.Path, "version.txt.new")));
            }
        }

        [TestMethod]
        public void TheDirectoryReadTriesAgainAfterA404()
        {
            var server = new RangeServer(Zip(Files(), true), HttpStatusCode.NotFound);
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                List<UpdateDownload.ZipEntryInfo> entries = null;

                Exception error = Capture(() => entries = InvokeReadDirectory(download, CancellationToken.None));

                Assert.IsNull(error, "a 404 that passes should not fail the directory read: " + error);
                CollectionAssert.AreEqual(Seconds(2), server.Waits, "waits between the tries");
                Assert.AreEqual(5, entries.Count);
            }
        }

        [TestMethod]
        public void AFileRunThatAlways404sGivesUpAfterFiveTriesWithTheStillPublishingMessage()
        {
            var server = new RangeServer(Zip(Files(), true), Enumerable.Repeat(HttpStatusCode.NotFound, 50).ToArray());
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                ZipRunAndFile(server, out var run, out var wanted, out _);

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsNotNull(error);
                Assert.AreEqual(StillPublishing, error.Message);
                Assert.AreEqual(404, error.Data["StatusCode"]);
                Assert.AreEqual(5, server.Calls.Count, "tries for the one range");
                CollectionAssert.AreEqual(Seconds(2, 5, 10, 20), server.Waits, "waits between the tries");
            }
        }

        [TestMethod]
        public void TheDirectoryReadThatAlways404sGivesUpAfterFiveTriesWithTheStillPublishingMessage()
        {
            var server = new RangeServer(Zip(Files(), true), Enumerable.Repeat(HttpStatusCode.NotFound, 50).ToArray());
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);

                Exception error = Capture(() => InvokeReadDirectory(download, CancellationToken.None));

                Assert.IsNotNull(error);
                Assert.AreEqual(StillPublishing, error.Message);
                Assert.AreEqual(404, error.Data["StatusCode"]);
                Assert.AreEqual(5, server.Calls.Count, "tries for the one range");
                CollectionAssert.AreEqual(Seconds(2, 5, 10, 20), server.Waits, "waits between the tries");
            }
        }

        [TestMethod]
        public void AServerErrorIsTriedAgainAndKeepsItsOwnMessageWhenItNeverEnds()
        {
            var server = new RangeServer(Zip(Files(), true),
                Enumerable.Repeat(HttpStatusCode.InternalServerError, 50).ToArray());
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                ZipRunAndFile(server, out var run, out var wanted, out _);

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsNotNull(error);
                Assert.AreEqual("500 Internal Server Error", error.Message);
                Assert.AreEqual(5, server.Calls.Count, "tries for the one range");
                CollectionAssert.AreEqual(Seconds(2, 5, 10, 20), server.Waits, "waits between the tries");
            }
        }

        [TestMethod]
        public void ACancelWhileWaitingStopsAtOnce()
        {
            var cancel = new CancellationTokenSource();
            var server = new RangeServer(Zip(Files(), true), Enumerable.Repeat(HttpStatusCode.NotFound, 50).ToArray());
            // the wait is what the cancel arrives in, and a wait that is cancelled ends canceled
            server.OnWait = () => cancel.Cancel();
            server.WaitResult = () => Task.FromCanceled(cancel.Token);
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                ZipRunAndFile(server, out var run, out var wanted, out _);

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, cancel.Token));

                CollectionAssert.AreEqual(Seconds(2), server.Waits, "waited once, then stopped");
                Assert.AreEqual(1, server.Calls.Count, "no try after the cancel");
                Assert.IsInstanceOfType(error, typeof(OperationCanceledException));
            }
        }

        // ---- what gets tried again, what is shown while waiting, what ends at once ----

        [TestMethod]
        public void TheChecksumsListIsTriedAgainAfterA404()
        {
            var server = new RangeServer(new byte[0]);
            server.GetScript.Enqueue(HttpStatusCode.NotFound);
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                string text = null;

                Exception error = Capture(() => text = InvokeGetString(download, CancellationToken.None));

                Assert.IsNull(error, "a 404 that passes should not fail the list: " + error);
                Assert.AreEqual("0123abcd  net461/a.dll", text);
                CollectionAssert.AreEqual(Seconds(2), server.Waits, "waits between the tries");
                Assert.AreEqual(2, server.GetCalls, "tries");
            }
        }

        [TestMethod]
        public void TheChecksumsListThatAlways404sGivesUpWithTheStillPublishingMessage()
        {
            var server = new RangeServer(new byte[0]);
            for (int i = 0; i < 50; i++)
                server.GetScript.Enqueue(HttpStatusCode.NotFound);
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);

                Exception error = Capture(() => InvokeGetString(download, CancellationToken.None));

                Assert.IsNotNull(error);
                Assert.AreEqual(StillPublishing, error.Message);
                Assert.AreEqual(404, error.Data["StatusCode"]);
                Assert.AreEqual(5, server.GetCalls, "tries");
                CollectionAssert.AreEqual(Seconds(2, 5, 10, 20), server.Waits, "waits between the tries");
            }
        }

        [TestMethod]
        public void TooManyRequests429IsTriedAgainLikeAServerError()
        {
            AssertTriedAgainAfter((HttpStatusCode) 429);
        }

        [TestMethod]
        public void RequestTimeout408IsTriedAgainLikeAServerError()
        {
            AssertTriedAgainAfter(HttpStatusCode.RequestTimeout);
        }

        private static void AssertTriedAgainAfter(HttpStatusCode status)
        {
            var server = new RangeServer(Zip(Files(), true), status, status);
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                ZipRunAndFile(server, out var run, out var wanted, out _);

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsNull(error, (int) status + " that passes should not fail the run: " + error);
                CollectionAssert.AreEqual(Seconds(2, 5), server.Waits, "waits between the tries");
                Assert.AreEqual(3, server.Calls.Count, "tries");
            }
        }

        [TestMethod]
        public void AFileThatCantBeWrittenFailsAtOnceWithoutWaiting()
        {
            var server = new RangeServer(Zip(Files(), true));
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                ZipRunAndFile(server, out var run, out var wanted, out _);
                // a folder where the file goes
                Directory.CreateDirectory(Path.Combine(folder.Path, "version.txt.new"));

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsInstanceOfType(error, typeof(UnauthorizedAccessException));
                Assert.AreEqual(0, server.Waits.Count, "waits");
                Assert.AreEqual(1, server.Calls.Count, "tries");
            }
        }

        [TestMethod]
        public void AFileHeldOpenByAnotherFailsAtOnceWithoutWaiting()
        {
            var server = new RangeServer(Zip(Files(), true));
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                ZipRunAndFile(server, out var run, out var wanted, out _);
                var target = Path.Combine(folder.Path, "version.txt.new");

                Exception error;
                using (new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsInstanceOfType(error, typeof(IOException));
                Assert.AreEqual(0, server.Waits.Count, "waits");
                Assert.AreEqual(1, server.Calls.Count, "tries");
            }
        }

        [TestMethod]
        public void TheStatusSaysWhatItWaitsForAndGoesWhenItGoesOn()
        {
            var server = new RangeServer(Zip(Files(), true), HttpStatusCode.NotFound, HttpStatusCode.NotFound);
            var shown = new List<string>();
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                server.OnWait = () => shown.Add(download.Status);
                ZipRunAndFile(server, out var run, out var wanted, out _);

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsNull(error, error?.ToString());
                Assert.AreEqual(2, shown.Count, "waits");
                StringAssert.Contains(shown[0], "Waiting");
                StringAssert.Contains(shown[0], "2 s");
                StringAssert.Contains(shown[1], "Waiting");
                StringAssert.Contains(shown[1], "5 s");
                Assert.IsNull(download.Status, "after it went on");
            }
        }

        [TestMethod]
        public void AForbiddenAnswerFailsAtOnceWithoutWaiting()
        {
            var server = new RangeServer(Zip(Files(), true), HttpStatusCode.Forbidden);
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                ZipRunAndFile(server, out var run, out var wanted, out _);

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsNotNull(error);
                Assert.AreEqual(403, error.Data["StatusCode"]);
                Assert.AreEqual(1, server.Calls.Count, "tries");
                Assert.AreEqual(0, server.Waits.Count, "waits");
            }
        }

        [TestMethod]
        public void ARunTriedAgainAfterAShortAnswerIsCountedOnce()
        {
            var server = new RangeServer(Zip(Files(), true));
            server.ShortenFirst = true;
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                var entry = ReadDirectory(server.Zip).Single(a => a.Name == "plugins/a.dll");
                var bytes = Files()["plugins/a.dll"];
                string hash;
                using (var md5 = System.Security.Cryptography.MD5.Create())
                    hash = BitConverter.ToString(md5.ComputeHash(bytes)).Replace("-", "").ToLower();
                var run = UpdateDownload.PlanRuns(new[] {entry}, 0, UpdateDownload.MaxRun).Single();
                var wanted = new Dictionary<UpdateDownload.ZipEntryInfo, UpdateDownload.ListedFile>
                {
                    {entry, new UpdateDownload.ListedFile {File = "plugins/a.dll", Hash = hash}}
                };

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsNull(error, error?.ToString());
                Assert.AreEqual(2, server.Calls.Count, "tries");
                Assert.AreEqual(run.Length, download.Done, "bytes counted");
                Assert.AreEqual(1, download.FilesDone, "files counted");
            }
        }

        private static string InvokeGetString(UpdateDownload download, CancellationToken cancel)
        {
            return (string) typeof(UpdateDownload)
                .GetMethod("GetString", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(download, new object[] {"http://test.invalid/checksums.txt", cancel});
        }

        private static void ZipRunAndFile(RangeServer server, out UpdateDownload.ZipRun run,
            out Dictionary<UpdateDownload.ZipEntryInfo, UpdateDownload.ListedFile> wanted, out byte[] bytes,
            string name = "version.txt")
        {
            var entry = ReadDirectory(server.Zip).Single(a => a.Name == name);
            bytes = Files()[name];
            string hash;
            using (var md5 = System.Security.Cryptography.MD5.Create())
                hash = BitConverter.ToString(md5.ComputeHash(bytes)).Replace("-", "").ToLower();
            run = UpdateDownload.PlanRuns(new[] {entry}, 0, UpdateDownload.MaxRun).Single();
            wanted = new Dictionary<UpdateDownload.ZipEntryInfo, UpdateDownload.ListedFile>
            {
                {entry, new UpdateDownload.ListedFile {File = name, Hash = hash}}
            };
        }

        private static Exception Capture(Action action)
        {
            try
            {
                action();
                return null;
            }
            catch (TargetInvocationException ex)
            {
                return ex.InnerException;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        // the two internal steps (InternalsVisibleTo): the seam (SendRange, Wait) is all the test replaces
        private static void InvokeFetchRun(UpdateDownload download, UpdateDownload.ZipRun run,
            Dictionary<UpdateDownload.ZipEntryInfo, UpdateDownload.ListedFile> wanted, CancellationToken cancel)
        {
            download.FetchRun(run, wanted, cancel);
        }

        private static List<UpdateDownload.ZipEntryInfo> InvokeReadDirectory(UpdateDownload download,
            CancellationToken cancel)
        {
            return download.ReadDirectory(cancel);
        }

        [TestMethod]
        public void ADiskThatFillsWhileWritingFailsAtOnceWithoutWaiting()
        {
            var server = new RangeServer(Zip(Files(), true));
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                download.OpenTarget = path => new BrokenTarget(failOnWrite: true);
                ZipRunAndFile(server, out var run, out var wanted, out _, "plugins/a.dll");

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsInstanceOfType(error, typeof(IOException));
                Assert.AreEqual("There is not enough space on the disk.", error.Message);
                Assert.AreEqual(0, server.Waits.Count, "waits");
                Assert.AreEqual(1, server.Calls.Count, "tries");
            }
        }

        [TestMethod]
        public void ADiskThatFillsWhileClosingAFileFailsAtOnceWithoutWaiting()
        {
            var server = new RangeServer(Zip(Files(), true));
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                download.OpenTarget = path => new BrokenTarget(failOnWrite: false);
                ZipRunAndFile(server, out var run, out var wanted, out _);

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsInstanceOfType(error, typeof(IOException));
                Assert.AreEqual("There is not enough space on the disk.", error.Message);
                Assert.AreEqual(0, server.Waits.Count, "waits");
                Assert.AreEqual(1, server.Calls.Count, "tries");
            }
        }

        [TestMethod]
        public void ARunOfTwoFilesCutShortInTheSecondCountsEachFileOnce()
        {
            // the first answer ends 4 bytes short: inside version.txt, after plugins/a.dll came whole
            var server = new RangeServer(Zip(Files(), true)) {CutLast = 4};
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                var entries = ReadDirectory(server.Zip);
                var picked = entries.Where(a => a.Name == "plugins/a.dll" || a.Name == "version.txt").ToList();
                var wanted = picked.ToDictionary(a => a, a => new UpdateDownload.ListedFile
                {
                    File = a.Name,
                    Hash = Md5(Files()[a.Name])
                });
                var run = UpdateDownload.PlanRuns(picked, UpdateDownload.MergeGap, UpdateDownload.MaxRun).Single();
                Assert.AreEqual(2, run.Entries.Count, "one run of both");

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsNull(error, error?.ToString());
                Assert.AreEqual(2, server.Calls.Count, "tries");
                Assert.AreEqual(2, download.FilesDone, "files counted");
                Assert.AreEqual(run.Length, download.Done, "bytes counted");
            }
        }

        [TestMethod]
        public void ARangeThatStallsIsNotAskedForAgainAsItWas()
        {
            var server = new RangeServer(Zip(Files(), true));
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                download.Stall = TimeSpan.FromMilliseconds(200);
                var picked = ReadDirectory(server.Zip)
                    .Where(a => a.Name == "plugins/a.dll" || a.Name == "version.txt").ToList();
                var wanted = picked.ToDictionary(a => a, a => new UpdateDownload.ListedFile
                {
                    File = a.Name,
                    Hash = Md5(Files()[a.Name])
                });
                var run = UpdateDownload.PlanRuns(picked, UpdateDownload.MergeGap, UpdateDownload.MaxRun).Single();
                Assert.AreEqual(2, run.Entries.Count, "one run of both");
                // the server sends the whole run's header and then nothing, though a part of it comes
                server.Hangs = (from, to) => from == run.Start && to == run.End - 1;

                Exception error = Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                Assert.IsNull(error, error?.ToString());
                Assert.IsTrue(server.Calls.Any(a => a.Key != run.Start || a.Value != run.End - 1),
                    "a try with another range than the one that stalled");
                foreach (var entry in picked)
                    CollectionAssert.AreEqual(Files()[entry.Name],
                        File.ReadAllBytes(Path.Combine(folder.Path, entry.Name + ".new")), entry.Name);
                Assert.AreEqual(2, download.FilesDone, "files counted");
                Assert.AreEqual(run.Length, download.Done, "bytes counted");
            }
        }

        [TestMethod]
        public void AOneFileRunThatStallsIsNotAskedForTheSameRangeMoreThanOnceAgain()
        {
            var server = new RangeServer(Zip(Files(), true));
            using (var folder = new TempFolder())
            {
                var download = server.Download(folder.Path);
                download.Stall = TimeSpan.FromMilliseconds(200);
                ZipRunAndFile(server, out var run, out var wanted, out _, "plugins/a.dll");
                server.Hangs = (from, to) => from == run.Start && to == run.End - 1;

                Capture(() => InvokeFetchRun(download, run, wanted, CancellationToken.None));

                // the first ask, and one more at most: the same ask again won't come out differently
                Assert.IsTrue(server.Calls.Count(a => a.Key == run.Start && a.Value == run.End - 1) <= 2,
                    "asks for the range that stalled: " + server.Calls.Count(a => a.Key == run.Start && a.Value == run.End - 1));
            }
        }

        /// <summary>A body that sends nothing until the request is cancelled (as the stall ends it).</summary>
        private class HangingStream : Stream
        {
            private readonly CancellationToken _cancel;

            public HangingStream(CancellationToken cancel)
            {
                _cancel = cancel;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                // never longer than a few seconds, so a test that isn't cancelled ends
                _cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                _cancel.ThrowIfCancellationRequested();
                throw new TimeoutException("the test's hanging body was never cancelled");
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static string Md5(byte[] bytes)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
                return BitConverter.ToString(md5.ComputeHash(bytes)).Replace("-", "").ToLower();
        }

        /// <summary>A file to write to that fails as a full disk does: after a few bytes, or when it is closed.</summary>
        private class BrokenTarget : Stream
        {
            private readonly bool _failOnWrite;
            private int _writes;

            public BrokenTarget(bool failOnWrite)
            {
                _failOnWrite = failOnWrite;
            }

            private static IOException Full() => new IOException("There is not enough space on the disk.");

            public override void Write(byte[] buffer, int offset, int count)
            {
                // the first write goes in, the next finds the disk full
                if (_failOnWrite && _writes++ > 0)
                    throw Full();
            }

            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                if (disposing && !_failOnWrite)
                    throw Full();
            }

            public override void Flush()
            {
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        private class TempFolder : IDisposable
        {
            public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "UpdateDownloadTests-" + Guid.NewGuid().ToString("N"));

            public TempFolder()
            {
                Directory.CreateDirectory(Path);
            }

            public void Dispose()
            {
                try
                {
                    Directory.Delete(Path, true);
                }
                catch (IOException)
                {
                }
            }
        }

        /// <summary>Answers range requests from a zip in memory, the first few with the statuses it is given.</summary>
        private class RangeServer
        {
            private readonly Queue<HttpStatusCode> _script;

            public readonly byte[] Zip;
            public readonly List<KeyValuePair<long, long>> Calls = new List<KeyValuePair<long, long>>();
            public readonly List<TimeSpan> Waits = new List<TimeSpan>();
            public Action OnWait = () => { };
            public Func<Task> WaitResult = () => Task.CompletedTask;

            public RangeServer(byte[] zip, params HttpStatusCode[] script)
            {
                Zip = zip;
                _script = new Queue<HttpStatusCode>(script);
            }

            public UpdateDownload Download(string folder)
            {
                return new UpdateDownload("http://test.invalid/checksums.txt", "http://test.invalid/DHHPlanner.zip",
                    folder)
                {
                    SendRange = Send,
                    SendGet = SendText,
                    Wait = (time, token) =>
                    {
                        Waits.Add(time);
                        OnWait();
                        return WaitResult();
                    }
                };
            }

            public readonly Queue<HttpStatusCode> GetScript = new Queue<HttpStatusCode>();
            public int GetCalls;

            /// <summary>The first answer with a status 206 has only half its bytes.</summary>
            public bool ShortenFirst;

            /// <summary>The first 206 answer lacks this many bytes at its end.</summary>
            public int CutLast;

            /// <summary>Ranges (from, to) answered with a 206 whose body never comes.</summary>
            public Func<long, long, bool> Hangs;

            private HttpResponseMessage SendText(string url, CancellationToken cancel)
            {
                GetCalls++;
                if (GetScript.Count > 0)
                    return new HttpResponseMessage(GetScript.Dequeue());
                return new HttpResponseMessage(HttpStatusCode.OK) {Content = new StringContent("0123abcd  net461/a.dll")};
            }

            private HttpResponseMessage Send(long from, long to, CancellationToken cancel)
            {
                Calls.Add(new KeyValuePair<long, long>(from, to));
                if (_script.Count > 0)
                    return new HttpResponseMessage(_script.Dequeue());

                if (Hangs != null && Hangs(from, to))
                {
                    var hung = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new StreamContent(new HangingStream(cancel))
                    };
                    hung.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, Zip.Length);
                    return hung;
                }

                to = Math.Min(to, Zip.Length - 1);
                var part = new byte[to - from + 1];
                if (ShortenFirst && Calls.Count == 1)
                    part = new byte[part.Length / 2];
                if (CutLast > 0 && Calls.Count == 1)
                    part = new byte[part.Length - CutLast];
                Array.Copy(Zip, from, part, 0, part.Length);
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(part)
                };
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, Zip.Length);
                return response;
            }
        }

        // files as a build has them: some that pack well, some that don't, an empty one, some in folders
        private static Dictionary<string, byte[]> Files()
        {
            var noise = new byte[300 * 1024];
            new Random(1).NextBytes(noise);
            return new Dictionary<string, byte[]>
            {
                {"MissionPlanner.exe", Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("MissionPlanner ", 20000)))},
                {"plugins/a.dll", noise},
                {"version.txt", Encoding.ASCII.GetBytes("1.3.9.0\n")},
                {"empty.txt", new byte[0]},
                {"Drivers/b.dll", Encoding.ASCII.GetBytes(new string('b', 5000))}
            };
        }

        private static byte[] Zip(Dictionary<string, byte[]> files, bool seekable)
        {
            var memory = new MemoryStream();
            using (var zip = new ZipArchive(seekable ? (Stream) memory : new ForwardOnly(memory), ZipArchiveMode.Create,
                       true))
            {
                foreach (var file in files)
                {
                    var level = file.Key == "version.txt" ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                    using (var stream = zip.CreateEntry(file.Key, level).Open())
                        stream.Write(file.Value, 0, file.Value.Length);
                }
            }

            return memory.ToArray();
        }

        private static List<UpdateDownload.ZipEntryInfo> ReadDirectory(byte[] zip)
        {
            var tail = zip.Skip(Math.Max(0, zip.Length - 1000)).ToArray();
            long offset, size, zip64End;
            Assert.IsTrue(UpdateDownload.FindEndOfDirectory(tail, out offset, out size, out zip64End));
            Assert.AreEqual(-1, zip64End);
            return UpdateDownload.ReadCentralDirectory(zip.Skip((int) offset).Take((int) size).ToArray(), offset);
        }

        private static UpdateDownload.ZipEntryInfo Entry(long offset, long end)
        {
            return new UpdateDownload.ZipEntryInfo {Name = offset.ToString(), Offset = offset, End = end};
        }

        private static void Put(byte[] buffer, int at, long value, int bytes)
        {
            for (int i = 0; i < bytes; i++)
                buffer[at + i] = (byte) (value >> (8 * i));
        }

        /// <summary>Writes through to another stream without seeking, as a zip written to a network would be.</summary>
        private class ForwardOnly : Stream
        {
            private readonly Stream _inner;

            public ForwardOnly(Stream inner)
            {
                _inner = inner;
            }

            private long _written;

            public override void Write(byte[] buffer, int offset, int count)
            {
                _inner.Write(buffer, offset, count);
                _written += count;
            }

            public override void Flush()
            {
                _inner.Flush();
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();

            // ZipArchive reads how far a non-seekable stream has come, to write the sizes it can't seek back to
            public override long Position
            {
                get => _written;
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        // ---- PathIn: a file named by the checksums stays inside the install folder ----

        private static readonly string InstallDir = Path.Combine(Path.GetTempPath(), "DHHPathIn", "DHHPlanner");

        [TestMethod]
        public void ThePathOfAFileIsInTheFolder()
        {
            Assert.AreEqual(Path.Combine(InstallDir, "a.dll"), UpdateDownload.PathIn(InstallDir, "a.dll"));
        }

        [TestMethod]
        public void ThePathOfAFileInASubfolderIsInTheFolderWithEitherSlash()
        {
            var expected = Path.Combine(InstallDir, "plugins", "a.dll");

            Assert.AreEqual(expected, UpdateDownload.PathIn(InstallDir, "plugins/a.dll"));
            Assert.AreEqual(expected, UpdateDownload.PathIn(InstallDir, @"plugins\a.dll"));
        }

        [TestMethod]
        public void ASlashAtTheStartIsDroppedAsTheZipMatchDoesAndTheFileIsInTheFolder()
        {
            // NameKey drops leading slashes, and ParseChecksums gives "/x.dll" for "net461//x.dll"
            Assert.AreEqual(Path.Combine(InstallDir, "x.dll"), UpdateDownload.PathIn(InstallDir, "/x.dll"));
        }

        [TestMethod]
        public void ADriveLetterPathIsRefused()
        {
            AssertRefused("C:/x.dll");
            AssertRefused(@"C:\x.dll");
            AssertRefused("C:x.dll");
        }

        [TestMethod]
        public void AParentFolderPathIsRefused()
        {
            AssertRefused("../x.dll");
            AssertRefused(@"..\x.dll");
            AssertRefused("plugins/../../x.dll");
        }

        [TestMethod]
        public void ASiblingFolderWithTheSamePrefixIsRefused()
        {
            AssertRefused(@"..\DHHPlanner2\x.dll");
            AssertRefused("../DHHPlanner2/x.dll");
        }

        private static void AssertRefused(string file)
        {
            var ex = Assert.ThrowsException<InvalidDataException>(() => UpdateDownload.PathIn(InstallDir, file),
                file);
            Assert.IsFalse(string.IsNullOrEmpty(ex.Message));
        }
    }
}
