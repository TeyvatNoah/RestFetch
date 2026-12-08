using System.Globalization;

using Cysharp.Text;

namespace RestFetch.OpenApi;

internal static class IdentifierHelper {
	private static readonly HashSet<string> s_keywords = new(StringComparer.Ordinal) {
		"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
		"class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
		"enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
		"foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
		"long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
		"private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
		"sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
		"try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
		"void", "volatile", "while", "required", "record", "init", "file", "scoped", "union"
	};

	private static readonly HashSet<string> s_recordReservedMemberNames = new(StringComparer.Ordinal) {
		"EqualityContract", "Equals", "GetHashCode", "ToString", "GetType",
		"PrintMembers", "MemberwiseClone", "ReferenceEquals", "Deconstruct", "Clone"
	};

	public static string ToPascalCase(string raw, string fallback = "Item") {
		if (string.IsNullOrWhiteSpace(raw)) {
			return fallback;
		}

		using var sb = ZString.CreateStringBuilder();
		var newWord = true;
		var prevWasUpper = false;

		foreach (var ch in raw) {
			if (!char.IsLetterOrDigit(ch)) {
				newWord = true;
				prevWasUpper = false;
				continue;
			}

			if (sb.Length == 0 && char.IsDigit(ch)) {
				sb.Append('_');
			}

			if (newWord) {
				sb.Append(char.ToUpperInvariant(ch));
				newWord = false;
				prevWasUpper = char.IsUpper(ch);
			} else {
				var isUpper = char.IsUpper(ch);
				if (isUpper && !prevWasUpper) {
					sb.Append(ch);
				} else if (isUpper && prevWasUpper) {
					sb.Append(char.ToLowerInvariant(ch));
				} else {
					sb.Append(ch);
				}

				prevWasUpper = isUpper;
			}
		}

		if (sb.Length == 0) {
			return fallback;
		}

		return sb.ToString();
	}

	public static string ToCamelCase(string raw, string fallback = "value") {
		var pascal = ToPascalCase(raw, fallback);
		if (pascal.Length == 0) {
			return fallback;
		}

		if (pascal[0] == '_') {
			return pascal;
		}

		var result = char.ToLowerInvariant(pascal[0]) + pascal[1..];
		return s_keywords.Contains(result) ? result + "Param" : result;
	}

	public static string EscapeKeyword(string identifier)
		=> s_keywords.Contains(identifier) ? "@" + identifier : identifier;

	public static string MakeSafeTypeName(string raw, string fallback = "Model") {
		var pascal = ToPascalCase(raw, fallback);
		return s_keywords.Contains(pascal) ? pascal + "Model" : pascal;
	}

	public static string MakeSafeMemberName(string raw, string containingTypeName, string fallback = "Value") {
		var pascal = ToPascalCase(raw, fallback);
		if (string.Equals(pascal, containingTypeName, StringComparison.Ordinal)
			|| s_recordReservedMemberNames.Contains(pascal)) {
			pascal += "Value";
		}

		return EscapeKeyword(pascal);
	}

	public static string EscapeXmlDoc(string text) {
		using var sb = ZString.CreateStringBuilder();
		var prevWasNewline = false;
		foreach (var ch in text) {
			switch (ch) {
				case '&':
					sb.Append("&amp;");
					prevWasNewline = false;
					break;
				case '<':
					sb.Append("&lt;");
					prevWasNewline = false;
					break;
				case '>':
					sb.Append("&gt;");
					prevWasNewline = false;
					break;
				case '\r':
					break;
				case '\n':
					if (!prevWasNewline) {
						sb.Append(' ');
						prevWasNewline = true;
					}
					break;
				default:
					sb.Append(ch);
					prevWasNewline = false;
					break;
			}
		}

		return sb.ToString().Trim();
	}

	public static string FormatNumericEnumName(long value)
		=> value < 0
			? "ValueNegative" + Math.Abs(value).ToString(CultureInfo.InvariantCulture)
			: "Value" + value.ToString(CultureInfo.InvariantCulture);

	public static string EnsureAsyncSuffix(string name)
		=> name.EndsWith("Async", StringComparison.Ordinal) ? name : name + "Async";
}

internal sealed class UniqueNameAllocator {
	private readonly HashSet<string> _used = new(StringComparer.Ordinal);

	public bool TryReserveExact(string name) => _used.Add(name);

	public string Allocate(string baseName) {
		if (_used.Add(baseName)) {
			return baseName;
		}

		var suffix = 2;
		while (true) {
			var candidate = baseName + suffix.ToString(CultureInfo.InvariantCulture);
			if (_used.Add(candidate)) {
				return candidate;
			}

			++suffix;
		}
	}

	public string AllocateMethodName(string baseName) {
		var normalized = IdentifierHelper.EnsureAsyncSuffix(baseName);
		if (_used.Add(normalized)) {
			return normalized;
		}

		var stem = normalized[..^5]; // strip "Async"
		var suffix = 2;
		while (true) {
			var candidate = stem + suffix.ToString(CultureInfo.InvariantCulture) + "Async";
			if (_used.Add(candidate)) {
				return candidate;
			}

			++suffix;
		}
	}
}
