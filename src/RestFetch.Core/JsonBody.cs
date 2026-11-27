using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace RestFetch;

public sealed class JsonBody<T>(T value): IDisposable {
	private readonly T _value = value;
	private byte[]? _buffer;
	private int _written;
	private bool _serialized;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static implicit operator JsonBody<T>(T value) => new(value);

	public ReadOnlyMemory<byte> Create(JsonTypeInfo<T> jsonTypeInfo) {
		if (_serialized) {
			return _buffer.AsMemory(0, _written);
		}

		var writer = new PooledBufferWriter();
		try {
			using (var jsonWriter = new Utf8JsonWriter(writer)) {
				JsonSerializer.Serialize(jsonWriter, _value, jsonTypeInfo);
			}

			_buffer = writer.Detach(out _written);
			_serialized = true;
			return _buffer.AsMemory(0, _written);
		} catch {
			writer.Dispose();
			throw;
		}
	}

	public ReadOnlyMemory<byte> Create(JsonSerializerOptions options) {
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
		var writer = new PooledBufferWriter();
		try {
			using (var jsonWriter = new Utf8JsonWriter(writer)) {
				JsonSerializer.Serialize(jsonWriter, _value, options);
			}

			_buffer = writer.Detach(out _written);
			_serialized = true;
			return _buffer.AsMemory(0, _written);
		} catch {
			writer.Dispose();
			throw;
		}
	}

	public void Dispose() {
		var buf = Interlocked.Exchange(ref _buffer, null);
		if (buf is not null) {
			ArrayPool<byte>.Shared.Return(buf);
		}
	}

	private sealed class PooledBufferWriter: IBufferWriter<byte>, IDisposable {
		private byte[]? _buffer;
		private int _index;

		public void Advance(int count) => _index += count;

		public Memory<byte> GetMemory(int sizeHint = 0) {
			EnsureCapacity(sizeHint);
			return _buffer.AsMemory(_index);
		}

		public Span<byte> GetSpan(int sizeHint = 0) {
			EnsureCapacity(sizeHint);
			return _buffer.AsSpan(_index);
		}

		public byte[] Detach(out int written) {
			written = _index;
			var buf = _buffer ?? ArrayPool<byte>.Shared.Rent(16);
			_buffer = null;
			_index = 0;
			return buf;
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

		public void Dispose() {
			var buf = _buffer;
			if (buf is not null) {
				_buffer = null;
				ArrayPool<byte>.Shared.Return(buf);
			}
		}
	}
}
