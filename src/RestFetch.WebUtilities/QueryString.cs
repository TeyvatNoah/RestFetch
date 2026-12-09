using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

using Cysharp.Text;

using InternalDictionary = System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<string>>;

namespace RestFetch.WebUtilities;

// 假装有默认泛型参数
public sealed class QueryString:
	QueryString<IURLEncoder>,
	IQueryStringConverter<QueryString>,
	IAliasQueryStringSerializer<QueryString> {

	public QueryString() {}

	public QueryString(string str): base(str) {}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(QueryString value) => QueryString<IURLEncoder>.Serialize(value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, QueryString? value) => QueryString<IURLEncoder>.Serialize(aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool TryParse(string? str, [NotNullWhen(true)]out QueryString? retval) {
		try {
			retval = Parse(str);
			return true;
		} catch {
			retval = null;
			return false;
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static new QueryString Parse(string? str) {
		if (string.IsNullOrWhiteSpace(str)) {
			return [];
		}

		var qs = new QueryString();
		Parse(str, qs._dict);
		return qs;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public new QueryString Set(string key, string value) {
		_dict[key] = [with(1), value];
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
		return this;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public new QueryString Set(string key, IEnumerable<string> list) {
		_dict[key] = list is List<string> l ? l : [..list];
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
		return this;
	}
}

public partial class QueryString<TEncoder>:
	IQueryStringConverter<QueryString<TEncoder>>,
	// for internal
	IQueryStringSerializer<FastQueryString<TEncoder>>,
	IQueryStringSerializer<FastQueryString>,
	IAliasQueryStringSerializer<FastQueryString<TEncoder>>,
	IAliasQueryStringSerializer<FastQueryString>,
	IAliasQueryStringSerializer<QueryString<TEncoder>>
	where TEncoder: IURLEncoder {
	public const string Separator = "&";

	public const string Eq = "=";

	// 此字符串不执行URL编码,务必提前URL编码
	public static string TrueValue = "1";

	public static string FalseValue = "0";

	protected readonly InternalDictionary _dict = [];

	protected string _lastToStringResult = "";

	protected string _lastToURIComponentResult = "";

	protected ShouldUpdateStatus _shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;

	public bool HasValue {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _dict.Count > 0;
	}

	public string Value => "?" + ToUriComponent();

	public int Count {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _dict.Count;
	}

	public ICollection<string> Keys {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _dict.Keys;
	}

	public QueryString() {}

	public QueryString(string str) {
		Parse(str, _dict);
	}

	public static QueryString<TEncoder> Parse(string? str) {
		if (string.IsNullOrWhiteSpace(str)) {
			return [];
		}
		var qs = new QueryString<TEncoder>();
		Parse(str, qs._dict);
		return qs;
	}

	protected static void Parse(string? input, InternalDictionary dict) {
		if (string.IsNullOrWhiteSpace(input)) return;

		ReadOnlySpan<char> qs = input;
		if (qs.Length > 0 && qs[0] == '?') {
			qs = qs[1..];
		}
		if (qs.IsEmpty) return;

		var len = qs.Length;
		int start = 0;
		for (int i = 0; i < len; ++i) {
			if (qs[i] == '&') {
				if (i > start) {
					AddKeyValuePair(qs[start..i], dict);
				}
				start = i + 1;
			}
		}

		if (start < len) {
			AddKeyValuePair(qs[start..], dict);
		}
	}

	private static void AddKeyValuePair(ReadOnlySpan<char> kvpair, InternalDictionary dict) {
		var eqIdx = kvpair.IndexOf('=');
		if (eqIdx >= 0) {
			var key = TEncoder.DecodeURIComponent(kvpair[..eqIdx]);
			var value = TEncoder.DecodeURIComponent(kvpair[(eqIdx + 1)..]);
			AddKeyValue(key, value, dict);
		} else {
			AddKeyValue(TEncoder.DecodeURIComponent(kvpair), string.Empty, dict);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		static void AddKeyValue(string k, string v, InternalDictionary dict) {
			if (dict.TryGetValue(k, out var list)) {
				list.Add(v);
			} else {
				dict[k] = [with(1), v];
			}
		}
	}

	public static bool TryParse(string? str, [NotNullWhen(true)]out QueryString<TEncoder>? retval) {
		try {
			var qs = Parse(str);
			retval = qs;
			return true;
		} catch {
			retval = null;
			return false;
		}
	}

	// QueryString
	public static string Serialize(QueryString<TEncoder>? qs) {
		if (qs is null) {
			return "";
		} else {
			using var sb = ZString.CreateStringBuilder(true);

			var iter = qs.GetEnumerator();

			if (iter.MoveNext()) {
				// iter.Current.Value必不为null,所有入口处确保
				var (key, value) = iter.Current;
				// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(key), Eq, TEncoder.EncodeURIComponent(value)));
				sb.Append(TEncoder.EncodeURIComponent(key));
				sb.Append(Eq);
				sb.Append(TEncoder.EncodeURIComponent(value));
			}

			while (iter.MoveNext()) {
				var (key, value) = iter.Current;
				// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(key), Eq, TEncoder.EncodeURIComponent(value)));
				sb.Append(Separator);
				sb.Append(TEncoder.EncodeURIComponent(key));
				sb.Append(Eq);
				sb.Append(TEncoder.EncodeURIComponent(value));
			}

			return sb.ToString();
		}
	}


	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(FastQueryString value) => value.ToString();

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(FastQueryString<TEncoder> value) => value.ToString();

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string _, FastQueryString value) => value.ToString();

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string _, FastQueryString<TEncoder> value) => value.ToString();

	// QueryString
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string _, QueryString<TEncoder>? value) => Serialize(value);

	// string
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string? value) => TEncoder.EncodeURIComponent(value);

	// IEnumerable<KeyValuePair<string, string?>>/IEnumerable<KeyValuePair<string, string>>
	public static string Serialize(IEnumerable<KeyValuePair<string, string?>> collection) {
		using var sb = ZString.CreateStringBuilder(true);
		using var iterator = collection.GetEnumerator();

		if (iterator.MoveNext()) {
			var (key, value) = iterator.Current;
			// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(key), Eq, TEncoder.EncodeURIComponent(value)));
			if (!string.IsNullOrEmpty(value)) {
				sb.Append(TEncoder.EncodeURIComponent(key));
				sb.Append(Eq);
				sb.Append(TEncoder.EncodeURIComponent(value));
			}
		}

		while (iterator.MoveNext()) {
			var (innerKey, innerValue) = iterator.Current;
			if (string.IsNullOrEmpty(innerValue)) continue;
				// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(innerKey), Eq, TEncoder.EncodeURIComponent(innerValue)));
			sb.Append(Separator);
			sb.Append(TEncoder.EncodeURIComponent(innerKey));
			sb.Append(Eq);
			sb.Append(TEncoder.EncodeURIComponent(innerValue));
		}

		return sb.ToString();
	}

	// IEnumerable<KeyValuePair<string, string?>>/IEnumerable<KeyValuePair<string, string>>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string _, IEnumerable<KeyValuePair<string, string?>> collection) => Serialize(collection);

	// string
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, string? value) => string.IsNullOrEmpty(value) ? "" : ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, TEncoder.EncodeURIComponent(value));

	// IEnumerable<string?>/IEnumerable<string>
	public static string Serialize(string aliasKey, IEnumerable<string?> collection) {
		using var sb = ZString.CreateStringBuilder(true);
		using var iterator = collection.GetEnumerator();

		var encodedKey = TEncoder.EncodeURIComponent(aliasKey);

		if (iterator.MoveNext()) {
			var current = iterator.Current;
			// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, TEncoder.EncodeURIComponent(current)));
			if (!string.IsNullOrEmpty(current)) {
				sb.Append(encodedKey);
				sb.Append(Eq);
				sb.Append(TEncoder.EncodeURIComponent(current));
			}
		}

		while (iterator.MoveNext()) {
			var innerCurrent = iterator.Current;
			if (string.IsNullOrEmpty(innerCurrent)) continue;
			// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(aliasKey), Eq, TEncoder.EncodeURIComponent(innerCurrent)));
			sb.Append(Separator);
			sb.Append(encodedKey);
			sb.Append(Eq);
			sb.Append(TEncoder.EncodeURIComponent(innerCurrent));
		}

		return sb.ToString();
	}

	// string[]/string?[]
	public static string Serialize(string aliasKey, string?[] array) {
		using var sb = ZString.CreateStringBuilder(true);

		if (array.Length > 0) {
			var encodedKey = TEncoder.EncodeURIComponent(aliasKey);
			if (!string.IsNullOrEmpty(array[0])) {
				// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, TEncoder.EncodeURIComponent(v)));
				sb.Append(encodedKey);
				sb.Append(Eq);
				sb.Append(TEncoder.EncodeURIComponent(array[0]));
			}
			for (var i = 1; i < array.Length; ++i) {
				if (string.IsNullOrEmpty(array[i])) continue;
				// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(aliasKey), Eq, TEncoder.EncodeURIComponent(vv)));
				sb.Append(Separator);
				sb.Append(encodedKey);
				sb.Append(Eq);
				sb.Append(TEncoder.EncodeURIComponent(array[i]));
			}
		} else {
			return "";
		}

		return sb.ToString();
	}

	// bool
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(bool value) => value ? TrueValue : FalseValue;

	// bool
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, bool value) => ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(value));

	// bool?
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(bool? value) => value is bool v ? v ? TrueValue : FalseValue : "";

	// bool?
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, bool? value) => value is bool ? ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(value)) : "";

	// bool[]
	public static string Serialize(string aliasKey, bool[] array) {
		using var sb = ZString.CreateStringBuilder(true);

		if (array.Length > 0) {
			var encodedKey = TEncoder.EncodeURIComponent(aliasKey);
			// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(array[0])));
			sb.Append(encodedKey);
			sb.Append(Eq);
			sb.Append(Serialize(array[0]));
			for (var i = 1; i < array.Length; ++i) {
				// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(array[i])));
				sb.Append(Separator);
				sb.Append(encodedKey);
				sb.Append(Eq);
				sb.Append(Serialize(array[i]));
			}
		} else {
			return "";
		}

		return sb.ToString();
	}

	// bool?[]
	public static string Serialize(string aliasKey, bool?[] array) {
		using var sb = ZString.CreateStringBuilder(true);

		if (array.Length > 0) {
			var encodedKey = TEncoder.EncodeURIComponent(aliasKey);

			if (array[0] is bool v) {
				// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(v)));
				sb.Append(encodedKey);
				sb.Append(Eq);
				sb.Append(Serialize(v));
			}

			for (var i = 1; i < array.Length; ++i) {
				if (array[i] is bool vv) {
					// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(vv)));
					sb.Append(Separator);
					sb.Append(encodedKey);
					sb.Append(Eq);
					sb.Append(Serialize(vv));
				}
			}
		} else {
			return "";
		}

		return sb.ToString();
	}

	// IEnumerable<bool>
	public static string Serialize(string aliasKey, IEnumerable<bool> collection) {
		using var sb = ZString.CreateStringBuilder(true);
		using var iterator = collection.GetEnumerator();

		var encodedKey = TEncoder.EncodeURIComponent(aliasKey);

		if (iterator.MoveNext()) {
			// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(iterator.Current)));
			sb.Append(encodedKey);
			sb.Append(Eq);
			sb.Append(Serialize(iterator.Current));
		}

		while (iterator.MoveNext()) {
			// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(iterator.Current)));
			sb.Append(Separator);
			sb.Append(encodedKey);
			sb.Append(Eq);
			sb.Append(Serialize(iterator.Current));
		}

		return sb.ToString();
	}

	// IEnumerable<bool?>
	public static string Serialize(string aliasKey, IEnumerable<bool?> collection) {
		using var sb = ZString.CreateStringBuilder(true);
		using var iterator = collection.GetEnumerator();

		var encodedKey = TEncoder.EncodeURIComponent(aliasKey);

		if (iterator.MoveNext() && iterator.Current is bool v) {
			// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(v)));
			sb.Append(encodedKey);
			sb.Append(Eq);
			sb.Append(Serialize(v));
		}

		while (iterator.MoveNext()) {
			if (iterator.Current is bool vv) {
				// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(aliasKey), Eq, Serialize(vv)));
				sb.Append(Separator);
				sb.Append(encodedKey);
				sb.Append(Eq);
				sb.Append(Serialize(vv));
			}
		}

		return sb.ToString();
	}

	// IEnumerable<KeyValuePair<string, bool>>
	public static string Serialize(IEnumerable<KeyValuePair<string, bool>> collection) {
		using var sb = ZString.CreateStringBuilder(true);
		using var iterator = collection.GetEnumerator();

		if (iterator.MoveNext()) {
			// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(key), Eq, Serialize(value)));
			var (key, value) = iterator.Current;
			sb.Append(TEncoder.EncodeURIComponent(key));
			sb.Append(Eq);
			sb.Append(Serialize(value));
		}

		while (iterator.MoveNext()) {
			var (innerKey, innerValue) = iterator.Current;
			// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(innerKey), Eq, Serialize(innerValue)));
			sb.Append(Separator);
			sb.Append(TEncoder.EncodeURIComponent(innerKey));
			sb.Append(Eq);
			sb.Append(Serialize(innerValue));
		}

		return sb.ToString();
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string _, IEnumerable<KeyValuePair<string, bool>> collection) => Serialize(collection);

	// IEnumerable<KeyValuePair<string, bool?>>
	public static string Serialize(IEnumerable<KeyValuePair<string, bool?>> collection) {
		using var sb = ZString.CreateStringBuilder(true);
		using var iterator = collection.GetEnumerator();

		if (iterator.MoveNext() && iterator.Current.Value is bool v) {
			// sb.Append(ZString.Concat(TEncoder.EncodeURIComponent(iterator.Current.Key), Eq, Serialize(v)));
			sb.Append(TEncoder.EncodeURIComponent(iterator.Current.Key));
			sb.Append(Eq);
			sb.Append(Serialize(v));
		}

		while (iterator.MoveNext()) {
			if (iterator.Current.Value is bool vv) {
				// sb.Append(ZString.Concat(Separator, TEncoder.EncodeURIComponent(iterator.Current.Key), Eq, Serialize(vv)));
				sb.Append(Separator);
				sb.Append(TEncoder.EncodeURIComponent(iterator.Current.Key));
				sb.Append(Eq);
				sb.Append(Serialize(vv));
			}
		}

		return sb.ToString();
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string _, IEnumerable<KeyValuePair<string, bool?>> collection) => Serialize(collection);

	// IDictionary
	public List<string>? this[string k] {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _dict[k];
		[param: DisallowNull]
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		set {
			if (value is not null) Set(k, value);
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public QueryString<TEncoder> Set(string key, string value) {
		_dict[key] = [with(1), value];
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
		return this;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public QueryString<TEncoder> Set(string key, IEnumerable<string> list) {
		_dict[key] = list is List<string> l ? l : [..list];
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
		return this;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public QueryString<TEncoder> Add(string key, string value) {
		if (_dict.TryGetValue(key, out var values)) {
			values.Add(value);
		} else {
			values = [with(1), value];
			_dict.Add(key, values);
		}
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
		return this;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public QueryString<TEncoder> Add(KeyValuePair<string, string> item) => Add(item.Key, item.Value);

	public QueryString<TEncoder> Add(string key, IEnumerable<string> collection) {
		if (_dict.TryGetValue(key, out var values)) {
			values.AddRange(collection);
		} else {
			values = [..collection];
			_dict.Add(key, values);
		}
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
		return this;
	}

	public QueryString<TEncoder> Add(string key, string[] array) {
		if (_dict.TryGetValue(key, out var values)) {
			for (var i = 0; i < array.Length; ++i) {
				values.Add(array[i]);
			}
		} else {
			values = [with(array.Length)];
			for (var i = 0; i < array.Length; ++i) {
				values.Add(array[i]);
			}
			_dict.Add(key, values);
		}
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
		return this;
	}

	public QueryString<TEncoder> Add(IEnumerable<KeyValuePair<string, string>> collection) {
		foreach (var item in collection) {
			Add(item.Key, item.Value);
		}
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
		return this;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool ContainsKey(string key) => _dict.ContainsKey(key);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Clear() {
		_dict.Clear();
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Remove(string key, out bool result) {
		result = _dict.Remove(key);
		_shouldUpdate = ShouldUpdateStatus.Raw | ShouldUpdateStatus.Escaped;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public QueryString<TEncoder> Remove(string key) {
		Remove(key, out _);
		return this;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool TryGetValue(string key, [NotNullWhen(true)]out List<string>? value) => _dict.TryGetValue(key, out value);

	// ICollection
	void ICollection<KeyValuePair<string, string>>.Add(KeyValuePair<string, string> item) => Add(item.Key, item.Value);

	bool ICollection<KeyValuePair<string, string>>.Remove(KeyValuePair<string, string> item) {
		Remove(item.Key, out var result);
		return result;
	}

	bool ICollection<KeyValuePair<string, string>>.IsReadOnly => false;

	bool ICollection<KeyValuePair<string, string>>.Contains(KeyValuePair<string, string> item) => ((ICollection<KeyValuePair<string, string>>)_dict).Contains(item);

	void ICollection<KeyValuePair<string, string>>.CopyTo(KeyValuePair<string, string>[] array, int index) => ((ICollection<KeyValuePair<string, string>>)_dict).CopyTo(array, index);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public Enumerator GetEnumerator() => new(this);

	IEnumerator<KeyValuePair<string, string>> IEnumerable<KeyValuePair<string, string>>.GetEnumerator() {
		foreach (var (key, list) in _dict) {
			foreach (var item in list) {
				yield return new(key, item);
			}
		}
	}

	IEnumerator IEnumerable.GetEnumerator() {
		foreach (var (key, list) in _dict) {
			foreach (var item in list) {
				yield return new KeyValuePair<string, string>(key, item);
			}
		}
	}

	// 无法实现约束
	// [MethodImpl(MethodImplOptions.AggressiveInlining)]
	// private static string SerializeNumeric<N>(string? aliasKey, N v) where N: struct => v is N ? ZString.Concat(TEncoder.EncodeURIComponent(aliasKey), Eq, v.ToString(CultureInfo.InvariantCulture)) : "";

	protected static string UnescapeSerialize(QueryString<TEncoder> qs) {
		using var sb = ZString.CreateStringBuilder(true);

		var iter = qs.GetEnumerator();

		if (iter.MoveNext()) {
			// iter.Current.Value必不为null,所有入口处确保
			var (key, value) = iter.Current;
			// sb.Append(ZString.Concat(key, Eq, value));
			sb.Append(key);
			sb.Append(Eq);
			sb.Append(value);
		}

		while (iter.MoveNext()) {
			var (key, value) = iter.Current;
			// sb.Append(ZString.Concat(Separator, key, Eq, value));
			sb.Append(Separator);
			sb.Append(key);
			sb.Append(Eq);
			sb.Append(value);
		}

		return sb.ToString();
	}

	// 不做URL escape
	// sealed 应该可以内联
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public sealed override string ToString() {
		if ((_shouldUpdate & ShouldUpdateStatus.Raw) == ShouldUpdateStatus.Raw) {
			_lastToStringResult = UnescapeSerialize(this);
			_shouldUpdate &= ~ShouldUpdateStatus.Raw;
		}
		return _lastToStringResult;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public string ToUriComponent() {
		if ((_shouldUpdate & ShouldUpdateStatus.Escaped) == ShouldUpdateStatus.Escaped) {
			_lastToURIComponentResult = Serialize(this);
			_shouldUpdate &= ~ShouldUpdateStatus.Escaped;
		}
		return _lastToURIComponentResult;
	}

	[Flags]
	protected enum ShouldUpdateStatus: byte {
		False = 0,
		Raw = 1,
		Escaped = 2
	}

	// [MethodImpl(MethodImplOptions.AggressiveInlining)]
	// public override ReadOnlySpan<byte> ToUTF8String() => SerializeUTF8String(this);

	public ref struct Enumerator: IEquatable<Enumerator> {
		public KeyValuePair<string, string> Current { get; private set; }

		private InternalDictionary.Enumerator _dictEnumerator;

		private List<string>.Enumerator _listEnumerator;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public Enumerator(QueryString<TEncoder> qs) {
			_dictEnumerator = qs._dict.GetEnumerator();
			_dictEnumerator.MoveNext();
			_listEnumerator = _dictEnumerator.Current.Value.GetEnumerator();
		}

		public bool MoveNext() {
			if (_listEnumerator.MoveNext()) {
				Current = new(_dictEnumerator.Current.Key, _listEnumerator.Current);
				return true;
			} else if (_dictEnumerator.MoveNext()) {
				_listEnumerator = _dictEnumerator.Current.Value.GetEnumerator();
				if (_listEnumerator.MoveNext()) {
					Current = new(_dictEnumerator.Current.Key, _listEnumerator.Current);
					return true;
				}
			}
			Current = default;
			return false;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public void Dispose() {
			_listEnumerator.Dispose();
			_dictEnumerator.Dispose();
		}

		public override readonly string ToString() => $"{Current.Key}={Current.Value}";

		public override readonly int GetHashCode() => string.GetHashCode(Current.Key + Current.Value, StringComparison.Ordinal);

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly bool Equals(Enumerator obj) => this == obj;

		public override readonly bool Equals(object? obj) => false;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static bool operator ==(Enumerator left, Enumerator right) => left.Current.Key == right.Current.Key && left.Current.Value == right.Current.Value ;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static bool operator !=(Enumerator left, Enumerator right) => !(left == right);
	}
}