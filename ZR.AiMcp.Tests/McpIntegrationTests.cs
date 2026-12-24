using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ZR.AiMcp.Tests;

[TestClass]
[DoNotParallelize]
public sealed class McpIntegrationTests
{
    [TestCleanup]
    public void Cleanup() => AiMcpSettings.Resolver = null;

    [TestMethod]
    public async Task DiscoversAndCallsTool_WithNegotiatedVersionAndSchema()
    {
        await using var server = new FakeMcpServer();
        server.Version = "2025-03-26";
        server.Schema = """{"type":"object","properties":{"additionalProperties":{"type":"string"},"item":{"$ref":"#/$defs/Item"}},"$defs":{"Item":{"type":"string"}}} """;
        UseServer(server);
        var provider = new AiMcpToolProvider();

        var definition = provider.GetToolDefs().Single();
        var schema = JsonSerializer.Serialize(definition.Parameters);
        StringAssert.Contains(schema, "additionalProperties");
        StringAssert.Contains(schema, "$defs");
        StringAssert.Contains(schema, "$ref");
        var result = await provider.ExecuteAsync(definition.Name, "{\"item\":\"value\"}", 1);

        Assert.IsNotNull(result);
        Assert.IsTrue(result.Ok, result.Content);
        Assert.AreEqual("ok", result.Content);
        Assert.AreEqual("2025-03-26", server.LastProtocolVersion);
        Assert.AreEqual(1, server.CallCount);
    }

    [TestMethod]
    public async Task RejectsNonObjectArgumentsWithoutCallingServer()
    {
        await using var server = new FakeMcpServer();
        UseServer(server);
        var provider = new AiMcpToolProvider();
        var tool = provider.GetToolDefs().Single();

        var result = await provider.ExecuteAsync(tool.Name, "[]", 1);

        Assert.IsNotNull(result);
        Assert.IsFalse(result.Ok);
        StringAssert.Contains(result.Content, "JSON 对象");
        Assert.AreEqual(0, server.CallCount);
    }

    [TestMethod]
    public async Task ChangedPermissionOrHeadersRejectsPreviouslyRegisteredRoute()
    {
        await using var server = new FakeMcpServer();
        var permission = "mcp:read";
        var header = "old";
        UseServer(server, () => permission, () => header);
        var provider = new AiMcpToolProvider();
        var tool = provider.GetToolDefs().Single();
        Assert.AreEqual("mcp:read", tool.Permission);

        permission = "mcp:admin";
        var permissionResult = await provider.ExecuteAsync(tool.Name, "{}", 1);
        Assert.IsNotNull(permissionResult);
        Assert.IsFalse(permissionResult.Ok);
        Assert.AreEqual(0, server.CallCount);

        permission = "mcp:read";
        header = "new";
        var headerResult = await provider.ExecuteAsync(tool.Name, "{}", 1);
        Assert.IsNotNull(headerResult);
        Assert.IsFalse(headerResult.Ok);
        Assert.AreEqual(0, server.CallCount);
        Assert.AreEqual("new", server.LastApiHeader);
    }

    [TestMethod]
    public async Task ParallelDiscoveryWaitsUntilInitializedNotificationCompletes()
    {
        await using var server = new FakeMcpServer { BlockNotification = true };
        UseServer(server);
        var first = Task.Run(() => new AiMcpToolProvider().GetToolDefs());
        await server.NotificationReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = Task.Run(() => new AiMcpToolProvider().GetToolDefs());
        Assert.AreEqual(0, server.ListCount);
        server.ReleaseNotification.TrySetResult();
        var definitions = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(8));

        Assert.AreEqual(1, server.InitializeCount);
        Assert.AreEqual(1, server.ListCount);
        Assert.AreEqual(1, definitions[0].Count);
        Assert.AreEqual(1, definitions[1].Count);
    }

    [TestMethod]
    public async Task AcceptsSseAndRejectsOversizedResponse()
    {
        await using var server = new FakeMcpServer { UseSse = true };
        UseServer(server);
        var provider = new AiMcpToolProvider();
        var tool = provider.GetToolDefs().Single();
        var success = await provider.ExecuteAsync(tool.Name, "{}", 1);
        Assert.IsNotNull(success);
        Assert.IsTrue(success.Ok, success.Content);
        Assert.AreEqual("ok", success.Content);

        server.UseSse = false;
        server.OversizedResult = true;
        var tooLarge = await provider.ExecuteAsync(tool.Name, "{}", 1);
        Assert.IsNotNull(tooLarge);
        Assert.IsFalse(tooLarge.Ok);
        StringAssert.Contains(tooLarge.Content, "过大");
        server.UseSse = true;
        var tooLargeSse = await provider.ExecuteAsync(tool.Name, "{}", 1);
        Assert.IsNotNull(tooLargeSse);
        Assert.IsFalse(tooLargeSse.Ok);
        StringAssert.Contains(tooLargeSse.Content, "过大");
    }

    [TestMethod]
    public async Task TimesOutWhenResponseBodyStalls()
    {
        await using var server = new FakeMcpServer();
        var id = Guid.NewGuid().ToString("N");
        AiMcpSettings.Resolver = () => new AiMcpOptions
        {
            Enable = true, TimeoutSeconds = 1,
            Servers = [new AiMcpServerOptions { Id = id, Endpoint = server.Endpoint }]
        };
        var provider = new AiMcpToolProvider();
        var tool = provider.GetToolDefs().Single();
        server.BlockCallBody = true;

        var result = await provider.ExecuteAsync(tool.Name, "{}", 1).WaitAsync(TimeSpan.FromSeconds(5));
        server.ReleaseCallBody.TrySetResult();
        Assert.IsNotNull(result);
        Assert.IsFalse(result.Ok);
        StringAssert.Contains(result.Content, "超时");
        Assert.AreEqual(1, server.CallCount);
    }

    [TestMethod]
    public async Task ConcurrentExpiredSessionsAreReinitializedOnce()
    {
        await using var server = new FakeMcpServer();
        UseServer(server);
        var provider = new AiMcpToolProvider();
        var tool = provider.GetToolDefs().Single();
        server.ExpireFirstSession = true;

        var calls = new[] { provider.ExecuteAsync(tool.Name, "{}", 1), provider.ExecuteAsync(tool.Name, "{}", 1) };
        await server.ExpiredRequestsReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        server.ReleaseExpiredRequests.TrySetResult();
        var results = await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(8));

        Assert.IsTrue(results.All(x => x != null && x.Ok));
        Assert.AreEqual(2, server.InitializeCount);
        Assert.AreEqual(2, server.CallCount);
    }

    [TestMethod]
    public async Task ChangingEndpointWhileOldRefreshRunsDoesNotPublishOldTools()
    {
        await using var oldServer = new FakeMcpServer { BlockList = true, ToolName = "old" };
        await using var newServer = new FakeMcpServer { ToolName = "new" };
        var endpoint = oldServer.Endpoint;
        var id = Guid.NewGuid().ToString("N");
        AiMcpSettings.Resolver = () => new AiMcpOptions
        {
            Enable = true, TimeoutSeconds = 5,
            Servers = [new AiMcpServerOptions { Id = id, Endpoint = endpoint }]
        };

        var oldDiscovery = Task.Run(() => new AiMcpToolProvider().GetToolDefs());
        await oldServer.ListReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        endpoint = newServer.Endpoint;
        var newDefs = await Task.Run(() => new AiMcpToolProvider().GetToolDefs()).WaitAsync(TimeSpan.FromSeconds(8));
        oldServer.ReleaseList.TrySetResult();
        await oldDiscovery.WaitAsync(TimeSpan.FromSeconds(8));
        var after = new AiMcpToolProvider().GetToolDefs();

        StringAssert.EndsWith(newDefs.Single().Name, "new");
        StringAssert.EndsWith(after.Single().Name, "new");
    }

    [TestMethod]
    public async Task RemovingServerCannotRedirectRegisteredToolToAnotherServer()
    {
        await using var first = new FakeMcpServer();
        await using var second = new FakeMcpServer();
        var firstEnabled = true;
        var suffix = Guid.NewGuid().ToString("N");
        AiMcpSettings.Resolver = () => new AiMcpOptions
        {
            Enable = true, TimeoutSeconds = 5,
            Servers =
            [
                new AiMcpServerOptions { Id = "first" + suffix, Endpoint = first.Endpoint, Enabled = firstEnabled, ToolPrefix = "shared_", Permission = "read" },
                new AiMcpServerOptions { Id = "second" + suffix, Endpoint = second.Endpoint, ToolPrefix = "shared_", Permission = "admin" }
            ]
        };
        var provider = new AiMcpToolProvider();
        var tool = provider.GetToolDefs().Single(x => x.Name == "shared_query");
        Assert.AreEqual("read", tool.Permission);
        firstEnabled = false;

        var result = await provider.ExecuteAsync(tool.Name, "{}", 1);

        Assert.IsNotNull(result);
        Assert.IsFalse(result.Ok);
        Assert.AreEqual(0, first.CallCount);
        Assert.AreEqual(0, second.CallCount);
    }

    [TestMethod]
    public async Task FetchesPaginatedToolsAndBoundsLongNames()
    {
        await using var server = new FakeMcpServer { Paginated = true };
        var id = Guid.NewGuid().ToString("N");
        AiMcpSettings.Resolver = () => new AiMcpOptions
        {
            Enable = true, TimeoutSeconds = 5,
            Servers = [new AiMcpServerOptions { Id = id, Endpoint = server.Endpoint, ToolPrefix = new string('p', 80) }]
        };
        var provider = new AiMcpToolProvider();
        var tools = provider.GetToolDefs();

        Assert.AreEqual(2, tools.Count);
        Assert.AreEqual(2, server.ListCount);
        Assert.IsTrue(tools.All(x => x.Name.Length <= 64));
        Assert.AreNotEqual(tools[0].Name, tools[1].Name);
        var result = await provider.ExecuteAsync(tools[1].Name, "{}", 1);
        Assert.IsNotNull(result);
        Assert.IsTrue(result.Ok, result.Content);
    }

    private static void UseServer(FakeMcpServer server, Func<string>? permission = null, Func<string>? header = null)
    {
        var id = Guid.NewGuid().ToString("N");
        AiMcpSettings.Resolver = () => new AiMcpOptions
        {
            Enable = true,
            TimeoutSeconds = 5,
            Servers = [new AiMcpServerOptions
            {
                Id = id,
                Endpoint = server.Endpoint,
                Permission = permission?.Invoke(),
                Headers = new Dictionary<string, string> { ["X-API-Key"] = header?.Invoke() ?? "test" }
            }]
        };
    }

    private sealed class FakeMcpServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private int _initializeCount;
        private int _listCount;
        private int _callCount;
        private int _expiredCount;

        public FakeMcpServer()
        {
            var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            var port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Endpoint = $"http://127.0.0.1:{port}/mcp/";
            _listener.Prefixes.Add(Endpoint);
            _listener.Start();
            _loop = RunAsync();
        }

        public string Endpoint { get; }
        public string Version { get; set; } = "2025-06-18";
        public string Schema { get; set; } = """{"type":"object","properties":{}}""";
        public bool BlockNotification { get; set; }
        public bool UseSse { get; set; }
        public bool OversizedResult { get; set; }
        public bool BlockList { get; set; }
        public bool BlockCallBody { get; set; }
        public bool ExpireFirstSession { get; set; }
        public bool Paginated { get; set; }
        public string ToolName { get; set; } = "query";
        public TaskCompletionSource NotificationReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseNotification { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ListReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseList { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseCallBody { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ExpiredRequestsReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseExpiredRequests { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int InitializeCount => Volatile.Read(ref _initializeCount);
        public int ListCount => Volatile.Read(ref _listCount);
        public int CallCount => Volatile.Read(ref _callCount);
        public string? LastProtocolVersion { get; private set; }
        public string? LastApiHeader { get; private set; }

        private async Task RunAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync().WaitAsync(_stop.Token); }
                catch (OperationCanceledException) { break; }
                catch (HttpListenerException) when (_stop.IsCancellationRequested) { break; }
                _ = HandleAsync(context);
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            try
            {
                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                using var request = JsonDocument.Parse(await reader.ReadToEndAsync());
                var root = request.RootElement;
                var method = root.GetProperty("method").GetString();
                LastProtocolVersion = context.Request.Headers["MCP-Protocol-Version"];
                LastApiHeader = context.Request.Headers["X-API-Key"];
                if (method == "notifications/initialized")
                {
                    NotificationReceived.TrySetResult();
                    if (BlockNotification) await ReleaseNotification.Task.WaitAsync(_stop.Token);
                    context.Response.StatusCode = 202;
                    context.Response.Close();
                    return;
                }
                var id = root.GetProperty("id").GetInt32();
                JsonNode result;
                switch (method)
                {
                    case "initialize":
                        var session = Interlocked.Increment(ref _initializeCount);
                        context.Response.Headers.Add("Mcp-Session-Id", $"session-{session}");
                        result = new JsonObject { ["protocolVersion"] = Version, ["capabilities"] = new JsonObject(), ["serverInfo"] = new JsonObject { ["name"] = "fake", ["version"] = "1" } };
                        break;
                    case "tools/list":
                        Interlocked.Increment(ref _listCount);
                        ListReceived.TrySetResult();
                        if (BlockList) await ReleaseList.Task.WaitAsync(_stop.Token);
                        var nextPage = root.GetProperty("params").TryGetProperty("cursor", out _);
                        result = new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = nextPage ? ToolName + "2" : ToolName, ["description"] = "query", ["inputSchema"] = JsonNode.Parse(Schema) }) };
                        if (Paginated && !nextPage) result["nextCursor"] = "page2";
                        break;
                    case "tools/call":
                        if (ExpireFirstSession && context.Request.Headers["Mcp-Session-Id"] == "session-1")
                        {
                            if (Interlocked.Increment(ref _expiredCount) == 2) ExpiredRequestsReceived.TrySetResult();
                            await ReleaseExpiredRequests.Task.WaitAsync(_stop.Token);
                            context.Response.StatusCode = 404;
                            context.Response.Close();
                            return;
                        }
                        Interlocked.Increment(ref _callCount);
                        result = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = OversizedResult ? new string('x', 2 * 1024 * 1024 + 1) : "ok" }) };
                        break;
                    default:
                        context.Response.StatusCode = 400;
                        context.Response.Close();
                        return;
                }
                var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();
                if (UseSse && method != "initialize")
                {
                    context.Response.ContentType = "text/event-stream";
                    body = $"data: {body}\n\n";
                }
                else context.Response.ContentType = "application/json";
                var bytes = Encoding.UTF8.GetBytes(body);
                context.Response.ContentLength64 = bytes.Length;
                if (method == "tools/call" && BlockCallBody)
                {
                    await context.Response.OutputStream.FlushAsync(_stop.Token);
                    await ReleaseCallBody.Task.WaitAsync(_stop.Token);
                }
                await context.Response.OutputStream.WriteAsync(bytes, _stop.Token);
                context.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or OperationCanceledException or IOException)
            {
                context.Response.Abort();
            }
        }

        public async ValueTask DisposeAsync()
        {
            ReleaseNotification.TrySetResult();
            ReleaseList.TrySetResult();
            ReleaseCallBody.TrySetResult();
            ReleaseExpiredRequests.TrySetResult();
            _stop.Cancel();
            _listener.Close();
            await _loop;
            _stop.Dispose();
        }
    }
}
