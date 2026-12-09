using System;
using System.Globalization;

using Cysharp.Text;

using Microsoft.CodeAnalysis.CSharp;

namespace RestFetch.SourceGenerator;

internal static class MethodEmitter {
	public static void EmitMethod(ref Utf16ValueStringBuilder sb, ApiGroupModel group, MethodModel m) {
		var isStreaming = m.Return.Wrapper is MethodWrapperKind.AsyncEnumerable or MethodWrapperKind.Observable;
		if (isStreaming) {
			EmitStreamingEntryAndIterator(ref sb, group, m);
		} else {
			EmitStandardMethod(ref sb, group, m);
		}
	}

	private static void EmitMethodSignature(ref Utf16ValueStringBuilder sb, ApiGroupModel group, MethodModel m, bool isAsync) {
		sb.AppendLine("\t[global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]");
		sb.AppendLine("\t[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"RestFetch\", \"1.0.0\")]");
		sb.Append('\t');
		sb.Append(m.Accessibility);
		if (isAsync) {
			sb.Append(" async");
		}
		if (!group.IsInterface) {
			sb.Append(" partial");
		}
		sb.Append(' ');
		sb.Append(m.Return.FullReturnTypeName);
		sb.Append(' ');
		sb.Append(m.Name);
		sb.Append(m.TypeParameters);
		sb.Append('(');
		for (var i = 0; i < m.Parameters.Length; ++i) {
			if (i > 0) sb.Append(", ");
			var p = m.Parameters[i];
			sb.Append(p.TypeName);
			sb.Append(' ');
			sb.Append(p.Name);
			if (p.DefaultValueClause is not null && group.IsInterface) {
				sb.Append(" = ");
				sb.Append(p.DefaultValueClause);
			}
		}
		sb.Append(')');
		sb.Append(m.Constraints);
		sb.AppendLine(" {");
	}

	private static void EmitStandardMethod(ref Utf16ValueStringBuilder sb, ApiGroupModel group, MethodModel m) {
		EmitMethodSignature(ref sb, group, m, isAsync: true);

		var classLit = SymbolDisplay.FormatLiteral(group.FullDisplayName, true);
		var methodLit = SymbolDisplay.FormatLiteral(m.Name, true);
		var resp = group.ResponseTypeName;
		var callerCt = m.CancellationTokenParamName ?? "global::System.Threading.CancellationToken.None";
		var isStreamOrRaw = m.Return.Kind is MethodReturnKind.Stream or MethodReturnKind.RawResponse;

		EmitDisposedAndConfigGuard(ref sb, classLit, methodLit);

		sb.AppendLine("\t\tvar __resourceManager = new global::RestFetch.ResourceManager();");
		sb.AppendLine("\t\tvar __failed = false;");
		sb.AppendLine("\t\tglobal::System.Threading.CancellationTokenSource? __totalCts = null;");
		sb.AppendLine("\t\tvar __hasTotalTimeout = false;");
		sb.AppendLine("\t\tlong __totalDeadline = 0;");
		sb.AppendLine("\t\tglobal::System.TimeSpan __totalTimeout = default;");
		sb.AppendLine("\t\tglobal::RestFetch.ApiContext? __context = null;");
		sb.AppendLine("\t\ttry {");

		// ADR-0008: JsonBody<T> 与 TakeOwnershipOfArgument 参数必须在方法入口立刻注册进请求作用域 ResourceManager
		if (m.Body is { TakeOwnershipOfArgument: true } ownedBody) {
			if (ownedBody.IsNullable) {
				sb.Append("\t\t\tif (");
				sb.Append(ownedBody.ParamName);
				sb.AppendLine(" is global::System.IDisposable __ownedBodyArg) __resourceManager.TakeOwnership(__ownedBodyArg);");
			} else {
				sb.Append("\t\t\t__resourceManager.TakeOwnership(");
				sb.Append(ownedBody.ParamName);
				sb.AppendLine(");");
			}
		}

		EmitTotalTimeoutSetup(ref sb, m.SlotIndex, callerCt);
		EmitContextCreation(ref sb, group, m, returnsAsyncEnumerable: false);
		EmitSendOrPipeline(ref sb, group, m, isStreaming: false);

		// 对于流式/原始响应, TotalTimeout 仅覆盖到收到响应头(Q17), 释放后将 __effectiveCt 重置回调用方 CancellationToken
		if (isStreamOrRaw) {
			sb.Append("\t\t\tif (__totalCts is not null) { __totalCts.Dispose(); __totalCts = null; __hasTotalTimeout = false; __effectiveCt = ");
			sb.Append(callerCt);
			sb.AppendLine("; }");
		}

		// ExceptionFactory (原始响应与 [AllowAnyStatusCode] 跳过)
		if (m.Return.Kind != MethodReturnKind.RawResponse && !m.AllowAnyStatusCode) {
			EmitExceptionFactoryCall(ref sb, group, m, "__effectiveCt");
		}

		// 反序列化
		if (m.Return.Kind == MethodReturnKind.Void) {
			EmitOnSuccessCall(ref sb, m, "default(object?)", "__effectiveCt");
			sb.AppendLine("\t\t\treturn;");
		} else if (m.Return.Kind == MethodReturnKind.RawResponse) {
			EmitOnSuccessCall(ref sb, m, "default(object?)", "__effectiveCt");
			sb.AppendLine("\t\t\t__resourceManager.Absolve(__resp);");
			sb.AppendLine("\t\t\tif (__resp is global::System.Net.Http.HttpResponseMessage __rawHttpResp && __rawHttpResp.RequestMessage is { } __rawReq) {");
			sb.AppendLine("\t\t\t\t__resourceManager.Absolve(__rawReq);");
			sb.AppendLine("\t\t\t\t__attemptRmRef?.Absolve(__rawReq);");
			sb.AppendLine("\t\t\t\tif (__rawReq.Content is { } __rawReqContent) {");
			sb.AppendLine("\t\t\t\t\t__resourceManager.Absolve(__rawReqContent);");
			sb.AppendLine("\t\t\t\t\t__attemptRmRef?.Absolve(__rawReqContent);");
			sb.AppendLine("\t\t\t\t}");
			sb.AppendLine("\t\t\t}");
			sb.AppendLine("\t\t\treturn __resp;");
		} else if (m.Return.Kind == MethodReturnKind.Stream) {
			EmitDeserializerCall(ref sb, group, m, "__effectiveCt");
			sb.AppendLine("\t\t\ttry {");
			EmitOnSuccessCall(ref sb, m, "default(object?)", "__effectiveCt", "\t\t\t\t");
			sb.AppendLine("\t\t\t} catch {");
			sb.AppendLine("\t\t\t\t__respBody?.Dispose();");
			sb.AppendLine("\t\t\t\tthrow;");
			sb.AppendLine("\t\t\t}");
			sb.AppendLine("\t\t\t__resourceManager.Absolve(__resp);");
			sb.AppendLine("\t\t\treturn __respBody!;");
		} else {
			EmitDeserializerCall(ref sb, group, m, "__effectiveCt");
			if (m.Return.NeedsNullCheck) {
				sb.AppendLine("\t\t\tif (__respBody is null) {");
				sb.AppendLine("\t\t\t\tglobal::RestFetch.ReturnTypeException.Throw(__context.MethodName, __context.ClassName);");
				sb.AppendLine("\t\t\t}");
			}
			EmitOnSuccessCall(ref sb, m, "__respBody", "__effectiveCt");
			sb.AppendLine("\t\t\treturn __respBody!;");
		}

		// 异常处理与 OnError
		EmitCatchAndFinally(ref sb, m, callerCt, isIterator: false);
		sb.AppendLine("\t}");
	}

	private static void EmitStreamingEntryAndIterator(ref Utf16ValueStringBuilder sb, ApiGroupModel group, MethodModel m) {
		var classLit = SymbolDisplay.FormatLiteral(group.FullDisplayName, true);
		var methodLit = SymbolDisplay.FormatLiteral(m.Name, true);
		var callerCt = m.CancellationTokenParamName ?? "global::System.Threading.CancellationToken.None";

		// 公开入口方法(非 async)
		EmitMethodSignature(ref sb, group, m, isAsync: false);
		EmitDisposedAndConfigGuard(ref sb, classLit, methodLit);

		if (m.Return.Wrapper == MethodWrapperKind.Observable) {
			sb.Append("\t\treturn new global::RestFetch.AsyncEnumerableObservable<");
			sb.Append(m.Return.InnerTypeName);
			sb.Append(">(__ct => __Stream_");
			sb.Append(m.SlotIndex);
			sb.Append(m.TypeArguments);
			sb.Append('(');
			EmitStreamCallArgs(ref sb, m, "__ct");
			sb.Append("), ");
			sb.Append(callerCt);
			sb.AppendLine(");");
		} else {
			sb.Append("\t\treturn new global::RestFetch.SingleUseAsyncEnumerable<");
			sb.Append(m.Return.InnerTypeName);
			sb.Append(">(");
			sb.Append(methodLit);
			sb.Append(", __ct => __Stream_");
			sb.Append(m.SlotIndex);
			sb.Append(m.TypeArguments);
			sb.Append('(');
			EmitStreamCallArgs(ref sb, m, "__ct");
			sb.Append("), ");
			sb.Append(callerCt);
			sb.AppendLine(");");
		}
		sb.AppendLine("\t}");

		// 私有迭代器方法
		sb.Append("\tprivate async global::System.Collections.Generic.IAsyncEnumerable<");
		sb.Append(m.Return.InnerTypeName);
		sb.Append("> __Stream_");
		sb.Append(m.SlotIndex);
		sb.Append(m.TypeParameters);
		sb.Append('(');
		var first = true;
		foreach (var p in m.Parameters) {
			if (p.Name == m.CancellationTokenParamName) {
				continue;
			}
			if (!first) sb.Append(", ");
			first = false;
			sb.Append(p.TypeName);
			sb.Append(' ');
			sb.Append(p.Name);
		}
		if (!first) sb.Append(", ");
		sb.Append("[global::System.Runtime.CompilerServices.EnumeratorCancellationAttribute] global::System.Threading.CancellationToken __streamCt");
		sb.Append(')');
		sb.Append(m.Constraints);
		sb.AppendLine(" {");

		sb.Append("\t\tvar __config = global::System.Threading.Volatile.Read(ref _config);");
		sb.AppendLine();
		sb.Append("\t\tif (__config is null) global::RestFetch.ThrowHelper.ThrowNotBuilt(");
		sb.Append(classLit);
		sb.Append(", ");
		sb.Append(methodLit);
		sb.AppendLine(");");

		sb.AppendLine("\t\tvar __resourceManager = new global::RestFetch.ResourceManager();");
		sb.AppendLine("\t\tvar __failed = false;");
		sb.AppendLine("\t\tglobal::System.Threading.CancellationTokenSource? __totalCts = null;");
		sb.AppendLine("\t\tvar __hasTotalTimeout = false;");
		sb.AppendLine("\t\tlong __totalDeadline = 0;");
		sb.AppendLine("\t\tglobal::System.TimeSpan __totalTimeout = default;");
		sb.AppendLine("\t\tglobal::RestFetch.ApiContext? __context = null;");
		sb.Append("\t\t");
		sb.Append(group.ResponseTypeName);
		sb.AppendLine("? __resp = default;");
		sb.Append("\t\tglobal::System.Collections.Generic.IAsyncEnumerator<global::RestFetch.WebUtilities.SseEventResult<");
		sb.Append(GetStreamingElementTypeName(m));
		sb.AppendLine(">> __enumerator = default!;");

		sb.AppendLine("\t\ttry {");
		sb.AppendLine("\t\t\ttry {");

		if (m.Body is { TakeOwnershipOfArgument: true } ownedBody) {
			if (ownedBody.IsNullable) {
				sb.Append("\t\t\t\tif (");
				sb.Append(ownedBody.ParamName);
				sb.AppendLine(" is global::System.IDisposable __ownedBodyArg) __resourceManager.TakeOwnership(__ownedBodyArg);");
			} else {
				sb.Append("\t\t\t\t__resourceManager.TakeOwnership(");
				sb.Append(ownedBody.ParamName);
				sb.AppendLine(");");
			}
		}

		EmitTotalTimeoutSetup(ref sb, m.SlotIndex, "__streamCt", "\t\t\t\t");
		EmitContextCreation(ref sb, group, m, returnsAsyncEnumerable: true, "\t\t\t\t");
		EmitSendOrPipeline(ref sb, group, m, isStreaming: true, "\t\t\t\t");

		// 流式返回: TotalTimeout 覆盖到建连+收到响应头+ExceptionFactory+OnSuccess(Q17)
		if (!m.AllowAnyStatusCode) {
			EmitExceptionFactoryCall(ref sb, group, m, "__effectiveCt", "\t\t\t\t");
		}
		EmitOnSuccessCall(ref sb, m, "default(object?)", "__effectiveCt", "\t\t\t\t");
		sb.AppendLine("\t\t\t\tif (__totalCts is not null) { __totalCts.Dispose(); __totalCts = null; __hasTotalTimeout = false; __effectiveCt = __streamCt; }");
		sb.Append("\t\t\t\t__enumerator = ");
		EmitStreamingDeserializerCall(ref sb, group, m, "__streamCt");
		sb.AppendLine(".GetAsyncEnumerator(__streamCt);");

		sb.AppendLine("\t\t\t} catch (global::System.Exception __ex) {");
		sb.AppendLine("\t\t\t\t__failed = true;");
		sb.AppendLine("\t\t\t\tvar __finalEx = __ex;");
		sb.AppendLine("\t\t\t\tif (__ex is global::System.OperationCanceledException && !__streamCt.IsCancellationRequested && __hasTotalTimeout && ((__totalCts is not null && __totalCts.IsCancellationRequested) || global::System.Diagnostics.Stopwatch.GetTimestamp() >= __totalDeadline)) {");
		sb.AppendLine("\t\t\t\t\t__finalEx = new global::RestFetch.RestFetchTimeoutException(__context?.MethodName ?? " + methodLit + ", __context?.Id ?? default, __totalTimeout, isAttemptTimeout: false, __ex);");
		sb.AppendLine("\t\t\t\t}");
		EmitInvokeOnError(ref sb, m, "__finalEx", "__streamCt", "\t\t\t\t");
		sb.AppendLine("\t\t\t\tif (ReferenceEquals(__finalEx, __ex)) throw;");
		sb.AppendLine("\t\t\t\tglobal::RestFetch.ThrowHelper.Throw(__finalEx);");
		sb.AppendLine("\t\t\t}");

		// 进入流式迭代(严禁 yield return 放在 try-catch 内)
		sb.AppendLine("\t\t\ttry {");
		sb.AppendLine("\t\t\t\twhile (true) {");
		sb.AppendLine("\t\t\t\t\tbool __moved;");
		sb.AppendLine("\t\t\t\t\ttry {");
		sb.AppendLine("\t\t\t\t\t\t__moved = await __enumerator.MoveNextAsync().ConfigureAwait(false);");
		if (m.OnError is not null) {
			sb.AppendLine("\t\t\t\t\t} catch (global::System.Exception __iterEx) {");
			sb.AppendLine("\t\t\t\t\t\t__failed = true;");
			EmitInvokeOnError(ref sb, m, "__iterEx", "__streamCt", "\t\t\t\t\t\t");
			sb.AppendLine("\t\t\t\t\t\tthrow;");
			sb.AppendLine("\t\t\t\t\t}");
		} else {
			sb.AppendLine("\t\t\t\t\t} catch (global::System.Exception) {");
			sb.AppendLine("\t\t\t\t\t\t__failed = true;");
			sb.AppendLine("\t\t\t\t\t\tthrow;");
			sb.AppendLine("\t\t\t\t\t}");
		}
		sb.AppendLine("\t\t\t\t\tif (!__moved) break;");
		sb.AppendLine("\t\t\t\t\tvar __evt = __enumerator.Current;");
		sb.AppendLine("\t\t\t\t\tif (__evt.IsError) {");
		sb.AppendLine("\t\t\t\t\t\tbool __skip;");
		sb.AppendLine("\t\t\t\t\t\ttry {");
		var sseHookType = m.OnSseEventError?.TypeName ?? "global::RestFetch.DefaultOnSseEventError";
		var sseCfgAwait = (m.OnSseEventError?.ConfigureAwait ?? false) ? "" : ".ConfigureAwait(false)";
		sb.Append("\t\t\t\t\t\t\t__skip = await ");
		sb.Append(sseHookType);
		sb.Append(".OnSseEventError(__evt.Error, __context!, __streamCt)");
		sb.Append(sseCfgAwait);
		sb.AppendLine(";");
		if (m.OnError is not null) {
			sb.AppendLine("\t\t\t\t\t\t} catch (global::System.Exception __sseHookEx) {");
			sb.AppendLine("\t\t\t\t\t\t\t__failed = true;");
			EmitInvokeOnError(ref sb, m, "__sseHookEx", "__streamCt", "\t\t\t\t\t\t\t");
			sb.AppendLine("\t\t\t\t\t\t\tthrow;");
			sb.AppendLine("\t\t\t\t\t\t}");
		} else {
			sb.AppendLine("\t\t\t\t\t\t} catch (global::System.Exception) {");
			sb.AppendLine("\t\t\t\t\t\t\t__failed = true;");
			sb.AppendLine("\t\t\t\t\t\t\tthrow;");
			sb.AppendLine("\t\t\t\t\t\t}");
		}
		sb.AppendLine("\t\t\t\t\t\tif (__skip) continue;");
		sb.AppendLine("\t\t\t\t\t\t__failed = true;");
		EmitInvokeOnError(ref sb, m, "__evt.Error", "__streamCt", "\t\t\t\t\t\t");
		sb.AppendLine("\t\t\t\t\t\tglobal::RestFetch.ThrowHelper.Throw(__evt.Error);");
		sb.AppendLine("\t\t\t\t\t}");
		sb.AppendLine("\t\t\t\t\tyield return __evt.Value!;");
		sb.AppendLine("\t\t\t\t}");
		sb.AppendLine("\t\t\t} finally {");
		sb.AppendLine("\t\t\t\tawait __enumerator.DisposeAsync().ConfigureAwait(false);");
		sb.AppendLine("\t\t\t}");

		sb.AppendLine("\t\t} finally {");
		sb.AppendLine("\t\t\t__totalCts?.Dispose();");
		sb.AppendLine("\t\t\t__resp?.Dispose();");
		sb.AppendLine("\t\t\tif (__failed) __resourceManager.DisposeOnError(); else __resourceManager.Dispose();");
		sb.AppendLine("\t\t}");
		sb.AppendLine("\t}");
	}

	private static string GetStreamingElementTypeName(MethodModel m) {
		var r = m.Return;
		var nullablePayload = r.IsPayloadValueType ? r.PayloadTypeName : $"{r.PayloadTypeName}?";
		return r.Kind switch {
			MethodReturnKind.SseString => "string?",
			MethodReturnKind.SseJsonNode => "global::System.Text.Json.Nodes.JsonNode?",
			MethodReturnKind.SseJsonDocument => "global::System.Text.Json.JsonDocument?",
			MethodReturnKind.SseEvent => "global::RestFetch.WebUtilities.SseEvent",
			MethodReturnKind.SseEventString => "global::RestFetch.WebUtilities.SseEvent<string?>",
			MethodReturnKind.SseEventJsonNode => "global::RestFetch.WebUtilities.SseEvent<global::System.Text.Json.Nodes.JsonNode?>",
			MethodReturnKind.SseEventJsonDocument => "global::RestFetch.WebUtilities.SseEvent<global::System.Text.Json.JsonDocument?>",
			MethodReturnKind.SseEventJson => $"global::RestFetch.WebUtilities.SseEvent<{nullablePayload}>",
			MethodReturnKind.SseItemString => "global::System.Net.ServerSentEvents.SseItem<string?>",
			MethodReturnKind.SseItemJsonNode => "global::System.Net.ServerSentEvents.SseItem<global::System.Text.Json.Nodes.JsonNode?>",
			MethodReturnKind.SseItemJsonDocument => "global::System.Net.ServerSentEvents.SseItem<global::System.Text.Json.JsonDocument?>",
			MethodReturnKind.SseItemJson => $"global::System.Net.ServerSentEvents.SseItem<{nullablePayload}>",
			_ => nullablePayload
		};
	}

	private static void EmitStreamCallArgs(ref Utf16ValueStringBuilder sb, MethodModel m, string ctArg) {
		var first = true;
		foreach (var p in m.Parameters) {
			if (p.Name == m.CancellationTokenParamName) {
				continue;
			}
			if (!first) sb.Append(", ");
			first = false;
			sb.Append(p.Name);
		}
		if (!first) sb.Append(", ");
		sb.Append(ctArg);
	}

	private static void EmitDisposedAndConfigGuard(ref Utf16ValueStringBuilder sb, string classLit, string methodLit) {
		sb.AppendLine("\t\tif (global::System.Threading.Volatile.Read(ref _disposed) != 0) {");
		sb.Append("\t\t\tglobal::RestFetch.ThrowHelper.ThrowObjectDisposed(");
		sb.Append(classLit);
		sb.AppendLine(");");
		sb.AppendLine("\t\t}");
		sb.AppendLine("\t\tvar __config = global::System.Threading.Volatile.Read(ref _config);");
		sb.AppendLine("\t\tif (__config is null) {");
		sb.Append("\t\t\tglobal::RestFetch.ThrowHelper.ThrowNotBuilt(");
		sb.Append(classLit);
		sb.Append(", ");
		sb.Append(methodLit);
		sb.AppendLine(");");
		sb.AppendLine("\t\t}");
	}

	private static void EmitTotalTimeoutSetup(ref Utf16ValueStringBuilder sb, int slotIndex, string callerCt, string indent = "\t\t\t") {
		sb.Append(indent);
		sb.Append("var __timeoutOpts = __config.TimeoutOptions[");
		sb.Append(slotIndex);
		sb.AppendLine("];");
		sb.Append(indent);
		sb.Append("var __effectiveCt = ");
		sb.Append(callerCt);
		sb.AppendLine(";");
		sb.Append(indent);
		sb.AppendLine("if (__timeoutOpts is { TotalTimeout: > 0 }) {");
		sb.Append(indent);
		sb.AppendLine("\t__hasTotalTimeout = true;");
		sb.Append(indent);
		sb.AppendLine("\t__totalTimeout = global::System.TimeSpan.FromSeconds(__timeoutOpts.TotalTimeout.Value);");
		sb.Append(indent);
		sb.AppendLine("\t__totalDeadline = global::RestFetch.ResilienceHelper.ComputeDeadlineTimestamp(__totalTimeout);");
		sb.Append(indent);
		sb.Append("\t__totalCts = ");
		sb.Append(callerCt);
		sb.Append(".CanBeCanceled ? global::System.Threading.CancellationTokenSource.CreateLinkedTokenSource(");
		sb.Append(callerCt);
		sb.AppendLine(") : new global::System.Threading.CancellationTokenSource();");
		sb.Append(indent);
		sb.AppendLine("\t__totalCts.CancelAfter(__totalTimeout);");
		sb.Append(indent);
		sb.AppendLine("\t__effectiveCt = __totalCts.Token;");
		sb.Append(indent);
		sb.AppendLine("}");
	}

	private static void EmitContextCreation(ref Utf16ValueStringBuilder sb, ApiGroupModel group, MethodModel m, bool returnsAsyncEnumerable, string indent = "\t\t\t") {
		sb.Append(indent);
		sb.Append("var __requestId = ");
		sb.Append(m.IdGeneratorTypeName);
		sb.AppendLine(".NextId();");

		string returnTypeInfoExpr;
		if (m.Return.IsInnerGenericParam) {
			returnTypeInfoExpr = $"new global::RestFetch.ReturnTypeInfo(typeof({m.Return.PayloadTypeName}), {(m.Return.IsInnerNullable ? "true" : "false")}, {(m.Return.SkipNullableCheck ? "true" : "false")}, true, global::RestFetch.ReturnTypeKind.{m.Return.ReturnTypeKindEnumName}, global::RestFetch.ReturnTypeWrapperKind.{m.Return.WrapperKindEnumName})";
		} else {
			returnTypeInfoExpr = $"__ReturnTypeInfo_{m.SlotIndex}";
		}

		sb.Append(indent);
		sb.Append("global::System.Collections.Generic.Dictionary<string, object?>? __metadata = ");
		if (m.StaticMetadata.Length == 0 && m.DynamicMetadata.Length == 0) {
			sb.AppendLine("null;");
		} else {
			sb.Append("__BuildMetadata_");
			sb.Append(m.SlotIndex);
			sb.Append(m.TypeArguments);
			sb.Append('(');
			for (var i = 0; i < m.DynamicMetadata.Length; ++i) {
				if (i > 0) sb.Append(", ");
				sb.Append(m.DynamicMetadata[i].ParamName);
			}
			sb.AppendLine(");");
		}

		sb.Append(indent);
		sb.Append("__context = new global::RestFetch.ApiContext(id: __requestId, client: Client, methodName: ");
		sb.Append(SymbolDisplay.FormatLiteral(m.Name, true));
		sb.Append(", className: ");
		sb.Append(SymbolDisplay.FormatLiteral(group.FullDisplayName, true));
		sb.Append(", returnsAsyncEnumerable: ");
		sb.Append(returnsAsyncEnumerable ? "true" : "false");
		sb.Append(", httpMethod: global::System.Net.Http.HttpMethod.");
		sb.Append(m.HttpMethodName);
		sb.Append(", options: Client.Options, metadata: __metadata, returnTypeInfo: ");
		sb.Append(returnTypeInfoExpr);
		sb.AppendLine(");");

		// URL 构造
		sb.Append(indent);
		sb.Append("__context.Url = __BuildUrl_");
		sb.Append(m.SlotIndex);
		sb.Append(m.TypeArguments);
		sb.Append('(');
		var firstUrlArg = true;
		for (var i = 0; i < m.Parameters.Length; ++i) {
			if (!ApiGroupScaffoldingEmitter.IsParamUsedInUrl(m, i)) {
				continue;
			}
			if (!firstUrlArg) sb.Append(", ");
			firstUrlArg = false;
			sb.Append(m.Parameters[i].Name);
		}
		sb.AppendLine(");");

		// Headers 构造
		if (m.StaticHeaders.Length > 0 || m.DynamicHeaders.Length > 0) {
			sb.Append(indent);
			sb.Append("__context.Headers = __BuildHeaders_");
			sb.Append(m.SlotIndex);
			sb.Append(m.TypeArguments);
			sb.Append('(');
			for (var i = 0; i < m.DynamicHeaders.Length; ++i) {
				if (i > 0) sb.Append(", ");
				sb.Append(m.DynamicHeaders[i].ParamName);
			}
			sb.AppendLine(");");
		}
	}

	private static void EmitSendOrPipeline(ref Utf16ValueStringBuilder sb, ApiGroupModel group, MethodModel m, bool isStreaming, string indent = "\t\t\t") {
		var resp = group.ResponseTypeName;
		var defaultPred = group.DefaultRetryPredicateTypeName ?? $"global::RestFetch.NoOpRetryPredicate<{resp}>";
		var compileWinner = m.MethodRetry ?? group.ClassRetry;
		var compilePred = compileWinner?.PredicateTypeName ?? defaultPred;

		sb.Append(indent);
		sb.Append("var __retryOpts = __config.RetryOptions[");
		sb.Append(m.SlotIndex);
		sb.AppendLine("];");

		// 前置 Retry 安全校验(每请求、正确单态化, Q5 / ADR-0001, 且严格遵守覆盖而非合并)
		sb.Append(indent);
		sb.AppendLine("if (__retryOpts is not null) {");
		sb.Append(indent);
		sb.AppendLine("\tif (__retryOpts.ValidateHttpMethod is not null) __retryOpts.ValidateHttpMethod(__context.HttpMethod, __retryOpts, __context);");
		if (compilePred != defaultPred) {
			sb.Append(indent);
			sb.Append("\telse if (__config.UseRuntimeDefaultRetry[");
			sb.Append(m.SlotIndex);
			sb.Append("]) global::RestFetch.RetryPredicateHelper.ValidateHttpMethod<");
			sb.Append(defaultPred);
			sb.Append(", ");
			sb.Append(resp);
			sb.AppendLine(">(__context.HttpMethod, __retryOpts, __context);");
			sb.Append(indent);
			sb.Append("\telse global::RestFetch.RetryPredicateHelper.ValidateHttpMethod<");
			sb.Append(compilePred);
			sb.Append(", ");
			sb.Append(resp);
			sb.AppendLine(">(__context.HttpMethod, __retryOpts, __context);");
		} else {
			sb.Append(indent);
			sb.Append("\telse global::RestFetch.RetryPredicateHelper.ValidateHttpMethod<");
			sb.Append(defaultPred);
			sb.Append(", ");
			sb.Append(resp);
			sb.AppendLine(">(__context.HttpMethod, __retryOpts, __context);");
		}

		if (m.Body is not null) {
			sb.Append(indent);
			sb.Append("\tif (__retryOpts.ValidateRequestBody is not null) __retryOpts.ValidateRequestBody(");
			sb.Append(m.Body.ParamName);
			sb.AppendLine(", __retryOpts, __context);");
			if (compilePred != defaultPred) {
				sb.Append(indent);
				sb.Append("\telse if (__config.UseRuntimeDefaultRetry[");
				sb.Append(m.SlotIndex);
				sb.Append("]) ");
				sb.Append(defaultPred);
				sb.Append(".ValidateRequestBody(");
				sb.Append(m.Body.ParamName);
				sb.AppendLine(", __retryOpts, __context);");
				sb.Append(indent);
				sb.Append("\telse ");
				sb.Append(compilePred);
				sb.Append(".ValidateRequestBody(");
				sb.Append(m.Body.ParamName);
				sb.AppendLine(", __retryOpts, __context);");
			} else {
				sb.Append(indent);
				sb.Append("\telse ");
				sb.Append(defaultPred);
				sb.Append(".ValidateRequestBody(");
				sb.Append(m.Body.ParamName);
				sb.AppendLine(", __retryOpts, __context);");
			}
		} else {
			sb.Append(indent);
			sb.AppendLine("\tif (__retryOpts.ValidateRequestBody is not null) __retryOpts.ValidateRequestBody(null, __retryOpts, __context);");
		}
		sb.Append(indent);
		sb.AppendLine("}");

		sb.Append(indent);
		sb.Append("var __pipeline = __config.Pipelines[");
		sb.Append(m.SlotIndex);
		sb.AppendLine("];");
		if (!isStreaming) {
			sb.Append(indent);
			sb.Append(resp);
			sb.AppendLine(" __resp;");
			if (m.Return.Kind == MethodReturnKind.RawResponse) {
				sb.Append(indent);
				sb.AppendLine("global::RestFetch.ResourceManager? __attemptRmRef = null;");
			}
		}

		// 零配置快速路径: 不进 Polly, 不借 ResilienceContext
		sb.Append(indent);
		sb.AppendLine("if (__pipeline is null) {");
		EmitSingleAttemptBody(
			ref sb,
			group,
			m,
			rmVar: "__resourceManager",
			ctVar: "__effectiveCt",
			attemptStateVar: null,
			clientExpr: "Client",
			contextVar: "__context",
			timeoutOptsExpr: "__timeoutOpts",
			bodyParamExpr: m.Body?.ParamName,
			indent + "\t");
		sb.Append(indent);
		sb.AppendLine("\t__resp = __attemptResp;");
		if (!isStreaming) {
			sb.Append(indent);
			sb.AppendLine("\t__resourceManager.TakeOwnership(__resp);");
		}
		sb.Append(indent);
		sb.AppendLine("} else {");
		// Pipeline / Retry 路径 (static async lambda + ValueTuple 状态, 消除每次请求的闭包与委托堆分配)
		sb.Append(indent);
		sb.AppendLine("\tvar __attemptRm = new global::RestFetch.ResourceManager(__resourceManager);");
		if (!isStreaming && m.Return.Kind == MethodReturnKind.RawResponse) {
			sb.Append(indent);
			sb.AppendLine("\t__attemptRmRef = __attemptRm;");
		}
		sb.Append(indent);
		sb.AppendLine("\t__resourceManager.TakeOwnership(__attemptRm);");
		sb.Append(indent);
		sb.AppendLine("\tvar __attemptState = new global::RestFetch.AttemptExecutionState {");
		sb.Append(indent);
		sb.AppendLine("\t\tHasTotalTimeout = __hasTotalTimeout,");
		sb.Append(indent);
		sb.AppendLine("\t\tTotalDeadlineTimestamp = __totalDeadline,");
		sb.Append(indent);
		sb.AppendLine("\t\tTotalTimeout = __totalTimeout,");
		sb.Append(indent);
		sb.AppendLine("\t\tAttemptResourceManager = __attemptRm,");
		sb.Append(indent);
		sb.AppendLine("\t\tBaseUrl = __context.Url,");
		sb.Append(indent);
		sb.AppendLine("\t\tHadInitialHeaders = __context.Headers is not null,");
		sb.Append(indent);
		sb.AppendLine("\t\tHeaderSnapshot = __context.Headers?.CaptureSnapshot() ?? default,");
		sb.Append(indent);
		sb.AppendLine("\t\tTimeoutOptions = __timeoutOpts");
		sb.Append(indent);
		sb.AppendLine("\t};");
		sb.Append(indent);
		sb.AppendLine("\tvar __rc = global::Polly.ResilienceContextPool.Shared.Get(__effectiveCt);");
		sb.Append(indent);
		sb.AppendLine("\ttry {");
		sb.Append(indent);
		sb.AppendLine("\t\t__rc.Properties.Set(ApiContextKey, __context);");
		sb.Append(indent);
		sb.AppendLine("\t\t__rc.Properties.Set(global::RestFetch.ResilienceHelper.AttemptStateKey, __attemptState);");
		sb.Append(indent);
		sb.AppendLine("\t\t__resp = await __pipeline.ExecuteAsync(static async (__pollyCtx, __execState) => {");
		sb.Append(indent);
		if (m.Body is not null) {
			sb.AppendLine("\t\t\tvar (__execClient, __execCtx, __execAttemptState, __execAttemptRm, __execBody) = __execState;");
		} else {
			sb.AppendLine("\t\t\tvar (__execClient, __execCtx, __execAttemptState, __execAttemptRm) = __execState;");
		}
		sb.Append(indent);
		sb.AppendLine("\t\t\tif (__execAttemptState.AttemptNumber++ > 0) {");
		sb.Append(indent);
		sb.AppendLine("\t\t\t\t__execAttemptRm.Reset(swallowExceptions: true);");
		sb.Append(indent);
		sb.AppendLine("\t\t\t\t__execCtx.Url = __execAttemptState.BaseUrl;");
		sb.Append(indent);
		sb.AppendLine("\t\t\t\tif (!__execAttemptState.HadInitialHeaders) __execCtx.Headers = null;");
		sb.Append(indent);
		sb.AppendLine("\t\t\t\telse if (__execCtx.Headers is { } __retryHeaders) __retryHeaders.RestoreSnapshot(in __execAttemptState.HeaderSnapshot);");
		sb.Append(indent);
		sb.AppendLine("\t\t\t}");
		sb.Append(indent);
		sb.AppendLine("\t\t\ttry {");
		EmitSingleAttemptBody(
			ref sb,
			group,
			m,
			rmVar: "__execAttemptRm",
			ctVar: "__pollyCtx.CancellationToken",
			attemptStateVar: "__execAttemptState",
			clientExpr: "__execClient",
			contextVar: "__execCtx",
			timeoutOptsExpr: "__execAttemptState.TimeoutOptions",
			bodyParamExpr: m.Body is not null ? "__execBody" : null,
			indent + "\t\t\t\t");
		sb.Append(indent);
		sb.AppendLine("\t\t\t\treturn __attemptResp;");
		sb.Append(indent);
		sb.AppendLine("\t\t\t} catch {");
		sb.Append(indent);
		sb.AppendLine("\t\t\t\t__execAttemptRm.Reset(swallowExceptions: true);");
		sb.Append(indent);
		sb.AppendLine("\t\t\t\tthrow;");
		sb.Append(indent);
		sb.AppendLine("\t\t\t}");
		sb.Append(indent);
		if (m.Body is not null) {
			sb.Append("\t\t}, __rc, (Client, __context, __attemptState, __attemptRm, ");
			sb.Append(m.Body.ParamName);
			sb.AppendLine(")).ConfigureAwait(false);");
		} else {
			sb.AppendLine("\t\t}, __rc, (Client, __context, __attemptState, __attemptRm)).ConfigureAwait(false);");
		}
		if (!isStreaming) {
			sb.Append(indent);
			sb.AppendLine("\t\t__resourceManager.TakeOwnership(__resp);");
		}
		sb.Append(indent);
		sb.AppendLine("\t} finally {");
		sb.Append(indent);
		sb.AppendLine("\t\tglobal::Polly.ResilienceContextPool.Shared.Return(__rc);");
		sb.Append(indent);
		sb.AppendLine("\t}");
		sb.Append(indent);
		sb.AppendLine("}");
	}

	private static void EmitSingleAttemptBody(
		ref Utf16ValueStringBuilder sb,
		ApiGroupModel group,
		MethodModel m,
		string rmVar,
		string ctVar,
		string? attemptStateVar,
		string clientExpr,
		string contextVar,
		string timeoutOptsExpr,
		string? bodyParamExpr,
		string indent) {
		var transportBodyType = m.Body?.TransportBodyTypeName ?? group.DefaultTransportBodyTypeName;
		var sendCfgAwait = group.ProxyConfigureAwait ? "" : ".ConfigureAwait(false)";

		// AttemptTimeout linked CTS (ADR-0006)
		sb.Append(indent);
		sb.AppendLine("global::System.Threading.CancellationTokenSource? __attemptCts = null;");
		sb.Append(indent);
		sb.Append("var __attemptCt = ");
		sb.Append(ctVar);
		sb.AppendLine(";");
		sb.Append(indent);
		sb.AppendLine("var __attemptTimeout = default(global::System.TimeSpan);");
		sb.Append(indent);
		sb.Append("if (");
		sb.Append(timeoutOptsExpr);
		sb.AppendLine(" is { AttemptTimeout: > 0 } __attemptTimeoutOpts) {");
		sb.Append(indent);
		sb.AppendLine("\t__attemptTimeout = global::System.TimeSpan.FromSeconds(__attemptTimeoutOpts.AttemptTimeout.Value);");
		sb.Append(indent);
		sb.Append("\t__attemptCts = ");
		sb.Append(ctVar);
		sb.Append(".CanBeCanceled ? global::System.Threading.CancellationTokenSource.CreateLinkedTokenSource(");
		sb.Append(ctVar);
		sb.AppendLine(") : new global::System.Threading.CancellationTokenSource();");
		sb.Append(indent);
		sb.AppendLine("\t__attemptCts.CancelAfter(__attemptTimeout);");
		sb.Append(indent);
		sb.AppendLine("\t__attemptCt = __attemptCts.Token;");
		sb.Append(indent);
		sb.AppendLine("}");

		sb.Append(indent);
		sb.Append(group.ResponseTypeName);
		sb.AppendLine(" __attemptResp;");
		sb.Append(indent);
		sb.AppendLine("try {");

		if (attemptStateVar is not null) {
			sb.Append(indent);
			sb.Append('\t');
			sb.Append(attemptStateVar);
			sb.AppendLine(".InTransport = false;");
		}

		// 1. 请求体转换器
		if (m.Body is { } body) {
			var bodyCfgAwait = body.ConfigureAwait ? "" : ".ConfigureAwait(false)";
			var jsonCtxArg = body.JsonContextTypeName is not null ? $"{body.JsonContextTypeName}.Default" : "null";
			sb.Append(indent);
			sb.Append('\t');
			sb.Append(transportBodyType);
			sb.Append("? __body = default;");
			sb.AppendLine();

			var bodyIndent = indent + "\t";
			var bodyExpr = bodyParamExpr ?? body.ParamName;
			var bodyArgExpr = bodyExpr;
			if (body.IsNullableValueType) {
				// Use HasValue / .Value explicitly so C# 15 union? parameters never trigger union pattern-matching unwrapping.
				sb.Append(bodyIndent);
				sb.Append("if (");
				sb.Append(bodyExpr);
				sb.AppendLine(".HasValue) {");
				bodyIndent += "\t";
				bodyArgExpr = bodyExpr + ".Value";
			} else if (body.IsNullable) {
				sb.Append(bodyIndent);
				sb.Append("if (");
				sb.Append(bodyExpr);
				sb.AppendLine(" is not null) {");
				bodyIndent += "\t";
			}

			sb.Append(bodyIndent);
			sb.Append("__body = await ");
			sb.Append(body.SerializerTypeName);
			sb.Append(".Serialize");
			if (body.IsJsonBody && body.JsonBodyInnerTypeName is not null) {
				sb.Append('<');
				sb.Append(body.JsonBodyInnerTypeName);
				sb.Append('>');
			} else if (body.UseGenericSerializeMethod) {
				sb.Append('<');
				sb.Append(body.ParamTypeName);
				sb.Append('>');
			}
			sb.Append('(');
			sb.Append(bodyArgExpr);
			sb.Append(", ");
			sb.Append(jsonCtxArg);
			sb.Append(", ");
			sb.Append(contextVar);
			sb.Append(", __attemptCt)");
			sb.Append(bodyCfgAwait);
			sb.AppendLine(";");

			if (body.TakeOwnershipOfSerializeResult) {
				sb.Append(bodyIndent);
				sb.Append("if (__body is global::System.IDisposable __dispBody) ");
				sb.Append(rmVar);
				sb.AppendLine(".TakeOwnership(__dispBody);");
			}

			if (body.IsNullable) {
				sb.Append(indent);
				sb.AppendLine("\t}");
			}
		} else {
			sb.Append(indent);
			sb.Append('\t');
			sb.Append(transportBodyType);
			sb.AppendLine("? __body = default;");
		}

		// 2. IBeforeSendHook (尝试级, Q1 / Q15)
		if (m.BeforeSend is { } bs) {
			var bsCfgAwait = bs.ConfigureAwait ? "" : ".ConfigureAwait(false)";
			sb.Append(indent);
			sb.Append("\tawait ");
			sb.Append(bs.TypeName);
			sb.Append(".BeforeSend");
			if (bs.IsGenericAny) {
				sb.Append('<');
				sb.Append(transportBodyType);
				sb.Append('>');
			}
			sb.Append("(__body, ");
			sb.Append(contextVar);
			sb.Append(", ");
			sb.Append(rmVar);
			sb.Append(", __attemptCt)");
			sb.Append(bsCfgAwait);
			sb.AppendLine(";");
		}

		// 3. 传输代理 SendAsync (标为 InTransport = true 以隔离 Hook 异常, Q23)
		if (attemptStateVar is not null) {
			sb.Append(indent);
			sb.Append('\t');
			sb.Append(attemptStateVar);
			sb.AppendLine(".InTransport = true;");
		}

		sb.Append(indent);
		sb.Append("\t__attemptResp = await ");
		sb.Append(clientExpr);
		sb.Append(".SendAsync<");
		sb.Append(transportBodyType);
		sb.Append(">(__body, ");
		sb.Append(contextVar);
		sb.Append(", ");
		sb.Append(rmVar);
		sb.Append(", __attemptCt)");
		sb.Append(sendCfgAwait);
		sb.AppendLine(";");

		if (attemptStateVar is not null) {
			sb.Append(indent);
			sb.Append('\t');
			sb.Append(attemptStateVar);
			sb.AppendLine(".InTransport = false;");
		}

		// 4. IAfterResponseHook (若抛异常则立即释放尚未移交的 __attemptResp)
		if (m.AfterResponse is { } ar) {
			var arCfgAwait = ar.ConfigureAwait ? "" : ".ConfigureAwait(false)";
			sb.Append(indent);
			sb.AppendLine("\ttry {");
			sb.Append(indent);
			sb.Append("\t\tawait ");
			sb.Append(ar.TypeName);
			sb.Append(".AfterResponse(__attemptResp, ");
			sb.Append(contextVar);
			sb.Append(", ");
			sb.Append(rmVar);
			sb.Append(", __attemptCt)");
			sb.Append(arCfgAwait);
			sb.AppendLine(";");
			sb.Append(indent);
			sb.AppendLine("\t} catch {");
			sb.Append(indent);
			sb.AppendLine("\t\t__attemptResp?.Dispose();");
			sb.Append(indent);
			sb.AppendLine("\t\tthrow;");
			sb.Append(indent);
			sb.AppendLine("\t}");
		}

		sb.Append(indent);
		sb.Append("} catch (global::System.OperationCanceledException __oce) when (__attemptCts is not null && __attemptCts.IsCancellationRequested && !");
		sb.Append(ctVar);
		sb.AppendLine(".IsCancellationRequested) {");
		sb.Append(indent);
		sb.Append("\tglobal::RestFetch.ThrowHelper.ThrowTimeout(");
		sb.Append(contextVar);
		sb.Append(".MethodName, ");
		sb.Append(contextVar);
		sb.AppendLine(".Id, __attemptTimeout, isAttemptTimeout: true, __oce);");
		sb.Append(indent);
		sb.AppendLine("\tthrow;");
		sb.Append(indent);
		sb.AppendLine("} finally {");
		sb.Append(indent);
		sb.AppendLine("\t__attemptCts?.Dispose();");
		sb.Append(indent);
		sb.AppendLine("}");
	}

	private static void EmitExceptionFactoryCall(ref Utf16ValueStringBuilder sb, ApiGroupModel group, MethodModel m, string ctVar, string indent = "\t\t\t") {
		var factoryType = m.ExceptionFactory?.TypeName ?? "global::RestFetch.DefaultExceptionFactory";
		var cfgAwait = (m.ExceptionFactory?.ConfigureAwait ?? false) ? "" : ".ConfigureAwait(false)";

		sb.Append(indent);
		sb.Append("var __apiEx = await ");
		sb.Append(factoryType);
		sb.Append(".CreateException(__resp, __context, ");
		sb.Append(ctVar);
		sb.Append(')');
		sb.Append(cfgAwait);
		sb.AppendLine(";");
		sb.Append(indent);
		sb.AppendLine("if (__apiEx is not null) {");
		sb.Append(indent);
		sb.AppendLine("\tglobal::RestFetch.ThrowHelper.Throw(__apiEx);");
		sb.Append(indent);
		sb.AppendLine("}");
	}

	private static void EmitDeserializerCall(ref Utf16ValueStringBuilder sb, ApiGroupModel group, MethodModel m, string ctVar) {
		var r = m.Return;
		var cfgAwait = r.ConfigureAwait ? "" : ".ConfigureAwait(false)";
		var jsonCtx = r.JsonContextTypeName is not null ? $"{r.JsonContextTypeName}.Default" : "null";
		var root = group.ResponseDeserializerRoot;

		sb.Append("\t\t\tvar __respBody = await ");
		switch (r.Kind) {
			case MethodReturnKind.CustomDeserializer:
				sb.Append(r.CustomDeserializerTypeName!);
				sb.Append(".Parse");
				if (r.UseGenericParseMethod) {
					sb.Append('<');
					sb.Append(r.PayloadTypeName);
					sb.Append('>');
				}
				sb.Append("(__resp, __context, ");
				sb.Append(jsonCtx);
				sb.Append(", ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.Stream:
				sb.Append(root);
				sb.Append(".Stream.Parse(__resp, __context, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.String:
				sb.Append(root);
				sb.Append(".PlainText.Parse(__resp, __context, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.ByteArray:
				sb.Append(root);
				sb.Append(".ByteArray.Parse(__resp, __context, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.JsonNode:
				sb.Append(root);
				sb.Append(".JsonNode.Parse(__resp, __context, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.JsonDocument:
				sb.Append(root);
				sb.Append(".JsonDocument.Parse(__resp, __context, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.ApiResponseString:
				sb.Append(root);
				sb.Append(".ApiResponse.ParseString(__resp, __context, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.ApiResponseByteArray:
				sb.Append(root);
				sb.Append(".ApiResponse.ParseByteArray(__resp, __context, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.ApiResponseJsonNode:
				sb.Append(root);
				sb.Append(".ApiResponse.ParseJsonNode(__resp, __context, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.ApiResponseJsonDocument:
				sb.Append(root);
				sb.Append(".ApiResponse.ParseJsonDocument(__resp, __context, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.ApiResponseJson:
				sb.Append(root);
				sb.Append(".ApiResponse.ParseJson<");
				sb.Append(r.PayloadTypeName);
				sb.Append(">(__resp, __context, ");
				sb.Append(jsonCtx);
				sb.Append(", ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			default:
				sb.Append(root);
				sb.Append(".Json.Parse<");
				sb.Append(r.PayloadTypeName);
				sb.Append(">(__resp, __context, ");
				sb.Append(jsonCtx);
				sb.Append(", ");
				sb.Append(ctVar);
				sb.Append(')');
				break;
		}
		sb.Append(cfgAwait);
		sb.AppendLine(";");
	}

	private static void EmitStreamingDeserializerCall(ref Utf16ValueStringBuilder sb, ApiGroupModel group, MethodModel m, string ctVar) {
		var r = m.Return;
		var jsonCtx = r.JsonContextTypeName is not null ? $"{r.JsonContextTypeName}.Default" : "null";
		var root = group.ResponseDeserializerRoot;

		switch (r.Kind) {
			case MethodReturnKind.CustomAsyncEnumerableDeserializer:
				sb.Append(r.CustomDeserializerTypeName!);
				sb.Append(".Parse");
				if (r.UseGenericParseMethod) {
					sb.Append('<');
					sb.Append(r.PayloadTypeName);
					sb.Append('>');
				}
				sb.Append("(__resp!, __context!, ");
				sb.Append(jsonCtx);
				sb.Append(", ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseString:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseString(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseJsonNode:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseJsonNode(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseJsonDocument:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseJsonDocument(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseEvent:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseEvent(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseEventString:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseEventString(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseEventJsonNode:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseEventJsonNode(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseEventJsonDocument:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseEventJsonDocument(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseEventJson:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseEventJson<");
				sb.Append(r.PayloadTypeName);
				sb.Append(">(__resp!, __context!, ");
				sb.Append(jsonCtx);
				sb.Append(", ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseItemString:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseItemString(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseItemJsonNode:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseItemJsonNode(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseItemJsonDocument:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseItemJsonDocument(__resp!, __context!, null, ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			case MethodReturnKind.SseItemJson:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseSseItemJson<");
				sb.Append(r.PayloadTypeName);
				sb.Append(">(__resp!, __context!, ");
				sb.Append(jsonCtx);
				sb.Append(", ");
				sb.Append(ctVar);
				sb.Append(')');
				break;

			default:
				sb.Append(root);
				sb.Append(".AsyncEnumerable.ParseJsonOrSse<");
				sb.Append(r.PayloadTypeName);
				sb.Append(">(__resp!, __context!, ");
				sb.Append(jsonCtx);
				sb.Append(", ");
				sb.Append(ctVar);
				sb.Append(')');
				break;
		}
	}

	private static void EmitOnSuccessCall(ref Utf16ValueStringBuilder sb, MethodModel m, string bodyExpr, string ctVar, string indent = "\t\t\t") {
		if (m.OnSuccess is not { } os) {
			return;
		}

		var cfgAwait = os.ConfigureAwait ? "" : ".ConfigureAwait(false)";
		sb.Append(indent);
		sb.Append("await ");
		sb.Append(os.TypeName);
		sb.Append(".OnSuccess(");
		sb.Append(bodyExpr);
		sb.Append(", __context, ");
		sb.Append(ctVar);
		sb.Append(')');
		sb.Append(cfgAwait);
		sb.AppendLine(";");
	}

	private static void EmitInvokeOnError(ref Utf16ValueStringBuilder sb, MethodModel m, string exVar, string ctVar, string indent) {
		if (m.OnError is not { } oe) {
			return;
		}

		var cfgAwait = oe.ConfigureAwait ? "" : ".ConfigureAwait(false)";
		sb.Append(indent);
		sb.AppendLine("if (__context is not null) {");
		sb.Append(indent);
		sb.AppendLine("\ttry {");
		sb.Append(indent);
		sb.Append("\t\tawait ");
		sb.Append(oe.TypeName);
		sb.Append(".OnError(");
		sb.Append(exVar);
		sb.Append(", __context, ");
		sb.Append(ctVar);
		sb.Append(')');
		sb.Append(cfgAwait);
		sb.AppendLine(";");
		sb.Append(indent);
		sb.AppendLine("\t} catch { }");
		sb.Append(indent);
		sb.AppendLine("}");
	}

	private static void EmitCatchAndFinally(ref Utf16ValueStringBuilder sb, MethodModel m, string callerCt, bool isIterator) {
		var methodLit = SymbolDisplay.FormatLiteral(m.Name, true);
		sb.AppendLine("\t\t} catch (global::System.Exception __ex) {");
		sb.AppendLine("\t\t\t__failed = true;");
		sb.AppendLine("\t\t\tvar __finalEx = __ex;");
		sb.Append("\t\t\tif (__ex is global::System.OperationCanceledException && !");
		sb.Append(callerCt);
		sb.AppendLine(".IsCancellationRequested && __hasTotalTimeout && ((__totalCts is not null && __totalCts.IsCancellationRequested) || global::System.Diagnostics.Stopwatch.GetTimestamp() >= __totalDeadline)) {");
		sb.Append("\t\t\t\t__finalEx = new global::RestFetch.RestFetchTimeoutException(__context?.MethodName ?? ");
		sb.Append(methodLit);
		sb.AppendLine(", __context?.Id ?? default, __totalTimeout, isAttemptTimeout: false, __ex);");
		sb.AppendLine("\t\t\t}");
		EmitInvokeOnError(ref sb, m, "__finalEx", callerCt, "\t\t\t");
		sb.AppendLine("\t\t\tif (ReferenceEquals(__finalEx, __ex)) throw;");
		sb.AppendLine("\t\t\tglobal::RestFetch.ThrowHelper.Throw(__finalEx);");
		sb.AppendLine("\t\t\tthrow;");
		sb.AppendLine("\t\t} finally {");
		sb.AppendLine("\t\t\t__totalCts?.Dispose();");
		sb.AppendLine("\t\t\tif (__failed) __resourceManager.DisposeOnError(); else __resourceManager.Dispose();");
		sb.AppendLine("\t\t}");
	}
}
