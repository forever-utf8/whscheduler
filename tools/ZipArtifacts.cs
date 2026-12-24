using System.IO.Compression;

using var archive = ZipFile.Open(args[1], ZipArchiveMode.Create);
foreach (var path in Directory.EnumerateFiles(args[0], "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
{
    var relative = Path.GetRelativePath(args[0], path).Replace(Path.DirectorySeparatorChar, '/');
    var entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
    entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    using var input = File.OpenRead(path);
    using var output = entry.Open();
    input.CopyTo(output);
}
