using System.Collections.Generic;
using System.IO;

namespace EliteBioRadar
{
    // Reading the game's own files without ever getting in its way: File.ReadAllText and File.ReadLines refuse other programs write access while they hold
    // the file, so everything the game writes is read through here, leaving it free to write, rename or delete.
    public static class SharedFile
    {
        public static FileStream OpenRead(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        public static string ReadAllText(string path)
        {
            using var reader = new StreamReader(OpenRead(path));
            return reader.ReadToEnd();
        }

        // Opens the file at the call (so the caller's try/catch sees a failure), then reads it line by line.
        public static IEnumerable<string> ReadLines(string path) => Lines(new StreamReader(OpenRead(path)));

        private static IEnumerable<string> Lines(StreamReader reader)
        {
            using (reader)
            {
                string? line;
                while ((line = reader.ReadLine()) != null) yield return line;
            }
        }
    }
}
