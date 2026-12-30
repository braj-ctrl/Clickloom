// The browser starts this program and talks to it over stdin and stdout.
// It passes messages on to the desktop app through a pipe that only the same Windows user can open.
using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;

const int MaxToBrowser = 1024 * 1024; // the browser's own limit for one message
var pipeName = Environment.GetEnvironmentVariable("CLICKLOOM_PIPE") ?? $"clickloom-{Environment.UserName}";
var stdin = Console.OpenStandardInput();
var stdout = Console.OpenStandardOutput();
var writeLock = new SemaphoreSlim(1);
StreamWriter? toApp = null;

_ = Task.Run(PumpApp);

// When the browser closes its side, reading ends and so does this program.
var header = new byte[4];
while (await stdin.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false) == 4)
{
    var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header)];
    await stdin.ReadExactlyAsync(body);
    try { if (toApp is { } w) await w.WriteLineAsync(Encoding.UTF8.GetString(body)); }
    catch (IOException) { } // the app has closed; PumpApp reconnects
}

async Task PumpApp()
{
    while (true)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync();
            using var reader = new StreamReader(pipe, new UTF8Encoding(false));
            toApp = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            await ToBrowser("""{"type":"status","connected":true}""");
            while (await reader.ReadLineAsync() is { } line) await ToBrowser(line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException) { }
        if (toApp is not null) { toApp = null; await ToBrowser("""{"type":"status","connected":false}"""); }
        await Task.Delay(1000);
    }
}

async Task ToBrowser(string json)
{
    var body = Encoding.UTF8.GetBytes(json);
    if (body.Length > MaxToBrowser) return;
    var frame = new byte[4 + body.Length];
    BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
    body.CopyTo(frame, 4);
    await writeLock.WaitAsync();
    try { await stdout.WriteAsync(frame); await stdout.FlushAsync(); }
    finally { writeLock.Release(); }
}
