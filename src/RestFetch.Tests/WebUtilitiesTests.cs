using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using RestFetch.WebUtilities;

using Xunit;

namespace RestFetch.Tests;

public sealed record SsePayload(int Id, string Text);

[JsonSerializable(typeof(SsePayload))]
public sealed partial class SsePayloadContext: JsonSerializerContext;

public sealed class WebUtilitiesTests {
	[Fact]
	public void QueryStringParseAndTryParseWorkWithoutUndefinedBehavior() {
		var parsed = QueryString.Parse("a=1&b=hello%20world&a=2");
		Assert.IsType<QueryString>(parsed);
		Assert.Equal(["1", "2"], parsed["a"]);

		Assert.True(QueryString.TryParse("x=42&y=ok", out var parsed2));
		Assert.NotNull(parsed2);
		Assert.Equal(["42"], parsed2!["x"]);
		Assert.Equal(["ok"], parsed2["y"]);
	}

	[Fact]
	public void QueryStringAppenderWritesPrimitivesStringsAndLongValues() {
		var writer = new QueryStringBuilderWriter();
		try {
			QueryStringSerializerHelper.Append<QueryString, int, QueryStringBuilderWriter>(ref writer, "id".AsSpan(), 42);
			writer.AppendRaw('&');
			QueryStringSerializerHelper.Append<QueryString, string, QueryStringBuilderWriter>(ref writer, "name".AsSpan(), "a b&c=1");
			writer.AppendRaw('&');
			QueryStringSerializerHelper.Append<QueryString, bool, QueryStringBuilderWriter>(ref writer, "ok".AsSpan(), true);
			writer.AppendRaw('&');
			QueryStringSerializerHelper.Append<QueryString, int, QueryStringBuilderWriter>(ref writer, ReadOnlySpan<char>.Empty, 99);
			Assert.Equal("id=42&name=a%20b%26c%3D1&ok=1&99", writer.ToString());
		} finally {
			writer.Dispose();
		}

		// 验证超过 256 字符时走 ArrayPool 慢路径
		var longText = new string(' ', 120);
		var writer2 = new QueryStringBuilderWriter();
		try {
			QueryStringSerializerHelper.Append<QueryString, string, QueryStringBuilderWriter>(ref writer2, "q".AsSpan(), longText);
			var result = writer2.ToString();
			Assert.StartsWith("q=%20%20", result, StringComparison.Ordinal);
			Assert.Equal(2 + 120 * 3, result.Length);
		} finally {
			writer2.Dispose();
		}

		// 验证 CJK 多字节字符(每 UTF-16 字符最多展开 9 字符)以及代理对 Emoji 的 Span 编码与解码闭环
		var cjk = "中文测试🎉a&b=1";
		var spanEncoded = UrlHelper.EncodeURIComponent(cjk.AsSpan());
		Assert.Equal(UrlHelper.EncodeURIComponent(cjk), spanEncoded);
		Assert.Equal(cjk, UrlHelper.DecodeURIComponent(spanEncoded));
		Assert.Equal(cjk, UrlHelper.DecodeURIComponent(spanEncoded.AsSpan()));
		Assert.Equal("100%ZZ%2", UrlHelper.DecodeURIComponent("100%ZZ%2"));

		var writer3 = new QueryStringBuilderWriter();
		try {
			QueryStringSerializerHelper.Append<QueryString, string, QueryStringBuilderWriter>(ref writer3, "kw".AsSpan(), cjk);
			Assert.Equal("kw=" + spanEncoded, writer3.ToString());
		} finally {
			writer3.Dispose();
		}
	}

	[Fact]
	public async Task SseParserHandlesMultilineDataBomCrLfAndMetadataPersistence() {
		var raw = "\uFEFF: keep-alive\r\nid: 10\r\nevent: msg\r\nretry: 1500\r\ndata: line1\r\ndata:  line2\r\n\r\ndata: second\n\nid: bad\0id\rretry: notnum\rdata: third\r\r";
		using var stream = new ChunkedStream(Encoding.UTF8.GetBytes(raw), chunkSize: 3);

		var events = new List<SseEvent>();
		await foreach (var res in SseEventParser.ParseEventsAsync(stream, TestContext.Current.CancellationToken).ConfigureAwait(false)) {
			Assert.True(res.IsSuccess);
			events.Add(res.Value);
		}

		Assert.Equal(3, events.Count);

		Assert.Equal("10", events[0].Id);
		Assert.Equal("msg", events[0].Event);
		Assert.Equal(TimeSpan.FromMilliseconds(1500), events[0].Retry);
		Assert.Equal("line1\n line2", events[0].Data);

		// event 只对当前消息有效, id 与 retry 按规范跨消息保留
		Assert.Equal("10", events[1].Id);
		Assert.Null(events[1].Event);
		Assert.Equal(TimeSpan.FromMilliseconds(1500), events[1].Retry);
		Assert.Equal("second", events[1].Data);

		// 含 \0 的 id 与非数字 retry 被忽略
		Assert.Equal("10", events[2].Id);
		Assert.Equal(TimeSpan.FromMilliseconds(1500), events[2].Retry);
		Assert.Equal("third", events[2].Data);
	}

	[Fact]
	public async Task SseParserMapsJsonTypeInfoAndIsolatesPerEventErrors() {
		var raw = "data: {\"Id\":1,\"Text\":\"ok\"}\n\ndata: {broken json\n\ndata: {\"Id\":2,\"Text\":\"after\"}\n\n";
		using var stream = new ChunkedStream(Encoding.UTF8.GetBytes(raw), chunkSize: 5);

		var results = new List<SseEventResult<SseEvent<SsePayload?>>>();
		await foreach (var res in SseEventParser.ParseEventsAsync<SsePayload?, JsonTypeInfoSseDataMapper<SsePayload>>(stream, new(SsePayloadContext.Default.SsePayload), TestContext.Current.CancellationToken).ConfigureAwait(false)) {
			results.Add(res);
		}

		Assert.Equal(3, results.Count);
		Assert.True(results[0].IsSuccess);
		Assert.Equal(1, results[0].Value.Data!.Id);
		Assert.True(results[1].IsError);
		Assert.IsType<JsonException>(results[1].Error);
		Assert.True(results[2].IsSuccess);
		Assert.Equal(2, results[2].Value.Data!.Id);
	}

	[Fact]
	public async Task SseParserMapsJsonNodeJsonDocumentAndSseItem() {
		var raw = "id: e1\nevent: update\nretry: 500\ndata: {\"k\":\"v\"}\n\n";
		using var s1 = new MemoryStream(Encoding.UTF8.GetBytes(raw));
		await foreach (var item in SseEventParser.ParseSseItemsAsync<JsonNode?, JsonNodeSseDataMapper>(s1, default, TestContext.Current.CancellationToken).ConfigureAwait(false)) {
			Assert.True(item.IsSuccess);
			Assert.Equal("e1", item.Value.EventId);
			Assert.Equal("update", item.Value.EventType);
			Assert.Equal(TimeSpan.FromMilliseconds(500), item.Value.ReconnectionInterval);
			Assert.Equal("v", item.Value.Data!["k"]!.GetValue<string>());
		}

		using var s2 = new MemoryStream(Encoding.UTF8.GetBytes(raw));
		await foreach (var item in SseEventParser.ParseDataAsync<JsonDocument, JsonDocumentSseDataMapper>(s2, default, TestContext.Current.CancellationToken).ConfigureAwait(false)) {
			Assert.True(item.IsSuccess);
			using var doc = item.Value;
			Assert.Equal("v", doc.RootElement.GetProperty("k").GetString());
		}
	}

	[Fact]
	public async Task SseParserPropagatesCancellationInsteadOfSwallowing() {
		var pipe = new Pipe();
		using var cts = new CancellationTokenSource();
		cts.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
			await foreach (var _ in SseEventParser.ParseDataAsync<string, StringSseDataMapper>(pipe.Reader, default, cts.Token).ConfigureAwait(false)) {
			}
		});
	}

	private sealed class ChunkedStream(byte[] data, int chunkSize): Stream {
		private int _pos;

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => data.Length;
		public override long Position { get => _pos; set => throw new NotSupportedException(); }
		public override void Flush() { }
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override int Read(byte[] buffer, int offset, int count) {
			if (_pos >= data.Length) return 0;
			var toRead = Math.Min(Math.Min(count, chunkSize), data.Length - _pos);
			Buffer.BlockCopy(data, _pos, buffer, offset, toRead);
			_pos += toRead;
			return toRead;
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
			cancellationToken.ThrowIfCancellationRequested();
			if (_pos >= data.Length) return ValueTask.FromResult(0);
			var toRead = Math.Min(Math.Min(buffer.Length, chunkSize), data.Length - _pos);
			data.AsSpan(_pos, toRead).CopyTo(buffer.Span);
			_pos += toRead;
			return ValueTask.FromResult(toRead);
		}
	}
}
