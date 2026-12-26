using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZR.AiMcp;
using ZR.Model.AI.Dto;

namespace ZR.Tests;

public class AiMcpTests
{
	private sealed class MockResponse
	{
		public int Status { get; init; } = 200;

		public string ContentType { get; init; } = "application/json; charset=utf-8";

		public string Body { get; init; } = "";

		public Dictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
	}

	private sealed class MockRequest
	{
		public string Method { get; init; }

		public string Body { get; init; }

		public JsonObject Json { get; init; }

		public Dictionary<string, string> Headers { get; init; }

		public string Header(string name)
		{
			string value;
			return Headers.TryGetValue(name, out value) ? value : null;
		}
	}

	private sealed class MockMcpServer : IDisposable
	{
		private readonly TcpListener _listener;

		private readonly CancellationTokenSource _cts = new CancellationTokenSource();

		private readonly Func<MockRequest, MockResponse> _handler;

		private int _count;

		public string Endpoint { get; }

		public int RequestCount => Volatile.Read(in _count);

		public ConcurrentQueue<MockRequest> Requests { get; } = new ConcurrentQueue<MockRequest>();

		public MockMcpServer(Func<MockRequest, MockResponse> handler)
		{
			_handler = handler;
			_listener = new TcpListener(IPAddress.Loopback, 0);
			_listener.Start();
			int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
			Endpoint = $"http://127.0.0.1:{port}/mcp";
			Task.Run((Func<Task?>)AcceptLoopAsync);
		}

		private async Task AcceptLoopAsync()
		{
			while (!_cts.IsCancellationRequested)
			{
				TcpClient client;
				try
				{
					client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch
				{
					break;
				}
				Task.Run(() => HandleAsync(client));
			}
		}

		private async Task HandleAsync(TcpClient client)
		{
			try
			{
				using (client)
				{
					NetworkStream stream = client.GetStream();
					(Dictionary<string, string>, string)? parsed = await ReadRequestAsync(stream).ConfigureAwait(continueOnCapturedContext: false);
					if (!parsed.HasValue)
					{
						return;
					}
					Interlocked.Increment(ref _count);
					(Dictionary<string, string>, string) value = parsed.Value;
					Dictionary<string, string> headers = value.Item1;
					string body = value.Item2;
					JsonObject json = (string.IsNullOrWhiteSpace(body) ? new JsonObject() : ((JsonNode.Parse(body) as JsonObject) ?? new JsonObject()));
					MockRequest req = new MockRequest
					{
						Method = json["method"]?.GetValue<string>(),
						Body = body,
						Json = json,
						Headers = headers
					};
					Requests.Enqueue(req);
					MockResponse resp;
					try
					{
						resp = _handler(req) ?? new MockResponse
						{
							Status = 204
						};
					}
					catch (Exception ex)
					{
						resp = new MockResponse
						{
							Status = 500,
							Body = ex.Message
						};
					}
					await WriteResponseAsync(stream, resp).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			catch
			{
			}
		}

		private static async Task<(Dictionary<string, string>, string)?> ReadRequestAsync(NetworkStream stream)
		{
			MemoryStream buffer = new MemoryStream();
			byte[] chunk = new byte[8192];
			int headerEnd;
			for (headerEnd = -1; headerEnd < 0; headerEnd = FindHeaderEnd(buffer.GetBuffer(), (int)buffer.Length))
			{
				int n = await stream.ReadAsync(chunk.AsMemory()).ConfigureAwait(continueOnCapturedContext: false);
				if (n <= 0)
				{
					return null;
				}
				buffer.Write(chunk, 0, n);
			}
			byte[] all = buffer.GetBuffer();
			string headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
			string[] lines = headerText.Split(new string[1] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
			Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (string line in lines.Skip(1))
			{
				int idx = line.IndexOf(':');
				if (idx > 0)
				{
					headers[line.Substring(0, idx).Trim()] = line.Substring(idx + 1).Trim();
				}
			}
			int contentLength = ((headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var len)) ? len : 0);
			int bodyStart = headerEnd + 4;
			int existing = (int)buffer.Length - bodyStart;
			byte[] bodyBytes = new byte[contentLength];
			int read = 0;
			if (existing > 0)
			{
				read = Math.Min(existing, contentLength);
				Buffer.BlockCopy(all, bodyStart, bodyBytes, 0, read);
			}
			int n2;
			for (; read < contentLength; read += n2)
			{
				n2 = await stream.ReadAsync(bodyBytes.AsMemory(read, contentLength - read)).ConfigureAwait(continueOnCapturedContext: false);
				if (n2 <= 0)
				{
					break;
				}
			}
			return (headers, Encoding.UTF8.GetString(bodyBytes, 0, read));
		}

		private static async Task WriteResponseAsync(NetworkStream stream, MockResponse resp)
		{
			byte[] bodyBytes = Encoding.UTF8.GetBytes(resp.Body ?? "");
			StringBuilder head = new StringBuilder();
			StringBuilder stringBuilder = head;
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(12, 2, stringBuilder);
			handler.AppendLiteral("HTTP/1.1 ");
			handler.AppendFormatted(resp.Status);
			handler.AppendLiteral(" ");
			string value;
			if (resp.Status == 202)
			{
				value = "Accepted";
			}
			else if (resp.Status == 404)
			{
				value = "Not Found";
			}
			else
			{
				value = ((resp.Status == 500) ? "Internal Server Error" : "OK");
			}
			handler.AppendFormatted(value);
			handler.AppendLiteral("\r\n");
			stringBuilder2.Append(ref handler);
			head.Append("Connection: close\r\n");
			stringBuilder = head;
			StringBuilder stringBuilder3 = stringBuilder;
			handler = new StringBuilder.AppendInterpolatedStringHandler(18, 1, stringBuilder);
			handler.AppendLiteral("Content-Length: ");
			handler.AppendFormatted(bodyBytes.Length);
			handler.AppendLiteral("\r\n");
			stringBuilder3.Append(ref handler);
			if (!string.IsNullOrEmpty(resp.ContentType))
			{
				stringBuilder = head;
				StringBuilder stringBuilder4 = stringBuilder;
				handler = new StringBuilder.AppendInterpolatedStringHandler(16, 1, stringBuilder);
				handler.AppendLiteral("Content-Type: ");
				handler.AppendFormatted(resp.ContentType);
				handler.AppendLiteral("\r\n");
				stringBuilder4.Append(ref handler);
			}
			foreach (var (k, v) in resp.Headers)
			{
				if (!string.IsNullOrWhiteSpace(k) && v != null)
				{
					stringBuilder = head;
					StringBuilder stringBuilder5 = stringBuilder;
					handler = new StringBuilder.AppendInterpolatedStringHandler(4, 2, stringBuilder);
					handler.AppendFormatted(k);
					handler.AppendLiteral(": ");
					handler.AppendFormatted(v);
					handler.AppendLiteral("\r\n");
					stringBuilder5.Append(ref handler);
				}
			}
			head.Append("\r\n");
			byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
			await stream.WriteAsync(headBytes).ConfigureAwait(continueOnCapturedContext: false);
			if (bodyBytes.Length != 0)
			{
				await stream.WriteAsync(bodyBytes).ConfigureAwait(continueOnCapturedContext: false);
			}
			await stream.FlushAsync().ConfigureAwait(continueOnCapturedContext: false);
		}

		private static int FindHeaderEnd(byte[] data, int length)
		{
			for (int i = 0; i + 3 < length; i++)
			{
				if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
				{
					return i;
				}
			}
			return -1;
		}

		public void Dispose()
		{
			_cts.Cancel();
			try
			{
				_listener.Stop();
			}
			catch
			{
			}
			_cts.Dispose();
		}
	}

	private static string NewId()
	{
		return "t" + Guid.NewGuid().ToString("N").Substring(0, 8);
	}

	private static JsonNode InitResult()
	{
		return new JsonObject
		{
			["protocolVersion"] = "2025-06-18",
			["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
			["serverInfo"] = new JsonObject
			{
				["name"] = "mock-mcp",
				["version"] = "1.0.0"
			}
		};
	}

	private static MockResponse RpcResult(MockRequest req, JsonNode result, string session = null)
	{
		JsonObject jsonObject = new JsonObject
		{
			["jsonrpc"] = "2.0",
			["id"] = req.Json["id"]?.DeepClone(),
			["result"] = result
		};
		Dictionary<string, string> dictionary = new Dictionary<string, string>();
		if (session != null)
		{
			dictionary["Mcp-Session-Id"] = session;
		}
		return new MockResponse
		{
			Status = 200,
			Body = jsonObject.ToJsonString(),
			Headers = dictionary
		};
	}

	private static AiMcpOptions Options(string id, string endpoint, string permission = null, bool enable = true, int timeoutSeconds = 5)
	{
		return new AiMcpOptions
		{
			Enable = enable,
			Permission = permission,
			TimeoutSeconds = timeoutSeconds,
			ToolCacheSeconds = 300,
			FailureRetrySeconds = 60,
			Servers = new List<AiMcpServerOptions>
			{
				new AiMcpServerOptions
				{
					Id = id,
					Name = "测试服务器",
					Endpoint = endpoint,
					ApiKey = "sk-test",
					Description = "查询测试数据"
				}
			}
		};
	}

	private static async Task WithOptionsAsync(AiMcpOptions options, Func<Task> body)
	{
		Func<AiMcpOptions> previous = AiMcpSettings.Resolver;
		AiMcpSettings.Resolver = () => options;
		try
		{
			await body();
		}
		finally
		{
			AiMcpSettings.Resolver = previous;
		}
	}

	[Fact]
	public void Options_BuildServers_FiltersAndNormalizes()
	{
		AiMcpOptions aiMcpOptions = new AiMcpOptions
		{
			Servers = new List<AiMcpServerOptions>
			{
				new AiMcpServerOptions
				{
					Id = "s1",
					Endpoint = "https://mcp.example.com/mcp"
				},
				new AiMcpServerOptions
				{
					Id = "s1",
					Endpoint = "https://dup.example.com/mcp"
				},
				new AiMcpServerOptions
				{
					Id = "s2",
					Endpoint = "ftp://bad/mcp"
				},
				new AiMcpServerOptions
				{
					Id = "s3",
					Endpoint = "not-a-url"
				},
				new AiMcpServerOptions
				{
					Id = "s4",
					Enabled = false,
					Endpoint = "https://off.example.com/mcp"
				},
				new AiMcpServerOptions
				{
					Id = "s5",
					Endpoint = " http://127.0.0.1:8080/mcp ",
					ToolPrefix = "bad prefix",
					TimeoutSeconds = 999
				}
			}
		}.Normalize();
		List<AiMcpServerOptions> list = aiMcpOptions.BuildServers();
		Assert.Equal(2, list.Count);
		Assert.Equal("s1", list[0].Id);
		Assert.Equal("s1", list[0].Name);
		Assert.Equal("mcp_s1_", list[0].ToolPrefix);
		Assert.Equal(15, list[0].TimeoutSeconds);
		Assert.Equal("s5", list[1].Id);
		Assert.Equal("http://127.0.0.1:8080/mcp", list[1].Endpoint);
		Assert.Equal("bad_prefix", list[1].ToolPrefix);
		Assert.Equal(120, list[1].TimeoutSeconds);
	}

	[Fact]
	public async Task Disabled_DoesNotContactServer_AndDoesNotClaimToolNames()
	{
		using MockMcpServer server = new MockMcpServer((MockRequest req) => RpcResult(req, InitResult()));
		string id = NewId();
		AiMcpOptions options = Options(id, server.Endpoint, null, enable: false);
		await WithOptionsAsync(options, async () =>
		{
			AiMcpToolProvider provider = new AiMcpToolProvider();
			Assert.Empty(provider.GetToolDefs());
			Assert.Null(await provider.ExecuteAsync("mcp_" + id + "_weather", "{}", 1L));
		});
		Assert.Equal(0, server.RequestCount);
	}

	[Fact]
	public async Task Enabled_Discovers_Executes_HandlesSseAndErrors()
	{
		MockMcpServer server = new MockMcpServer((MockRequest req) =>
		{
			switch (req.Method)
			{
			case "initialize":
				return RpcResult(req, InitResult(), "sess-1");
			case "notifications/initialized":
				return new MockResponse
				{
					Status = 202
				};
			case "tools/list":
			{
				string value = req.Json["params"]?["cursor"]?.GetValue<string>();
				if (string.IsNullOrEmpty(value))
				{
					return RpcResult(req, new JsonObject
					{
						["tools"] = new JsonArray(new JsonObject
						{
							["name"] = "weather.get",
							["title"] = "查天气",
							["description"] = "查询指定城市天气",
							["inputSchema"] = new JsonObject
							{
								["$schema"] = "https://json-schema.org/draft/2020-12/schema",
								["type"] = "object",
								["additionalProperties"] = false,
								["properties"] = new JsonObject { ["city"] = new JsonObject { ["type"] = "string" } },
								["required"] = new JsonArray("city")
							}
						}, new JsonObject
						{
							["name"] = "echo",
							["description"] = "回显文本"
						}),
						["nextCursor"] = "p2"
					});
				}
				return RpcResult(req, new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "ping" }) });
			}
			case "tools/call":
			{
				string text = req.Json["params"]?["name"]?.GetValue<string>();
				JsonObject jsonObject = req.Json["params"]?["arguments"] as JsonObject;
				switch (text)
				{
				case "weather.get":
					return RpcResult(req, new JsonObject { ["content"] = new JsonArray(new JsonObject
					{
						["type"] = "text",
						["text"] = "天气：" + jsonObject?["city"]?.GetValue<string>() + " 晴"
					}) });
				case "echo":
				{
					string body = RpcResult(req, new JsonObject { ["content"] = new JsonArray(new JsonObject
					{
						["type"] = "text",
						["text"] = "SSE 结果"
					}) }).Body;
					return new MockResponse
					{
						Status = 200,
						ContentType = "text/event-stream",
						Body = "event: message\r\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{}}\r\n\r\nevent: message\r\ndata: " + body + "\r\n\r\n"
					};
				}
				case "ping":
					return RpcResult(req, new JsonObject
					{
						["isError"] = true,
						["content"] = new JsonArray(new JsonObject
						{
							["type"] = "text",
							["text"] = "远端业务失败"
						})
					});
				default:
					return RpcResult(req, new JsonObject { ["content"] = new JsonArray() });
				}
			}
			default:
				return new MockResponse
				{
					Status = 200,
					Body = "{\"jsonrpc\":\"2.0\",\"error\":{\"code\":-32601,\"message\":\"Method not found\"}}"
				};
			}
		});
		try
		{
			string id = NewId();
			string prefix = "mcp_" + id + "_";
			await WithOptionsAsync(Options(id, server.Endpoint, "ai:mcp:use"), async () =>
			{
				AiMcpToolProvider provider = new AiMcpToolProvider();
				List<AiToolDef> defs = provider.GetToolDefs();
				Assert.Equal(3, defs.Count);
				Assert.Contains((IEnumerable<AiToolDef>)defs, (Predicate<AiToolDef>)((AiToolDef d) => d.Name == prefix + "weather_get"));
				Assert.Contains((IEnumerable<AiToolDef>)defs, (Predicate<AiToolDef>)((AiToolDef d) => d.Name == prefix + "echo"));
				Assert.Contains((IEnumerable<AiToolDef>)defs, (Predicate<AiToolDef>)((AiToolDef d) => d.Name == prefix + "ping"));
				AiToolDef weather = defs.Single((AiToolDef d) => d.Name == prefix + "weather_get");
				Assert.Equal("测试服务器·查天气", weather.Label);
				Assert.Equal("ai:mcp:use", weather.Permission);
				Assert.Empty(weather.Samples);
				Assert.Contains("【测试服务器】", weather.Description);
				Assert.Contains("查询指定城市天气", weather.Description);
				Assert.Contains("用途：查询测试数据", weather.Description);
				Assert.Contains("外部 MCP 工具", weather.Description);
				string schemaJson = JsonSerializer.Serialize(weather.Parameters);
				Assert.Contains("\"type\":\"object\"", schemaJson);
				Assert.Contains("\"required\":[\"city\"]", schemaJson);
				Assert.DoesNotContain("$schema", schemaJson);
				Assert.DoesNotContain("additionalProperties", schemaJson);
				Assert.Equal(2, Enumerable.Count(server.Requests, (MockRequest r) => r.Method == "tools/list"));
				MockRequest init = server.Requests.First((MockRequest r) => r.Method == "initialize");
				Assert.Contains("ZRAdmin.AiMcp", init.Body);
				Assert.Equal("Bearer sk-test", init.Header("Authorization"));
				MockRequest list = server.Requests.First((MockRequest r) => r.Method == "tools/list");
				Assert.Equal("sess-1", list.Header("Mcp-Session-Id"));
				Assert.Equal("2025-06-18", list.Header("MCP-Protocol-Version"));
				AiToolExecResult ok = await provider.ExecuteAsync(prefix + "weather_get", "{\"city\":\"北京\"}", 1001L);
				Assert.True(ok.Ok);
				Assert.Equal("天气：北京 晴", ok.Content);
				MockRequest call = server.Requests.Last((MockRequest r) => r.Method == "tools/call");
				Assert.Equal("sess-1", call.Header("Mcp-Session-Id"));
				Assert.Contains("\"name\":\"weather.get\"", call.Body);
				Assert.Contains("\"city\":\"北京\"", call.Body);
				AiToolExecResult sse = await provider.ExecuteAsync(prefix + "echo", "{\"text\":\"hi\"}", 1001L);
				Assert.True(sse.Ok);
				Assert.Equal("SSE 结果", sse.Content);
				AiToolExecResult failed = await provider.ExecuteAsync(prefix + "ping", "{}", 1001L);
				Assert.False(failed.Ok);
				Assert.Contains("MCP 工具返回失败：远端业务失败", failed.Content);
				AiToolExecResult badArgs = await provider.ExecuteAsync(prefix + "weather_get", "{not-json", 1001L);
				Assert.False(badArgs.Ok);
				Assert.Contains("不是合法 JSON", badArgs.Content);
				Assert.Null(await provider.ExecuteAsync("other_provider_tool", "{}", 1001L));
				AiToolExecResult missing = await provider.ExecuteAsync(prefix + "gone", "{}", 1001L);
				Assert.False(missing.Ok);
				Assert.Contains("当前不可用", missing.Content);
			});
		}
		finally
		{
			if (server != null)
			{
				((IDisposable)server).Dispose();
			}
		}
	}

	[Fact]
	public async Task SessionExpired_404_ReinitializesAndRetriesOnce()
	{
		int sessions = 0;
		int listCalls = 0;
		using MockMcpServer server = new MockMcpServer((MockRequest req) =>
		{
			switch (req.Method)
			{
			case "initialize":
			{
				string session = "sess-" + Interlocked.Increment(ref sessions);
				return RpcResult(req, InitResult(), session);
			}
			case "notifications/initialized":
				return new MockResponse
				{
					Status = 202
				};
			case "tools/list":
				if (Interlocked.Increment(ref listCalls) == 1)
				{
					return new MockResponse
					{
						Status = 404,
						Body = "{\"error\":\"session expired\"}"
					};
				}
				return RpcResult(req, new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "only_one" }) });
			default:
				return new MockResponse
				{
					Status = 202
				};
			}
		});
		string id = NewId();
		await WithOptionsAsync(Options(id, server.Endpoint), async () =>
		{
			List<AiToolDef> defs = new AiMcpToolProvider().GetToolDefs();
			Assert.Single(defs);
			Assert.Equal("mcp_" + id + "_only_one", defs[0].Name);
		});
		Assert.Equal(2, sessions);
		List<MockRequest> listRequests = server.Requests.Where((MockRequest r) => r.Method == "tools/list").ToList();
		Assert.Equal(2, listRequests.Count);
		Assert.Equal("sess-1", listRequests[0].Header("Mcp-Session-Id"));
		Assert.Equal("sess-2", listRequests[1].Header("Mcp-Session-Id"));
		Assert.NotEqual(listRequests[0].Body, listRequests[1].Body);
	}

	[Fact]
	public async Task ServerPermission_OverridesGlobal_AndInvalidEndpointsAreSkipped()
	{
		using MockMcpServer server = new MockMcpServer((MockRequest req) =>
		{
			if (req.Method == "initialize")
			{
				return RpcResult(req, InitResult(), "s1");
			}
			return (req.Method == "notifications/initialized") ? new MockResponse
			{
				Status = 202
			} : RpcResult(req, new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "search" }) });
		});
		string id = NewId();
		AiMcpOptions options = Options(id, server.Endpoint, "global:perm");
		options.Servers[0].Permission = "server:perm";
		options.Servers.Add(new AiMcpServerOptions
		{
			Id = "bad1",
			Endpoint = "ftp://x/mcp"
		});
		options.Servers.Add(new AiMcpServerOptions
		{
			Id = "bad2",
			Endpoint = "not-a-url"
		});
		await WithOptionsAsync(options, async () =>
		{
			List<AiToolDef> defs = new AiMcpToolProvider().GetToolDefs();
			Assert.Single(defs);
			Assert.Equal("server:perm", defs[0].Permission);
		});
	}

	[Fact]
	public async Task ServerFailure_EntersBackoff_AndReportsUnavailable()
	{
		MockMcpServer server = new MockMcpServer((MockRequest _) => new MockResponse
		{
			Status = 500,
			Body = "boom"
		});
		try
		{
			string id = NewId();
			string prefix = "mcp_" + id + "_";
			await WithOptionsAsync(Options(id, server.Endpoint), async () =>
			{
				AiMcpToolProvider provider = new AiMcpToolProvider();
				Assert.Empty(provider.GetToolDefs());
				Assert.Equal(1, server.RequestCount);
				Assert.Empty(provider.GetToolDefs());
				Assert.Equal(1, server.RequestCount);
				AiToolExecResult result = await provider.ExecuteAsync(prefix + "anything", "{}", 1L);
				Assert.False(result.Ok);
				Assert.Contains("当前不可用", result.Content);
				Assert.Equal(1, server.RequestCount);
			});
		}
		finally
		{
			if (server != null)
			{
				((IDisposable)server).Dispose();
			}
		}
	}

	[Fact]
	public async Task RequestTimeout_ReturnsEmptyToolsWithinBudget()
	{
		using MockMcpServer server = new MockMcpServer((MockRequest req) =>
		{
			if (req.Method == "initialize")
			{
				Thread.Sleep(1500);
				return RpcResult(req, InitResult(), "s1");
			}
			return new MockResponse
			{
				Status = 202
			};
		});
		string id = NewId();
		Stopwatch sw = Stopwatch.StartNew();
		await WithOptionsAsync(Options(id, server.Endpoint, null, enable: true, 1), async () =>
		{
			List<AiToolDef> defs = new AiMcpToolProvider().GetToolDefs();
			Assert.Empty(defs);
			sw.Stop();
			Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4.0), $"elapsed={sw.Elapsed}");
		});
	}
}
