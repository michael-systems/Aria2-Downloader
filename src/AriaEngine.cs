using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class AriaEngine : IDisposable
{
    private static readonly string[] StatusKeys = {
        "gid", "status", "totalLength", "completedLength", "downloadSpeed", "errorCode", "errorMessage", "files"
    };
    private readonly string executable;
    private readonly string stateDirectory;
    private readonly HttpClient http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
    private Uri endpoint;
    private string token;
    private Process child;
    private Task<string> stderr;

    internal AriaEngine(string executable, string stateDirectory)
    {
        this.executable = executable;
        this.stateDirectory = stateDirectory;
        http.Timeout = TimeSpan.FromSeconds(4);
        http.DefaultRequestHeaders.ConnectionClose = true;
    }

    internal bool Running { get { return child != null && !child.HasExited; } }

    internal async Task Start()
    {
        if (Running) return;
        DisposeChild();
        if (!File.Exists(executable)) throw new FileNotFoundException("Файл не найден: " + executable);
        Directory.CreateDirectory(stateDirectory);
        string session = Path.Combine(stateDirectory, "queue.txt");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        endpoint = new Uri("http://127.0.0.1:" + port + "/jsonrpc");
        string secret = Guid.NewGuid().ToString("N");
        token = "token:" + secret;
        int owner;
        using (var self = Process.GetCurrentProcess()) owner = self.Id;
        var arguments = new List<string> {
            "--no-conf=true", "--enable-rpc=true", "--rpc-listen-all=false", "--rpc-listen-port=" + port,
            "--rpc-secret=" + secret, "--stop-with-process=" + owner,
            "--max-connection-per-server=8", "--split=8", "--max-concurrent-downloads=3", "--continue=true",
            "--auto-file-renaming=true", "--allow-overwrite=false", "--file-allocation=none",
            "--connect-timeout=10", "--timeout=15", "--max-tries=2", "--retry-wait=1",
            "--summary-interval=0", "--show-console-readout=false", "--console-log-level=error",
            "--save-session=" + session, "--save-session-interval=5", "--save-not-found=false", "--pause=true",
            "--follow-torrent=false", "--follow-metalink=false", "--enable-dht=false", "--enable-dht6=false"
        };
        if (File.Exists(session)) arguments.Add("--input-file=" + session);
        child = Process.Start(HiddenProcess.Info(executable, arguments.ToArray()));
        child.BeginOutputReadLine();
        stderr = child.StandardError.ReadToEndAsync();
        try
        {
            HttpRequestException connectionError = null;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                if (!Running) throw new IOException("Не удалось запустить aria2. " + (await stderr).Trim());
                try { await Call("getVersion"); return; }
                catch (HttpRequestException error) { connectionError = error; }
                await Task.Delay(100);
            }
            throw new IOException("aria2 не ответила на локальный запрос.", connectionError);
        }
        catch { DisposeChild(); throw; }
    }

    internal async Task Add(string url, string folder)
    {
        await Call("addUri", new[] { url }, new Dictionary<string, string> { { "dir", folder }, { "pause", "false" } });
    }

    internal async Task Pause()
    {
        await Call("forcePauseAll");
        await Call("saveSession");
    }

    internal async Task Resume()
    {
        await Call("unpauseAll");
        await Call("saveSession");
    }

    internal Task Save() { return Call("saveSession"); }

    internal async Task<List<Transfer>> Snapshot()
    {
        var methods = new object[] {
            new { methodName = "aria2.tellActive", @params = new object[] { token, StatusKeys } },
            new { methodName = "aria2.tellWaiting", @params = new object[] { token, 0, int.MaxValue, StatusKeys } },
            new { methodName = "aria2.tellStopped", @params = new object[] { token, 0, int.MaxValue, StatusKeys } }
        };
        var response = (IList)await Request("system.multicall", new object[] { methods });
        return response.Cast<IList>().SelectMany(group => ((IList)group[0]).Cast<object>())
            .Cast<Dictionary<string, object>>().Select(data => new Transfer(data)).ToList();
    }

    internal async Task Stop()
    {
        if (!Running) { DisposeChild(); return; }
        try
        {
            await Call("forcePauseAll");
            await Call("saveSession");
            // Once the paused queue is saved, a stalled RPC shutdown must not hold the window open.
            try { await Call("forceShutdown"); }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            await Task.Run(() => child.WaitForExit(3000));
        }
        finally { DisposeChild(); }
    }

    private Task<object> Call(string method, params object[] arguments)
    {
        var parameters = new object[arguments.Length + 1];
        parameters[0] = token;
        arguments.CopyTo(parameters, 1);
        return Request("aria2." + method, parameters);
    }

    private async Task<object> Request(string method, object[] parameters)
    {
        string body = json.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters });
        using (var content = new StringContent(body, Encoding.UTF8, "application/json"))
        using (var response = await http.PostAsync(endpoint, content))
        {
            var result = json.Deserialize<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
            object error;
            if (result.TryGetValue("error", out error))
                throw new IOException(Convert.ToString(((Dictionary<string, object>)error)["message"]));
            response.EnsureSuccessStatusCode();
            return result["result"];
        }
    }

    private void DisposeChild()
    {
        if (child == null) return;
        try
        {
            if (!child.HasExited) { child.Kill(); child.WaitForExit(3000); }
        }
        catch (InvalidOperationException) { }
        finally { child.Dispose(); child = null; }
    }

    public void Dispose() { DisposeChild(); http.Dispose(); }
}

internal sealed class Transfer
{
    internal readonly string Id, State, Name, Code, Error;
    internal readonly long Total, Done, Speed;

    internal Transfer(Dictionary<string, object> data)
    {
        Id = Field(data, "gid"); State = Field(data, "status"); Code = Field(data, "errorCode"); Error = Field(data, "errorMessage");
        Total = Number(data, "totalLength"); Done = Number(data, "completedLength"); Speed = Number(data, "downloadSpeed");
        Name = Id;
        object item;
        if (!data.TryGetValue("files", out item)) return;
        var files = (IList)item;
        if (files.Count == 0) return;
        var file = (Dictionary<string, object>)files[0];
        string path = Field(file, "path");
        if (!string.IsNullOrEmpty(path)) { Name = Path.GetFileName(path); return; }
        var urls = (IList)file["uris"];
        if (urls.Count == 0) return;
        Uri uri;
        if (Uri.TryCreate(Field((Dictionary<string, object>)urls[0], "uri"), UriKind.Absolute, out uri))
            Name = Uri.UnescapeDataString(uri.Segments.LastOrDefault() ?? "").Trim('/');
        if (Name.Length == 0 && uri != null) Name = uri.Host;
    }

    private static string Field(Dictionary<string, object> data, string key)
    {
        object value;
        return data.TryGetValue(key, out value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
    }

    private static long Number(Dictionary<string, object> data, string key)
    {
        long number;
        return long.TryParse(Field(data, key), NumberStyles.None, CultureInfo.InvariantCulture, out number) ? number : 0;
    }
}
