using System.Buffers;
using System.IO.Pipelines;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;

namespace RestFetch.WebUtilities;

public static class SseEventParser {
	private static readonly ReadOnlyMemory<byte> s_newlineSegment = new byte[] { (byte)'\n' };

	private interface ISseProjector<in TData, out TResult> {
		TResult Project(string? id, string? eventType, TimeSpan? retry, TData data);
	}

	private readonly struct IdentityProjector<T>: ISseProjector<T, T> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public T Project(string? id, string? eventType, TimeSpan? retry, T data) => data;
	}

	private readonly struct SseEventProjector<T>: ISseProjector<T, SseEvent<T>> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public SseEvent<T> Project(string? id, string? eventType, TimeSpan? retry, T data)
			=> new(id, eventType, retry, data);
	}

	private readonly struct StringSseEventProjector: ISseProjector<string, SseEvent> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public SseEvent Project(string? id, string? eventType, TimeSpan? retry, string data)
			=> new(id, eventType, retry, data);
	}

	private readonly struct SseItemProjector<T>: ISseProjector<T, SseItem<T>> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public SseItem<T> Project(string? id, string? eventType, TimeSpan? retry, T data)
			=> new(data, eventType) {
				EventId = id,
				ReconnectionInterval = retry
			};
	}

	public static IAsyncEnumerable<SseEventResult<T>> ParseDataAsync<T, TMapper>(
		Stream stream,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseDataAsync<T, TMapper>(stream, mapper, leaveOpen: true, cancellationToken);

	public static IAsyncEnumerable<SseEventResult<T>> ParseDataAsync<T, TMapper>(
		Stream stream,
		TMapper mapper,
		bool leaveOpen,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseCoreAsync<T, T, TMapper, IdentityProjector<T>>(
			PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: leaveOpen)),
			completeReader: true,
			mapper,
			default,
			cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseEvent<T>>> ParseEventsAsync<T, TMapper>(
		Stream stream,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseEventsAsync<T, TMapper>(stream, mapper, leaveOpen: true, cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseEvent<T>>> ParseEventsAsync<T, TMapper>(
		Stream stream,
		TMapper mapper,
		bool leaveOpen,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseCoreAsync<T, SseEvent<T>, TMapper, SseEventProjector<T>>(
			PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: leaveOpen)),
			completeReader: true,
			mapper,
			default,
			cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseEvent>> ParseEventsAsync(
		Stream stream,
		CancellationToken cancellationToken = default)
		=> ParseEventsAsync(stream, leaveOpen: true, cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseEvent>> ParseEventsAsync(
		Stream stream,
		bool leaveOpen,
		CancellationToken cancellationToken = default)
		=> ParseCoreAsync<string, SseEvent, StringSseDataMapper, StringSseEventProjector>(
			PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: leaveOpen)),
			completeReader: true,
			default,
			default,
			cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseItem<T>>> ParseSseItemsAsync<T, TMapper>(
		Stream stream,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseSseItemsAsync<T, TMapper>(stream, mapper, leaveOpen: true, cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseItem<T>>> ParseSseItemsAsync<T, TMapper>(
		Stream stream,
		TMapper mapper,
		bool leaveOpen,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseCoreAsync<T, SseItem<T>, TMapper, SseItemProjector<T>>(
			PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: leaveOpen)),
			completeReader: true,
			mapper,
			default,
			cancellationToken);

	public static IAsyncEnumerable<SseEventResult<T>> ParseDataAsync<T, TMapper>(
		PipeReader reader,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseCoreAsync<T, T, TMapper, IdentityProjector<T>>(reader, completeReader: false, mapper, default, cancellationToken);

	public static IAsyncEnumerable<SseEventResult<SseEvent<T>>> ParseEventsAsync<T, TMapper>(
		PipeReader reader,
		TMapper mapper,
		CancellationToken cancellationToken = default)
		where TMapper: struct, ISseDataMapper<T>
		=> ParseCoreAsync<T, SseEvent<T>, TMapper, SseEventProjector<T>>(reader, completeReader: false, mapper, default, cancellationToken);

	private static async IAsyncEnumerable<SseEventResult<TResult>> ParseCoreAsync<TData, TResult, TMapper, TProjector>(
		PipeReader reader,
		bool completeReader,
		TMapper mapper,
		TProjector projector,
		[EnumeratorCancellation] CancellationToken cancellationToken)
		where TMapper: struct, ISseDataMapper<TData>
		where TProjector: struct, ISseProjector<TData, TResult> {
		List<(long Offset, long Length)>? extraDataRanges = null;
		long firstDataOffset = 0;
		long firstDataLength = 0;
		var dataLineCount = 0;
		var checkedBom = false;
		string? lastEventId = null;
		string? currentEvent = null;
		string? cachedEventType = null;
		TimeSpan? retry = null;
		long pendingBytes = 0;

		try {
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
					long lineLength;
					int newlineLength;
					if (buffer.IsSingleSegment) {
						var remSpan = buffer.FirstSpan[(int)pendingBytes..];
						if (!TryReadLineSpan(remSpan, result.IsCompleted, out var spanLineLen, out newlineLength)) {
							break;
						}

						lineLength = spanLineLen;
					} else {
						var remaining = buffer.Slice(pendingBytes);
						if (!TryReadLineSequence(in remaining, result.IsCompleted, out lineLength, out newlineLength)) {
							break;
						}
					}

					var lineOffset = pendingBytes;
					pendingBytes += lineLength + newlineLength;

					if (lineLength == 0) {
						if (dataLineCount > 0) {
							var eventResult = DispatchEvent<TData, TResult, TMapper, TProjector>(
								in buffer,
								firstDataOffset,
								firstDataLength,
								dataLineCount,
								extraDataRanges,
								lastEventId,
								currentEvent,
								retry,
								mapper,
								projector);

							dataLineCount = 0;
							extraDataRanges?.Clear();
							currentEvent = null;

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

					if (buffer.IsSingleSegment) {
						ProcessLineSpan(
							buffer.FirstSpan,
							(int)lineOffset,
							(int)lineLength,
							ref firstDataOffset,
							ref firstDataLength,
							ref dataLineCount,
							ref extraDataRanges,
							ref lastEventId,
							ref currentEvent,
							ref cachedEventType,
							ref retry);
					} else {
						ProcessLineSequence(
							in buffer,
							lineOffset,
							lineLength,
							ref firstDataOffset,
							ref firstDataLength,
							ref dataLineCount,
							ref extraDataRanges,
							ref lastEventId,
							ref currentEvent,
							ref cachedEventType,
							ref retry);
					}
				}

				reader.AdvanceTo(consumed, buffer.End);

				if (result.IsCompleted) {
					break;
				}
			}
		} finally {
			if (completeReader) {
				await reader.CompleteAsync().ConfigureAwait(false);
			}
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool HasUtf8Bom(in ReadOnlySequence<byte> buffer) {
		if (buffer.IsSingleSegment) {
			var span = buffer.FirstSpan;
			return span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF;
		}

		Span<byte> bom = stackalloc byte[3];
		buffer.Slice(0, 3).CopyTo(bom);
		return bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool TryReadLineSpan(ReadOnlySpan<byte> span, bool isCompleted, out int lineLength, out int newlineLength) {
		var idx = span.IndexOfAny((byte)'\n', (byte)'\r');
		if (idx < 0) {
			lineLength = 0;
			newlineLength = 0;
			return false;
		}

		if (span[idx] == (byte)'\n') {
			lineLength = idx;
			newlineLength = 1;
			return true;
		}

		// '\r'
		if (idx + 1 < span.Length) {
			lineLength = idx;
			newlineLength = span[idx + 1] == (byte)'\n' ? 2 : 1;
			return true;
		}

		if (isCompleted) {
			lineLength = idx;
			newlineLength = 1;
			return true;
		}

		lineLength = 0;
		newlineLength = 0;
		return false;
	}

	private static bool TryReadLineSequence(in ReadOnlySequence<byte> sequence, bool isCompleted, out long lineLength, out int newlineLength) {
		var reader = new SequenceReader<byte>(sequence);
		if (!reader.TryAdvanceToAny("\n\r"u8, advancePastDelimiter: false)) {
			lineLength = 0;
			newlineLength = 0;
			return false;
		}

		var pos = reader.Consumed;
		reader.TryRead(out var b);
		if (b == (byte)'\n') {
			lineLength = pos;
			newlineLength = 1;
			return true;
		}

		if (reader.TryPeek(out var next)) {
			lineLength = pos;
			newlineLength = next == (byte)'\n' ? 2 : 1;
			return true;
		}

		if (isCompleted) {
			lineLength = pos;
			newlineLength = 1;
			return true;
		}

		lineLength = 0;
		newlineLength = 0;
		return false;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static void RecordDataRange(
		long offset,
		long length,
		ref long firstDataOffset,
		ref long firstDataLength,
		ref int dataLineCount,
		ref List<(long Offset, long Length)>? extraDataRanges) {
		if (dataLineCount == 0) {
			firstDataOffset = offset;
			firstDataLength = length;
		} else {
			if (dataLineCount == 1) {
				extraDataRanges ??= new List<(long Offset, long Length)>(4);
				extraDataRanges.Add((firstDataOffset, firstDataLength));
			}

			extraDataRanges!.Add((offset, length));
		}

		++dataLineCount;
	}

	private static void ProcessLineSpan(
		ReadOnlySpan<byte> fullSpan,
		int lineOffset,
		int lineLength,
		ref long firstDataOffset,
		ref long firstDataLength,
		ref int dataLineCount,
		ref List<(long Offset, long Length)>? extraDataRanges,
		ref string? lastEventId,
		ref string? currentEvent,
		ref string? cachedEventType,
		ref TimeSpan? retry) {
		var line = fullSpan.Slice(lineOffset, lineLength);
		if (line[0] == (byte)':') {
			return;
		}

		var colonIndex = line.IndexOf((byte)':');
		ReadOnlySpan<byte> fieldSpan;
		int valueOffset;
		int valueLength;
		if (colonIndex >= 0) {
			fieldSpan = line[..colonIndex];
			valueOffset = lineOffset + colonIndex + 1;
			valueLength = lineLength - colonIndex - 1;
			if (valueLength > 0 && fullSpan[valueOffset] == (byte)' ') {
				++valueOffset;
				--valueLength;
			}
		} else {
			fieldSpan = line;
			valueOffset = lineOffset + lineLength;
			valueLength = 0;
		}

		if (fieldSpan.SequenceEqual("data"u8)) {
			RecordDataRange(valueOffset, valueLength, ref firstDataOffset, ref firstDataLength, ref dataLineCount, ref extraDataRanges);
		} else if (fieldSpan.SequenceEqual("event"u8)) {
			var valSpan = fullSpan.Slice(valueOffset, valueLength);
			if (cachedEventType is not null && AsciiEquals(cachedEventType, valSpan)) {
				currentEvent = cachedEventType;
			} else {
				currentEvent = valSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(valSpan);
				cachedEventType = currentEvent;
			}
		} else if (fieldSpan.SequenceEqual("id"u8)) {
			var idSpan = fullSpan.Slice(valueOffset, valueLength);
			if (idSpan.IndexOf((byte)0) < 0) {
				lastEventId = idSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(idSpan);
			}
		} else if (fieldSpan.SequenceEqual("retry"u8)) {
			if (TryParseAsciiMillisecondsSpan(fullSpan.Slice(valueOffset, valueLength), out var ms)) {
				retry = TimeSpan.FromMilliseconds(ms);
			}
		}
	}

	private static void ProcessLineSequence(
		in ReadOnlySequence<byte> buffer,
		long lineOffset,
		long lineLength,
		ref long firstDataOffset,
		ref long firstDataLength,
		ref int dataLineCount,
		ref List<(long Offset, long Length)>? extraDataRanges,
		ref string? lastEventId,
		ref string? currentEvent,
		ref string? cachedEventType,
		ref TimeSpan? retry) {
		var line = buffer.Slice(lineOffset, lineLength);
		var reader = new SequenceReader<byte>(line);

		if (!reader.TryPeek(out var firstByte) || firstByte == (byte)':') {
			return;
		}

		long colonIndex = reader.TryAdvanceTo((byte)':', advancePastDelimiter: false)
			? reader.Consumed
			: -1;

		ReadOnlySequence<byte> fieldSeq;
		long valueOffset;
		long valueLength;
		if (colonIndex >= 0) {
			fieldSeq = line.Slice(0, colonIndex);
			valueOffset = lineOffset + colonIndex + 1;
			valueLength = lineLength - colonIndex - 1;

			if (valueLength > 0 && buffer.Slice(valueOffset, 1).FirstSpan[0] == (byte)' ') {
				++valueOffset;
				--valueLength;
			}
		} else {
			fieldSeq = line;
			valueOffset = lineOffset + lineLength;
			valueLength = 0;
		}

		if (FieldEquals(in fieldSeq, "data"u8)) {
			RecordDataRange(valueOffset, valueLength, ref firstDataOffset, ref firstDataLength, ref dataLineCount, ref extraDataRanges);
		} else if (FieldEquals(in fieldSeq, "event"u8)) {
			var evSeq = buffer.Slice(valueOffset, valueLength);
			if (evSeq.IsSingleSegment && cachedEventType is not null && AsciiEquals(cachedEventType, evSeq.FirstSpan)) {
				currentEvent = cachedEventType;
			} else {
				currentEvent = DecodeUtf8(in evSeq);
				cachedEventType = currentEvent;
			}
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

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool AsciiEquals(string cached, ReadOnlySpan<byte> utf8) {
		if (cached.Length != utf8.Length) {
			return false;
		}

		for (var i = 0; i < utf8.Length; ++i) {
			var b = utf8[i];
			if (b >= 0x80 || cached[i] != (char)b) {
				return false;
			}
		}

		return true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static SseEventResult<TResult> DispatchEvent<TData, TResult, TMapper, TProjector>(
		in ReadOnlySequence<byte> buffer,
		long firstDataOffset,
		long firstDataLength,
		int dataLineCount,
		List<(long Offset, long Length)>? extraDataRanges,
		string? lastEventId,
		string? currentEvent,
		TimeSpan? retry,
		TMapper mapper,
		TProjector projector)
		where TMapper: struct, ISseDataMapper<TData>
		where TProjector: struct, ISseProjector<TData, TResult> {
		var payload = dataLineCount == 1
			? buffer.Slice(firstDataOffset, firstDataLength)
			: BuildMultiLinePayloadSequence(in buffer, extraDataRanges!);
		try {
			var mapped = mapper.Map(in payload);
			return SseEventResult<TResult>.Ok(projector.Project(lastEventId, currentEvent, retry, mapped));
		} catch (Exception ex) when (ex is not OperationCanceledException) {
			return SseEventResult<TResult>.Fail(ex);
		}
	}

	private static ReadOnlySequence<byte> BuildMultiLinePayloadSequence(in ReadOnlySequence<byte> buffer, List<(long Offset, long Length)> dataRanges) {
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

	private const long MaxRetryMilliseconds = long.MaxValue / TimeSpan.TicksPerMillisecond;

	private static bool TryParseAsciiMillisecondsSpan(ReadOnlySpan<byte> span, out long milliseconds) {
		milliseconds = 0;
		if (span.IsEmpty) {
			return false;
		}

		long value = 0;
		for (var i = 0; i < span.Length; ++i) {
			var b = span[i];
			if (b < (byte)'0' || b > (byte)'9') {
				return false;
			}

			var digit = b - (byte)'0';
			if (value > (MaxRetryMilliseconds - digit) / 10) {
				return false;
			}

			value = value * 10 + digit;
		}

		milliseconds = value;
		return true;
	}

	private static bool TryParseAsciiMilliseconds(ReadOnlySequence<byte> seq, out long milliseconds) {
		if (seq.IsSingleSegment) {
			return TryParseAsciiMillisecondsSpan(seq.FirstSpan, out milliseconds);
		}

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
			if (value > (MaxRetryMilliseconds - digit) / 10) {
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
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public ChainedSegment(ReadOnlyMemory<byte> memory) {
			Memory = memory;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public ChainedSegment Append(ReadOnlyMemory<byte> memory) {
			var next = new ChainedSegment(memory) {
				RunningIndex = RunningIndex + Memory.Length
			};
			Next = next;
			return next;
		}
	}
}
