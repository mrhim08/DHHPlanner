using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace MissionPlanner.Utilities
{
    /// <summary>
    /// Puts an update in place, every file or none: each X.new under the folder becomes X, and X becomes X.old until all
    /// are done. When one can't be changed, everything goes back as it was. Linked into Updater.csproj too, so it uses
    /// nothing but the framework and <see cref="FolderLinks"/>. An instance is for one <see cref="Run"/>.
    /// </summary>
    public sealed class UpdateSwap
    {
        public enum Outcome
        {
            /// <summary>Every file is changed. Left alone: the Updater's own files and a thumbnail handler that is held (DHHPlanner puts both in place as it starts), and a file named just ".new".</summary>
            Updated,

            /// <summary>Nothing is changed: every file is as it was, the .new files included, though a stale .old of an earlier update may have been deleted.</summary>
            PutBack,

            /// <summary>The update is put back but for the files in <see cref="NotPutBack"/>.</summary>
            Damaged
        }

        private const string NewExtension = ".new";
        private const string OldExtension = ".old";

        private sealed class Item
        {
            public string New;
            public string Target;

            // where the target's own file is now, null while it is in its place
            public string Old;

            // whether the new file is in the target's place
            public bool InPlace;
        }

        private readonly string _folder;
        private readonly Action<string> _say;
        private readonly List<Item> _changed = new List<Item>();
        private readonly List<string> _notPutBack = new List<string>();

        /// <param name="say">Gets each line of progress; may be null.</param>
        public UpdateSwap(string folder, Action<string> say)
        {
            _folder = folder;
            _say = say;
        }

        /// <summary>How often a file is tried before it counts as one that can't be changed (or put back).</summary>
        public int Tries { get; set; } = 10;

        /// <summary>The time between two tries.</summary>
        public TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(0.5);

        /// <summary>Moves a file (from, to). Replaceable so a test can make a move fail.</summary>
        internal Action<string, string> Move { get; set; } = File.Move;

        /// <summary>Whether a move, or the listing of a folder, was refused for want of permission.</summary>
        public bool AccessDenied { get; private set; }

        /// <summary>The full paths of the files that could not be put back.</summary>
        public IReadOnlyList<string> NotPutBack => _notPutBack;

        /// <summary>
        /// Takes the turn to update a folder, which one Updater at a time may have: the turn, whose disposal gives it
        /// back, or null when another has it. It never throws; where the turn can't be known, it is given.
        /// </summary>
        public static IDisposable Turn(string folder)
        {
            try
            {
                string full;
                try
                {
                    full = Path.GetFullPath(folder);
                }
                catch (Exception)
                {
                    full = folder;
                }

                // a name can't have a backslash, and is at most 260 characters: the hash of the path
                var text = (full ?? "").TrimEnd('\\', '/').ToUpperInvariant();
                string hash;
                using (var sha = SHA256.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");

                bool createdNew;
                var mutex = new Mutex(false, "Global\\DHHPlannerUpdater" + hash, out createdNew);
                if (createdNew)
                    return mutex;

                mutex.Dispose();
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                // made by a copy running as admin
                return null;
            }
            catch (Exception)
            {
                // an update must not fail for want of the turn
                return new NoTurn();
            }
        }

        private sealed class NoTurn : IDisposable
        {
            public void Dispose()
            {
            }
        }

        /// <summary>Changes the files. It never throws.</summary>
        public Outcome Run()
        {
            List<Item> items;
            try
            {
                // all of them before the first is changed, so a folder that can't be listed stops it in time
                items = FilesUnder(_folder, NewExtension).Where(IsForUpdate).Select(a => new Item
                {
                    New = a, Target = a.Substring(0, a.Length - NewExtension.Length)
                }).ToList();
            }
            catch (Exception ex)
            {
                Failed("Could not list the files of the update", ex);
                return Outcome.PutBack;
            }

            Say("Updating " + items.Count + " files in " + _folder);
            foreach (var item in items)
            {
                if (Change(item))
                {
                    _changed.Add(item);
                    continue;
                }

                if (PutBack(item) && IsThumbnailHandler(item.Target))
                {
                    Say("Left " + Name(item.Target) + " for DHHPlanner to update as it starts");
                    continue;
                }

                Say("Putting the previous version back");
                for (int i = _changed.Count - 1; i >= 0; i--)
                    PutBack(_changed[i]);
                return _notPutBack.Count == 0 ? Outcome.PutBack : Outcome.Damaged;
            }

            DeleteOldFiles();
            return Outcome.Updated;
        }

        private bool Change(Item item)
        {
            // looked at once: after a move, what is there may be the update's own file
            var hadTarget = File.Exists(item.Target);
            return Try("update", item, () =>
            {
                if (hadTarget && item.Old == null)
                {
                    var old = FreeOldName(item.Target);
                    Move(item.Target, old);
                    item.Old = old;
                }

                Move(item.New, item.Target);
                item.InPlace = true;
                Say("Updated " + Name(item.Target));
            });
        }

        /// <summary>Undoes what was done of an item; false (and it is in NotPutBack) when that can't be.</summary>
        private bool PutBack(Item item)
        {
            if (!item.InPlace && item.Old == null)
                return true;

            var back = Try("put back", item, () =>
            {
                if (item.InPlace)
                {
                    Move(item.Target, item.New);
                    item.InPlace = false;
                }

                if (item.Old != null)
                {
                    Move(item.Old, item.Target);
                    item.Old = null;
                }

                Say("Put back " + Name(item.Target));
            });
            if (!back)
                _notPutBack.Add(item.Target);
            return back;
        }

        /// <summary>Tries the step up to <see cref="Tries"/> times; it goes on from where its last try got.</summary>
        private bool Try(string what, Item item, Action step)
        {
            for (int tries = 1; tries <= Tries; tries++)
            {
                try
                {
                    step();
                    return true;
                }
                catch (Exception ex)
                {
                    Failed("Could not " + what + " " + Name(item.Target) + " (try " + tries + " of " + Tries + ")", ex);
                }

                if (tries < Tries)
                    Thread.Sleep(Pause);
            }

            return false;
        }

        /// <summary>X.old, any earlier one deleted; where that can't be, the first free of X.1.old, X.2.old...</summary>
        private string FreeOldName(string target)
        {
            for (int i = 0;; i++)
            {
                var old = target + (i == 0 ? "" : "." + i) + OldExtension;
                // not one this update may have to put back (X.1.old is also the old file of a file named X.1)
                if (_changed.Any(a => string.Equals(a.Old, old, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (File.Exists(old))
                    Delete(old);
                if (!File.Exists(old) && !Directory.Exists(old))
                    return old;
            }
        }

        private void DeleteOldFiles()
        {
            try
            {
                foreach (var old in FilesUnder(_folder, OldExtension))
                    Delete(old);
            }
            catch (Exception ex)
            {
                Say("Could not list the old files to delete: " + ex.Message);
            }
        }

        private void Delete(string file)
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            catch (Exception ex)
            {
                Say("Could not delete the old file " + Name(file) + ", which does no harm: " + ex.Message);
            }
        }

        /// <summary>Not a file named just ".new", nor the Updater's own files, which DHHPlanner puts in place.</summary>
        private static bool IsForUpdate(string file)
        {
            var name = Path.GetFileName(file);
            return name.Length > NewExtension.Length &&
                   name.IndexOf("updater.exe", StringComparison.OrdinalIgnoreCase) < 0;
        }

        /// <summary>Explorer may hold it; DHHPlanner puts it in place as it starts.</summary>
        private static bool IsThumbnailHandler(string file)
        {
            return Path.GetFileName(file).StartsWith("tlogThumbnailHandler", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The files with the extension, in any case, but not those behind a junction or symbolic link.</summary>
        private static List<string> FilesUnder(string folder, string extension)
        {
            // a pattern with three letters also finds longer extensions (*.new finds .newer)
            var found = Directory.GetFiles(folder, "*" + extension)
                .Where(a => a.EndsWith(extension, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var sub in Directory.GetDirectories(folder))
            {
                if (!FolderLinks.IsLink(sub))
                    found.AddRange(FilesUnder(sub, extension));
            }

            return found;
        }

        private string Name(string file)
        {
            return file.StartsWith(_folder, StringComparison.OrdinalIgnoreCase)
                ? file.Substring(_folder.Length).TrimStart('\\', '/')
                : file;
        }

        private void Failed(string what, Exception ex)
        {
            if (ex is UnauthorizedAccessException)
                AccessDenied = true;
            Say(what + ": " + ex.Message);
        }

        private void Say(string line)
        {
            try
            {
                _say?.Invoke(line.Replace("\r", "").Replace("\n", " "));
            }
            catch
            {
                // a line that can't be shown must not stop the files halfway
            }
        }
    }
}
