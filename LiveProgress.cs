using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class LiveProgress : IDisposable
{
    private const int MaxMessageSize = 65536;
    public Action<byte[]> Preview;
    private readonly Uri endpoint;
    private readonly Action<string, string, int, int> report;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer
    {
        MaxJsonLength = MaxMessageSize,
        RecursionLimit = 32
    };
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private readonly object gate = new object();
    private bool started, disposed;
    private volatile bool connected;

    public LiveProgress(string clientId, Action<string, string, int, int> callback)
    {
        if (String.IsNullOrWhiteSpace(clientId)) throw new ArgumentException("clientId");
        if (callback == null) throw new ArgumentNullException("callback");
        endpoint = new Uri("ws://127.0.0.1:"+Backend.Port+"/ws?clientId=" + Uri.EscapeDataString(clientId));
        report = callback;
    }

    public bool Connected { get { return connected; } }

    public void Start()
    {
        lock (gate)
        {
            if (disposed || started) return;
            started = true;
            var token = stop.Token;
            Task.Run(() => ListenAsync(token));
        }
    }

    private async Task ListenAsync(CancellationToken token)
    {
        int delay = 500;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using (var socket = new ClientWebSocket())
                    {
                        socket.Options.Proxy = null;
                        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            timeout.CancelAfter(5000);
                            await socket.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
                        }
                        lock (gate)
                        {
                            if (disposed) return;
                            connected = true;
                        }
                        delay = 500;
                        await ReadMessagesAsync(socket, token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                        System.Diagnostics.Debug.WriteLine(ex.Message);
                }
                finally { connected = false; }

                if (token.IsCancellationRequested) break;
                await Task.Delay(delay, token).ConfigureAwait(false);
                delay = Math.Min(4000, delay * 2);
            }
        }
        catch (OperationCanceledException) { }
        finally { stop.Dispose(); }
    }

    private async Task ReadMessagesAsync(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new ArraySegment<byte>(new byte[8192]);
        using (var message = new MemoryStream())
        {
            while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                message.SetLength(0);
                bool skip = false;
                WebSocketReceiveResult frame;
                do
                {
                    frame = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
                    if (frame.MessageType == WebSocketMessageType.Close) return;
                    long limit=frame.MessageType==WebSocketMessageType.Binary ? 2097152 : MaxMessageSize;
                    if (message.Length+frame.Count>limit) skip=true;
                    if (!skip) message.Write(buffer.Array, 0, frame.Count);
                }
                while (!frame.EndOfMessage);

                if(skip || token.IsCancellationRequested) continue;
                if(frame.MessageType==WebSocketMessageType.Binary)
                {
                    // Legacy ComfyUI preview: two big-endian uint32s, then JPEG or PNG.
                    var bytes=message.GetBuffer();
                    if(message.Length>8 && bytes[0]==0 && bytes[1]==0 && bytes[2]==0 && bytes[3]==1 &&
                       (bytes[7]==1 || bytes[7]==2) && Preview!=null)
                    {
                        var image=new byte[(int)message.Length-8];
                        Buffer.BlockCopy(bytes,8,image,0,image.Length);
                        Preview(image);
                    }
                }
                else HandleMessage(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
            }
        }
    }

    private static string Field(Dictionary<string, object> data, string key)
    {
        object value;
        return data.TryGetValue(key, out value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
    }

    private void HandleMessage(string text)
    {
        Dictionary<string, object> envelope;
        try { envelope = json.Deserialize<Dictionary<string, object>>(text); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        if (envelope == null) return;
        string type = Field(envelope, "type");
        if (type != "executing" && type != "progress") return;
        object payload;
        if (!envelope.TryGetValue("data", out payload)) return;
        var data = payload as Dictionary<string, object>;
        if (data == null) return;
        int step = 0, max = 0;
        if (type == "progress" &&
            (!Int32.TryParse(Field(data, "value"), out step) ||
             !Int32.TryParse(Field(data, "max"), out max) || max <= 0 || step < 0))
            return;
        report(Field(data, "prompt_id"), Field(data, "node"), step, max);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            connected = false;
            if (!started) stop.Dispose();
            else stop.Cancel();
        }
    }
}
