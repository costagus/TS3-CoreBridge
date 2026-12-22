namespace CoreBridge.Configurator.Core;

// Publish the base descriptor last. Roll back completed replacements on ordinary I/O errors.
internal sealed class FileBatch : IDisposable
{
    readonly Stack<(string Path,string? Backup)> changes = new();
    bool committed;

    internal static void Plain(string path)
    {
        for (string? item = Path.GetFullPath(path); item != null; item = Path.GetDirectoryName(item))
        {
            try
            {
                if (File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"Review this link or junction first: {item}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    public void Put(string path, byte[] bytes, bool replace = true)
    {
        Plain(path);
        if (Directory.Exists(path)) throw new IOException($"Expected a file at {path}.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            string? backup = null;
            if (replace && File.Exists(path))
            {
                backup = temp + ".bak";
                File.Copy(path,backup);
                try { File.Move(temp,path,true); }
                catch { File.Delete(backup); throw; }
            }
            else File.Move(temp,path);
            changes.Push((path,backup));
        }
        finally { File.Delete(temp); }
    }

    public void Commit() => committed = true;

    public void Dispose()
    {
        foreach (var (path,backup) in changes)
        {
            if (!committed)
            {
                if (backup == null) File.Delete(path);
                else File.Move(backup,path,true);
            }
            else if (backup != null) File.Delete(backup);
        }
    }
}
