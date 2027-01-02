using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BlazorBlogs.Tests.Support;

/// <summary>
/// A tiny mail server on this computer. It keeps the raw text of every message, so a test
/// can see what really left the application. It accepts all addresses unless a test refuses some.
/// </summary>
internal sealed class LoopbackSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<string> _messages = new();
    private readonly ConcurrentQueue<string> _recipients = new();
    private readonly Task _loop;

    public LoopbackSmtpServer()
    {
        _listener.Start();
        _loop = AcceptAsync();
    }

    /// <summary>The value for the SMTP server setting.</summary>
    public string Address => _listener.LocalEndpoint.ToString()!;

    public IReadOnlyList<string> Messages => [.. _messages];

    /// <summary>The address of each accepted message, in order.</summary>
    public IReadOnlyList<string> Recipients => [.. _recipients];

    /// <summary>Says which addresses get the answer "no such mailbox".</summary>
    public Func<string, bool> Refuses { get; set; } = _ => false;

    /// <summary>Runs after each accepted message.</summary>
    public Action<string> Accepted { get; set; } = _ => { };

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                await TalkAsync(client);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException)
        {
            // The test is over.
        }
    }

    private async Task TalkAsync(TcpClient client)
    {
        try
        {
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false))
            {
                NewLine = "\r\n",
                AutoFlush = true
            };

            await writer.WriteLineAsync("220 loopback");
            var recipient = "";
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                if (line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                {
                    recipient = line["RCPT TO:".Length..].Trim('<', '>', ' ');
                    if (Refuses(recipient))
                    {
                        await writer.WriteLineAsync("550 no such mailbox");
                        continue;
                    }
                }
                else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("354 go ahead");
                    var message = new StringBuilder();
                    while (await reader.ReadLineAsync(_stop.Token) is { } data && data != ".")
                        message.AppendLine(data.StartsWith("..", StringComparison.Ordinal) ? data[1..] : data);
                    _messages.Enqueue(message.ToString());
                    _recipients.Enqueue(recipient);
                    Accepted(recipient);
                }
                else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("221 bye");
                    return;
                }

                await writer.WriteLineAsync("250 ok");
            }
        }
        catch (IOException)
        {
            // The client closed the connection.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        // First let the loop end: it must not use a listener that is already stopped.
        await _loop;
        _listener.Stop();
        _stop.Dispose();
    }
}
