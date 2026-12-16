using System.IO;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace WinUI3Starter.Wallpapers;

/// <summary>为壁纸渲染器提供受限的本机虚拟资源地址。</summary>
internal sealed class WallpaperResources(CoreWebView2Environment environment, WallpaperItem item, string? assetsRoot)
{
    internal const string EngineHost = "wallpaper-engine.hoyotool.invalid";
    internal const string EnginePage = "https://" + EngineHost + "/index.html";
    internal static string EngineDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "Wallpapers");
    private const string ProjectPrefix = "/project/";
    private const string Headers = "Access-Control-Allow-Origin: *\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n";
    internal string ProjectUrl => "https://" + EngineHost + ProjectPrefix.TrimEnd('/');

    internal bool IsWebEntry(string address) =>
        item.Kind == WallpaperKind.Web && Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        IsLocal(uri) && uri.AbsolutePath.StartsWith(ProjectPrefix, StringComparison.Ordinal) &&
        Uri.UnescapeDataString(uri.AbsolutePath[ProjectPrefix.Length..]).Replace('/', '\\')
            .Equals(item.Entry.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

    internal void OnRequest(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri))
        {
            args.Response = Reply(403, "Forbidden");
            return;
        }
        if (uri.Scheme is "data" or "blob" or "about")
            return;
        if (args.Request.Method is not ("GET" or "HEAD"))
        {
            args.Response = Reply(405, "Method Not Allowed");
            return;
        }

        try
        {
            if (!IsLocal(uri))
            {
                args.Response = Reply(403, "Forbidden");
                return;
            }
            if (uri.AbsolutePath.StartsWith(ProjectPrefix, StringComparison.Ordinal))
            {
                string path = Uri.UnescapeDataString(uri.AbsolutePath[ProjectPrefix.Length..]);
                if (path == "project.json")
                {
                    args.Response = Manifest();
                    return;
                }
                if (item.Kind == WallpaperKind.Web && path == "__hoyotool_web_shim.js")
                {
                    args.Response = ServeFile(Path.Combine(EngineDirectory, "engine", "web-shim.js"), args.Request);
                    return;
                }
                string? file = WallpaperLibrary.Resolve(item.Root, path);
                args.Response = file is not null && item.Kind == WallpaperKind.Web &&
                    WallpaperLibrary.Identify(file) == WallpaperKind.Web
                    ? WebDocument(file) : ServeFile(file, args.Request);
                return;
            }
            if (uri.AbsolutePath is "/index.html" or "/wallpaper.js" or "/engine/webwallgl.mjs" or "/engine/mediabunny.min.mjs")
            {
                args.Response = ServeFile(Path.Combine(EngineDirectory, uri.AbsolutePath[1..]), args.Request);
                return;
            }
            if (assetsRoot is not null && uri.AbsolutePath == "/api/local-assets")
            {
                args.Response = FromText("""{"ok":true,"roots":[{"id":"steam"}]}""", "application/json");
                return;
            }
            const string fonts = "/api/local-assets/steam/fonts/";
            if (assetsRoot is not null && uri.AbsolutePath.StartsWith(fonts, StringComparison.Ordinal))
            {
                string? font = WallpaperLibrary.Resolve(assetsRoot, "fonts/" + Uri.UnescapeDataString(uri.AbsolutePath[fonts.Length..]));
                args.Response = ServeFile(font, args.Request);
                return;
            }
            args.Response = Reply(403, "Forbidden");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            args.Response = Reply(404, "Not Found");
        }
    }

    private CoreWebView2WebResourceResponse Manifest()
    {
        string file = Path.Combine(item.Root, "project.json");
        using var input = File.OpenRead(file);
        if (input.Length > 2 * 1024 * 1024)
            return Reply(413, "Project Too Large");
        var manifest = JsonNode.Parse(input) as JsonObject ?? new();
        manifest["type"] = item.Kind == WallpaperKind.Web ? "web" : "scene";
        manifest["file"] = item.Entry.Replace('\\', '/');
        return FromText(manifest.ToJsonString(), "application/json");
    }

    private CoreWebView2WebResourceResponse WebDocument(string file)
    {
        using var input = File.OpenRead(file);
        if (input.Length > 6 * 1024 * 1024)
            return Reply(413, "Document Too Large");
        using var reader = new StreamReader(input);
        string html = reader.ReadToEnd();
        var head = Regex.Match(html, @"<head(?:\s[^>]*)?>", RegexOptions.IgnoreCase);
        if (!head.Success)
            head = Regex.Match(html, @"^\s*<!doctype[^>]*>", RegexOptions.IgnoreCase);
        int offset = head.Success ? head.Index + head.Length : 0;
        string tag = $"<script src=\"{ProjectPrefix}__hoyotool_web_shim.js\"></script>";
        string source = ProjectUrl + "/";
        string policy = "Content-Security-Policy: sandbox allow-scripts; default-src 'none'; " +
            $"script-src {source} 'unsafe-inline' 'unsafe-eval'; style-src {source} 'unsafe-inline'; " +
            $"img-src {source} data: blob:; media-src {source} data: blob:; font-src {source} data: blob:; " +
            $"connect-src {source}; worker-src blob:; base-uri 'none'; form-action 'none'\r\n";
        return FromText(html.Insert(offset, tag), "text/html", policy);
    }

    private CoreWebView2WebResourceResponse ServeFile(string? file, CoreWebView2WebResourceRequest request)
    {
        if (file is null || !File.Exists(file))
            return Reply(404, "Not Found");
        string mime = MimeType(file);
        var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.RandomAccess);
        try
        {
            long length = stream.Length;
            long start = 0, end = length - 1;
            bool partial = request.Headers.Contains("Range");
            if (partial)
            {
                if (!RangeHeaderValue.TryParse(request.Headers.GetHeader("Range"), out var range) ||
                    range.Unit != "bytes" || range.Ranges.Count != 1 || length == 0)
                    return Reply(416, "Range Not Satisfiable", $"Content-Range: bytes */{length}\r\n");
                var bounds = range.Ranges.Single();
                start = bounds.From ?? Math.Max(0, length - bounds.To!.Value);
                end = bounds.From.HasValue ? Math.Min(end, bounds.To ?? end) : end;
                if (start > end)
                    return Reply(416, "Range Not Satisfiable", $"Content-Range: bytes */{length}\r\n");
            }
            long count = end - start + 1;
            string headers = Headers + $"Content-Type: {mime}\r\nAccept-Ranges: bytes\r\nContent-Length: {count}\r\n";
            if (partial)
                headers += $"Content-Range: bytes {start}-{end}/{length}\r\n";
            if (request.Method == "HEAD")
                return environment.CreateWebResourceResponse(null, partial ? 206 : 200, partial ? "Partial Content" : "OK", headers);

            Stream body = partial ? new FileWindowStream(stream, start, count) : stream;
            var response = environment.CreateWebResourceResponse(body.AsRandomAccessStream(),
                partial ? 206 : 200, partial ? "Partial Content" : "OK", headers);
            stream = null!; // 响应对象从此处接管文件流的生命周期。
            return response;
        }
        finally { stream?.Dispose(); }
    }

    private CoreWebView2WebResourceResponse FromText(string text, string type, string extra = "") =>
        environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(text), writable: false).AsRandomAccessStream(),
            200, "OK", Headers + $"Content-Type: {type}; charset=utf-8\r\n" + extra);

    private CoreWebView2WebResourceResponse Reply(int code, string reason, string extra = "") =>
        environment.CreateWebResourceResponse(null, code, reason, Headers + extra);

    private static bool IsLocal(Uri uri) =>
        uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Host == EngineHost;

    private static string MimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css",
        ".json" => "application/json",
        ".wasm" => "application/wasm",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".svg" => "image/svg+xml",
        ".webp" => "image/webp",
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".mp3" => "audio/mpeg",
        ".ogg" => "audio/ogg",
        ".wav" => "audio/wav",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        _ => "application/octet-stream",
    };

    internal sealed class FileWindowStream(FileStream source, long offset, long length) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }
        public override int Read(byte[] buffer, int index, int count)
        {
            return Read(buffer.AsSpan(index, count));
        }
        public override int Read(Span<byte> buffer)
        {
            source.Position = offset + _position;
            int read = source.Read(buffer[..(int)Math.Min(buffer.Length, length - _position)]);
            _position += read;
            return read;
        }
        public override long Seek(long position, SeekOrigin origin)
        {
            long next = origin switch { SeekOrigin.Begin => position, SeekOrigin.Current => _position + position,
                SeekOrigin.End => length + position, _ => throw new ArgumentOutOfRangeException(nameof(origin)) };
            if (next < 0 || next > length) throw new IOException("Position is outside the media range.");
            return _position = next;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) source.Dispose();
            base.Dispose(disposing);
        }
    }
}
