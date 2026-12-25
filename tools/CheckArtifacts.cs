using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;

CheckPackage("whscheduler-win-x64.zip", "WHScheduler");
CheckPackage("whscheduler-win11-smoke-x64.zip", "Win11Smoke");
Console.WriteLine("Verified both ZIPs: win-x64 apphost, .NET 10 Windows Desktop framework references, no runtime data, and the supplied PsSuspend only in the app package.");

void CheckPackage(string filename, string program)
{
    using var archive = ZipFile.OpenRead(Path.Combine(args[0], filename));
    var apphost = archive.GetEntry(program + ".exe") ?? throw new InvalidDataException($"Missing {program}.exe");
    Span<byte> dos = stackalloc byte[64];
    Span<byte> pe = stackalloc byte[6];
    using (var stream = apphost.Open())
    {
        stream.ReadExactly(dos);
        if (!dos[..2].SequenceEqual("MZ"u8)) throw new InvalidDataException("Missing DOS header");
        var offset = BinaryPrimitives.ReadInt32LittleEndian(dos[60..]);
        stream.ReadExactly(new byte[offset - dos.Length]);
        stream.ReadExactly(pe);
        if (!pe[..4].SequenceEqual("PE\0\0"u8) || BinaryPrimitives.ReadUInt16LittleEndian(pe[4..]) != 0x8664)
            throw new InvalidDataException("Not a win-x64 apphost");
    }
    using var config = JsonDocument.Parse(archive.GetEntry(program + ".runtimeconfig.json")!.Open());
    var options = config.RootElement.GetProperty("runtimeOptions");
    var frameworks = options.TryGetProperty("frameworks", out var multi) ? multi.EnumerateArray().ToArray() : [options.GetProperty("framework")];
    if (options.GetProperty("tfm").GetString() != "net10.0" || frameworks.Length != 2 ||
        !frameworks.Any(item => item.GetProperty("name").GetString() == "Microsoft.NETCore.App") ||
        !frameworks.Any(item => item.GetProperty("name").GetString() == "Microsoft.WindowsDesktop.App") ||
        frameworks.Any(item => !Version.TryParse(item.GetProperty("version").GetString(), out var version) || version is not { Major: 10, Minor: 0 }) ||
        archive.GetEntry("coreclr.dll") is not null)
        throw new InvalidDataException("Expected an external .NET 10 Windows Desktop Runtime");
    const string helper = "bin/pssuspend.exe";
    var helperEntry = archive.GetEntry(helper);
    if (program == "WHScheduler")
    {
        using var bundled = (helperEntry ?? throw new InvalidDataException($"Missing {helper}")).Open();
        using var bytes = new MemoryStream();
        bundled.CopyTo(bytes);
        if (!bytes.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(helper)))
            throw new InvalidDataException($"Bundled {helper} differs from the supplied binary.");
    }
    else if (helperEntry is not null)
        throw new InvalidDataException("The smoke package need not include PsSuspend.");
    foreach (var entry in archive.Entries)
    {
        if (entry.Name is "settings.json" or "settings.json.tmp" or "execution.log" or "execution.log.tmp")
            throw new InvalidDataException($"Unexpected runtime data: {entry.FullName}");
        using var content = entry.Open();
        content.CopyTo(Stream.Null);
    }
}
