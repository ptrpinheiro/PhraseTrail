using System;
using System.IO;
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
    internal int EntryIndex;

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
        string root = path.Substring(0, path.Length - relative.Length);
        MatchDocument document;
        try { document = MatchDocument.Open(root, path); }
        catch (DecoderFallbackException error)
        {
            throw new InvalidOperationException("Use Open source YAML to fix the file's encoding.", error);
        }
        string contents = document.Text;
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
        return document.SaveScalar(EntryIndex, updated, label, text, preferences);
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
}
