using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace RestFetch;

public sealed class JsonBody<T>: IJsonBodyPayload {
	private readonly T _value;
	private byte[]? _buffer;
	private int _written;
	private bool _serialized;
	private bool _disposed;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public JsonBody(T value) {
		_value = value;
	}

	/// <summary>
	/// 接管一段已预编码的 UTF-8 JSON 字节（内容将复制到 <see cref="ArrayPool{T}.Shared"/> 租借缓冲区），
	/// 后续 <see cref="Create(JsonTypeInfo{T})"/> / <see cref="Create(JsonSerializerOptions)"/> 直接零序列化复用该缓冲。
	/// </summary>
	public JsonBody(ReadOnlySpan<byte> utf8Json) {
		_value = default!;
		var length = utf8Json.Length;
		var rented = ArrayPool<byte>.Shared.Rent(length == 0 ? 1 : length);
		utf8Json.CopyTo(rented);
		_buffer = rented;
		_written = length;
		_serialized = true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static implicit operator JsonBody<T>(T value) => new(value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	ReadOnlyMemory<byte> IJsonBodyPayload.Serialize(JsonSerializerOptions options) => Create(options);

	public ReadOnlyMemory<byte> Create(JsonTypeInfo<T> jsonTypeInfo) {
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (_serialized) {
			return _buffer.AsMemory(0, _written);
		}

		var writerOptions = CreateWriterOptions(jsonTypeInfo.Options);
		var state = JsonBodyThreadState.Acquire(writerOptions);
		try {
			JsonSerializer.Serialize(state.JsonWriter, _value, jsonTypeInfo);
			state.JsonWriter.Flush();
			_buffer = state.BufferWriter.Detach(out _written);
			_serialized = true;
			return _buffer.AsMemory(0, _written);
		} catch {
			state.BufferWriter.ResetAndReturn();
			throw;
		} finally {
			state.Release();
		}
	}

	public ReadOnlyMemory<byte> Create(JsonSerializerOptions options) {
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (_serialized) {
			return _buffer.AsMemory(0, _written);
		}

		if (options.TryGetTypeInfo<T>(out var typeInfo)) {
			return Create(typeInfo);
		}

		if (!JsonSerializer.IsReflectionEnabledByDefault) {
			ThrowHelper.ThrowAotReflectionUnavailable(typeof(T));
		}

		return CreateWithReflection(options);
	}

	[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
	[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
	private ReadOnlyMemory<byte> CreateWithReflection(JsonSerializerOptions options) {
		var writerOptions = CreateWriterOptions(options);
		var state = JsonBodyThreadState.Acquire(writerOptions);
		try {
			JsonSerializer.Serialize(state.JsonWriter, _value, options);
			state.JsonWriter.Flush();
			_buffer = state.BufferWriter.Detach(out _written);
			_serialized = true;
			return _buffer.AsMemory(0, _written);
		} catch {
			state.BufferWriter.ResetAndReturn();
			throw;
		} finally {
			state.Release();
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static JsonWriterOptions CreateWriterOptions(JsonSerializerOptions options) => new() {
		Encoder = options.Encoder,
		Indented = options.WriteIndented,
		MaxDepth = options.MaxDepth,
		IndentCharacter = options.IndentCharacter,
		IndentSize = options.IndentSize,
		NewLine = options.NewLine
	};

	public void Dispose() {
		_disposed = true;
		_serialized = false;
		_written = 0;
		var buf = Interlocked.Exchange(ref _buffer, null);
		if (buf is not null) {
			ArrayPool<byte>.Shared.Return(buf);
		}
	}
}

internal sealed class JsonBodyThreadState: IDisposable {
	[ThreadStatic]
	private static JsonBodyThreadState? t_cached;

	public readonly PooledBufferWriter BufferWriter;
	public Utf8JsonWriter JsonWriter;
	private JsonWriterOptions _writerOptions;
	private bool _inUse;
	private readonly bool _isPooled;

	private JsonBodyThreadState(bool isPooled, JsonWriterOptions writerOptions) {
		_isPooled = isPooled;
		_writerOptions = writerOptions;
		BufferWriter = new PooledBufferWriter();
		JsonWriter = new Utf8JsonWriter(BufferWriter, writerOptions);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static JsonBodyThreadState Acquire(JsonWriterOptions writerOptions) {
		var state = t_cached;
		if (state is null) {
			state = new JsonBodyThreadState(isPooled: true, writerOptions);
			t_cached = state;
			state._inUse = true;
			return state;
		}

		if (state._inUse) {
			return new JsonBodyThreadState(isPooled: false, writerOptions) { _inUse = true };
		}

		state._inUse = true;
		if (!OptionsEqual(state._writerOptions, writerOptions)) {
			state.JsonWriter.Dispose();
			state._writerOptions = writerOptions;
			state.JsonWriter = new Utf8JsonWriter(state.BufferWriter, writerOptions);
		} else {
			state.JsonWriter.Reset(state.BufferWriter);
		}

		return state;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool OptionsEqual(in JsonWriterOptions left, in JsonWriterOptions right)
		=> ReferenceEquals(left.Encoder, right.Encoder)
			&& left.Indented == right.Indented
			&& left.MaxDepth == right.MaxDepth
			&& left.IndentCharacter == right.IndentCharacter
			&& left.IndentSize == right.IndentSize
			&& string.Equals(left.NewLine, right.NewLine, StringComparison.Ordinal);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Release() {
		if (_isPooled) {
			JsonWriter.Reset(NullBufferWriter.Instance);
			_inUse = false;
		} else {
			Dispose();
		}
	}

	public void Dispose() {
		BufferWriter.ResetAndReturn();
		JsonWriter.Dispose();
	}

	private sealed class NullBufferWriter: IBufferWriter<byte> {
		public static readonly NullBufferWriter Instance = new();
		public void Advance(int count) { }
		public Memory<byte> GetMemory(int sizeHint = 0) => Memory<byte>.Empty;
		public Span<byte> GetSpan(int sizeHint = 0) => Span<byte>.Empty;
	}

	internal sealed class PooledBufferWriter: IBufferWriter<byte> {
		private byte[]? _buffer;
		private int _index;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public void Advance(int count) => _index += count;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public Memory<byte> GetMemory(int sizeHint = 0) {
			EnsureCapacity(sizeHint);
			return _buffer.AsMemory(_index);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public Span<byte> GetSpan(int sizeHint = 0) {
			EnsureCapacity(sizeHint);
			return _buffer.AsSpan(_index);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public byte[] Detach(out int written) {
			written = _index;
			var buf = _buffer ?? ArrayPool<byte>.Shared.Rent(16);
			_buffer = null;
			_index = 0;
			return buf;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public void ResetAndReturn() {
			var buf = _buffer;
			_buffer = null;
			_index = 0;
			if (buf is not null) {
				ArrayPool<byte>.Shared.Return(buf);
			}
		}

		private void EnsureCapacity(int sizeHint) {
			if (sizeHint <= 0) {
				sizeHint = 256;
			}

			if (_buffer is null) {
				_buffer = ArrayPool<byte>.Shared.Rent(Math.Max(256, sizeHint));
				return;
			}

			var available = _buffer.Length - _index;
			if (available >= sizeHint) {
				return;
			}

			var required = _index + sizeHint;
			var nextSize = Math.Max(_buffer.Length * 2, required);
			var nextBuffer = ArrayPool<byte>.Shared.Rent(nextSize);
			Buffer.BlockCopy(_buffer, 0, nextBuffer, 0, _index);
			ArrayPool<byte>.Shared.Return(_buffer);
			_buffer = nextBuffer;
		}
	}
}
