using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

internal sealed class PhraseSource
{
    const string LineBreaks = "\r\n\u0085\u2028\u2029";
    static readonly ISerializer Serializer = new SerializerBuilder().WithDefaultScalarStyle(ScalarStyle.DoubleQuoted).Build();
    readonly string path, relative, revision;
    readonly int start, end;
    readonly bool block, label;
    readonly string prefix, suffix;
    string[] fileKeys;
    int entryIndex;

    internal PhraseSource(string path, string relative, string revision, int start, int end, bool block,
        bool label = false, string prefix = "", string suffix = "")
    {
        this.path = path;
        this.relative = relative;
        this.revision = revision;
        this.start = start;
        this.end = end;
        this.block = block;
        this.label = label;
        this.prefix = prefix;
        this.suffix = suffix;
    }

    internal static void BindFileKeys(List<MatchPhrase> phrases)
    {
        var keys = phrases.Select(phrase => phrase.ColorKey).ToArray();
        for (int i = 0; i < phrases.Count; i++)
        {
            Bind(phrases[i].EditableSource, keys, i);
            Bind(phrases[i].RenameSource, keys, i);
        }
    }

    static void Bind(PhraseSource source, string[] keys, int index)
    {
        if (source == null) return;
        source.fileKeys = keys;
        source.entryIndex = index;
    }

    internal static string Revision(string contents)
    {
        using (var hash = SHA256.Create())
            return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(contents)));
    }

    internal PhraseSource Save(string text, TrayPreferences preferences = null)
    {
        return WriteValue(text, preferences).EditableSource;
    }

    internal string Rename(string name, TrayPreferences preferences)
    {
        return WriteValue(name, preferences).ColorKey;
    }

    MatchPhrase WriteValue(string text, TrayPreferences preferences)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Use Open source YAML to edit a linked file.");

        // Keep ordinary writes out until the atomic replacement is complete.
        using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            string contents;
            Encoding encoding;
            using (var reader = new StreamReader(input, new UTF8Encoding(false, true), true, 4096, true))
            {
                try { contents = reader.ReadToEnd(); }
                catch (DecoderFallbackException error)
                {
                    throw new InvalidOperationException("Use Open source YAML to fix the file's encoding.", error);
                }
                encoding = reader.CurrentEncoding;
            }
            if (Revision(contents) != revision)
                throw new InvalidOperationException(label ? "The source YAML changed. Reload the library and try again." :
                    "The source YAML changed. Reopen the phrase and transfer your edits to the new working copy.");

            string value;
            using (var writer = new StringWriter())
            {
                Serializer.Serialize(new Emitter(writer, EmitterSettings.Default.WithBestWidth(Int32.MaxValue)), text);
                value = writer.ToString().TrimEnd('\r', '\n');
            }
            // The emitter can add a document marker for an empty root scalar.
            if (value.StartsWith("--- ", StringComparison.Ordinal)) value = value.Substring(4);
            string blockSuffix = block ? BlockSuffix(contents.Substring(start, end - start)) : "";
            string updated = contents.Substring(0, start) + prefix + value + blockSuffix + suffix + contents.Substring(end);
            var issues = new List<string>();
            var next = Catalog.ParseFile(relative, path, updated, issues);
            if (next.Count != fileKeys.Length) throw new InvalidOperationException("The edit changed the number of matches.");
            var edited = next[entryIndex];
            if (label && edited.Label != text) throw new InvalidOperationException("The new label could not be saved.");
            if (!label && edited.EditableSource == null)
                throw new InvalidOperationException("The edited match can no longer be saved as plain text.");
            Dictionary<string, string> remap = null;
            if (preferences != null && preferences.HasEntrySettings)
            {
                // Editing a scalar preserves match order, even when line offsets and duplicate identities change.
                remap = fileKeys.Select((key, i) => new { Old = key, New = next[i].ColorKey })
                    .Where(pair => pair.Old != pair.New).ToDictionary(pair => pair.Old, pair => pair.New);
            }
            ReplaceFile(input, updated, encoding, preferences, remap);
            return edited;
        }
    }

    static string BlockSuffix(string scalar)
    {
        int firstBreak = scalar.IndexOfAny(LineBreaks.ToCharArray());
        string header = firstBreak < 0 ? scalar : scalar.Substring(0, firstBreak);
        int headerEnd = header.IndexOfAny(new[] { ' ', '\t' });
        string comment = headerEnd < 0 ? "" : header.Substring(headerEnd);
        int tail = scalar.Length;
        for (int index = scalar.Length - 1; index >= 0; index--)
        {
            char ch = scalar[index];
            if (LineBreaks.IndexOf(ch) >= 0) tail = index;
            else if (ch != ' ' && ch != '\t') break;
        }
        return comment + scalar.Substring(tail);
    }

    void ReplaceFile(FileStream original, string contents, Encoding encoding, TrayPreferences preferences, Dictionary<string, string> remap)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
        // Keep the original until both the YAML and its picker settings have been committed.
        string backup = remap != null && remap.Count > 0 ? temp + ".bak" : null;
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                using (var writer = new StreamWriter(output, encoding)) writer.Write(contents);
            }
            File.Replace(temp, path, backup);
            // The original handle now refers to the backup. Release it before a possible rollback.
            original.Dispose();
            if (backup != null)
            {
                try { preferences.RemapEntries(remap); }
                catch
                {
                    File.Replace(backup, path, null);
                    throw;
                }
                File.Delete(backup);
            }
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    }
}
