using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class PhraseColors : IDisposable
{
    internal const string FolderColor = "folder";
    internal static readonly IList<string> Names = Array.AsReadOnly(new[] { "blue", "teal", "purple", "orange", "green", "pink", "red", "gray" });
    static readonly int[] Rgb = { 0x2769A8, 0x17828A, 0x8054A8, 0xBB6527, 0x45803E, 0xB74380, 0xBE493B, 0x747E8B };
    readonly Bitmap[] dots = new Bitmap[Names.Count];
    readonly TrayPreferences preferences;
    readonly Bitmap[] folders = new Bitmap[Names.Count];
    internal readonly ImageList Images = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };

    internal PhraseColors(TrayPreferences preferences)
    {
        this.preferences = preferences;
        for (int i = 0; i < dots.Length; i++)
        {
            var dot = new Bitmap(16, 16);
            using (var graphic = Graphics.FromImage(dot))
            using (var brush = new SolidBrush(Color.FromArgb(255, Color.FromArgb(Rgb[i]))))
            {
                graphic.SmoothingMode = SmoothingMode.AntiAlias;
                graphic.FillEllipse(brush, 3, 3, 10, 10);
            }
            dots[i] = dot;
            Images.Images.Add(dot);
        }
        for (int i = 0; i < folders.Length; i++)
        {
            var folder = folders[i] = new Bitmap(16, 16);
            using (var graphic = Graphics.FromImage(folder))
            using (var brush = new SolidBrush(Color.FromArgb(255, Color.FromArgb(Rgb[i]))))
            {
                graphic.FillRectangle(brush, 1, 3, 6, 3);
                graphic.FillRectangle(brush, 1, 5, 14, 9);
                graphic.DrawLine(Pens.White, 2, 7, 13, 7);
            }
            Images.Images.Add(folder);
        }
    }

    internal static int NamedIndex(string name)
    {
        for (int i = 0; i < Names.Count; i++)
            if (String.Equals(Names[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    internal string ChoiceFor(MatchPhrase phrase)
    {
        return preferences.Get(phrase.ColorKey) ?? (NamedIndex(phrase.PickerColor) < 0 ? FolderColor : null);
    }

    internal void Set(MatchPhrase phrase, string choice)
    {
        preferences.Set(phrase.ColorKey, choice == FolderColor && NamedIndex(phrase.PickerColor) < 0 ? null : choice);
    }

    internal string ChoiceFor(CatalogFolder folder)
    {
        return folder.ColorKey == null ? null : preferences.Get(folder.ColorKey);
    }

    internal void Set(CatalogFolder folder, string choice)
    {
        preferences.Set(folder.ColorKey, choice);
    }

    internal int IndexFor(MatchPhrase phrase)
    {
        return IndexForChoice(phrase, ChoiceFor(phrase));
    }

    internal int FolderImage(CatalogFolder folder) { return dots.Length + IndexFor(folder); }

    internal int IndexFor(CatalogFolder folder)
    {
        return IndexForFolder(folder, ChoiceFor(folder));
    }

    int IndexForChoice(MatchPhrase phrase, string choice)
    {
        int named = NamedIndex(choice ?? phrase.PickerColor);
        if (named >= 0) return named;
        return IndexForFolder(phrase.Category, ChoiceFor(phrase.Category));
    }

    int IndexForFolder(CatalogFolder folder, string choice)
    {
        int named = NamedIndex(choice);
        for (var parent = folder.Parent; named < 0 && parent != null; parent = parent.Parent)
            named = NamedIndex(ChoiceFor(parent));
        if (named >= 0) return named;

        uint hash = 2166136261;
        foreach (char character in folder.Path)
            hash = unchecked((hash ^ Char.ToUpperInvariant(character)) * 16777619);
        // Leave gray for phrases the user marks explicitly.
        return (int)(hash % (Names.Count - 1));
    }

    internal Image Swatch(CatalogFolder folder, string choice)
    {
        return dots[IndexForFolder(folder, choice)];
    }

    internal Image Swatch(MatchPhrase phrase, string choice)
    {
        return dots[IndexForChoice(phrase, choice)];
    }

    internal Image For(MatchPhrase phrase)
    {
        return dots[IndexFor(phrase)];
    }

    internal Image For(CatalogFolder folder)
    {
        return dots[IndexFor(folder)];
    }

    public void Dispose()
    {
        Images.Dispose();
        foreach (var dot in dots) dot.Dispose();
        foreach (var folder in folders) folder.Dispose();
    }
}
