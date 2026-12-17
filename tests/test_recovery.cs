using System;
using System.IO;
using System.Linq;

// Compile with src/*.cs and /main:RecoveryTests using the exporter references.
internal static class RecoveryTests
{
    static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    [STAThread]
    static void Main()
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "capture-test-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string archive = Path.Combine(root, "capture"), dest = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(archive, "assets"));
            const string asset = "assets/1.rtf";
            File.WriteAllText(Path.Combine(archive, asset), @"{\rtf1 Hello}");
            var library = new Library { Complete = true, Root = "Test" };
            library.Phrases.Add(new Phrase { Label = "Greeting", Text = "Hello", Folder = new[] { "Test" }, RichTextFile = asset });
            Program.WriteLibrary(archive, library, "library.json");
            var json = File.ReadAllBytes(Path.Combine(archive, "library.json"));
            var rtf = File.ReadAllBytes(Path.Combine(archive, asset));

            // Fail after one record, leaving the serialized capture intact.
            library.Phrases.Add(new Phrase());
            try
            {
                Program.FinishCapture(archive, dest, library, true, true, true, null);
                throw new Exception("Invalid input should stop conversion");
            }
            catch (IOException error)
            {
                archive = Directory.GetDirectories(root, "export.recovered-*").Single();
                Require(error.Message.Contains(Path.Combine(archive, "library.json")) &&
                    error.Message.Contains("--autotext --folders --skip-duplicates"), "Report the recovery path and conversion flags");
            }
            Require(!Directory.Exists(dest) && !Directory.Exists(Path.Combine(archive, "match")) &&
                !File.Exists(Path.Combine(archive, "review.txt")), "Keep partial output out of the recovered capture");
            Require(json.SequenceEqual(File.ReadAllBytes(Path.Combine(archive, "library.json"))) &&
                rtf.SequenceEqual(File.ReadAllBytes(Path.Combine(archive, asset))), "Preserve the original JSON and RTF");
            Require(Program.Main(new[] { "convert", Path.Combine(archive, "library.json"), "--out", Path.Combine(root, "offline") }) == 0,
                "The saved archive can be converted without the editor");

            int retries = 0;
            var result = Program.FinishCapture(archive, dest, library, false, false, false, message =>
            {
                if (++retries > 1) return false;
                library.Phrases.RemoveAt(1);
                return true;
            });
            Require(retries == 1 && result.Ready == 1 && File.Exists(Path.Combine(dest, "match", "phraseexpress.yml")) &&
                json.SequenceEqual(File.ReadAllBytes(Path.Combine(dest, "library.json"))) &&
                rtf.SequenceEqual(File.ReadAllBytes(Path.Combine(dest, asset))), "Retry publishes output alongside the capture");
            Require(!Directory.GetDirectories(root, ".phraseexpress-convert-*").Any(), "Remove temporary conversion output");
            Console.WriteLine("Passed capture recovery, offline conversion and retry tests.");
        }
        finally { Directory.Delete(root, true); }
    }
}
