using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

var config = JsonDocument.Parse(File.ReadAllText("Launcher/server.json")).RootElement;
using var input = File.OpenRead(args[0]);
if (Convert.ToHexString(SHA256.HashData(input)) != config.GetProperty("Sha256").GetString())
    throw new InvalidDataException("Archive digest mismatch");
input.Position = 0;
using var zip = new ZipArchive(input,ZipArchiveMode.Read);
var exe = zip.Entries.Single(e=>e.Name=="gmzstarter_r.exe");
string prefix = exe.FullName[..^exe.Name.Length];
var files = zip.Entries.Where(e=>e.Name.Length>0 && e.FullName.StartsWith(prefix,StringComparison.Ordinal)).ToList();
const string target = "Launcher/Assets/files.gz";
using (var writer = new BinaryWriter(new GZipStream(File.Create(target + ".tmp"), CompressionLevel.Fastest)))
{
    writer.Write(config.GetProperty("Sha256").GetString());
    writer.Write(files.Count);
    int i=0;
    foreach(var entry in files)
    {
        writer.Write(entry.FullName[prefix.Length..]);
        writer.Write(entry.Length);
        using var stream = entry.Open();
        writer.Write(SHA256.HashData(stream));
        if (++i%5000==0) Console.WriteLine(i);
    }
}
File.Move(target+".tmp",target,true);
Console.WriteLine($"Hashed {files.Count} files.");
