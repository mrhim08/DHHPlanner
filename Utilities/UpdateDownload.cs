using log4net;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MissionPlanner.Utilities
{
    /// <summary>
    /// Fetches an update: each file whose checksum (the release's checksums.txt) differs from the installed copy's, into
    /// a .new beside it for the Updater to put in place. The files come out of the release zip by HTTP range, from
    /// where its central directory puts them, files lying near each other in one request: a few changed files cost a
    /// few requests rather than the whole zip, and every byte is counted for the window (<c>DownloadDialog</c>).
    /// </summary>
    public class UpdateDownload : IDownloadProgress
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        // files this close in the zip come in one request, the bytes between read and dropped: cheaper than another
        // request
        public const long MergeGap = 512 * 1024;
        // nor is a request made longer than this (unless one file is), so a retry doesn't fetch much again
        public const long MaxRun = 32L * 1024 * 1024;
        private const int Attempts = 5;
        // the seconds waited after each failed try
        private static readonly int[] Delays = {2, 5, 10, 20};
        // the end of central directory record, its longest comment, and a zip64 locator before it
        private const int TailBytes = 22 + 65535 + 20;

        private const uint LocalHeader = 0x04034b50;
        private const uint CentralHeader = 0x02014b50;
        private const uint EndOfDirectory = 0x06054b50;
        private const uint Zip64Locator = 0x07064b50;
        private const uint Zip64End = 0x06064b50;

        // a checksums.txt line: the hash, then the path under the build's folder ("net461/")
        private static readonly Regex ChecksumLine = new Regex(@"([^\s]+)\s+[^/]+/(.*)", RegexOptions.IgnoreCase);

        private static readonly HttpClient client = Client();

        public class ListedFile
        {
            /// <summary>The path from the install folder, with '/'.</summary>
            public string File;

            public string Hash;
        }

        public class ZipEntryInfo
        {
            public string Name;
            public int Method;
            public long CompressedSize;
            public long Size;

            /// <summary>Where its local header starts in the zip.</summary>
            public long Offset;

            /// <summary>
            /// Where the next entry (or the central directory) starts: Offset to End is the entry, with any data
            /// descriptor after it.
            /// </summary>
            public long End;
        }

        /// <summary>A part of the zip fetched in one request: its entries in order, and what lies between them.</summary>
        public class ZipRun
        {
            public long Start;
            public long End;
            public readonly List<ZipEntryInfo> Entries = new List<ZipEntryInfo>();

            public long Length => End - Start;
        }

        private readonly string _checksumsUrl, _zipUrl, _directory;

        private volatile FileSetDownload.Stage _state = FileSetDownload.Stage.Checking;
        private volatile string _checkingLine = "Getting the list of files";
        private volatile string _current, _error, _status, _failureKind;
        private long _done, _total, _currentDone, _currentSize, _zipLength, _tookTicks;
        private int _filesDone, _filesToGet;

        /// <param name="directory">The install folder.</param>
        public UpdateDownload(string checksumsUrl, string zipUrl, string directory)
        {
            _checksumsUrl = checksumsUrl;
            _zipUrl = zipUrl;
            _directory = directory;
        }

        /// <summary>The files the release has (paths from the install folder), once the check has read them.</summary>
        public IReadOnlyList<string> Listed { get; private set; } = new List<string>();

        public FileSetDownload.Stage State => _state;
        public string CheckingLine => _checkingLine;

        /// <summary>What the download is waiting for (between tries), or null; for the window to show over its line.</summary>
        public string Status => _status;
        public string Current => _current;
        public long CurrentDone => Interlocked.Read(ref _currentDone);
        public long CurrentSize => Interlocked.Read(ref _currentSize);
        public string Error => _error;

        /// <summary>
        /// What kind of failure it was, for the usage statistics ("network", "timeout", "bad_update", "disk" or
        /// "error"): not its message, which can hold a server's answer or a path.
        /// </summary>
        public string FailureKind => _failureKind;

        /// <summary>The whole zip's size, once its directory has been read; 0 before.</summary>
        public long ZipLength => Interlocked.Read(ref _zipLength);

        /// <summary>How long it took, from its start to how it ended; zero until then.</summary>
        public TimeSpan Took => TimeSpan.FromTicks(Interlocked.Read(ref _tookTicks));

        public long Done => Interlocked.Read(ref _done);
        public long Total => Interlocked.Read(ref _total);
        public int FilesDone => Volatile.Read(ref _filesDone);
        public int FilesToGet => Volatile.Read(ref _filesToGet);
        public int Percent => State == FileSetDownload.Stage.Checking ? -1 : FileSetDownload.PercentOf(Done, Total);

        public async Task RunAsync(CancellationToken cancel)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                await Task.Run(() => Fetch(cancel), cancel).ConfigureAwait(false);
                _current = null;
                Interlocked.Exchange(ref _tookTicks, watch.Elapsed.Ticks);
                _state = FileSetDownload.Stage.Done;
            }
            catch (Exception) when (cancel.IsCancellationRequested)
            {
                Interlocked.Exchange(ref _tookTicks, watch.Elapsed.Ticks);
                _state = FileSetDownload.Stage.Canceled;
            }
            catch (Exception ex)
            {
                log.Error("Update download failed", ex);
                _error = Reason(ex);
                _failureKind = KindOf(ex);
                Interlocked.Exchange(ref _tookTicks, watch.Elapsed.Ticks);
                _state = FileSetDownload.Stage.Failed;
            }
        }

        private void Fetch(CancellationToken cancel)
        {
            // what the release has
            var text = GetString(_checksumsUrl, cancel);
            File.WriteAllText(Path.Combine(_directory, "checksums.txt.new"), text);
            var listed = ParseChecksums(text);
            if (listed.Count == 0)
                throw new InvalidDataException("the update's list of files is empty");
            Listed = listed.Select(a => a.File).ToList();

            // which differ from the installed copy (and from a .new fetched before)
            var check = listed.Where(a => !a.File.EndsWith("files.html", StringComparison.OrdinalIgnoreCase)).ToList();
            var changed = new ConcurrentBag<ListedFile>();
            // the .new files the Updater is to put in place, fetched before or about to be
            var keep = new ConcurrentBag<string> {PathOf("checksums.txt") + ".new"};
            int compared = 0;
            Parallel.ForEach(check,
                new ParallelOptions {CancellationToken = cancel, MaxDegreeOfParallelism = Environment.ProcessorCount},
                item =>
                {
                    var path = PathOf(item.File);
                    if (!Update.MD5File(path, item.Hash))
                    {
                        keep.Add(path + ".new");
                        if (!Update.MD5File(path + ".new", item.Hash))
                            changed.Add(item);
                    }

                    _checkingLine = string.Format("Comparing the installed files ({0} of {1})",
                        Interlocked.Increment(ref compared), check.Count);
                });
            log.InfoFormat("Update: {0} of {1} files differ", changed.Count, check.Count);
            DeleteLeftovers(keep);
            if (changed.IsEmpty)
                return;

            // where they are in the zip
            _checkingLine = "Finding the changed files in the update";
            var byName = new Dictionary<string, ZipEntryInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in ReadDirectory(cancel))
                byName[NameKey(entry.Name)] = entry;
            var wanted = new Dictionary<ZipEntryInfo, ListedFile>();
            foreach (var item in changed)
            {
                ZipEntryInfo entry;
                if (!byName.TryGetValue(NameKey(item.File), out entry))
                    throw new InvalidDataException("the update's zip has no " + item.File);
                wanted[entry] = item;
            }

            var runs = PlanRuns(wanted.Keys, MergeGap, MaxRun);
            Volatile.Write(ref _filesToGet, wanted.Count);
            Interlocked.Exchange(ref _total, runs.Sum(a => a.Length));
            log.InfoFormat("Update: {0} files, {1} bytes, in {2} requests", wanted.Count, Total, runs.Count);
            _state = FileSetDownload.Stage.Downloading;

            foreach (var run in runs)
                FetchRun(run, wanted, cancel);
        }

        /// <summary>
        /// Deletes every .new under the folder but those to keep (full paths): the Updater would put a stale one in
        /// place. One that can't be deleted, and is still there, ends the download with an IOException naming it.
        /// </summary>
        private void DeleteLeftovers(IEnumerable<string> keep)
        {
            var kept = new HashSet<string>(keep, StringComparer.OrdinalIgnoreCase);
            foreach (var file in Update.FilesUnder(Path.GetFullPath(_directory), "*.new"))
            {
                // the pattern also finds longer extensions (.newer)
                if (!file.EndsWith(".new", StringComparison.OrdinalIgnoreCase) || kept.Contains(file))
                    continue;

                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    log.Info("Update: deleted the leftover " + file);
                }
                catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
                {
                    // gone by itself in between: nothing left to put in place
                }
                catch (Exception ex)
                {
                    log.Warn("Update: could not delete the leftover " + file, ex);
                    // no inner exception: Reason would show that one's message instead
                    throw new IOException("Could not delete " + file + ", left by an earlier update: " + ex.Message);
                }
            }
        }

        internal void FetchRun(ZipRun run, Dictionary<ZipEntryInfo, ListedFile> wanted, CancellationToken cancel)
        {
            var done = Done;
            var files = FilesDone;
            // a range that stalled is asked for again in twice the pieces: the same ask may stall the same way
            int pieces = 1;
            WithTries("bytes " + run.Start + " to " + run.End, cancel, () =>
            {
                // counted again as they come again
                Interlocked.Exchange(ref _done, done);
                Volatile.Write(ref _filesDone, files);
                try
                {
                    FetchRunOnce(run, wanted, cancel, pieces);
                }
                catch (TimeoutException)
                {
                    pieces *= 2;
                    throw;
                }

                return 0;
            });
        }

        /// <summary>
        /// Tries a request up to <see cref="Attempts"/> times, waiting (<see cref="Wait"/>) longer between each: a release
        /// just published may have no zip for a minute or two (404), and a server or the network may fail for a moment.
        /// Other 4xx answers (forbidden, a bad range) won't change by asking again, so they end it at once.
        /// </summary>
        private T WithTries<T>(string what, CancellationToken cancel, Func<T> attempt)
        {
            for (int tries = 1;; tries++)
            {
                try
                {
                    return attempt();
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested && !ex.Data.Contains(LocalKey) &&
                                           MayPass(StatusOf(ex)))
                {
                    if (tries >= Attempts)
                    {
                        if (StatusOf(ex) != 404)
                            throw;
                        // no inner exception: Reason would show that one's message instead
                        var still = new HttpRequestException(
                            "The update is still being published. Try again in a minute or two.");
                        still.Data["StatusCode"] = 404;
                        throw still;
                    }

                    var delay = TimeSpan.FromSeconds(Delays[tries - 1]);
                    log.Warn("Update: " + what + " failed, trying again in " + delay.TotalSeconds + " s", ex);
                    _status = "Waiting " + delay.TotalSeconds + " s to try again (" +
                              (StatusOf(ex)?.ToString() ?? "no answer") + ")...";
                    try
                    {
                        Wait(delay, cancel).GetAwaiter().GetResult();
                    }
                    finally
                    {
                        _status = null;
                    }
                }
            }
        }

        // marks an exception from the local disk, which asking the server again can't mend
        private const string LocalKey = "Local";

        private static int? StatusOf(Exception ex)
        {
            return ex.Data["StatusCode"] as int?;
        }

        /// <summary>No status (the network, a stall, a short answer), a 404, a timeout, too many requests, or a server error.</summary>
        private static bool MayPass(int? status)
        {
            return status == null || status == 404 || status == 408 || status == 429 || status >= 500;
        }

        private void FetchRunOnce(ZipRun run, Dictionary<ZipEntryInfo, ListedFile> wanted, CancellationToken cancel,
            int pieces)
        {
            using (var network = new PieceStream(this, run.Start, run.Length, pieces, cancel))
            {
                var counted = new BoundedStream(network, run.Length, read => Interlocked.Add(ref _done, read));

                ExtractRun(counted, run,
                    entry =>
                    {
                        var path = PathOf(wanted[entry].File) + ".new";
                        try
                        {
                            if (OpenTarget != null)
                                return new LocalStream(OpenTarget(path));
                            Directory.CreateDirectory(Path.GetDirectoryName(path));
                            if (File.Exists(path))
                                File.SetAttributes(path, FileAttributes.Normal);
                            return new LocalStream(new FileStream(path, FileMode.Create, FileAccess.Write,
                                FileShare.None, 81920));
                        }
                        catch (Exception ex)
                        {
                            ex.Data[LocalKey] = true;
                            throw;
                        }
                    },
                    entry =>
                    {
                        _current = Path.GetFileName(NameKey(entry.Name));
                        Interlocked.Exchange(ref _currentDone, 0);
                        Interlocked.Exchange(ref _currentSize, entry.CompressedSize);
                    },
                    read => Interlocked.Add(ref _currentDone, read),
                    entry =>
                    {
                        var item = wanted[entry];
                        if (!Update.MD5File(PathOf(item.File) + ".new", item.Hash))
                            throw new InvalidDataException(item.File + " doesn't match the update's checksum");
                        log.Info("Update: got " + item.File);
                        Interlocked.Increment(ref _filesDone);
                    });
            }
        }

        /// <summary>Reads the zip's central directory: its last bytes for where it is, then the directory.</summary>
        internal List<ZipEntryInfo> ReadDirectory(CancellationToken cancel)
        {
            // the zip's length, from the answer for its first byte
            long length;
            GetBytes(0, 0, cancel, out length);
            if (length <= 0)
                throw new InvalidDataException("the server didn't give the update's size");
            Interlocked.Exchange(ref _zipLength, length);

            long ignored;
            var tailStart = Math.Max(0, length - TailBytes);
            var tail = GetBytes(tailStart, length - 1, cancel, out ignored);

            long offset, size, zip64End;
            if (!FindEndOfDirectory(tail, out offset, out size, out zip64End))
                throw new InvalidDataException("the update's zip has no directory");
            if (zip64End >= 0 && !ReadZip64End(GetBytes(zip64End, zip64End + 55, cancel, out ignored), out offset,
                    out size))
                throw new InvalidDataException("the update's zip has no zip64 directory");

            byte[] directory;
            if (offset >= tailStart && offset + size <= length)
            {
                directory = new byte[size];
                Array.Copy(tail, offset - tailStart, directory, 0, size);
            }
            else
            {
                directory = GetBytes(offset, offset + size - 1, cancel, out ignored);
            }

            var entries = ReadCentralDirectory(directory, offset);
            if (entries.Count == 0)
                throw new InvalidDataException("the update's zip is empty");
            return entries;
        }

        private string PathOf(string file)
        {
            return PathIn(_directory, file);
        }

        /// <summary>
        /// The path of a file the checksums name, which has to be inside the directory: a leading slash is dropped
        /// as the zip match does, and a drive, a "..", or anything else that leads out is refused. The full path is
        /// returned, so that what was checked is what is written (not "C:x" made again from the current folder).
        /// </summary>
        public static string PathIn(string directory, string file)
        {
            var path = Path.Combine(directory, NameKey(file).Replace('/', Path.DirectorySeparatorChar));
            try
            {
                var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var full = Path.GetFullPath(path);
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return full;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException ||
                                       ex is PathTooLongException)
            {
            }

            throw new InvalidDataException("the update names a file outside the install folder: " + file);
        }

        /// <summary>A path in the zip or the checksums as one key: '/' between folders, none in front.</summary>
        private static string NameKey(string name)
        {
            return name.Replace('\\', '/').TrimStart('/');
        }

        public static List<ListedFile> ParseChecksums(string text)
        {
            var list = new List<ListedFile>();
            foreach (Match match in ChecksumLine.Matches(text ?? ""))
            {
                var file = match.Groups[2].Value.Trim();
                if (file.Length > 0)
                    list.Add(new ListedFile {File = file, Hash = match.Groups[1].Value.Trim()});
            }

            return list;
        }

        /// <summary>
        /// Finds the end of central directory record in the zip's last bytes and reads where the directory is. A zip64
        /// zip gives only where its zip64 record is (<paramref name="zip64End"/>, else -1), for
        /// <see cref="ReadZip64End"/>.
        /// </summary>
        /// <param name="tail">The zip's last bytes, to its end.</param>
        public static bool FindEndOfDirectory(byte[] tail, out long offset, out long size, out long zip64End)
        {
            offset = size = 0;
            zip64End = -1;
            for (int p = tail.Length - 22; p >= 0; p--)
            {
                // the record, its comment reaching the end
                if (U32(tail, p) != EndOfDirectory || p + 22 + U16(tail, p + 20) != tail.Length)
                    continue;

                size = U32(tail, p + 12);
                offset = U32(tail, p + 16);
                if (offset == 0xFFFFFFFF || size == 0xFFFFFFFF || U16(tail, p + 10) == 0xFFFF)
                {
                    if (p < 20 || U32(tail, p - 20) != Zip64Locator)
                        return false;
                    zip64End = (long) U64(tail, p - 20 + 8);
                }

                return true;
            }

            return false;
        }

        public static bool ReadZip64End(byte[] record, out long offset, out long size)
        {
            offset = size = 0;
            if (record.Length < 56 || U32(record, 0) != Zip64End)
                return false;
            size = (long) U64(record, 40);
            offset = (long) U64(record, 48);
            return true;
        }

        /// <summary>The entries of a central directory, in the order they lie in the zip, each with its end.</summary>
        /// <param name="directoryOffset">Where the directory starts in the zip: the last entry's end.</param>
        public static List<ZipEntryInfo> ReadCentralDirectory(byte[] directory, long directoryOffset)
        {
            var list = new List<ZipEntryInfo>();
            int p = 0;
            while (p + 46 <= directory.Length && U32(directory, p) == CentralHeader)
            {
                int nameLength = U16(directory, p + 28);
                int extraLength = U16(directory, p + 30);
                int commentLength = U16(directory, p + 32);
                var entry = new ZipEntryInfo
                {
                    Method = U16(directory, p + 10),
                    CompressedSize = U32(directory, p + 20),
                    Size = U32(directory, p + 24),
                    Offset = U32(directory, p + 42),
                    // UTF-8 when flagged, else code page 437, the same for the ASCII names a build has
                    Name = Encoding.UTF8.GetString(directory, p + 46, nameLength)
                };

                // the zip64 extra field holds those too big for 32 bits, in this order
                int extra = p + 46 + nameLength;
                int extraEnd = Math.Min(directory.Length, extra + extraLength);
                while (extra + 4 <= extraEnd)
                {
                    int id = U16(directory, extra);
                    int length = U16(directory, extra + 2);
                    if (id == 1)
                    {
                        int q = extra + 4;
                        if (entry.Size == 0xFFFFFFFF && q + 8 <= extraEnd)
                        {
                            entry.Size = (long) U64(directory, q);
                            q += 8;
                        }

                        if (entry.CompressedSize == 0xFFFFFFFF && q + 8 <= extraEnd)
                        {
                            entry.CompressedSize = (long) U64(directory, q);
                            q += 8;
                        }

                        if (entry.Offset == 0xFFFFFFFF && q + 8 <= extraEnd)
                            entry.Offset = (long) U64(directory, q);
                    }

                    extra += 4 + length;
                }

                list.Add(entry);
                p += 46 + nameLength + extraLength + commentLength;
            }

            var sorted = list.OrderBy(a => a.Offset).ToList();
            for (int i = 0; i < sorted.Count; i++)
                sorted[i].End = i + 1 < sorted.Count ? sorted[i + 1].Offset : directoryOffset;
            return sorted;
        }

        /// <summary>
        /// The requests for these entries: in zip order, an entry within <paramref name="mergeGap"/> of the last one's
        /// end joining its request while that stays within <paramref name="maxRun"/>.
        /// </summary>
        public static List<ZipRun> PlanRuns(IEnumerable<ZipEntryInfo> entries, long mergeGap, long maxRun)
        {
            var runs = new List<ZipRun>();
            ZipRun run = null;
            foreach (var entry in entries.OrderBy(a => a.Offset))
            {
                if (run == null || entry.Offset - run.End > mergeGap || entry.End - run.Start > maxRun)
                {
                    run = new ZipRun {Start = entry.Offset};
                    runs.Add(run);
                }

                run.Entries.Add(entry);
                run.End = entry.End;
            }

            return runs;
        }

        /// <summary>
        /// Reads a run's bytes from <paramref name="source"/>, from its start and in order (as a ranged response comes),
        /// and writes each of its entries, unpacked, to the stream <paramref name="create"/> gives for it.
        /// </summary>
        /// <param name="starting">Before an entry's data is read.</param>
        /// <param name="read">The entry's packed bytes as they are read.</param>
        /// <param name="finished">After an entry is written and its stream closed.</param>
        public static void ExtractRun(Stream source, ZipRun run, Func<ZipEntryInfo, Stream> create,
            Action<ZipEntryInfo> starting = null, Action<int> read = null, Action<ZipEntryInfo> finished = null)
        {
            var buffer = new byte[81920];
            var header = new byte[30];
            long position = run.Start;
            foreach (var entry in run.Entries)
            {
                Skip(source, entry.Offset - position, buffer);
                ReadExactly(source, header, header.Length);
                if (U32(header, 0) != LocalHeader)
                    throw new InvalidDataException("the update's zip has no file header for " + entry.Name);
                // the local name and extra field, which may differ from the directory's
                int fields = U16(header, 26) + U16(header, 28);
                Skip(source, fields, buffer);

                starting?.Invoke(entry);
                var data = new BoundedStream(source, entry.CompressedSize, read);
                using (var output = create(entry))
                {
                    if (entry.Method == 8)
                    {
                        using (var inflate = new DeflateStream(data, CompressionMode.Decompress, true))
                            inflate.CopyTo(output, buffer.Length);
                    }
                    else if (entry.Method == 0)
                    {
                        data.CopyTo(output, buffer.Length);
                    }
                    else
                    {
                        throw new InvalidDataException(entry.Name + " is packed in a way this can't unpack (method " +
                                                       entry.Method + ")");
                    }
                }

                // any the inflater left
                data.SkipRest(buffer);
                position = entry.Offset + header.Length + fields + entry.CompressedSize;
                finished?.Invoke(entry);
            }

            // the last entry's data descriptor
            Skip(source, run.End - position, buffer);
        }

        private static void Skip(Stream source, long count, byte[] buffer)
        {
            if (count < 0)
                throw new InvalidDataException("the update's zip has files that overlap");
            while (count > 0)
            {
                int got = source.Read(buffer, 0, (int) Math.Min(buffer.Length, count));
                if (got == 0)
                    throw new EndOfStreamException("the update's download ended early");
                count -= got;
            }
        }

        private static void ReadExactly(Stream source, byte[] buffer, int count)
        {
            int at = 0;
            while (at < count)
            {
                int got = source.Read(buffer, at, count - at);
                if (got == 0)
                    throw new EndOfStreamException("the update's download ended early");
                at += got;
            }
        }

        private static int U16(byte[] b, int p)
        {
            return b[p] | b[p + 1] << 8;
        }

        private static uint U32(byte[] b, int p)
        {
            return (uint) (b[p] | b[p + 1] << 8 | b[p + 2] << 16 | b[p + 3] << 24);
        }

        private static ulong U64(byte[] b, int p)
        {
            return U32(b, p) | (ulong) U32(b, p + 4) << 32;
        }

        /// <summary>
        /// Sends the request for a range of the zip (from, to, cancel) and gives the response; the real one uses the
        /// HttpClient. Replaceable so a test can answer with any status.
        /// </summary>
        public Func<long, long, CancellationToken, HttpResponseMessage> SendRange { get; set; }

        /// <summary>
        /// Waits between tries of a request. Replaceable so a test needn't wait.
        /// </summary>
        public Func<TimeSpan, CancellationToken, Task> Wait { get; set; } = Task.Delay;

        /// <summary>A request that sends nothing for this long has stalled.</summary>
        public TimeSpan Stall { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Opens the file a changed file is written to (its .new path) for writing; null opens it as a file on disk.
        /// Replaceable so a test can make a write fail.
        /// </summary>
        public Func<string, Stream> OpenTarget { get; set; }

        private HttpResponseMessage SendRangeToServer(long from, long to, CancellationToken cancel)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, _zipUrl);
            request.Headers.Range = new RangeHeaderValue(from, to);
            return client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).GetAwaiter()
                .GetResult();
        }

        private HttpResponseMessage GetRange(long from, long to, CancellationToken cancel)
        {
            var response = (SendRange ?? SendRangeToServer)(from, to, cancel);
            if (response.StatusCode == HttpStatusCode.PartialContent)
                return response;

            var reason = response.IsSuccessStatusCode
                ? "the server sent the whole update, not the part asked for"
                : (int) response.StatusCode + " " + response.ReasonPhrase;
            var status = response.StatusCode;
            response.Dispose();
            // the status, for a caller that treats a 404 differently from other failures
            var ex = new HttpRequestException(reason);
            ex.Data["StatusCode"] = (int) status;
            throw ex;
        }

        private byte[] GetBytes(long from, long to, CancellationToken cancel, out long length)
        {
            long found = -1;
            var bytes = WithTries("bytes " + from + " to " + to, cancel, () =>
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    timeout.CancelAfter(Stall);
                    try
                    {
                        using (var response = GetRange(from, to, timeout.Token))
                        using (timeout.Token.Register(response.Dispose))
                        {
                            found = response.Content.Headers.ContentRange?.Length ?? -1;
                            return response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        }
                    }
                    catch (Exception) when (timeout.IsCancellationRequested && !cancel.IsCancellationRequested)
                    {
                        throw new TimeoutException("no answer from the server for " + (int) Stall.TotalSeconds + " s");
                    }
                }
            });
            length = found;
            return bytes;
        }

        /// <summary>
        /// Sends the request for a URL's text (url, cancel) and gives the response; the real one uses the HttpClient.
        /// Replaceable so a test can answer with any status.
        /// </summary>
        public Func<string, CancellationToken, HttpResponseMessage> SendGet { get; set; }

        internal string GetString(string url, CancellationToken cancel)
        {
            return WithTries(url, cancel, () => GetStringOnce(url, cancel));
        }

        private string GetStringOnce(string url, CancellationToken cancel)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                timeout.CancelAfter(Stall);
                try
                {
                    using (var response = SendGet != null
                               ? SendGet(url, timeout.Token)
                               : client.GetAsync(url, timeout.Token).GetAwaiter().GetResult())
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            var ex = new HttpRequestException((int) response.StatusCode + " " + response.ReasonPhrase);
                            ex.Data["StatusCode"] = (int) response.StatusCode;
                            throw ex;
                        }

                        return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    }
                }
                catch (Exception) when (timeout.IsCancellationRequested && !cancel.IsCancellationRequested)
                {
                    throw new TimeoutException("no answer from the server for " + (int) Stall.TotalSeconds + " s");
                }
            }
        }

        private static string Reason(Exception ex)
        {
            while (ex.InnerException != null && (ex is HttpRequestException || ex is AggregateException))
                ex = ex.InnerException;
            return ex.Message;
        }

        private static string KindOf(Exception ex)
        {
            for (var inner = ex; inner != null; inner = inner.InnerException)
            {
                if (inner is HttpRequestException || inner is WebException ||
                    inner is System.Net.Sockets.SocketException)
                    return "network";
            }

            while (ex.InnerException != null && ex is AggregateException)
                ex = ex.InnerException;
            if (ex is TimeoutException)
                return "timeout";
            if (ex is InvalidDataException)
                return "bad_update";
            if (ex is IOException || ex is UnauthorizedAccessException)
                return "disk";
            return "error";
        }

        private static HttpClient Client()
        {
            var http = new HttpClient {Timeout = Timeout.InfiniteTimeSpan};
            try
            {
                if (!string.IsNullOrEmpty(Settings.Instance.UserAgent))
                    http.DefaultRequestHeaders.Add("User-Agent", Settings.Instance.UserAgent);
            }
            catch (Exception ex)
            {
                log.Warn(ex);
            }

            return http;
        }

        /// <summary>
        /// A run's bytes as one stream, fetched in pieces of the same size, one request each, as they are read. Each
        /// has its own stall: nothing for <see cref="Stall"/> ends the read with a <see cref="TimeoutException"/>.
        /// </summary>
        private class PieceStream : Stream
        {
            private readonly UpdateDownload _owner;
            private readonly long _start, _length;
            private readonly int _pieces;
            private readonly CancellationToken _cancel;
            private int _index;
            private long _left;
            private CancellationTokenSource _stall;
            private HttpResponseMessage _response;
            private CancellationTokenRegistration _registration;
            private Stream _network;

            public PieceStream(UpdateDownload owner, long start, long length, int pieces, CancellationToken cancel)
            {
                _owner = owner;
                _start = start;
                _length = length;
                _pieces = (int) Math.Max(1, Math.Min(pieces, length));
                _cancel = cancel;
            }

            private TimeoutException Stalled()
            {
                return new TimeoutException("nothing arrived for " + (int) _owner.Stall.TotalSeconds + " s");
            }

            private void Open()
            {
                var from = _start + _length * _index / _pieces;
                var to = _start + _length * (_index + 1) / _pieces - 1;
                _index++;
                _stall = CancellationTokenSource.CreateLinkedTokenSource(_cancel);
                _stall.CancelAfter(_owner.Stall);
                try
                {
                    _response = _owner.GetRange(from, to, _stall.Token);
                    // a cancel or a stall ends a read that is waiting
                    _registration = _stall.Token.Register(_response.Dispose);
                    _network = _response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
                    _left = to - from + 1;
                }
                catch (Exception) when (_stall.IsCancellationRequested && !_cancel.IsCancellationRequested)
                {
                    throw Stalled();
                }
            }

            private void Close()
            {
                _network?.Dispose();
                _network = null;
                _registration.Dispose();
                _response?.Dispose();
                _response = null;
                _stall?.Dispose();
                _stall = null;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (count == 0)
                    return 0;
                if (_network == null)
                {
                    if (_index >= _pieces)
                        return 0;
                    Open();
                }

                int got;
                try
                {
                    got = _network.Read(buffer, offset, (int) Math.Min(count, _left));
                }
                catch (Exception) when (_stall.IsCancellationRequested && !_cancel.IsCancellationRequested)
                {
                    throw Stalled();
                }

                if (got == 0)
                    throw new EndOfStreamException("the update's download ended early");
                _left -= got;
                if (_left == 0)
                    Close();
                else
                    _stall.CancelAfter(_owner.Stall);
                return got;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    Close();
                base.Dispose(disposing);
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

        /// <summary>
        /// The file a changed file is written to: what fails in writing, flushing or closing it is the local disk's
        /// (marked so <see cref="WithTries"/> doesn't ask the server again), unlike what fails reading the response.
        /// </summary>
        private class LocalStream : Stream
        {
            private readonly Stream _inner;

            public LocalStream(Stream inner)
            {
                _inner = inner;
            }

            private static void Mark(Exception ex)
            {
                ex.Data[LocalKey] = true;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                try
                {
                    _inner.Write(buffer, offset, count);
                }
                catch (Exception ex)
                {
                    Mark(ex);
                    throw;
                }
            }

            public override void Flush()
            {
                try
                {
                    _inner.Flush();
                }
                catch (Exception ex)
                {
                    Mark(ex);
                    throw;
                }
            }

            protected override void Dispose(bool disposing)
            {
                try
                {
                    if (disposing)
                        _inner.Dispose();
                }
                catch (Exception ex)
                {
                    Mark(ex);
                    throw;
                }

                base.Dispose(disposing);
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

        /// <summary>
        /// Reads at most a length from another stream, telling each read, and fails if that ends sooner: an entry's
        /// packed bytes, or a ranged response.
        /// </summary>
        private class BoundedStream : Stream
        {
            private readonly Stream _inner;
            private readonly Action<int> _read;
            private long _left;

            public BoundedStream(Stream inner, long length, Action<int> read)
            {
                _inner = inner;
                _left = length;
                _read = read;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_left <= 0 || count == 0)
                    return 0;
                int got = _inner.Read(buffer, offset, (int) Math.Min(count, _left));
                if (got == 0)
                    throw new EndOfStreamException("the update's download ended early");
                _left -= got;
                _read?.Invoke(got);
                return got;
            }

            public void SkipRest(byte[] buffer)
            {
                while (_left > 0)
                    Read(buffer, 0, buffer.Length);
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
    }
}
