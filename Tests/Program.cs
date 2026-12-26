using GoMazing;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

var server = Server.Load();
var root = Directory.CreateTempSubdirectory("GoMazingTest-").FullName;
try
{
    await TestSuite.Run(root, server);
    if (args is ["--release-check", var original])
    {
        await TestSuite.ReleaseCheck(root, server, original);
    }
    else if (args is ["--repair-check"])
    {
        var report = new FileReport(0, [Game.Starter], [], []);
        int restored = await Repair.Restore(root, server, report, false, Path.Combine(root, "backup"),
            new MonitorProgress(), new CancellationTokenSource(TimeSpan.FromMinutes(2)).Token);
        if (restored != 1 || !Game.Installed(root)) throw new Exception("Release repair failed");
        Console.WriteLine("Repaired the real launcher file from GitHub and verified SHA-256.");
    }
    else if (args is ["--patch-check", var patchZip, var gameFolder])
    {
        var patch = GamePatch.Current;
        if (Game.ReadVersion(gameFolder) != patch.BaseVersion) throw new Exception("A fresh base install is required.");
        string starter = Path.Combine(gameFolder, Game.Starter);
        byte[] expectedStarter = SHA256.HashData(File.ReadAllBytes(starter));
        int changed = patch.ApplyLocal(gameFolder, patchZip, default);
        if (changed == 0 || Game.ReadVersion(gameFolder) != patch.Version ||
            !SHA256.HashData(File.ReadAllBytes(starter)).SequenceEqual(expectedStarter) ||
            patch.ApplyLocal(gameFolder, patchZip, default) != 0)
            throw new Exception("Game update did not install cleanly or could not be repeated.");
        var baseReport = Integrity.Verify(gameFolder, server, new MonitorProgress(), default);
        var report = patch.Verify(gameFolder, baseReport, default);
        if (!report.Clean) throw new Exception("Updated game failed verification. " + report.Summary);
        Console.WriteLine($"Game {patch.BaseVersion} → {patch.Version}, {changed} updated files. All {report.Count} files verified.");
    }
    else if (args is ["--patch-feed-check", var feedGameFolder, var expectedLauncher])
    {
        var feed = await Updates.Fetch(server, default) ?? throw new Exception("Update feed is disabled.");
        var patch = GamePatch.Current;
        var launcherVersion = Updates.ParseVersion(System.Diagnostics.FileVersionInfo.GetVersionInfo(expectedLauncher).FileVersion);
        if (feed.Launcher != launcherVersion || feed.Game != Updates.ParseVersion(patch.Version) ||
            Game.ReadVersion(feedGameFolder) != patch.BaseVersion)
            throw new Exception("Unexpected version in the update feed or in the base install.");
        string launcherPath = Path.Combine(root, "launcher.exe");
        await Updates.Download(feed.LauncherUri, launcherPath, new MonitorProgress(), default);
        using (var downloaded = File.OpenRead(launcherPath))
        using (var local = File.OpenRead(expectedLauncher))
            if (!SHA256.HashData(downloaded).SequenceEqual(SHA256.HashData(local)))
                throw new Exception("Downloaded launcher differs from the release build.");
        await patch.ConfirmManifest(feed.GameManifestUri, default);
        int changed = await patch.DownloadAndApply(feedGameFolder, server, new MonitorProgress(), default);
        if (changed == 0 || Game.ReadVersion(feedGameFolder) != patch.Version ||
            !patch.Verify(feedGameFolder, new FileReport(0, [], [], []), default).Clean)
            throw new Exception("Fetched game update did not install cleanly.");
        Console.WriteLine($"Public update delivered launcher {feed.Launcher} and game {patch.Version} ({changed} files).");
    }
    else if (args.Length != 0)
    {
        var path = await new Installer(server, new MonitorProgress()).Install(root, args[0], default);
        Console.WriteLine($"Starter: {Game.Installed(path)}, files: {Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Count()}");
        Console.WriteLine(string.Join(' ', Game.Command(server, new("Nick_Name",path)).ArgumentList));
        using var z = ZipFile.OpenRead(args[0]);
        foreach (var e in z.Entries.Where(x => x.Name.Length != 0))
        {
            var actual = new FileInfo(Path.Combine(path, e.FullName[(e.FullName.IndexOf('/')+1)..]));
            if (!actual.Exists || actual.Length != e.Length) throw new Exception(e.FullName);
        }
        Console.WriteLine("All extracted paths and sizes match the original archive.");
        var report = Integrity.Verify(path, server, new MonitorProgress(), default);
        Console.WriteLine(report.Summary);
        if (!report.Clean) throw new Exception("Verification failed");
    }
}
finally { Directory.Delete(root, true); }

static class TestSuite
{
    public static async Task ReleaseCheck(string root, Server server, string original)
    {
        if (server.Parts.Length == 0) throw new InvalidDataException("В server.json не указаны части релиза.");
        using var local = File.OpenRead(original);
        Check(local.Length == server.ArchiveBytes);
        var partial = Path.Combine(root, "probe.part");
        long start = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            bool resumed = false;
            try
            {
                await Release.Fetch(server,partial,(stage,done,total) =>
                {
                    if (stage != "Загрузка") return;
                    if (done == start) resumed = true;
                    if (done >= start + 1048576) stop.Cancel();
                }, stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            var actual = File.ReadAllBytes(partial);
            Check(resumed && actual.Length >= start + 1048576);
            byte[] expected = new byte[actual.Length];
            local.Position = 0;
            local.ReadExactly(expected);
            Check(expected.SequenceEqual(actual));
            Console.WriteLine($"Release download from {start} to {actual.Length} matches ZIP");
            start = actual.Length;
        }
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        foreach (var offset in new[] { 0L, local.Length - 65536 })
        {
            long partStart = 0;
            ReleasePart part = server.Parts[0];
            foreach (var p in server.Parts)
            {
                if (offset < partStart + p.Bytes) { part = p; break; }
                partStart += p.Bytes;
            }
            long within = offset - partStart;
            int len = (int)Math.Min(65536, part.Bytes - within);
            using var request = new HttpRequestMessage(HttpMethod.Get, part.Url);
            request.Headers.Range = new RangeHeaderValue(within, within + len - 1);
            using var response = await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead);
            Check(response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From == within &&
                response.Content.Headers.ContentRange?.Length == part.Bytes);
            using var remote = await response.Content.ReadAsStreamAsync();
            var actual = new byte[len];
            await remote.ReadExactlyAsync(actual);
            byte[] expected = new byte[len];
            local.Position = offset;
            local.ReadExactly(expected);
            Check(expected.SequenceEqual(actual));
            Console.WriteLine($"Release range at {offset} matches ZIP");
        }
    }

    static (ReleasePart[] Parts, Dictionary<string, byte[]> Map) Split(byte[] archive, string assetUrl, int chunk)
    {
        var parts = new List<ReleasePart>();
        var map = new Dictionary<string, byte[]>();
        string asset = assetUrl.Split('/')[^1];
        for (int i = 0, n = 1; i < archive.Length; i += chunk, n++)
        {
            byte[] slice = archive[i..Math.Min(i + chunk, archive.Length)];
            string name = $"{asset}.part{n}";
            parts.Add(new($"{assetUrl}.part{n}", slice.Length, Convert.ToHexString(SHA256.HashData(slice))));
            map[name] = slice;
        }
        return ([.. parts], map);
    }

    static HttpResponseMessage Serve(HttpRequestMessage req, Dictionary<string, byte[]> map, bool ignoreRange = false)
    {
        byte[] data = map[req.RequestUri!.Segments[^1]];
        long from = 0;
        if (!ignoreRange && req.Headers.Range?.Ranges.Single().From is long start) from = start;
        if (from > 0)
        {
            var content = new ByteArrayContent(data[(int)from..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(from, data.Length - 1, data.Length);
            return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
    }

    static int checks;
    static void Check(bool success)
    {
        if (!success) throw new Exception($"Test {checks+1} failed");
        checks++;
    }

    static async Task Reject<T>(Func<Task> run) where T:Exception
    {
        try { await run(); }
        catch (T) { checks++; return; }
        throw new Exception($"Expected {typeof(T)}");
    }

    static async Task RepairCheck(string folder, Server server)
    {
        Directory.CreateDirectory(folder);
        byte[] expected = "Sergevsk Online repair test"u8.ToArray();
        using var encoded = new MemoryStream();
        using (var deflate = new DeflateStream(encoded, CompressionLevel.Fastest, true)) deflate.Write(expected);
        var bytes = new byte[] { 22, 33 }.Concat(encoded.ToArray()).Concat(expected).ToArray();
        var (parts, map) = Split(bytes, server.Parts[0].Url, 11);
        var config = server with { Parts = parts, ArchiveBytes = bytes.Length };
        const string missing = @"nested\missing.dat", changed = "changed.dat";
        string destination = Path.Combine(folder, changed);
        string backup = Path.Combine(folder, "backup");
        File.WriteAllText(destination, "edited");
        var report = new FileReport(2, [missing], [changed], []);
        using var catalog = new MemoryStream();
        using (var writer = new BinaryWriter(new GZipStream(catalog, CompressionLevel.Fastest, true)))
        {
            writer.Write(config.Sha256);
            writer.Write(2);
            foreach (string name in new[] { missing, changed })
            {
                writer.Write(name);
                writer.Write((long)expected.Length);
                writer.Write(SHA256.HashData(expected));
            }
        }
        using var ranges = new MemoryStream();
        using (var gzip = new GZipStream(ranges, CompressionLevel.Fastest, true))
            JsonSerializer.Serialize(gzip, new
            {
                Archive = config.Sha256,
                Files = new Dictionary<string, long[]>
                {
                    ["nested/missing.dat"] = [2, encoded.Length, 8],
                    [changed] = [2 + encoded.Length, expected.Length, 0]
                }
            });
        int requests = 0;
        using var cancel = new CancellationTokenSource();
        async Task<int> Restore(bool replace, bool corrupt = false, bool cancelRequest = false, bool ignoreRange = false)
        {
            using var client = new HttpClient(new Handler(req =>
            {
                requests++;
                if (cancelRequest) cancel.Cancel();
                var part = map[req.RequestUri!.Segments[^1]];
                var range = req.Headers.Range!.Ranges.Single();
                int start = (int)range.From!.Value, end = (int)range.To!.Value;
                var data = part[start..(end + 1)];
                if (corrupt) Array.Clear(data);
                var body = new ByteArrayContent(data);
                body.Headers.ContentRange = new ContentRangeHeaderValue(start, end, part.Length);
                return new HttpResponseMessage(ignoreRange ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = body };
            }));
            return await Repair.Restore(folder, config, report, replace, backup, new Progress<Transfer>(),
                cancelRequest ? cancel.Token : default, new MemoryStream(catalog.ToArray()), new MemoryStream(ranges.ToArray()), client);
        }
        await Reject<OperationCanceledException>(() => Restore(false, cancelRequest: true));
        await Reject<DownloadException>(() => Restore(false, ignoreRange: true));
        Check(!File.Exists(Path.Combine(folder, missing)) && !Directory.GetDirectories(folder).Any());
        requests = 0;
        Check(await Restore(false) == 1 && requests > 1);
        Check(File.ReadAllBytes(Path.Combine(folder, missing)).SequenceEqual(expected) &&
            File.ReadAllText(destination) == "edited" && !Directory.Exists(backup));
        report.Missing.Clear();
        await Reject<InvalidDataException>(() => Restore(true, corrupt: true));
        Check(File.ReadAllText(destination) == "edited" && !Directory.Exists(backup));
        Check(await Restore(true) == 1 && File.ReadAllBytes(destination).SequenceEqual(expected) &&
            File.ReadAllText(Path.Combine(backup, changed)) == "edited");
        Check(!Directory.EnumerateDirectories(folder, ".sergevsk-repair-*").Any());
    }

    public static async Task Run(string root, Server s)
    {
        await RepairCheck(Path.Combine(root, "repair"), s);
        string shaderRoot = Path.Combine(root, "shader-first-run");
        Directory.CreateDirectory(Path.Combine(shaderRoot, "gomazing"));
        Check(!GameShaders.ReadyForEnb(shaderRoot));
        File.WriteAllText(Path.Combine(shaderRoot, "gomazing", "amz_mp.cfg"), "fpzlimit=48");
        Check(GameShaders.ReadyForEnb(shaderRoot));
        Check(Game.ValidNick("Misha_Smirnov"));
        var rate = new Rate();
        Check(rate.Measure(new Transfer("Загрузка",5000000000,10000000000),0)==0);
        Check(rate.Measure(new Transfer("Загрузка",5010000000,10000000000),2)==5000000);
        Check(rate.Measure(new Transfer("Загрузка",5010000000,10000000000),9)==0);
        Check(rate.Measure(new Transfer("Распаковка",0,20000000000),10)==0);
        Check(Rate.Clock(3661)=="01:01:01");
        Check(!Game.ValidNick("Misha & echo") && !Game.ValidNick("Ник") && !Game.ValidNick("") && !Game.ValidNick(new string('a',25)));
        foreach (var u in new[] { s.Discord,s.Telegram,s.Developer }) Check(Server.Social(u).Scheme=="https");
        Check(Live.Parse("unavailable","demo").Count == 0);
        var feed = Live.Parse("data-post=\"demo/12\" class=\"tgme_widget_message_text js-message_text\" >Here &amp; <b>now</b></div>", "demo");
        Check(feed.Count == 1 && feed[0].Text == "Here & now" && feed[0].Link.AbsoluteUri == "https://t.me/demo/12");
        var update = Updates.Parse("0.2.0\n8.0\nhttps://github.com/gomazz-rp/gomazz-rp.github.io/releases/download/launcher-0.2.0/Gomazing-8.0.exe\nhttps://raw.githubusercontent.com/gomazz-rp/gomazz-rp.github.io/main/game.json");
        Check(update.Launcher == new Version(0,2,0) && update.Game == new Version(8,0,0) && Updates.IsNewer(update.Launcher, new Version(0,1,0)));
        Check(Updates.ParseVersion("v8.1") == new Version(8,1,0) && Updates.Normalize(new Version(0,2)) == new Version(0,2,0));
        await Reject<InvalidDataException>(() => Task.FromResult(Updates.Parse("0.2.0\n8.0\nhttp://bad/launcher.exe\nhttps://raw.githubusercontent.com/a/b")));
        await Reject<InvalidDataException>(() => Task.FromResult(Updates.ParseVersion("abc")));
        string work = Directory.CreateDirectory(Path.Combine(root,"test files")).FullName;
        string zip = Path.Combine(work,"mock.zip"), part = Path.Combine(work,"download.part");
        string asset = "https://github.com/gomazz-rp/gomazing/releases/download/game-8.0/gomazing-8.0.zip";
        Check(Release.Validate(asset + ".part1").AbsoluteUri == asset + ".part1");
        await Reject<InvalidDataException>(() => Task.FromResult(Release.Validate("https://test.example/?id=123")));
        await Reject<InvalidDataException>(() => Task.FromResult(Release.Validate("https://github.com/gomazz-rp/gomazing/archive/refs/tags/game-8.0.zip")));
        byte[] data = [1,2,3,4,5,6];
        using (var z = ZipFile.Open(zip,ZipArchiveMode.Create))
        {
            using (var stream = z.CreateEntry("nested/"+Game.Starter).Open()) stream.Write(data);
            using (var stream = z.CreateEntry("nested/assets/файл.dat").Open()) stream.Write(data);
        }
        var archive = File.ReadAllBytes(zip);
        var (parts, map) = Split(archive, asset, (archive.Length + 2) / 3);
        var mock = s with { Parts = parts, ArchiveBytes = archive.Length, UnpackedBytes = 12, Sha256 = Convert.ToHexString(SHA256.HashData(archive)) };
        int calls = 0;
        using (var fake = new HttpClient(new Handler(req => { calls++; return Serve(req, map); })))
        {
            await Release.Fetch(mock, part, (_,_,_) => {}, default, fake);
            Check(parts.Length == 3 && calls == 3 && File.ReadAllBytes(part).SequenceEqual(archive));
        }
        int resumedCalls = 0;
        File.WriteAllBytes(part, archive[..((int)parts[0].Bytes + 1)]);
        using (var fake = new HttpClient(new Handler(req =>
        {
            resumedCalls++;
            if (req.RequestUri!.AbsolutePath.EndsWith(".part1")) throw new Exception("Part 1 must be skipped");
            if (req.RequestUri!.AbsolutePath.EndsWith(".part2")) Check(req.Headers.Range?.Ranges.Single().From == 1);
            return Serve(req, map);
        })))
        {
            await Release.Fetch(mock, part, (_,_,_) => {}, default, fake);
            Check(resumedCalls == 2 && File.ReadAllBytes(part).SequenceEqual(archive));
        }
        File.WriteAllBytes(part, archive[..1]);
        using (var fake = new HttpClient(new Handler(req => Serve(req, map, ignoreRange: true))))
        {
            await Release.Fetch(mock, part, (_,_,_) => {}, default, fake);
            Check(File.ReadAllBytes(part).SequenceEqual(archive));
        }
        File.Delete(part);
        int tries = 0;
        using (var fake = new HttpClient(new Handler(req => ++tries == 1
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1)) } }
            : Serve(req, map))))
        {
            int delayed = 0;
            await Release.Fetch(mock, part, (_,_,_) => {}, default, fake, (_, _) => { delayed++; return Task.CompletedTask; });
            Check(tries == 4 && delayed == 1 && File.ReadAllBytes(part).SequenceEqual(archive));
        }
        File.Delete(part);
        var badMap = map.ToDictionary(p => p.Key, p => (byte[])p.Value.Clone());
        badMap["gomazing-8.0.zip.part1"][0] ^= 0xFF;
        using (var fake = new HttpClient(new Handler(req => Serve(req, badMap))))
        {
            await Reject<InvalidDataException>(() => Release.Fetch(mock, part, (_,_,_) => {}, default, fake, (_, _) => Task.CompletedTask));
            Check(new FileInfo(part).Length == 0);
        }
        var wrong = mock with { Parts = [new(mock.Parts[0].Url, 999999, mock.Parts[0].Sha256)] };
        using (var fake = new HttpClient(new Handler(req => Serve(req, map))))
        {
            await Reject<InvalidDataException>(() => Release.Fetch(wrong, Path.Combine(work, "wrong.part"), (_,_,_) => {}, default, fake));
            await Reject<DownloadException>(() => Release.Fetch(mock, Path.Combine(work, "missing.part"), (_,_,_) => {}, default,
                new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)))));
        }
        string feedText = "0.2.0\n8.0\nhttps://github.com/gomazz-rp/gomazz-rp.github.io/releases/download/launcher-0.2.0/Gomazing-8.0.exe\nhttps://raw.githubusercontent.com/gomazz-rp/gomazz-rp.github.io/main/game.json";
        using (var fake = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(feedText) })))
        {
            var fetched = await Updates.Fetch(mock, default, fake);
            Check(fetched is not null && fetched.Game == new Version(8,0,0));
        }
        string manifestJson = "{\"Version\":\"8.1\",\"ArchiveBytes\":" + archive.Length + ",\"UnpackedBytes\":12,\"Sha256\":\"" + mock.Sha256 +
            "\",\"Parts\":[" + string.Join(",", parts.Select(p => "{\"Url\":\"" + p.Url + "\",\"Bytes\":" + p.Bytes + ",\"Sha256\":\"" + p.Sha256 + "\"}")) + "]}";
        using (var fake = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifestJson) })))
        {
            var manifest = await Updates.FetchManifest(mock, new Uri("https://raw.githubusercontent.com/gomazz-rp/gomazz-rp.github.io/main/game.json"), default, fake);
            Check(manifest.GameVersion == "8.1" && manifest.Parts.Length == parts.Length && manifest.Sha256 == mock.Sha256);
        }
        string profileDir = Directory.CreateDirectory(Path.Combine(work, "profile")).FullName;
        string profilePath = Path.Combine(profileDir, "profile.json");
        File.WriteAllText(profilePath, "{\"Nick\":\"Old\",\"Folder\":\"C:\\\\game\",\"Motion\":false}");
        Check(Profile.Read(profilePath).Snow && !Profile.Read(profilePath).Motion);
        File.WriteAllText(profilePath, "{\"Nick\":\"New\",\"Folder\":\"C:\\\\game\",\"Motion\":true,\"Snow\":false}");
        Check(!Profile.Read(profilePath).Snow);
        var progress = new Progress<Transfer>();
        using var catalog = new MemoryStream();
        using (var writer = new BinaryWriter(new GZipStream(catalog,CompressionLevel.Fastest,true)))
        {
            writer.Write(mock.Sha256);
            writer.Write(3);
            foreach (var name in new[] {"good.dat","edited.dat","missing.dat"})
            {
                writer.Write(name);
                writer.Write((long)data.Length);
                writer.Write(SHA256.HashData(data));
            }
        }
        catalog.Position=0;
        File.WriteAllBytes(Path.Combine(work,"good.dat"),data);
        File.WriteAllBytes(Path.Combine(work,"edited.dat"),[1,2,3,4,5,7]);
        var report = Integrity.VerifyCatalog(catalog,work,mock with { UnpackedBytes = 18 },progress,default);
        Check(report.Changed.Single()=="edited.dat" && report.Missing.Single()=="missing.dat" && report.Unreadable.Count==0);
        Check(File.ReadAllBytes(Path.Combine(work,"edited.dat")).Last()==7 && !File.Exists(Path.Combine(work,"missing.dat")));
        Check(File.ReadAllText(report.Save(work)).Contains("edited.dat"));
        await Reject<OperationCanceledException>(() => new Installer(mock,progress).Install(work,zip,new CancellationToken(true)));
        await Reject<InvalidDataException>(() => new Installer(mock with { Sha256 = new string('0',64) },progress).Install(work,zip,default));
        Check(File.Exists(zip));
        string path = await new Installer(mock,progress).Install(work,zip,default);
        Check(File.Exists(Path.Combine(path,"assets","файл.dat")) && Game.Locate(work) == path && Game.ReadVersion(path) == mock.GameVersion);
        var updated = mock with { GameVersion = "8.1" };
        string updatedPath = await new Installer(updated,progress).Update(path,zip,default);
        Check(updatedPath == path && Game.ReadVersion(path) == "8.1" && File.Exists(Path.Combine(path,"assets","файл.dat")));
        Check(!Directory.EnumerateDirectories(work, "Sergevsk Online.old-*").Any());
        await Reject<IOException>(() => new Installer(mock,progress).Install(work,zip,default));
        var command = Game.Command(s, new Profile("Nick_Name",path));
        Check(command.WorkingDirectory == path && command.FileName == Path.Combine(path,"gmzstarter_r.exe") &&
            string.Join(' ',command.ArgumentList) == "-amazing -c -h 195.18.27.226 -p 3392 -n Nick_Name");
        var other = Directory.CreateDirectory(Path.Combine(work,"bad")).FullName;
        using (var z = ZipFile.Open(zip,ZipArchiveMode.Update)) z.CreateEntry("nested/../outside.txt");
        archive = File.ReadAllBytes(zip);
        mock = mock with { ArchiveBytes=archive.Length, Sha256=Convert.ToHexString(SHA256.HashData(archive)) };
        await Reject<InvalidDataException>(() => new Installer(mock,progress).Install(other,zip,default));
        Check(!Directory.EnumerateFileSystemEntries(other).Any());
        Console.WriteLine($"{checks} checks passed");
    }
}

class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        => Task.FromResult(respond(req));
}

class MonitorProgress : IProgress<Transfer>
{
    int step = -1;
    public void Report(Transfer t)
    {
        if ((int)t.Percent / 10 == step) return;
        step = (int)t.Percent / 10;
        Console.WriteLine($"{t.Stage} {t.Percent:0}%");
    }
}
