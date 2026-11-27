using System.Buffers;
using System.IO.Pipelines;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;

namespace RestFetch.WebUtilities;

public static class SseEventParser {
	private static readonly ReadOnlyMemory<byte> s_newlineSegment = new byte[] { (byte)'\n' };

	public static IAsyncEnumerable<SseEventResult<T>> ParseDataAsync<T, TMapper>(
		Stream stream,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseCoreAsync<T, T, TMapper>(stream, mapper, static (id, ev, retry, data) => data, cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseEvent<T>>> ParseEventsAsync<T, TMapper>(
		Stream stream,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseCoreAsync<T, SseEvent<T>, TMapper>(stream, mapper, static (id, ev, retry, data) => new SseEvent<T>(id, ev, retry, data), cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseEvent>> ParseEventsAsync(
		Stream stream,
		CancellationToken cancellationToken = default)
		=> ParseCoreAsync<string, SseEvent, StringSseDataMapper>(stream, default, static (id, ev, retry, data) => new SseEvent(id, ev, retry, data), cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseItem<T>>> ParseSseItemsAsync<T, TMapper>(
		Stream stream,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseCoreAsync<T, SseItem<T>, TMapper>(stream, mapper, static (id, ev, retry, data) => new SseItem<T>(data, ev) {
			EventId = id,
			ReconnectionInterval = retry
		}, cancellationToken);

	public static IAsyncEnumerable<SseEventResult<T>> ParseDataAsync<T, TMapper>(
		PipeReader reader,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseReaderCoreAsync<T, T, TMapper>(reader, mapper, static (id, ev, retry, data) => data, cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseEvent<T>>> ParseEventsAsync<T, TMapper>(
		PipeReader reader,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseReaderCoreAsync<T, SseEvent<T>, TMapper>(reader, mapper, static (id, ev, retry, data) => new SseEvent<T>(id, ev, retry, data), cancellationToken);

	private static async IAsyncEnumerable<SseEventResult<TResult>> ParseCoreAsync<TData, TResult, TMapper>(
		Stream stream,
		TMapper mapper,
		Func<string?, string?, TimeSpan?, TData, TResult> projector,
		[EnumeratorCancellation] CancellationToken cancellationToken)
		where TMapper: struct, ISseDataMapper<TData> {
		var reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
		try {
			await foreach (var item in ParseReaderCoreAsync(reader, mapper, projector, cancellationToken).ConfigureAwait(false)) {
				yield return item;
			}
		} finally {
			await reader.CompleteAsync().ConfigureAwait(false);
		}
	}

	private static async IAsyncEnumerable<SseEventResult<TResult>> ParseReaderCoreAsync<TData, TResult, TMapper>(
		PipeReader reader,
		TMapper mapper,
		Func<string?, string?, TimeSpan?, TData, TResult> projector,
		[EnumeratorCancellation] CancellationToken cancellationToken)
		where TMapper: struct, ISseDataMapper<TData> {
		var dataRanges = new List<(long Offset, long Length)>(4);
		var hasData = false;
		var checkedBom = false;
		string? lastEventId = null;
		string? currentEvent = null;
		TimeSpan? retry = null;
		long pendingBytes = 0;

		while (true) {
			var result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
			var buffer = result.Buffer;

			if (!checkedBom) {
				if (buffer.Length >= 3) {
					checkedBom = true;
					if (HasUtf8Bom(in buffer)) {
						buffer = buffer.Slice(3);
						reader.AdvanceTo(buffer.Start, buffer.Start);
						continue;
					}
				} else if (result.IsCompleted) {
					checkedBom = true;
				} else {
					reader.AdvanceTo(buffer.Start, buffer.End);
					continue;
				}
			}

			var consumed = buffer.Start;

			while (true) {
				var remaining = buffer.Slice(pendingBytes);
				if (!TryReadLine(in remaining, result.IsCompleted, out var lineLength, out var newlineLength)) {
					break;
				}

				var lineOffset = pendingBytes;
				pendingBytes += lineLength + newlineLength;

				if (lineLength == 0) {
					if (hasData) {
						var eventResult = DispatchEvent(in buffer, dataRanges, lastEventId, currentEvent, retry, mapper, projector);
						dataRanges.Clear();
						hasData = false;
						currentEvent = null;

						// 将当前已分发事件从管道缓冲区释放
						buffer = buffer.Slice(pendingBytes);
						consumed = buffer.Start;
						pendingBytes = 0;

						yield return eventResult;
					} else {
						currentEvent = null;
						buffer = buffer.Slice(pendingBytes);
						consumed = buffer.Start;
						pendingBytes = 0;
					}

					continue;
				}

				ProcessLine(in buffer, lineOffset, lineLength, dataRanges, ref hasData, ref lastEventId, ref currentEvent, ref retry);
			}

			reader.AdvanceTo(consumed, buffer.End);

			if (result.IsCompleted) {
				break;
			}
		}
	}

	private static bool HasUtf8Bom(in ReadOnlySequence<byte> buffer) {
		Span<byte> bom = stackalloc byte[3];
		buffer.Slice(0, 3).CopyTo(bom);
		return bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF;
	}

	private static bool TryReadLine(in ReadOnlySequence<byte> sequence, bool isCompleted, out long lineLength, out int newlineLength) {
		var reader = new SequenceReader<byte>(sequence);
		while (reader.TryRead(out var b)) {
			if (b == (byte)'\n') {
				lineLength = reader.Consumed - 1;
				newlineLength = 1;
				return true;
			}

			if (b == (byte)'\r') {
				if (reader.TryPeek(out var next)) {
					lineLength = reader.Consumed - 1;
					newlineLength = next == (byte)'\n' ? 2 : 1;
					return true;
				}

				if (isCompleted) {
					lineLength = reader.Consumed - 1;
					newlineLength = 1;
					return true;
				}

				// 末尾刚好是 '\r', 等下一批字节确认是 '\r\n' 还是独立 '\r'
				lineLength = 0;
				newlineLength = 0;
				return false;
			}
		}

		lineLength = 0;
		newlineLength = 0;
		return false;
	}

	private static void ProcessLine(
		in ReadOnlySequence<byte> buffer,
		long lineOffset,
		long lineLength,
		List<(long Offset, long Length)> dataRanges,
		ref bool hasData,
		ref string? lastEventId,
		ref string? currentEvent,
		ref TimeSpan? retry) {
		var line = buffer.Slice(lineOffset, lineLength);
		var reader = new SequenceReader<byte>(line);

		if (!reader.TryPeek(out var firstByte) || firstByte == (byte)':') {
			return;
		}

		long colonIndex = -1;
		while (reader.TryRead(out var b)) {
			if (b == (byte)':') {
				colonIndex = reader.Consumed - 1;
				break;
			}
		}

		ReadOnlySequence<byte> fieldSeq;
		long valueOffset;
		long valueLength;
		if (colonIndex >= 0) {
			fieldSeq = line.Slice(0, colonIndex);
			valueOffset = lineOffset + colonIndex + 1;
			valueLength = lineLength - colonIndex - 1;

			if (valueLength > 0) {
				var firstValByte = buffer.Slice(valueOffset, 1).FirstSpan[0];
				if (firstValByte == (byte)' ') {
					++valueOffset;
					--valueLength;
				}
			}
		} else {
			fieldSeq = line;
			valueOffset = lineOffset + lineLength;
			valueLength = 0;
		}

		if (FieldEquals(in fieldSeq, "data"u8)) {
			dataRanges.Add((valueOffset, valueLength));
			hasData = true;
		} else if (FieldEquals(in fieldSeq, "event"u8)) {
			currentEvent = DecodeUtf8(buffer.Slice(valueOffset, valueLength));
		} else if (FieldEquals(in fieldSeq, "id"u8)) {
			var idSeq = buffer.Slice(valueOffset, valueLength);
			if (!ContainsNullByte(in idSeq)) {
				lastEventId = DecodeUtf8(in idSeq);
			}
		} else if (FieldEquals(in fieldSeq, "retry"u8)) {
			if (TryParseAsciiMilliseconds(buffer.Slice(valueOffset, valueLength), out var ms)) {
				retry = TimeSpan.FromMilliseconds(ms);
			}
		}
	}

	private static SseEventResult<TResult> DispatchEvent<TData, TResult, TMapper>(
		in ReadOnlySequence<byte> buffer,
		List<(long Offset, long Length)> dataRanges,
		string? lastEventId,
		string? currentEvent,
		TimeSpan? retry,
		TMapper mapper,
		Func<string?, string?, TimeSpan?, TData, TResult> projector)
		where TMapper: struct, ISseDataMapper<TData> {
		var payload = BuildPayloadSequence(in buffer, dataRanges);
		try {
			var mapped = mapper.Map(in payload);
			return SseEventResult<TResult>.Ok(projector(lastEventId, currentEvent, retry, mapped));
		} catch (Exception ex) when (ex is not OperationCanceledException) {
			return SseEventResult<TResult>.Fail(ex);
		}
	}

	private static ReadOnlySequence<byte> BuildPayloadSequence(in ReadOnlySequence<byte> buffer, List<(long Offset, long Length)> dataRanges) {
		if (dataRanges.Count == 1) {
			var (offset, length) = dataRanges[0];
			return buffer.Slice(offset, length);
		}

		ChainedSegment? first = null;
		ChainedSegment? current = null;

		for (var i = 0; i < dataRanges.Count; ++i) {
			if (i > 0) {
				AppendMemory(s_newlineSegment, ref first, ref current);
			}

			var (offset, length) = dataRanges[i];
			if (length == 0) {
				continue;
			}

			var slice = buffer.Slice(offset, length);
			foreach (var mem in slice) {
				if (!mem.IsEmpty) {
					AppendMemory(mem, ref first, ref current);
				}
			}
		}

		if (first is null || current is null) {
			return ReadOnlySequence<byte>.Empty;
		}

		return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static void AppendMemory(ReadOnlyMemory<byte> memory, ref ChainedSegment? first, ref ChainedSegment? current) {
		if (first is null) {
			first = new ChainedSegment(memory);
			current = first;
		} else {
			current = current!.Append(memory);
		}
	}

	private static bool FieldEquals(in ReadOnlySequence<byte> seq, ReadOnlySpan<byte> expected) {
		if (seq.Length != expected.Length) {
			return false;
		}

		if (seq.IsSingleSegment) {
			return seq.FirstSpan.SequenceEqual(expected);
		}

		Span<byte> temp = stackalloc byte[8];
		if (expected.Length > temp.Length) {
			return false;
		}

		seq.CopyTo(temp);
		return temp[..expected.Length].SequenceEqual(expected);
	}

	private static bool ContainsNullByte(in ReadOnlySequence<byte> seq) {
		foreach (var mem in seq) {
			if (mem.Span.IndexOf((byte)0) >= 0) {
				return true;
			}
		}

		return false;
	}

	private static bool TryParseAsciiMilliseconds(ReadOnlySequence<byte> seq, out long milliseconds) {
		milliseconds = 0;
		if (seq.IsEmpty) {
			return false;
		}

		long value = 0;
		var reader = new SequenceReader<byte>(seq);
		while (reader.TryRead(out var b)) {
			if (b < (byte)'0' || b > (byte)'9') {
				return false;
			}

			var digit = b - (byte)'0';
			if (value > (long.MaxValue - digit) / 10) {
				return false;
			}

			value = value * 10 + digit;
		}

		milliseconds = value;
		return true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static string DecodeUtf8(in ReadOnlySequence<byte> seq)
		=> seq.IsEmpty ? string.Empty : Encoding.UTF8.GetString(seq);

	private sealed class ChainedSegment: ReadOnlySequenceSegment<byte> {
		public ChainedSegment(ReadOnlyMemory<byte> memory) {
			Memory = memory;
		}

		public ChainedSegment Append(ReadOnlyMemory<byte> memory) {
			var next = new ChainedSegment(memory) {
				RunningIndex = RunningIndex + Memory.Length
			};
			Next = next;
			return next;
		}
	}
}
