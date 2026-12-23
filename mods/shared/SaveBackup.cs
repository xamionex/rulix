using System;
using System.IO;
using System.Linq;

namespace Rulix
{
    /// <summary>Copies the save file of the character before rules can change it. Keeps the newest few copies of every slot.</summary>
    internal sealed class SaveBackup
    {
        private const int Keep = 10;
        private readonly string _folder;
        private readonly Action<string> _log;

        public SaveBackup(string folder, Action<string> log)
        {
            _folder = folder;
            _log = log;
        }

        public void Make(string save)
        {
            try
            {
                if (save == null || !File.Exists(save)) return;
                Directory.CreateDirectory(_folder);
                var slot = Path.GetFileNameWithoutExtension(save);
                // The names have the date in them, so sorting by name sorts by age.
                var copies = Directory.GetFiles(_folder, slot + " *.slv").OrderBy(f => f, StringComparer.Ordinal).ToList();
                var data = File.ReadAllBytes(save);
                if (copies.Count > 0 && File.ReadAllBytes(copies.Last()).SequenceEqual(data)) return;
                var copy = Path.Combine(_folder, slot + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".slv");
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
    }
}
