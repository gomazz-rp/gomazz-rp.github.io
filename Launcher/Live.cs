using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Buffers.Binary;
using System.Globalization;

namespace GoMazing;

public record Post(string Text, string Date, Uri Link);
public static class Live
{
    static readonly HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(7), MaxResponseContentBufferSize = 2_000_000 };

    public static async Task<List<Post>> News(string channel)
    {
        string name = Server.Social(channel).AbsolutePath.Trim('/');
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9_]+$")) return [];
        var html = await Web.GetStringAsync("https://t.me/s/" + name);
        return Parse(html, name);
    }

    public static List<Post> Parse(string html, string name)
    {
        List<Post> posts = [];
        var limit = TimeSpan.FromMilliseconds(250);
        foreach (var part in html.Split("data-post=\"" + name + "/").Skip(1).Reverse())
        {
            string id = Regex.Match(part, @"^\d+").Value;
            if (id.Length == 0) continue;
            var body = Regex.Match(part, @"class=""tgme_widget_message_text js-message_text[^""]*""[^>]*>(.*?)</div>",RegexOptions.Singleline, limit);
            if (!body.Success) continue;
            string msg = WebUtility.HtmlDecode(Regex.Replace(body.Groups[1].Value, "<[^>]*>", " ", RegexOptions.None,limit));
            msg = Regex.Replace(msg, @"\s+", " ").Trim();
            if (msg.Length == 0) continue;
            var when = Regex.Match(part, @"<time datetime=""([^""]+)""").Groups[1].Value;
            string time = DateTimeOffset.TryParse(when, out var stamp) ?
                stamp.ToLocalTime().ToString("d MMMM · HH:mm", CultureInfo.GetCultureInfo("ru-RU")) : "Telegram";
            posts.Add(new(msg,time,new($"https://t.me/{name}/{id}")));
            if (posts.Count == 4) break;
        }
        return posts;
    }

    // Public SA-MP server information request, opcode i.
    public static async Task<(ushort Players,ushort Limit)> Count(Server s)
    {
        using var timeout = new CancellationTokenSource(3500);
        var ip = (await Dns.GetHostAddressesAsync(s.Host, AddressFamily.InterNetwork,timeout.Token)).First();
        byte[] request = [.. "SAMP"u8, .. ip.GetAddressBytes(), (byte)s.Port, (byte)(s.Port >> 8), (byte)'i'];
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Connect(ip,s.Port);
        await udp.SendAsync(request,timeout.Token);
        var data = (await udp.ReceiveAsync(timeout.Token)).Buffer;
        if (data.Length < 16 || !data.AsSpan(0,11).SequenceEqual(request)) throw new InvalidDataException();
        return (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)),BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14)));
    }
}
