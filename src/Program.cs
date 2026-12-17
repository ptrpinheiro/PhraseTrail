using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

[DataContract]
internal sealed class Library
{
    [DataMember(Name = "format", Order = 0)] public string Format = "phraseexpress-editor-export/1";
    [DataMember(Name = "source", Order = 1)] public string Source;
    [DataMember(Name = "root", Order = 2)] public string Root;
    [DataMember(Name = "phrases", Order = 3)] public List<Phrase> Phrases = new List<Phrase>();
    [DataMember(Name = "skipped", Order = 4)] public List<string> Skipped = new List<string>();
    [DataMember(Name = "captureComplete", Order = 5, EmitDefaultValue = false)] public bool? Complete;
    [DataMember(Name = "treeRows", Order = 6, EmitDefaultValue = false)] public int? TreeRows;
    [DataMember(Name = "lastPhraseRow", Order = 7, EmitDefaultValue = false)] public int? LastPhraseRow;
    [DataMember(Name = "treeSession", Order = 8, EmitDefaultValue = false)] public string TreeSession;
    [DataMember(Name = "skipsAtLastPhrase", Order = 9, EmitDefaultValue = false)] public int? SkipsAtLastPhrase;
    [DataMember(Name = "excludedFolderRows", Order = 10, EmitDefaultValue = false)] public int[] ExcludedFolderRows;
    [DataMember(Name = "omitDirectRows", Order = 11, EmitDefaultValue = false)] public int[] OmitDirectRows;
    [DataMember(Name = "includedFolderRows", Order = 12, EmitDefaultValue = false)] public int[] IncludedFolderRows;
    [DataMember(Name = "excludedPhraseRows", Order = 13, EmitDefaultValue = false)] public int[] ExcludedPhraseRows;
    [DataMember(Name = "includedPhraseRows", Order = 14, EmitDefaultValue = false)] public int[] IncludedPhraseRows;
}

[DataContract]
internal sealed class Phrase
{
    [DataMember(Name = "folder", Order = 0)] public string[] Folder;
    [DataMember(Name = "label", Order = 1)] public string Label;
    [DataMember(Name = "autotexts", Order = 2)] public string[] Autotexts;
    [DataMember(Name = "otherTriggers", Order = 3)] public string[] OtherTriggers;
    [DataMember(Name = "text", Order = 4)] public string Text;
    [DataMember(Name = "review", Order = 5)] public string[] Review;
    [DataMember(Name = "richTextFile", Order = 6, EmitDefaultValue = false)] public string RichTextFile;
}

internal static class Program
{
    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    internal static volatile bool Cancelled;

    static DataContractJsonSerializer Serializer()
    {
        return new DataContractJsonSerializer(typeof(Library),
            new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = int.MaxValue });
    }

    internal static void WriteLibrary(string directory, Library library, string filename)
    {
        using (var stream = File.Create(Path.Combine(directory, filename)))
        using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Utf8, false, true, "  "))
            Serializer().WriteObject(writer, library);
    }

    static Library ReadLibrary(string path, bool resume)
    {
        using (var stream = File.OpenRead(path))
        {
            var library = (Library)Serializer().ReadObject(stream);
            if (library == null || library.Format != "phraseexpress-editor-export/1" || library.Phrases == null)
                throw new InvalidDataException("Expected a library.json written by this exporter.");
            if (resume)
            {
                if (library.Complete != false || library.Phrases.Count == 0)
                    throw new InvalidDataException("Resume requires a nonempty incomplete-library.json.");
            }
            else if (library.Complete == false) throw new InvalidDataException("This archive records an interrupted capture.");
            return library;
        }
    }

    // The JSON and assets are complete at this point. Only generated output is disposable.
    internal static Counts FinishCapture(string archive, string dest, Library library, bool autotext,
        bool byFolder, bool skipDuplicates, Func<string, bool> retry)
    {
        try
        {
            while (true)
            {
                string output = Path.Combine(Path.GetDirectoryName(archive), ".phraseexpress-convert-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(output);
                try
                {
                    Counts result;
                    try
                    {
                        result = Conversion.Write(output, library, autotext, archive, byFolder, skipDuplicates);
                    }
                    catch (Exception error)
                    {
                        if (Cancelled || error is OperationCanceledException || retry == null || !retry(error.Message)) throw;
                        continue;
                    }
                    if (Cancelled) throw new OperationCanceledException();
                    foreach (string folder in Directory.GetDirectories(output))
                        Directory.Move(folder, Path.Combine(archive, Path.GetFileName(folder)));
                    foreach (string file in Directory.GetFiles(output))
                        File.Move(file, Path.Combine(archive, Path.GetFileName(file)));
                    Directory.Move(archive, dest);
                    return result;
                }
                finally
                {
                    try { Directory.Delete(output, true); }
                    catch (IOException) { Console.Error.WriteLine("Temporary conversion files: " + output); }
                    catch (UnauthorizedAccessException) { Console.Error.WriteLine("Temporary conversion files: " + output); }
                }
            }
        }
        catch (Exception error)
        {
            string recovery = dest + ".recovered-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try { Directory.Move(archive, recovery); }
            catch (IOException) { recovery = archive; }
            catch (UnauthorizedAccessException) { recovery = archive; }
            throw new IOException(error.Message + Environment.NewLine + "Completed capture saved in " + recovery +
                Environment.NewLine + "Retry with Export.cmd convert \"" + Path.Combine(recovery, "library.json") + "\"" +
                (autotext ? " --autotext" : "") + (byFolder ? " --folders" : "") +
                (skipDuplicates ? " --skip-duplicates" : ""), error);
        }
    }

    static bool RetryConversion(string error)
    {
        return System.Windows.Forms.MessageBox.Show(error + Environment.NewLine + Environment.NewLine +
            "Retry conversion without reading PhraseExpress again? Cancel keeps the completed archive.",
            "Conversion failed", System.Windows.Forms.MessageBoxButtons.RetryCancel,
            System.Windows.Forms.MessageBoxIcon.Warning) == System.Windows.Forms.DialogResult.Retry;
    }

    static void Usage()
    {
        Console.WriteLine("Open PhraseExpress in two-column view (Ctrl+2). Select your phrase file or folder in the left tree.");
        Console.WriteLine("Export.cmd capture [--expect SELECTED-NAME] [--delay MS] [export options]");
        Console.WriteLine("Export.cmd inspect");
        Console.WriteLine("Export.cmd resume incomplete-library.json [--delay MS] [export options]");
        Console.WriteLine("Export.cmd convert library.json [export options]");
        Console.WriteLine("--out NEW-DIRECTORY saves the export to a custom path. Default output is under exports.");
        Console.WriteLine("--espanso also publishes YAML to the configured Espanso match folder.");
        Console.WriteLine("--espanso-match DIRECTORY publishes to a specific existing match folder.");
        Console.WriteLine("--folders preserves the topic hierarchy on disk.");
        Console.WriteLine("--skip-duplicates keeps the first equivalent entry in the generated YAML.");
        Console.WriteLine("Double-click Exporter.cmd or Export.cmd to open PhraseExpress and choose a library and folders.");
        Console.WriteLine("By default, phrases are available through Espanso search (Alt+Space). --autotext also enables recorded abbreviations.");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        string staging = null;
        Editor editor = null;
        try
        {
            var command = args.Length == 0 ? "capture" : args[0].ToLowerInvariant();
            if (command == "--help" || command == "-h" || command == "help") { Usage(); return 0; }
            if (command == "inspect" && args.Length == 1) { new Editor().Describe(); return 0; }
            bool resuming = command == "resume";
            if (command != "capture" && command != "convert" && !resuming) throw new ArgumentException("Unknown command. Use --help.");
            int i = 1, delay = 250, atRow = 0, treeSize = 0;
            string source = null, dest = null, expect = null, matchFolder = null;
            bool autotext = false, byFolder = false, skipDuplicates = false;
            if (command == "convert" || resuming)
            {
                if (args.Length < 2) throw new ArgumentException("Specify the path to library.json.");
                source = Path.GetFullPath(args[i++]);
            }
            while (i < args.Length)
            {
                string key = args[i++];
                if (key == "--autotext") { autotext = true; continue; }
                if (key == "--folders") { byFolder = true; continue; }
                if (key == "--skip-duplicates") { skipDuplicates = true; continue; }
                if (key == "--espanso")
                {
                    if (matchFolder != null) throw new ArgumentException("Specify only one Espanso destination.");
                    matchFolder = ExportDestination.DefaultMatchFolder();
                    continue;
                }
                if (i == args.Length) throw new ArgumentException("Missing value for " + key);
                string value = args[i++];
                if (key == "--out") dest = value;
                else if (key == "--espanso-match")
                {
                    if (matchFolder != null) throw new ArgumentException("Specify only one Espanso destination.");
                    matchFolder = value;
                }
                else if (key == "--expect" && command == "capture") expect = value;
                else if (key == "--delay" && command != "convert" && int.TryParse(value, out delay) && delay >= 100 && delay <= 10000) { }
                else if (key == "--at-row" && resuming && int.TryParse(value, out atRow) && atRow > 0) { }
                else if (key == "--tree-size" && resuming && int.TryParse(value, out treeSize) && treeSize > 0) { }
                else throw new ArgumentException("Unknown or invalid option: " + key);
            }
            var exclusions = new List<Editor.TreeChoice>();
            if (args.Length == 0)
            {
                while (editor == null)
                {
                    try { editor = Editor.OpenInteractive(); if (editor == null) return 0; }
                    catch (IOException ex)
                    {
                        if (System.Windows.Forms.MessageBox.Show(ex.Message,
                            "Open PhraseExpress", System.Windows.Forms.MessageBoxButtons.RetryCancel,
                            System.Windows.Forms.MessageBoxIcon.Information) != System.Windows.Forms.DialogResult.Retry) return 0;
                    }
                }
                if (!ExportDestination.Choose(editor, exclusions, out dest, out matchFolder, out skipDuplicates, out byFolder)) return 0;
            }
            if (dest == null) dest = ExportDestination.NewRun("exports");
            dest = Path.GetFullPath(dest);
            if (Directory.Exists(dest) || File.Exists(dest)) throw new IOException("Output already exists. Choose a new directory.");
            if (matchFolder != null)
            {
                matchFolder = Path.GetFullPath(matchFolder);
                if (matchFolder.Length > Path.GetPathRoot(matchFolder).Length)
                    matchFolder = matchFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                ExportDestination.CheckMatchFolder(matchFolder);
                if (dest.Equals(matchFolder, StringComparison.OrdinalIgnoreCase) ||
                    dest.StartsWith(matchFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Save the export archive outside Espanso's match folder.");
            }
            string parent = Path.GetDirectoryName(dest);
            if (String.IsNullOrEmpty(parent)) throw new ArgumentException("Use a new output directory, not a drive root.");
            Directory.CreateDirectory(parent);
            staging = Path.Combine(parent, ".phraseexpress-partial-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e) { e.Cancel = true; Cancelled = true; };
            Library library;
            Counts result;
            if (command != "convert")
            {
                var checkpoint = resuming ? ReadLibrary(source, true) : null;
                if (editor == null) editor = new Editor();
                uint previousState = Native.SetThreadExecutionState(0x80000003); // Display and system required for this capture.
                try { library = editor.Capture(staging, expect, delay, checkpoint, source, atRow, treeSize, exclusions); }
                catch (IOException)
                {
                    if (editor.Progress != null && editor.Progress.Phrases.Count > 0)
                    {
                        editor.Progress.Complete = false;
                        WriteLibrary(staging, editor.Progress, "incomplete-library.json");
                        string incomplete = dest + ".incomplete-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        Directory.Move(staging, incomplete);
                        staging = null;
                        Console.Error.WriteLine("Preserved {0} entries from the interrupted run in {1}", editor.Progress.Phrases.Count, incomplete);
                    }
                    throw;
                }
                finally { if (previousState != 0) Native.SetThreadExecutionState(previousState | 0x80000000); }
                WriteLibrary(staging, library, "library.json");
                string archive = staging;
                staging = null;
                result = FinishCapture(archive, dest, library, autotext, byFolder, skipDuplicates,
                    args.Length == 0 ? (Func<string, bool>)RetryConversion : null);
            }
            else
            {
                library = ReadLibrary(source, false);
                result = Conversion.Write(staging, library, autotext, Path.GetDirectoryName(source), byFolder, skipDuplicates);
                if (Cancelled) throw new OperationCanceledException();
                Directory.Move(staging, dest);
                staging = null;
            }
            Console.WriteLine("Captured {0}; Espanso matches {1}; for review {2}; typed abbreviations {3}.",
                library.Phrases.Count, result.Ready, result.Review, result.Triggers);
            Console.WriteLine("Duplicate check: {0} repeated body text group(s), {1} shared abbreviation(s). See review.txt.",
                result.DuplicateBodies, result.SharedAutotexts);
            if (skipDuplicates) Console.WriteLine("Duplicate YAML entries skipped: " + result.DuplicatesSkipped);
            if (result.FilePaths > 0) Console.WriteLine("Optional file-path matches: " + result.FilePaths);
            Console.WriteLine("Output: " + dest);
            if (matchFolder != null)
            {
                if (result.Ready > 0)
                    Console.WriteLine("Espanso matches installed in: " + ExportDestination.Publish(dest, matchFolder, byFolder));
                else Console.WriteLine("No compatible matches to install in Espanso.");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Export stopped: " + ex.Message);
            return 1;
        }
        finally
        {
            if (editor != null)
                try { editor.RestoreSource(); } catch (IOException ex) { Console.Error.WriteLine("Selection restoration stopped: " + ex.Message); }
            // Only this run's uniquely named staging directory is ever removed.
            if (staging != null && Directory.Exists(staging))
                try { Directory.Delete(staging, true); } catch (IOException) { Console.Error.WriteLine("Partial files: " + staging); }
        }
    }
}
