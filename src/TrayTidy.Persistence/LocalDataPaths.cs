namespace TrayTidy.Persistence;

public sealed record LocalDataPaths(string RootDirectory, string DatabasePath, string LogsDirectory)
{
    public static LocalDataPaths CreateDefault()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrayTidy");
        return new LocalDataPaths(root, Path.Combine(root, "traytidy.db"), Path.Combine(root, "logs"));
    }

    public static LocalDataPaths CreateUnder(string root) =>
        new(root, Path.Combine(root, "traytidy.db"), Path.Combine(root, "logs"));
}
