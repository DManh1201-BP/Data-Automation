using Idp.Core.Model;

namespace Idp.Tests;

internal static class Repo
{
    public static readonly string Root = FindRoot();
    public static ProfileCatalog Catalog => ProfileCatalog.Load(Path.Combine(Root, "config", "profiles"));
    public static byte[] Template(string name) => File.ReadAllBytes(Path.Combine(Root, "samples", "templates", name));

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }
}
