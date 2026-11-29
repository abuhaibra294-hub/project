using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace DareCare.Api.Services;

public enum AttachmentScanResult { Clean, Infected, Unavailable }

public sealed class CareAttachmentScanner(IConfiguration configuration, ILogger<CareAttachmentScanner> logger)
{
    public async Task<AttachmentScanResult> ScanAsync(byte[] content, CancellationToken ct)
    {
        var host = configuration["Storage:CareAttachmentScannerHost"];
        var port = configuration.GetValue("Storage:CareAttachmentScannerPort", 3310);
        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
            return AttachmentScanResult.Unavailable;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, token);
            await using var stream = client.GetStream();
            await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), token);
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, content.Length);
            await stream.WriteAsync(length, token);
            await stream.WriteAsync(content, token);
            await stream.WriteAsync(new byte[4], token);

            var buffer = new byte[1024];
            var offset = 0;
            while (offset < buffer.Length)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(offset), token);
                if (count == 0) break;
                var terminator = Array.IndexOf(buffer, (byte)0, offset, count);
                if (terminator >= 0)
                {
                    var response = Encoding.ASCII.GetString(buffer, 0, terminator);
                    if (response == "stream: OK") return AttachmentScanResult.Clean;
                    if (response.StartsWith("stream: ", StringComparison.Ordinal) &&
                        response.EndsWith(" FOUND", StringComparison.Ordinal))
                        return AttachmentScanResult.Infected;
                    break;
                }
                offset += count;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is SocketException or IOException or OperationCanceledException)
        {
            logger.LogWarning("Care attachment scanner unavailable ({ErrorType}).", ex.GetType().Name);
        }
        return AttachmentScanResult.Unavailable;
    }
}
