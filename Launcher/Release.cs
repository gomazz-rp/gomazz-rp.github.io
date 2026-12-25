using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace GoMazing;

public sealed class DownloadException(string message, Exception? inner = null) : IOException(message, inner);

public static class Release
{
    const int MaxAttempts = 5;
    static readonly HttpClient Client = new(new HttpClientHandler { MaxAutomaticRedirections = 10 })
    { Timeout = TimeSpan.FromMinutes(2) };

    public static Uri Validate(string? link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme != "https" ||
            !u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || u.Port != 443)
            throw new InvalidDataException("Укажите ссылку на файл релиза GitHub.");
        if (!Regex.IsMatch(u.AbsolutePath, @"\A/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/releases/download/[^/]+/[^/]+\z"))
            throw new InvalidDataException("Ссылка должна вести на файл релиза GitHub.");
        return u;
    }

    static bool Transient(HttpStatusCode status) => status is HttpStatusCode.Forbidden or HttpStatusCode.RequestTimeout
        or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
        or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    static TimeSpan Backoff(int failures) => TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(failures - 1, 5)));

    static string LimitMessage(HttpStatusCode status) => status == HttpStatusCode.Forbidden
        ? "GitHub ограничил скачивание. Повторите позже или выберите ZIP вручную."
        : "Сервер GitHub временно недоступен. Повторите позже или выберите ZIP вручную.";

    static TimeSpan Wait(HttpResponseMessage response, int failures)
    {
        if (response.Headers.RetryAfter?.Delta is TimeSpan delta && delta > TimeSpan.Zero)
            return delta < TimeSpan.FromSeconds(30) ? delta : TimeSpan.FromSeconds(30);
        return Backoff(failures);
    }

    internal static async Task FetchRange(ReleasePart part, long offset, long count, Stream target,
        Action<long> progress, CancellationToken token, HttpClient? client)
    {
        long end = offset + count - 1;
        var uri = Validate(part.Url);
        long start = target.Position;
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Range = new RangeHeaderValue(offset, end);
                using var response = await (client ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (Transient(response.StatusCode))
                {
                    if (attempt == MaxAttempts) throw new DownloadException(LimitMessage(response.StatusCode));
                    await Task.Delay(Wait(response, attempt), token);
                    continue;
                }
                var range = response.Content.Headers.ContentRange;
                if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
                    range.From != offset || range.To != end || range.Length != part.Bytes)
                    throw new DownloadException("GitHub вернул неверный диапазон архива.");

                using var source = await response.Content.ReadAsStreamAsync(token);
                byte[] buffer = new byte[128 * 1024];
                long done = 0;
                while (done < count)
                {
                    using var read = CancellationTokenSource.CreateLinkedTokenSource(token);
                    read.CancelAfter(TimeSpan.FromMinutes(2));
                    int n = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count - done)), read.Token);
                    if (n == 0) throw new EndOfStreamException("Загрузка диапазона прервалась.");
                    await target.WriteAsync(buffer.AsMemory(0, n), token);
                    done += n;
                    progress(done);
                }
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or HttpIOException or EndOfStreamException or OperationCanceledException)
            {
                if (attempt == MaxAttempts) throw new DownloadException("Не удалось скачать диапазон архива.", ex);
                target.SetLength(start);
                target.Position = start;
                await Task.Delay(Backoff(attempt), token);
            }
        }
    }

    static void Truncate(string path, long length)
    {
        if (!File.Exists(path)) return;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        file.SetLength(length);
    }

    static FileStream OpenAt(string path, long position)
    {
        var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 131072, true);
        try
        {
            file.SetLength(position);
            file.Seek(position, SeekOrigin.Begin);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    static void HashPrefix(string path, long start, long count, IncrementalHash hash, CancellationToken token)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, false);
        file.Seek(start, SeekOrigin.Begin);
        byte[] buffer = new byte[131072];
        while (count > 0)
        {
            token.ThrowIfCancellationRequested();
            int n = file.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (n == 0) throw new IOException("Не удалось прочитать скачанные данные.");
            hash.AppendData(buffer, 0, n);
            count -= n;
        }
    }

    public static async Task Fetch(Server server, string path, Action<string, long, long> report,
        CancellationToken token, HttpClient? client = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (server.Parts is not { Length: > 0 })
            throw new InvalidDataException("В server.json не указаны файлы релиза GitHub.");
        delay ??= (time, ct) => Task.Delay(time, ct);
        var http = client ?? Client;
        long offset = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (offset > server.ArchiveBytes) { File.Delete(path); offset = 0; }
        if (offset == server.ArchiveBytes) return;
        report("Подключение", offset, server.ArchiveBytes);
        long partStart = 0;
        foreach (var part in server.Parts)
        {
            long partEnd = checked(partStart + part.Bytes);
            if (offset >= partEnd) { partStart = partEnd; continue; }
            var uri = Validate(part.Url);
            byte[] expected = Convert.FromHexString(part.Sha256);
            int failures = 0;
            while (offset < partEnd)
            {
                token.ThrowIfCancellationRequested();
                long local = Math.Max(0, offset - partStart);
                bool resumed = local > 0;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    if (local > 0) request.Headers.Range = new RangeHeaderValue(local, null);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                    if (Transient(response.StatusCode))
                    {
                        if (++failures >= MaxAttempts) throw new DownloadException(LimitMessage(response.StatusCode));
                        await delay(Wait(response, failures), token);
                        continue;
                    }
                    if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        if (++failures >= MaxAttempts) throw new DownloadException("Не удалось получить часть архива с сервера GitHub.");
                        Truncate(path, partStart);
                        offset = partStart;
                        await delay(Backoff(failures), token);
                        continue;
                    }
                    if (!response.IsSuccessStatusCode)
                        throw new DownloadException(response.StatusCode == HttpStatusCode.NotFound
                            ? "Файл релиза не найден на GitHub. Проверьте ссылку в server.json."
                            : $"Не удалось скачать часть архива с GitHub: ошибка {(int)response.StatusCode}.");
                    var headers = response.Content.Headers;
                    if (response.StatusCode == HttpStatusCode.PartialContent)
                    {
                        if (headers.ContentRange?.From != local || headers.ContentRange.Length != part.Bytes)
                            throw new DownloadException("Не удалось продолжить скачивание с нужной позиции.");
                        if (headers.ContentLength is long length && length != part.Bytes - local)
                            throw new InvalidDataException("Размер части архива на GitHub не совпадает с версией игры.");
                    }
                    else
                    {
                        if (local != 0)
                        {
                            Truncate(path, partStart);
                            offset = partStart;
                            local = 0;
                            resumed = false;
                        }
                        if (headers.ContentLength is long length && length != part.Bytes)
                            throw new InvalidDataException("Размер части архива на GitHub не совпадает с версией игры.");
                    }
                    report("Загрузка", offset, server.ArchiveBytes);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    if (local > 0) HashPrefix(path, partStart, local, hash, token);
                    await using (var input = await response.Content.ReadAsStreamAsync(token))
                    await using (var output = OpenAt(path, partStart + local))
                    {
                        byte[] data = new byte[262144];
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        while (true)
                        {
                            timeout.CancelAfter(TimeSpan.FromSeconds(60));
                            int n;
                            try { n = await input.ReadAsync(data, timeout.Token); }
                            catch (OperationCanceledException) when (!token.IsCancellationRequested)
                            { throw new IOException("Соединение с GitHub прервалось. Выберите ту же папку, чтобы продолжить."); }
                            if (n == 0) break;
                            if (output.Position + n > partEnd) throw new InvalidDataException("Получен слишком большой файл.");
                            await output.WriteAsync(data.AsMemory(0, n), token);
                            hash.AppendData(data, 0, n);
                            report("Загрузка", output.Position, server.ArchiveBytes);
                        }
                        if (output.Position != partEnd)
                            throw new IOException("Загрузка прервалась. Выберите ту же папку, чтобы продолжить.");
                    }
                    if (!hash.GetHashAndReset().SequenceEqual(expected))
                    {
                        Truncate(path, partStart);
                        offset = partStart;
                        if (!resumed || ++failures >= MaxAttempts)
                            throw new InvalidDataException("Контрольная сумма части архива не совпала. Скачайте архив заново.");
                        await delay(Backoff(failures), token);
                        continue;
                    }
                    offset = partEnd;
                    failures = 0;
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    (ex is HttpRequestException or TaskCanceledException || ex is IOException && ex is not DownloadException))
                {
                    if (++failures >= MaxAttempts)
                        throw new DownloadException("Соединение с GitHub прервалось. Выберите ту же папку, чтобы продолжить.", ex);
                    await delay(Backoff(failures), token);
                    offset = Math.Clamp(File.Exists(path) ? new FileInfo(path).Length : partStart, partStart, partEnd);
                }
            }
            partStart = partEnd;
        }
        if (offset != server.ArchiveBytes)
            throw new IOException("Загрузка прервалась. Выберите ту же папку, чтобы продолжить.");
    }
}
