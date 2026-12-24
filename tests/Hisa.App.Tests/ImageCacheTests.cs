using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Hisa.Rendering;
using SkiaSharp;

namespace Hisa.App.Tests;

public sealed class ImageCacheTests
{
    [AvaloniaFact]
    public async Task AsksTheServerOnceAnHour_AndReplacesAnImageOnlyWithANewerOne()
    {
        // An absolute folder keeps the test out of the app's own image cache.
        var folder = Path.Combine(Path.GetTempPath(), $"hisa-images-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        using var server = new ImageServer { Image = Png(32), LastModified = DateTimeOffset.UtcNow.AddDays(-2) };
        var cache = new RecentCache<int, Bitmap>(10);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "7.png"), Png(16));
            var first = await Load();
            Assert.Equal(16, first!.PixelSize.Width);
            Assert.Equal(["HEAD"], server.Requests);

            // Every further report about the same pilot uses the image in memory.
            for (var i = 0; i < 5; i++) Assert.Same(first, await Load());
            Assert.Same(first, await Load(check: false));
            Assert.Equal(["HEAD"], server.Requests);

            // An hour later, nothing newer: the image on screen stays the one in memory.
            HourPasses();
            Assert.Same(first, await Load());
            Assert.Equal(["HEAD", "HEAD"], server.Requests);

            server.LastModified = DateTimeOffset.UtcNow.AddDays(1);
            Assert.Same(first, await Load());
            HourPasses();
            var newer = await Load();
            Assert.Equal(32, newer!.PixelSize.Width);
            Assert.Equal(["HEAD", "HEAD", "HEAD", "GET"], server.Requests);
            Assert.Same(newer, await Load());
            Assert.Equal(1, cache.Count);
        }
        finally { Directory.Delete(folder, recursive: true); }

        Task<Bitmap?> Load(bool check = true) =>
            MainWindowViewModel.GetOrLoadCachedBitmapAsync(cache, 7, folder, "7.png", server.Url, check);

        void HourPasses() => MainWindowViewModel.BitmapCheckedAt[$"{folder}:7"] -= 3_600_000;
    }

    private static byte[] Png(int size)
    {
        using var bitmap = new SKBitmap(size, size);
        bitmap.Erase(SKColors.Orange);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class ImageServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ConcurrentQueue<string> _requests = new();

        public ImageServer()
        {
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        public required byte[] Image { get; init; }
        public DateTimeOffset LastModified { get; set; }
        public string[] Requests => _requests.ToArray();
        public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/image";

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    var method = (await reader.ReadLineAsync() ?? "").Split(' ')[0];
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
                    _requests.Enqueue(method);
                    var header = $"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: {Image.Length}\r\n" +
                        $"Last-Modified: {LastModified.ToString("R", CultureInfo.InvariantCulture)}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
                    if (method == "GET") await stream.WriteAsync(Image);
                }
            }
            catch (Exception exception) when (exception is ObjectDisposedException or SocketException or IOException) { }
        }

        public void Dispose() => _listener.Dispose();
    }
}
