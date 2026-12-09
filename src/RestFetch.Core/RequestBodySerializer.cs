using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

using Cysharp.Text;

namespace RestFetch;

public static class RequestBodySerializer {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static MediaTypeHeaderValue CreateJsonMediaType() => new("application/json", "utf-8");

	private static readonly JavaScriptEncoder s_cjkEncoder = JavaScriptEncoder.Create(
		UnicodeRanges.BasicLatin,
		UnicodeRanges.CjkUnifiedIdeographs,
		UnicodeRanges.Hiragana,
		UnicodeRanges.Katakana,
		UnicodeRanges.CjkSymbolsandPunctuation);

	internal static readonly JsonSerializerOptions DefaultAotOptions = new() {
		IncludeFields = true,
		Encoder = s_cjkEncoder,
		RespectNullableAnnotations = true,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
		ReferenceHandler = ReferenceHandler.IgnoreCycles,
		TypeInfoResolver = null,
	};

	// 反射默认配置放到独立嵌套类中按需初始化, 且仅在 JsonSerializer.IsReflectionEnabledByDefault 为 true 时访问,
	// 以便 Native AOT / IL Trimming 彻底裁掉反射回退路径与 JsonStringEnumConverter。
	private static class ReflectionDefaults {
		public static readonly JsonSerializerOptions Options = CreateReflectionOptions();

		private static JsonSerializerOptions CreateReflectionOptions() {
			var options = new JsonSerializerOptions(DefaultAotOptions);

			// 枚举序列化为字符串(默认是数字)。JsonStringEnumConverter 需要动态代码来构造 JsonStringEnumConverter<TEnum>,
			// 因此 AOT 下不注册; 需要"枚举写成字符串"时请在 JsonSerializerContext 上声明 JsonStringEnumConverter<MyEnum>。
			if (RuntimeFeature.IsDynamicCodeSupported) {
				options.Converters.Add(CreateEnumStringConverter());
			}

			return options;
		}

		[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported and JsonSerializer.IsReflectionEnabledByDefault.")]
		private static JsonStringEnumConverter CreateEnumStringConverter() => new(JsonNamingPolicy.CamelCase);
	}

	private static JsonSerializerOptions ResolveEffectiveOptions(ApiContext context, JsonSerializerContext? jsonContext) {
		var userOptions = JsonOptionsCache.ExtractSerializerOptions(context.Options);
		if (jsonContext is not null) {
			return userOptions is null
				? JsonOptionsCache.GetForDefaultSerializer(jsonContext)
				: JsonOptionsCache.Get(userOptions, jsonContext);
		}

		if (userOptions is not null) {
			return userOptions;
		}

		return JsonSerializer.IsReflectionEnabledByDefault
			? ReflectionDefaults.Options
			: DefaultAotOptions;
	}

	public sealed class Json: IRequestBodySerializer {
		public static ValueTask<HttpContent> Serialize<TRequestBody>(
			TRequestBody? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<HttpContent>(null!);
			}

			var effectiveOptions = ResolveEffectiveOptions(context, jsonContext);
			if (effectiveOptions.TryGetTypeInfo<TRequestBody>(out var typeInfo)) {
				return ValueTask.FromResult<HttpContent>(JsonContent.Create(value, typeInfo));
			}

			if (!JsonSerializer.IsReflectionEnabledByDefault) {
				ThrowHelper.ThrowAotReflectionUnavailable(typeof(TRequestBody));
			}

			return ValueTask.FromResult<HttpContent>(CreateWithReflection(value, effectiveOptions));
		}

		[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static JsonContent CreateWithReflection<TRequestBody>(TRequestBody value, JsonSerializerOptions options)
			=> JsonContent.Create(value, mediaType: null, options);
	}

	public sealed class JsonBuffered: IRequestBodySerializer {
		public static ValueTask<HttpContent> Serialize<TRequestBody>(
			TRequestBody? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<HttpContent>(null!);
			}

			var effectiveOptions = ResolveEffectiveOptions(context, jsonContext);
			byte[] bytes;
			if (effectiveOptions.TryGetTypeInfo<TRequestBody>(out var typeInfo)) {
				bytes = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
			} else {
				if (!JsonSerializer.IsReflectionEnabledByDefault) {
					ThrowHelper.ThrowAotReflectionUnavailable(typeof(TRequestBody));
				}

				bytes = SerializeWithReflection(value, effectiveOptions);
			}

			var content = new ByteArrayContent(bytes);
			content.Headers.ContentType = CreateJsonMediaType();
			return ValueTask.FromResult<HttpContent>(content);
		}

		[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		private static byte[] SerializeWithReflection<TRequestBody>(TRequestBody value, JsonSerializerOptions options)
			=> JsonSerializer.SerializeToUtf8Bytes(value, options);
	}

	public sealed class JsonBody {
		public static ValueTask<HttpContent> Serialize<T>(
			RestFetch.JsonBody<T>? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<HttpContent>(null!);
			}

			var effectiveOptions = ResolveEffectiveOptions(context, jsonContext);
			var memory = effectiveOptions.TryGetTypeInfo<T>(out var typeInfo)
				? value.Create(typeInfo)
				: value.Create(effectiveOptions);

			var content = new ReadOnlyMemoryContent(memory);
			content.Headers.ContentType = CreateJsonMediaType();
			content.Headers.ContentLength = memory.Length;
			return ValueTask.FromResult<HttpContent>(content);
		}
	}

	public sealed class Form: IRequestBodySerializer<IEnumerable<KeyValuePair<string, string?>>, HttpContent> {
		public static ValueTask<HttpContent> Serialize(
			IEnumerable<KeyValuePair<string, string?>>? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<HttpContent>(null!);
			}

			using var sb = ZString.CreateStringBuilder(true);
			var first = true;
			foreach (var (key, val) in value) {
				if (!first) {
					sb.Append('&');
				}

				first = false;
				sb.Append(UrlEncoder.Default.Encode(key));
				sb.Append('=');
				if (val is not null) {
					sb.Append(UrlEncoder.Default.Encode(val));
				}
			}

			return ValueTask.FromResult<HttpContent>(new StringContent(sb.ToString(), Encoding.UTF8, "application/x-www-form-urlencoded"));
		}
	}

	public sealed class SystemString: IRequestBodySerializer<string, HttpContent> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ValueTask<HttpContent> Serialize(
			string? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken)
			=> ValueTask.FromResult<HttpContent>(value is null ? null! : new StringContent(value, Encoding.UTF8));
	}

	public sealed class ByteArray: IRequestBodySerializer<byte[], HttpContent> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ValueTask<HttpContent> Serialize(
			byte[]? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken)
			=> ValueTask.FromResult<HttpContent>(value is null ? null! : new ByteArrayContent(value));
	}

	public sealed class ByteMemory: IRequestBodySerializer<ReadOnlyMemory<byte>, HttpContent> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ValueTask<HttpContent> Serialize(
			ReadOnlyMemory<byte> value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken)
			=> ValueTask.FromResult<HttpContent>(new ReadOnlyMemoryContent(value));
	}

	public sealed class Stream: IRequestBodySerializer<System.IO.Stream, HttpContent> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ValueTask<HttpContent> Serialize(
			System.IO.Stream? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken)
			=> ValueTask.FromResult<HttpContent>(value is null ? null! : new StreamContent(value));
	}

	public sealed class OctetStream: IRequestBodySerializer<System.IO.Stream, HttpContent> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ValueTask<HttpContent> Serialize(
			System.IO.Stream? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<HttpContent>(null!);
			}

			var content = new StreamContent(value);
			content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
			return ValueTask.FromResult<HttpContent>(content);
		}
	}

	public sealed class StreamFactory: IRequestBodySerializer<IStreamFactory, HttpContent> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ValueTask<HttpContent> Serialize(
			IStreamFactory? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<HttpContent>(null!);
			}

			return SerializeInternal(value, cancellationToken);

			static async ValueTask<HttpContent> SerializeInternal(IStreamFactory factory, CancellationToken ct) {
				var stream = await factory.CreateAsync(ct).ConfigureAwait(false);
				StreamContent? content = null;
				try {
					content = new StreamContent(stream);
					if (!string.IsNullOrEmpty(factory.ContentType)) {
						content.Headers.ContentType = MediaTypeHeaderValue.Parse(factory.ContentType);
					}

					return content;
				} catch {
					if (content is not null) {
						content.Dispose();
					} else {
						await stream.DisposeAsync().ConfigureAwait(false);
					}

					throw;
				}
			}
		}
	}

	public sealed class MultipartFormData:
		IRequestBodySerializer<FileInfo, HttpContent>,
		IRequestBodySerializer<RestFetchFileInfo, HttpContent>,
		IRequestBodySerializer<IEnumerable<FileInfo>, HttpContent>,
		IRequestBodySerializer<IEnumerable<RestFetchFileInfo>, HttpContent> {

		public static ValueTask<HttpContent> Serialize(
			FileInfo? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<HttpContent>(null!);
			}

			return Serialize(new RestFetchFileInfo(value), jsonContext, context, cancellationToken);
		}

		public static ValueTask<HttpContent> Serialize(
			RestFetchFileInfo value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			var form = new MultipartFormDataContent();
			try {
				AddFile(form, value);
				return ValueTask.FromResult<HttpContent>(form);
			} catch {
				form.Dispose();
				throw;
			}
		}

		public static ValueTask<HttpContent> Serialize(
			IEnumerable<FileInfo>? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<HttpContent>(null!);
			}

			var form = new MultipartFormDataContent();
			try {
				foreach (var file in value) {
					AddFile(form, new RestFetchFileInfo(file));
				}

				return ValueTask.FromResult<HttpContent>(form);
			} catch {
				form.Dispose();
				throw;
			}
		}

		public static ValueTask<HttpContent> Serialize(
			IEnumerable<RestFetchFileInfo>? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<HttpContent>(null!);
			}

			var form = new MultipartFormDataContent();
			try {
				foreach (var file in value) {
					AddFile(form, file);
				}

				return ValueTask.FromResult<HttpContent>(form);
			} catch {
				form.Dispose();
				throw;
			}
		}

		private static void AddFile(MultipartFormDataContent form, RestFetchFileInfo fileInfo) {
			var fs = new FileStream(fileInfo.File.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
			StreamContent? streamContent = null;
			try {
				streamContent = new StreamContent(fs);
				if (!string.IsNullOrEmpty(fileInfo.ContentType)) {
					streamContent.Headers.ContentType = MediaTypeHeaderValue.Parse(fileInfo.ContentType);
				}

				form.Add(streamContent, fileInfo.Name, fileInfo.FileName);
			} catch {
				if (streamContent is not null) {
					streamContent.Dispose();
				} else {
					fs.Dispose();
				}

				throw;
			}
		}
	}

	public sealed class Raw: IRequestBodySerializer<HttpContent, HttpContent> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ValueTask<HttpContent> Serialize(
			HttpContent? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken)
			=> ValueTask.FromResult(value!);
	}
}
