namespace Factory.Infrastructure.Local;

public static class LocalDirectory
{
    // Removes a folder the factory made. Git objects are read-only on Windows. Links are not followed, because
    // packages may point them anywhere.
    public static void Delete(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        var files = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", files))
            if (file.IsReadOnly)
                file.IsReadOnly = false;
        Directory.Delete(directory, recursive: true);
    }
}
