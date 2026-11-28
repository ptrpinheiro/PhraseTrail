using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Xml;

// Maps original folder components individually so duplicate or illegal Windows
// names cannot merge two topics or escape the export directory.
internal sealed class FolderLayout
{
    readonly string root;
    readonly string libraryRoot;
    readonly Dictionary<string, Dictionary<string, string>> children =
        new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<Phrase>> references = new Dictionary<string, List<Phrase>>();

    internal FolderLayout(string matchDirectory, string libraryRoot)
    {
        this.root = Path.Combine(matchDirectory, "PhraseExpress");
        this.libraryRoot = libraryRoot;
        Directory.CreateDirectory(root);
    }

    internal string DirectoryFor(string[] parts)
    {
        string parent = root;
        int start = parts.Length > 0 && libraryRoot == "Selected phrase file" && parts[0] == libraryRoot ? 1 : 0;
        for (int i = start; i < parts.Length; i++)
        {
            Dictionary<string, string> siblings;
            if (!children.TryGetValue(parent, out siblings))
                children.Add(parent, siblings = new Dictionary<string, string>(StringComparer.Ordinal));
            string mapped;
            if (!siblings.TryGetValue(parts[i], out mapped))
            {
                string name = Regex.Replace(parts[i], @"[<>:""/\\|?*\p{Cc}]", "-").Trim().TrimEnd(' ', '.');
                if (name.Length > 70)
                    name = name.Substring(0, Char.IsHighSurrogate(name[69]) ? 69 : 70).TrimEnd(' ', '.');
                if (name.Length == 0) name = "Unnamed folder";
                if (name.StartsWith("_") || name.StartsWith(".") ||
                    Regex.IsMatch(name, @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|$)|^(?:phrases\.yml|reference\.json)$", RegexOptions.IgnoreCase))
                    name = "Folder " + name;
                mapped = Path.Combine(parent, name);
                int number = 2;
                while (!used.Add(mapped))
                    mapped = Path.Combine(parent, name + " (" + number++ + ")");
                siblings.Add(parts[i], mapped);
                Directory.CreateDirectory(mapped);
            }
            parent = mapped;
        }
        return parent;
    }

    internal void AddReference(string folder, Phrase phrase)
    {
        List<Phrase> rows;
        if (!references.TryGetValue(folder, out rows))
            references.Add(folder, rows = new List<Phrase>());
        rows.Add(phrase);
    }

    internal void WriteReferences()
    {
        var serializer = new DataContractJsonSerializer(typeof(List<Phrase>),
            new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = Int32.MaxValue });
        foreach (var group in references)
        {
            using (var file = File.Create(Path.Combine(group.Key, "reference.json")))
            using (var writer = JsonReaderWriterFactory.CreateJsonWriter(file, Program.Utf8, false, true, "  "))
                serializer.WriteObject(writer, group.Value);
        }
    }
}
