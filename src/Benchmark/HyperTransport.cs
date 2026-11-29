using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch.Benchmarks;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RfHeader {
	public byte* NamePtr;
	public nuint NameLen;
	public byte* ValuePtr;
	public nuint ValueLen;
}

internal static unsafe partial class HyperNative {
	private const string LibName = "restfetch_hyper";

	[LibraryImport(LibName, EntryPoint = "rf_hyper_client_create")]
	public static partial nint ClientCreate(uint workerThreads, byte http2Only);

	[LibraryImport(LibName, EntryPoint = "rf_hyper_client_destroy")]
	public static partial void ClientDestroy(nint client);

	[LibraryImport(LibName, EntryPoint = "rf_hyper_send")]
	public static partial int Send(
		nint client,
		byte methodCode,
		byte* urlPtr,
		nuint urlLen,
		RfHeader* headersPtr,
		nuint headersLen,
		byte* bodyPtr,
		nuint bodyLen,
		delegate* unmanaged[Cdecl]<nint, ushort, byte*, nuint, nint, void> callback,
		nint userState);

	[LibraryImport(LibName, EntryPoint = "rf_hyper_response_free")]
	public static partial void ResponseFree(nint responseHandle);

	[LibraryImport(LibName, EntryPoint = "rf_bench_server_start")]
	public static partial nint BenchServerStart(out ushort port);

	[LibraryImport(LibName, EntryPoint = "rf_bench_server_stop")]
	public static partial void BenchServerStop(nint server);
}

public sealed unsafe class HyperResponse: IDisposable {
	private nint _nativeHandle;
	private readonly byte* _bodyPtr;
	private readonly int _bodyLen;

	public ushort StatusCode { get; }

	public bool IsSuccessStatusCode => StatusCode is >= 200 and <= 299;

	internal HyperResponse(ushort statusCode, byte* bodyPtr, int bodyLen, nint nativeHandle) {
		StatusCode = statusCode;
		_bodyPtr = bodyPtr;
		_bodyLen = bodyLen;
		_nativeHandle = nativeHandle;
	}

	/// <summary>
	/// 零拷贝只读视图，直接指向 Rust 侧堆上固定的 Bytes 缓冲区，直到 Dispose() 释放。
	/// </summary>
	public ReadOnlySpan<byte> BodySpan => new(_bodyPtr, _bodyLen);

	public void Dispose() {
		var handle = Interlocked.Exchange(ref _nativeHandle, 0);
		if (handle != 0) {
			HyperNative.ResponseFree(handle);
		}
	}
}

public sealed class HyperRequestBody: IDisposable {
	private byte[]? _buffer;
	private readonly int _length;

	public HyperRequestBody(byte[] buffer, int length) {
		_buffer = buffer;
		_length = length;
	}

	public ReadOnlySpan<byte> Span => _buffer is null ? ReadOnlySpan<byte>.Empty : _buffer.AsSpan(0, _length);

	public void Dispose() {
		var buf = Interlocked.Exchange(ref _buffer, null);
		if (buf is not null) {
			ArrayPool<byte>.Shared.Return(buf);
		}
	}
}

public sealed class HyperJsonBodySerializer: IRequestBodySerializer<HyperRequestBody> {
	[ThreadStatic]
	private static PooledWriter? t_writer;

	[ThreadStatic]
	private static Utf8JsonWriter? t_jsonWriter;

	public static ValueTask<HyperRequestBody> Serialize<TRequestBody>(
		TRequestBody? value,
		JsonSerializerContext? jsonContext,
		ApiContext context,
		CancellationToken cancellationToken) {
		if (value is null) {
			return ValueTask.FromResult<HyperRequestBody>(null!);
		}

		if (jsonContext?.GetTypeInfo(typeof(TRequestBody)) is not System.Text.Json.Serialization.Metadata.JsonTypeInfo<TRequestBody> typeInfo) {
			throw new InvalidOperationException($"Missing JsonTypeInfo for '{typeof(TRequestBody).Name}' in provided JsonSerializerContext.");
		}

		var writer = t_writer ??= new PooledWriter();
		var jsonWriter = t_jsonWriter ??= new Utf8JsonWriter(writer);
		jsonWriter.Reset(writer);
		try {
			JsonSerializer.Serialize(jsonWriter, value, typeInfo);
			jsonWriter.Flush();
			var buf = writer.Detach(out var written);
			return ValueTask.FromResult(new HyperRequestBody(buf, written));
		} catch {
			writer.ResetAndReturn();
			throw;
		}
	}

	private sealed class PooledWriter: IBufferWriter<byte> {
		private byte[]? _buf;
		private int _pos;

		public void Advance(int count) => _pos += count;

		public Memory<byte> GetMemory(int sizeHint = 0) {
			Ensure(sizeHint);
			return _buf.AsMemory(_pos);
		}

		public Span<byte> GetSpan(int sizeHint = 0) {
			Ensure(sizeHint);
			return _buf.AsSpan(_pos);
		}

		public byte[] Detach(out int written) {
			written = _pos;
			var buf = _buf ?? ArrayPool<byte>.Shared.Rent(64);
			_buf = null;
			_pos = 0;
			return buf;
		}

		public void ResetAndReturn() {
			var buf = _buf;
			_buf = null;
			_pos = 0;
			if (buf is not null) {
				ArrayPool<byte>.Shared.Return(buf);
			}
		}

		private void Ensure(int sizeHint) {
			var need = Math.Max(sizeHint, 256);
			if (_buf is null) {
				_buf = ArrayPool<byte>.Shared.Rent(need);
				return;
			}

			if (_buf.Length - _pos >= need) {
				return;
			}

			var next = ArrayPool<byte>.Shared.Rent(Math.Max(_buf.Length * 2, _pos + need));
			Buffer.BlockCopy(_buf, 0, next, 0, _pos);
			ArrayPool<byte>.Shared.Return(_buf);
			_buf = next;
		}
	}
}

public sealed class HyperJsonResponseDeserializer: IResponseBodyDeserializer<HyperResponse> {
	public static Task<TReturn?> Parse<TReturn>(
		HyperResponse resp,
		ApiContext context,
		JsonSerializerContext? jsonContext,
		CancellationToken cancellationToken) {
		var span = resp.BodySpan;
		if (span.Length == 0 || resp.StatusCode == 204) {
			return Task.FromResult<TReturn?>(default);
		}

		if (jsonContext?.GetTypeInfo(typeof(TReturn)) is not System.Text.Json.Serialization.Metadata.JsonTypeInfo<TReturn> typeInfo) {
			throw new InvalidOperationException($"Missing JsonTypeInfo for '{typeof(TReturn).Name}' in provided JsonSerializerContext.");
		}

		// 零拷贝：直接在 Rust 原生 Bytes 内存切片上执行 STJ 源生成反序列化，无 Stream、无中间托管缓冲
		var result = JsonSerializer.Deserialize(span, typeInfo);
		return Task.FromResult(result);
	}
}

public sealed class HyperExceptionFactory: IExceptionFactory<HyperResponse> {
	public static ValueTask<Exception?> CreateException(
		HyperResponse resp,
		ApiContext context,
		CancellationToken token) {
		if (resp.IsSuccessStatusCode) {
			return ValueTask.FromResult<Exception?>(null);
		}

		return ValueTask.FromResult<Exception?>(
			new HttpRequestException($"Hyper HTTP error {(int)resp.StatusCode} for {context.Url}"));
	}
}

public sealed unsafe class HyperProxy: IHttpClientProxy<HyperProxy, HyperResponse> {
	private nint _clientHandle;

	public string? BaseAddress { get; set; }

	public object? Options { get; init; }

	public HyperProxy(uint workerThreads = 2, bool http2Only = false) {
		_clientHandle = HyperNative.ClientCreate(workerThreads, http2Only ? (byte)1 : (byte)0);
		if (_clientHandle == 0) {
			throw new InvalidOperationException("Failed to initialize native restfetch_hyper client.");
		}
	}

	public static HyperProxy Create(string? baseAddress)
		=> new() { BaseAddress = baseAddress };

	public Task<HyperResponse> SendAsync<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token) {
		var client = Volatile.Read(ref _clientHandle);
		ObjectDisposedException.ThrowIf(client == 0, this);

		var url = context.Url;
		var methodCode = MapMethodCode(context.HttpMethod);

		// 小 URL 走栈上 UTF-8 编码（零堆分配），大 URL 走 ArrayPool
		var maxUrlBytes = Encoding.UTF8.GetMaxByteCount(url.Length);
		byte[]? rentedUrl = null;
		Span<byte> urlBuf = maxUrlBytes <= 512
			? stackalloc byte[512]
			: (rentedUrl = ArrayPool<byte>.Shared.Rent(maxUrlBytes));

		var tcs = new TaskCompletionSource<HyperResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
		var gcHandle = GCHandle.Alloc(tcs);

		try {
			var urlLen = Encoding.UTF8.GetBytes(url, urlBuf);

			// 固定 body（若是 POST/PUT HyperRequestBody）
			var bodySpan = body is HyperRequestBody hyperBody
				? hyperBody.Span
				: ReadOnlySpan<byte>.Empty;

			// 编码静态/动态 Header（POC 中大多数请求为 0~4 个短头，使用单块栈/池化连续 UTF-8 缓冲）
			var headerCount = context.Headers?.Count ?? 0;
			var hasBody = !bodySpan.IsEmpty;
			var totalHeaders = headerCount + (hasBody ? 1 : 0);

			byte[]? rentedHeaderBuf = null;
			Span<byte> headerUtf8 = totalHeaders == 0
				? Span<byte>.Empty
				: (totalHeaders <= 8 ? stackalloc byte[512] : (rentedHeaderBuf = ArrayPool<byte>.Shared.Rent(4096)));

			Span<RfHeader> headerStructs = totalHeaders == 0
				? Span<RfHeader>.Empty
				: stackalloc RfHeader[Math.Min(totalHeaders, 16)];

			try {
				fixed (byte* urlPtr = urlBuf)
				fixed (byte* bodyPtr = bodySpan)
				fixed (byte* hdrDataBase = headerUtf8)
				fixed (RfHeader* hdrStructPtr = headerStructs) {
					var writtenHeaders = 0;
					var cursor = 0;

					if (hasBody && writtenHeaders < headerStructs.Length) {
						WriteHeader(hdrDataBase, headerUtf8, ref cursor, hdrStructPtr, ref writtenHeaders, "content-type"u8, "application/json; charset=utf-8"u8);
					}

					if (context.Headers is { Count: > 0 } headers) {
						foreach (var h in headers) {
							if (writtenHeaders >= headerStructs.Length) {
								break;
							}

							var kMax = Encoding.UTF8.GetMaxByteCount(h.Key.Length);
							var vMax = Encoding.UTF8.GetMaxByteCount(h.Value.Length);
							if (cursor + kMax + vMax > headerUtf8.Length) {
								break;
							}

							var kStart = cursor;
							var kLen = Encoding.UTF8.GetBytes(h.Key, headerUtf8[cursor..]);
							cursor += kLen;
							var vStart = cursor;
							var vLen = Encoding.UTF8.GetBytes(h.Value, headerUtf8[cursor..]);
							cursor += vLen;

							hdrStructPtr[writtenHeaders++] = new RfHeader {
								NamePtr = hdrDataBase + kStart,
								NameLen = (nuint)kLen,
								ValuePtr = hdrDataBase + vStart,
								ValueLen = (nuint)vLen
							};
						}
					}

					var rc = HyperNative.Send(
						client,
						methodCode,
						urlPtr,
						(nuint)urlLen,
						writtenHeaders > 0 ? hdrStructPtr : null,
						(nuint)writtenHeaders,
						hasBody ? bodyPtr : null,
						(nuint)bodySpan.Length,
						&OnCompleted,
						GCHandle.ToIntPtr(gcHandle));

					if (rc != 0) {
						gcHandle.Free();
						tcs.SetException(new HttpRequestException($"rf_hyper_send failed with code {rc}"));
					}
				}
			} finally {
				if (rentedHeaderBuf is not null) {
					ArrayPool<byte>.Shared.Return(rentedHeaderBuf);
				}
			}
		} catch {
			if (gcHandle.IsAllocated) {
				gcHandle.Free();
			}
			throw;
		} finally {
			if (rentedUrl is not null) {
				ArrayPool<byte>.Shared.Return(rentedUrl);
			}
		}

		return tcs.Task;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static void WriteHeader(
		byte* basePtr,
		Span<byte> buf,
		ref int cursor,
		RfHeader* structs,
		ref int count,
		ReadOnlySpan<byte> name,
		ReadOnlySpan<byte> value) {
		var kStart = cursor;
		name.CopyTo(buf[cursor..]);
		cursor += name.Length;
		var vStart = cursor;
		value.CopyTo(buf[cursor..]);
		cursor += value.Length;
		structs[count++] = new RfHeader {
			NamePtr = basePtr + kStart,
			NameLen = (nuint)name.Length,
			ValuePtr = basePtr + vStart,
			ValueLen = (nuint)value.Length
		};
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	private static void OnCompleted(nint userState, ushort statusCode, byte* bodyPtr, nuint bodyLen, nint responseHandle) {
		var handle = GCHandle.FromIntPtr(userState);
		var tcs = (TaskCompletionSource<HyperResponse>)handle.Target!;
		handle.Free();

		if (statusCode == 0) {
			var errMsg = bodyPtr is not null && bodyLen > 0
				? Encoding.UTF8.GetString(bodyPtr, checked((int)bodyLen))
				: "Unknown native Hyper transport error";
			tcs.TrySetException(new HttpRequestException(errMsg));
			return;
		}

		tcs.TrySetResult(new HyperResponse(statusCode, bodyPtr, checked((int)bodyLen), responseHandle));
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static byte MapMethodCode(HttpMethod method) {
		if (ReferenceEquals(method, HttpMethod.Get)) return 0;
		if (ReferenceEquals(method, HttpMethod.Post)) return 1;
		if (ReferenceEquals(method, HttpMethod.Put)) return 2;
		if (ReferenceEquals(method, HttpMethod.Delete)) return 3;
		if (ReferenceEquals(method, HttpMethod.Patch)) return 4;
		if (ReferenceEquals(method, HttpMethod.Head)) return 5;
		if (ReferenceEquals(method, HttpMethod.Options)) return 6;
		return 0;
	}

	public void Dispose() {
		var handle = Interlocked.Exchange(ref _clientHandle, 0);
		if (handle != 0) {
			HyperNative.ClientDestroy(handle);
		}
	}
}

internal sealed class NativeBenchServer: IDisposable {
	private nint _handle;

	public ushort Port { get; }

	public string BaseAddress => $"http://127.0.0.1:{Port}";

	public NativeBenchServer() {
		_handle = HyperNative.BenchServerStart(out var port);
		if (_handle == 0 || port == 0) {
			throw new InvalidOperationException("Failed to start native Rust Hyper loopback benchmark server.");
		}

		Port = port;
	}

	public void Dispose() {
		var h = Interlocked.Exchange(ref _handle, 0);
		if (h != 0) {
			HyperNative.BenchServerStop(h);
		}
	}
}
