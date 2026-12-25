using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace Messiah.App;

/// <summary>Talks to the guard (the Messiah service) over its local pipe. One request at a time.</summary>
internal sealed class CoreClient : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private NamedPipeClientStream? pipe;
    private StreamReader? reader;
    private StreamWriter? writer;
    private long next;

    /// <summary>Sends {op, args} and returns the guard's reply: {ok, data} or {ok:false, error}.</summary>
    public async Task<JsonObject> Call(string op, JsonNode? args)
    {
        await gate.WaitAsync();
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    await Connect();
                    var id = ++next;
                    await writer!.WriteLineAsync(new JsonObject { ["id"] = id, ["op"] = op, ["args"] = args?.DeepClone(), ["lang"] = Speech.Language }.ToJsonString());
                    var line = await reader!.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                    if (line == null)
                        throw new IOException("closed");
                    return JsonNode.Parse(line)!.AsObject();
                }
                catch (Exception) when (attempt == 0)
                {
                    Drop(); // the guard may have restarted: try once more on a fresh connection
                }
            }
            throw new IOException("unreachable");
        }
        catch (Exception ex)
        {
            Drop();
            return new JsonObject { ["ok"] = false, ["offline"] = true, ["error"] = ex is TimeoutException ? "timeout" : ex.Message };
        }
        finally { gate.Release(); }
    }

    private async Task Connect()
    {
        if (pipe is { IsConnected: true })
            return;
        Drop();
        pipe = new NamedPipeClientStream(".", "Messiah.Core", PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(1500);
        reader = new StreamReader(pipe, new UTF8Encoding(false));
        writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
    }

    private void Drop()
    {
        try { pipe?.Dispose(); } catch { }
        pipe = null;
        reader = null;
        writer = null;
    }

    public void Dispose() => Drop();
}
