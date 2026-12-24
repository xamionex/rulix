using System;
using System.IO;
using System.Linq;

namespace Rulix
{
    /// <summary>Copies the save file of the character before rules can change it. Keeps the newest few copies of every slot.</summary>
    internal sealed class SaveBackup
    {
        public const string FolderName = "Rulix backups";
        private const int Keep = 10;
        private readonly string _oldFolder;
        private readonly Action<string> _log;

        /// <param name="oldFolder">Where version 0.2.2 and older kept the copies, in the game folder. They are moved from there.</param>
        /// <param name="log">Gets a line for every copy and every problem.</param>
        public SaveBackup(string oldFolder, Action<string> log)
        {
            _oldFolder = oldFolder;
            _log = log;
        }

        /// <summary>
        /// The copies go next to a savedata folder, or into a folder beside the save when the game has no savedata folder.
        /// Steam Cloud syncs at most 50 files for Salt and Sacrifice and counts everything in savedata, so they must stay out of it.
        /// </summary>
        public static string FolderFor(string save)
        {
            var saves = Path.GetDirectoryName(Path.GetFullPath(save));
            bool inSaveData = string.Equals(Path.GetFileName(saves), "savedata", StringComparison.OrdinalIgnoreCase);
            return Path.Combine(inSaveData ? Path.GetDirectoryName(saves) : saves, FolderName);
        }

        public void Make(string save)
        {
            try
            {
                if (save == null || !File.Exists(save)) return;
                var folder = FolderFor(save);
                Directory.CreateDirectory(folder);
                MoveOldCopies(folder);
                var slot = Path.GetFileNameWithoutExtension(save);
                // The names have the date in them, so sorting by name sorts by age.
                var copies = Directory.GetFiles(folder, slot + " *.slv").OrderBy(f => f, StringComparer.Ordinal).ToList();
                var data = File.ReadAllBytes(save);
                if (copies.Count > 0 && File.ReadAllBytes(copies.Last()).SequenceEqual(data)) return;
                var copy = Path.Combine(folder, slot + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".slv");
                File.WriteAllBytes(copy, data);
                copies.Add(copy);
                foreach (var old in copies.Take(copies.Count - Keep)) File.Delete(old);
                _log("Copied your save to " + copy);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _log("Your save could not be copied: " + e.Message);
            }
        }

        /// <summary>A problem here must not stop the new copy, so it is only logged.</summary>
        private void MoveOldCopies(string folder)
        {
            try
            {
                if (!Directory.Exists(_oldFolder)) return;
                foreach (var old in Directory.GetFiles(_oldFolder, "*.slv"))
                {
                    var moved = Path.Combine(folder, Path.GetFileName(old));
                    if (!File.Exists(moved)) File.Move(old, moved);
                }
                if (Directory.EnumerateFileSystemEntries(_oldFolder).Any()) return;
                Directory.Delete(_oldFolder);
                _log("Moved the copies of your saves to " + folder);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _log("The old copies of your saves could not be moved: " + e.Message);
            }
        }
    }
}
