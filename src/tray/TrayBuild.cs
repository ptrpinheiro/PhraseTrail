using System.Reflection;

[assembly: AssemblyTitle("PhraseTrail")]
[assembly: AssemblyProduct("PhraseTrail")]
[assembly: AssemblyVersion(TrayBuild.Version + ".0")]
[assembly: AssemblyFileVersion(TrayBuild.Version + ".0")]
[assembly: AssemblyInformationalVersion(TrayBuild.Version)]

internal static class TrayBuild
{
    internal const string Version = "1.7.0";

    internal static string Tooltip
    {
        get
        {
            string text = TrayProgram.Name + " v" + Version;
            foreach (AssemblyMetadataAttribute item in typeof(TrayBuild).Assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false))
                if (item.Key == "BuildDate") return text + " (built " + item.Value + ")";
            return text;
        }
    }
}
